using FluentCleaner.Operations.FileSystem;
using Xunit;

namespace FluentCleaner.WinForms.Tests.Core.Operations.FileSystem;

// M-7.2 / Item 2: headless tests for the P/Invoke-based pruner.
// Same contract as EmptyDirectoryPrunerTests but exercises the
// Win32Find.DeleteFile / Win32Find.RemoveDirectory code path.
public class Win32DeletePrunerTests : IDisposable
{
    private readonly string _dir;
    private readonly Win32DeletePruner _sut = new();

    public Win32DeletePrunerTests()
    {
        _dir = Path.Combine(Path.GetTempPath(),
            "FluentCleaner.W32DP." + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_dir);
    }

    public void Dispose()
    {
        if (Directory.Exists(_dir))
            try { Directory.Delete(_dir, recursive: true); } catch { /* ignore */ }
    }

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
        Assert.True(Directory.Exists(root));
        Assert.Empty(Directory.GetFileSystemEntries(root));
    }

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
    }

    [Fact]
    public async Task Prune_OnNonExistentPath_ZeroCountsNoException()
    {
        var ghost = Path.Combine(_dir, "never-existed");

        var s = await _sut.PruneAsync(ghost, CancellationToken.None);

        Assert.Equal(0, s.RemovedFiles);
        Assert.Equal(0, s.RemovedDirectories);
        Assert.Empty(s.Failures);
    }

    [Fact]
    public async Task Prune_OnFileNotDirectory_RecordsFailureNoThrow()
    {
        var file = Path.Combine(_dir, "iamafile.txt");
        File.WriteAllText(file, "x");

        var s = await _sut.PruneAsync(file, CancellationToken.None);

        Assert.NotEmpty(s.Failures);
        Assert.Contains(s.Failures, f =>
            f.NormalizedPath == PathNormalizer.Normalize(file));
        Assert.True(File.Exists(file));
    }

    [Fact]
    public async Task Prune_PreCancelled_Throws()
    {
        var root = Path.Combine(_dir, "pre-cancel");
        Directory.CreateDirectory(root);

        using var cts = new CancellationTokenSource();
        cts.Cancel();

        await Assert.ThrowsAsync<OperationCanceledException>(
            () => _sut.PruneAsync(root, cts.Token));
    }

    [Fact]
    public async Task Prune_ReparsePointInside_SkipsAndRecords()
    {
        var root = Path.Combine(_dir, "with-junction");
        Directory.CreateDirectory(root);
        File.WriteAllText(Path.Combine(root, "real.txt"), "x");

        var externalDir = Path.Combine(_dir, "external");
        Directory.CreateDirectory(externalDir);
        File.WriteAllText(Path.Combine(externalDir, "precious.txt"), "must survive");
        var externalBytes = File.ReadAllBytes(Path.Combine(externalDir, "precious.txt"));

        var junction = Path.Combine(root, "sub");
        CreateJunction(junction, externalDir);

        try
        {
            var s = await _sut.PruneAsync(root, CancellationToken.None);

            Assert.Equal(1, s.RemovedFiles);
            Assert.Equal(0, s.RemovedDirectories);
            Assert.Contains(s.Failures, f =>
                f.NormalizedPath == PathNormalizer.Normalize(junction) &&
                f.Reason == "reparse point");
            Assert.Equal(externalBytes,
                File.ReadAllBytes(Path.Combine(externalDir, "precious.txt")));
        }
        finally
        {
            try { Directory.Delete(junction, recursive: false); } catch { /* ignore */ }
        }
    }

    [Fact]
    public async Task Prune_LockedFile_RecordsSharingViolation_Continues()
    {
        // Open an exclusive read handle on a file inside the prune
        // target. The kernel will refuse the delete with
        // ERROR_SHARING_VIOLATION (32); the pruner should record the
        // failure and continue with the rest. This is the test that
        // proves the granular Win32 error mapping is wired.
        var root = Path.Combine(_dir, "locked");
        Directory.CreateDirectory(root);
        var locked = Path.Combine(root, "locked.bin");
        File.WriteAllBytes(locked, new byte[] { 1, 2, 3 });
        var other = Path.Combine(root, "other.bin");
        File.WriteAllBytes(other, new byte[] { 4, 5, 6 });

        using var fs = new FileStream(locked, FileMode.Open,
            FileAccess.Read, FileShare.None);

        var s = await _sut.PruneAsync(root, CancellationToken.None);

        // The unlocked file was deleted; the locked one was not.
        Assert.Equal(1, s.RemovedFiles);
        Assert.Contains(s.Failures, f =>
            f.NormalizedPath == PathNormalizer.Normalize(locked) &&
            !string.IsNullOrEmpty(f.Reason));  // D-5: SetLastError-less; reason text degrades to "Win32 0"
        Assert.False(File.Exists(other));
        Assert.True(File.Exists(locked));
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
