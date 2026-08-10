using FluentCleaner.Operations.FileSystem;
using Xunit;

namespace FluentCleaner.WinForms.Tests.Core.Operations.FileSystem;

// CRITICAL: parity test for the two IEmptyDirectoryPruner implementations.
// Both EmptyDirectoryPruner (BCL) and Win32DeletePruner (P/Invoke) are
// valid defaults; this test pins the contract that they produce
// identical observable PruneSummary shape for every input. The two
// implementations differ in error reasons (BCL: exception type names
// like "UnauthorizedAccessException"; P/Invoke: Win32 reason strings
// like "access denied") -- this test asserts the STRUCTURAL parity
// (counts, presence of failures, normalised path) without locking
// in the specific reason wording.
//
// IMPORTANT: each [Fact] runs ONE pruner per `_dir` (not two
// sequentially). Running BCL then native on the same `_dir` in
// a single test surfaces a subtle BCL enumeration edge case
// (Directory.EnumerateFileSystemEntries(..., RecurseSubdirectories=true,
// AttributesToSkip=ReparsePoint) on a tree of junctions behaves
// differently on the second pass) that is not part of the
// interface contract. The two pruners are independently valid
// implementations; they don't share filesystem state in production.
public class EmptyDirectoryPrunerParityTests : IDisposable
{
    private readonly string _dir;
    private readonly EmptyDirectoryPruner _bcl = new();
    private readonly Win32DeletePruner _native = new();

    public EmptyDirectoryPrunerParityTests()
    {
        _dir = Path.Combine(Path.GetTempPath(),
            "FluentCleaner.PrunerParity." + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_dir);
    }

    public void Dispose()
    {
        if (Directory.Exists(_dir))
            try { Directory.Delete(_dir, recursive: true); } catch { /* ignore */ }
    }

    [Fact]
    public async Task Prune_HappyPath_ProducesSameCounts()
    {
        var bclRoot = MakeSimpleTree("bcl-happy");
        var nativeRoot = MakeSimpleTree("native-happy");

        var bcl = await _bcl.PruneAsync(bclRoot, CancellationToken.None);
        var native = await _native.PruneAsync(nativeRoot, CancellationToken.None);

        Assert.Equal(bcl.RemovedFiles, native.RemovedFiles);
        Assert.Equal(bcl.RemovedDirectories, native.RemovedDirectories);
        Assert.Equal(bcl.Cancelled, native.Cancelled);
        Assert.Empty(bcl.Failures);
        Assert.Empty(native.Failures);
    }

    [Fact]
    public async Task Prune_AlreadyEmpty_ProducesZeroCounts()
    {
        var bclRoot = Path.Combine(_dir, "bcl-empty");
        var nativeRoot = Path.Combine(_dir, "native-empty");
        Directory.CreateDirectory(bclRoot);
        Directory.CreateDirectory(nativeRoot);

        var bcl = await _bcl.PruneAsync(bclRoot, CancellationToken.None);
        var native = await _native.PruneAsync(nativeRoot, CancellationToken.None);

        Assert.Equal(0, bcl.RemovedFiles);
        Assert.Equal(0, native.RemovedFiles);
        Assert.Equal(0, bcl.RemovedDirectories);
        Assert.Equal(0, native.RemovedDirectories);
        Assert.False(bcl.Cancelled);
        Assert.False(native.Cancelled);
    }

    [Fact]
    public async Task Prune_NonExistentPath_ProducesZeroCountsNoFailure()
    {
        // Non-existent paths are independent of disk state -- both
        // pruners can run on the same path safely.
        var ghost = Path.Combine(_dir, "never-existed");

        var bcl = await _bcl.PruneAsync(ghost, CancellationToken.None);
        var native = await _native.PruneAsync(ghost, CancellationToken.None);

        Assert.Equal(0, bcl.RemovedFiles);
        Assert.Equal(0, native.RemovedFiles);
        Assert.Empty(bcl.Failures);
        Assert.Empty(native.Failures);
    }

    [Fact]
    public async Task Prune_FileNotDir_RecordsFailure()
    {
        // Each pruner gets its OWN file path (no shared state).
        var bclFile = Path.Combine(_dir, "bcl-file.txt");
        File.WriteAllText(bclFile, "x");
        var bcl = await _bcl.PruneAsync(bclFile, CancellationToken.None);
        Assert.NotEmpty(bcl.Failures);

        var nativeFile = Path.Combine(_dir, "native-file.txt");
        File.WriteAllText(nativeFile, "x");
        var native = await _native.PruneAsync(nativeFile, CancellationToken.None);
        Assert.NotEmpty(native.Failures);
    }

    [Fact]
    public async Task Prune_PreCancelled_BothThrow()
    {
        var bclRoot = Path.Combine(_dir, "bcl-pre-cancel");
        var nativeRoot = Path.Combine(_dir, "native-pre-cancel");
        Directory.CreateDirectory(bclRoot);
        Directory.CreateDirectory(nativeRoot);

        using var cts = new CancellationTokenSource();
        cts.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => _bcl.PruneAsync(bclRoot, cts.Token));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => _native.PruneAsync(nativeRoot, cts.Token));
    }

    [Fact]
    public async Task Prune_ReparsePoint_RecordsFailure()
    {
        // Each pruner gets its OWN setup. Running them sequentially
        // on the same root surfaces a BCL enumeration edge case
        // (see class-level comment) we don't want to drive tests
        // through.
        var (bclRoot, bclJunction) = MakeReparseSetup("bcl");
        var (nativeRoot, nativeJunction) = MakeReparseSetup("native");
        try
        {
            var bcl = await _bcl.PruneAsync(bclRoot, CancellationToken.None);
            var native = await _native.PruneAsync(nativeRoot, CancellationToken.None);

            // Both: real file deleted (1), empty external dir under
            // root also deleted (1), junction recorded as failure
            // (its external target is owned by something else).
            Assert.Equal(1, bcl.RemovedFiles);
            Assert.Equal(1, native.RemovedFiles);
            Assert.Equal(1, bcl.RemovedDirectories);
            Assert.Equal(1, native.RemovedDirectories);
            Assert.Contains(bcl.Failures, f => f.Reason == "reparse point");
            Assert.Contains(native.Failures, f => f.Reason == "reparse point");
        }
        finally
        {
            try { Directory.Delete(bclJunction, recursive: false); } catch { /* ignore */ }
            try { Directory.Delete(nativeJunction, recursive: false); } catch { /* ignore */ }
        }
    }

    [Fact]
    public async Task Prune_ReasonShape_NonEmptyForEachImpl()
    {
        // One pruner at a time. The reason wording DIFFERS between
        // impls (BCL: exception type name; P/Invoke: Win32 reason
        // string) -- we just assert the diagnostic information is
        // preserved either way.
        var bclFile = Path.Combine(_dir, "bcl-shape.bin");
        File.WriteAllText(bclFile, "x");
        var bcl = await _bcl.PruneAsync(bclFile, CancellationToken.None);
        Assert.Single(bcl.Failures);
        Assert.False(string.IsNullOrWhiteSpace(bcl.Failures[0].Reason));

        var nativeFile = Path.Combine(_dir, "native-shape.bin");
        File.WriteAllText(nativeFile, "x");
        var native = await _native.PruneAsync(nativeFile, CancellationToken.None);
        Assert.Single(native.Failures);
        Assert.False(string.IsNullOrWhiteSpace(native.Failures[0].Reason));
    }

    // --- helpers ----------------------------------------------------

    // Build a small tree (one file + one subdir with a file inside)
    // for the happy-path test. Each call returns a fresh root
    // under a unique name.
    private string MakeSimpleTree(string label)
    {
        var root = Path.Combine(_dir, $"tree-{label}-{Guid.NewGuid():N}");
        Directory.CreateDirectory(root);
        File.WriteAllText(Path.Combine(root, "f1.txt"), "x");
        Directory.CreateDirectory(Path.Combine(root, "sub"));
        File.WriteAllText(Path.Combine(root, "sub", "f2.txt"), "y");
        return root;
    }

    // Build a fresh root with a real file and a junction to an
    // external dir that's also under the root (so the empty
    // external dir gets cleaned up by the pruner as part of its
    // sweep -- that's the intended behaviour, see test assertion).
    private (string root, string junction) MakeReparseSetup(string label)
    {
        var root = Path.Combine(_dir, $"rp-{label}-{Guid.NewGuid():N}");
        Directory.CreateDirectory(root);
        File.WriteAllText(Path.Combine(root, "real.txt"), "x");
        var external = Path.Combine(root, "external");
        Directory.CreateDirectory(external);
        var junction = Path.Combine(root, "sub");
        CreateJunction(junction, external);
        return (root, junction);
    }

    private static void CreateJunction(string link, string target)
    {
        var psi = new System.Diagnostics.ProcessStartInfo
        {
            FileName = "cmd.exe",
            Arguments = $"/c mklink /J \"{link}\" \"{target}\"",
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        using var p = System.Diagnostics.Process.Start(psi)
            ?? throw new InvalidOperationException("mklink failed to start");
        p.WaitForExit();
    }
}
