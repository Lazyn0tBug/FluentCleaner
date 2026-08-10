using FluentCleaner.Operations.FileSystem;
using Xunit;

namespace FluentCleaner.WinForms.Tests.Core.Operations.FileSystem;

// M-7.1c: headless tests for EmptyDirectoryPruner. No WinForms dependency.
// Each test uses a per-fixture temp dir; Dispose sweeps it with the
// standard recursive Delete (test-only pattern, allowed by TODO policy).
public class EmptyDirectoryPrunerTests : IDisposable
{
    private readonly string _dir;
    private readonly EmptyDirectoryPruner _sut = new();

    public EmptyDirectoryPrunerTests()
    {
        _dir = Path.Combine(Path.GetTempPath(),
            "FluentCleaner.EDP." + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_dir);
    }

    public void Dispose()
    {
        if (Directory.Exists(_dir))
            try { Directory.Delete(_dir, recursive: true); } catch { /* ignore */ }
    }

    // --- 1. Happy path: removes all entries, preserves target ---------

    [Fact]
    public async Task Prune_RemovesAllEntries_PreservesTarget()
    {
        var root = Path.Combine(_dir, "root");
        Directory.CreateDirectory(root);
        File.WriteAllText(Path.Combine(root, "f1.txt"), "x");
        Directory.CreateDirectory(Path.Combine(root, "sub"));
        File.WriteAllText(Path.Combine(root, "sub", "f2.txt"), "y");
        Directory.CreateDirectory(Path.Combine(root, "sub", "deep"));
        File.WriteAllText(Path.Combine(root, "sub", "deep", "f3.txt"), "z");

        var s = await _sut.PruneAsync(root, CancellationToken.None);

        Assert.Equal(3, s.RemovedFiles);
        Assert.Equal(2, s.RemovedDirectories);
        Assert.False(s.Cancelled);
        Assert.Empty(s.Failures);
        // Target preserved as empty directory.
        Assert.True(Directory.Exists(root));
        Assert.Empty(Directory.GetFileSystemEntries(root));
    }

    // --- 2. Already-empty: zero counts, no failures -------------------

    [Fact]
    public async Task Prune_OnAlreadyEmptyPath_ZeroCounts()
    {
        var root = Path.Combine(_dir, "empty");
        Directory.CreateDirectory(root);

        var s = await _sut.PruneAsync(root, CancellationToken.None);

        Assert.Equal(0, s.RemovedFiles);
        Assert.Equal(0, s.RemovedDirectories);
        Assert.False(s.Cancelled);
        Assert.Empty(s.Failures);
        Assert.True(Directory.Exists(root));
    }

    // --- 3. Non-existent: zero counts, no exception -------------------

    [Fact]
    public async Task Prune_OnNonExistentPath_ZeroCountsNoException()
    {
        var ghost = Path.Combine(_dir, "never-existed");

        var s = await _sut.PruneAsync(ghost, CancellationToken.None);

        Assert.Equal(0, s.RemovedFiles);
        Assert.Equal(0, s.RemovedDirectories);
        Assert.False(s.Cancelled);
        Assert.Empty(s.Failures);
    }

    // --- 4. Path is a file, not a directory: failure, not throw --------

    [Fact]
    public async Task Prune_OnFileNotDirectory_RecordsFailureNoThrow()
    {
        var file = Path.Combine(_dir, "iamafile.txt");
        File.WriteAllText(file, "x");

        var s = await _sut.PruneAsync(file, CancellationToken.None);

        // Per contract: file-not-dir is a "wrong type" failure, not a
        // silent skip. Caller (executor) decides whether to surface.
        Assert.NotEmpty(s.Failures);
        Assert.Contains(s.Failures, f =>
            f.NormalizedPath == PathNormalizer.Normalize(file));
        // File is left untouched.
        Assert.True(File.Exists(file));
    }

    // --- 5. Pre-cancelled: throws, doesn't run -----------------------

    [Fact]
    public async Task Prune_PreCancelled_Throws()
    {
        var root = Path.Combine(_dir, "pre-cancel");
        Directory.CreateDirectory(root);
        File.WriteAllText(Path.Combine(root, "f.txt"), "x");

        using var cts = new CancellationTokenSource();
        cts.Cancel();

        await Assert.ThrowsAsync<OperationCanceledException>(
            () => _sut.PruneAsync(root, cts.Token));
    }

    // --- 6. Reparse point inside: skip + record, no external deletion --

    [Fact]
    public async Task Prune_ReparsePointInside_SkipsAndRecords()
    {
        var root = Path.Combine(_dir, "with-junction");
        Directory.CreateDirectory(root);

        // Real file inside the target: should be deleted.
        var realFile = Path.Combine(root, "real.txt");
        File.WriteAllText(realFile, "delete me");

        // External target outside the prune root: must NOT be touched.
        var externalDir = Path.Combine(_dir, "external-data");
        Directory.CreateDirectory(externalDir);
        var externalFile = Path.Combine(externalDir, "precious.txt");
        File.WriteAllText(externalFile, "must survive");
        var externalFileBytes = File.ReadAllBytes(externalFile);

        // Junction from root\sub -> externalDir.
        var junction = Path.Combine(root, "sub");
        CreateJunction(junction, externalDir);

        var s = await _sut.PruneAsync(root, CancellationToken.None);

        // real.txt deleted, junction recorded as failure.
        Assert.Equal(1, s.RemovedFiles);
        Assert.Equal(0, s.RemovedDirectories);
        Assert.False(s.Cancelled);
        Assert.Contains(s.Failures, f =>
            f.NormalizedPath == PathNormalizer.Normalize(junction) &&
            f.Reason == "reparse point");

        // The external target's data was not touched.
        Assert.Equal(externalFileBytes, File.ReadAllBytes(externalFile));

        // Cleanup: remove the junction we created (Dispose will sweep
        // _dir, but junctions in non-empty external targets would block
        // recursive Delete).
        try { Directory.Delete(junction, recursive: false); } catch { /* ignore */ }
    }

    // mklink /J doesn't require admin on Windows for directory junctions.
    // Wrapped here so the test reads as a single concept.
    private static void CreateJunction(string linkPath, string target)
    {
        var psi = new System.Diagnostics.ProcessStartInfo
        {
            FileName = "cmd.exe",
            Arguments = $"/c mklink /J \"{linkPath}\" \"{target}\"",
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        using var p = System.Diagnostics.Process.Start(psi)
            ?? throw new InvalidOperationException("mklink failed to start");
        p.WaitForExit();
        if (p.ExitCode != 0)
            throw new InvalidOperationException(
                $"mklink /J exited with code {p.ExitCode} for {linkPath}");
    }
}
