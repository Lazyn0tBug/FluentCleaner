using FluentCleaner.Operations.FileSystem;
using Xunit;

namespace FluentCleaner.WinForms.Tests.Core.Operations.FileSystem;

// IEntryStatistics P/Invoke implementation tests. Parallel to the
// existing FileSystemEntryStatisticsTests but exercises the kernel
// code path (GetFileAttributesExW + recursive FindFirstFileEx walk).
// Contract must be identical: callers can't tell the two impls apart
// except for the syscall count.
public class Win32FindEntryStatisticsTests : IDisposable
{
    private readonly string _dir;
    private readonly Win32FindEntryStatistics _sut = new();

    public Win32FindEntryStatisticsTests()
    {
        _dir = Path.Combine(Path.GetTempPath(),
            "FluentCleaner.W32ES." + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_dir);
    }

    public void Dispose()
    {
        if (Directory.Exists(_dir))
            try { Directory.Delete(_dir, recursive: true); } catch { /* ignore */ }
    }

    // --- GetEntry ---------------------------------------------------

    [Fact]
    public void GetEntry_File_ReturnsFileAttributes()
    {
        var bytes = new byte[] { 1, 2, 3, 4, 5 };
        var path = Path.Combine(_dir, "a.bin");
        File.WriteAllBytes(path, bytes);

        var entry = _sut.GetEntry(path);

        Assert.True(entry.Exists);
        Assert.True(entry.IsFile);
        Assert.False(entry.IsDirectory);
        Assert.Equal(5, entry.Size);
        Assert.NotNull(entry.LastModifiedUtc);
        Assert.Equal(PathNormalizer.Normalize(path), entry.Path);
    }

    [Fact]
    public void GetEntry_Directory_ReturnsDirectoryAttributes_SizeZero()
    {
        var sub = Path.Combine(_dir, "sub");
        Directory.CreateDirectory(sub);
        File.WriteAllBytes(Path.Combine(sub, "f.bin"), new byte[10]);

        var entry = _sut.GetEntry(sub);

        Assert.True(entry.Exists);
        Assert.False(entry.IsFile);
        Assert.True(entry.IsDirectory);
        Assert.Equal(0, entry.Size); // intentional: per IEntryStatistics contract
        Assert.NotNull(entry.LastModifiedUtc);
    }

    [Fact]
    public void GetEntry_NonExistentPath_ReturnsMissing()
    {
        var ghost = Path.Combine(_dir, "does-not-exist");
        var entry = _sut.GetEntry(ghost);
        Assert.False(entry.Exists);
        Assert.Equal(0, entry.Size);
        Assert.Null(entry.LastModifiedUtc);
    }

    [Fact]
    public void GetEntry_NullOrEmpty_ReturnsEmptyMissing()
    {
        Assert.Equal("", _sut.GetEntry("").Path);
        Assert.Equal("", _sut.GetEntry(null!).Path);
    }

    // --- GetFolder --------------------------------------------------

    [Fact]
    public void GetFolder_PopulatesTotalBytesAndFileCount()
    {
        File.WriteAllBytes(Path.Combine(_dir, "a.bin"), new byte[10]);
        File.WriteAllBytes(Path.Combine(_dir, "b.bin"), new byte[20]);
        Directory.CreateDirectory(Path.Combine(_dir, "sub"));
        File.WriteAllBytes(Path.Combine(_dir, "sub", "c.bin"), new byte[30]);

        var stats = _sut.GetFolder(_dir, CancellationToken.None);

        Assert.True(stats.Exists);
        Assert.Equal(60, stats.TotalBytes);
        Assert.Equal(3, stats.FileCount);
    }

    [Fact]
    public void GetFolder_ReparsePointInside_SkippedFromCount()
    {
        File.WriteAllBytes(Path.Combine(_dir, "real.bin"), new byte[10]);

        // External data the junction points to -- OUTSIDE _dir so the
        // recursive walk from _dir sees the junction as the only entry
        // point. The external target's contents are NOT under _dir and
        // must NOT be counted.
        var external = Path.Combine(Path.GetTempPath(),
            "FluentCleaner.W32Ext." + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(external);
        File.WriteAllBytes(Path.Combine(external, "external-file.bin"), new byte[99]);

        var junction = Path.Combine(_dir, "link");
        CreateJunction(junction, external);
        try
        {
            var stats = _sut.GetFolder(_dir, CancellationToken.None);
            // Only real.bin counted; the junction is skipped, the
            // external target is never enumerated.
            Assert.Equal(1, stats.FileCount);
            Assert.Equal(10, stats.TotalBytes);
        }
        finally
        {
            try { Directory.Delete(junction, recursive: false); } catch { /* ignore */ }
            try { Directory.Delete(external, recursive: true); } catch { /* ignore */ }
        }
    }

    [Fact]
    public void GetFolder_PreCancelled_Throws()
    {
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        Assert.Throws<OperationCanceledException>(
            () => _sut.GetFolder(_dir, cts.Token));
    }

    [Fact]
    public void GetFolder_NonExistent_ReturnsMissing()
    {
        var ghost = Path.Combine(_dir, "nope");
        var stats = _sut.GetFolder(ghost, CancellationToken.None);
        Assert.False(stats.Exists);
        Assert.Equal(0, stats.TotalBytes);
        Assert.Equal(0, stats.FileCount);
    }

    // --- Contract parity with FileSystemEntryStatistics ------------

    // The two implementations must produce identical EntryInfo for
    // the same input -- callers can't tell them apart. If this
    // test ever fails, the interface contract is broken.
    [Fact]
    public void ContractParity_FileSystemEntryStatistics_Match()
    {
        var bcl = new FileSystemEntryStatistics();
        var path = Path.Combine(_dir, "parity.bin");
        File.WriteAllBytes(path, new byte[] { 1, 2, 3, 4, 5, 6, 7 });

        var a = bcl.GetEntry(path);
        var b = _sut.GetEntry(path);

        Assert.Equal(a.Exists, b.Exists);
        Assert.Equal(a.IsFile, b.IsFile);
        Assert.Equal(a.IsDirectory, b.IsDirectory);
        Assert.Equal(a.Size, b.Size);
        // LastModifiedUtc may differ by a tick if the file system
        // rounds; both should be within the same second.
        Assert.NotNull(a.LastModifiedUtc);
        Assert.NotNull(b.LastModifiedUtc);
        Assert.True((a.LastModifiedUtc!.Value - b.LastModifiedUtc!.Value).Duration() < TimeSpan.FromSeconds(1));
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
