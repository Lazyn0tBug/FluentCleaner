using FluentCleaner.Operations.FileSystem;
using Xunit;

namespace FluentCleaner.WinForms.Tests.Core.Operations.FileSystem;

// Focused tests for Win32Find.SumBytesAndCountFiles, the single-walk
// optimisation that powers IEntryStatistics.GetFolder. The method
// MUST produce the same observable output as the two-pass
// (SumDirectoryBytes + CountFilesRecursive) combination -- the
// only difference is syscall count.
public class Win32FindSumBytesAndCountTests : IDisposable
{
    private readonly string _dir;
    public Win32FindSumBytesAndCountTests()
    {
        _dir = Path.Combine(Path.GetTempPath(),
            "FluentCleaner.W32BC." + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_dir);
    }

    public void Dispose()
    {
        if (Directory.Exists(_dir))
            try { Directory.Delete(_dir, recursive: true); } catch { /* ignore */ }
    }

    [Fact]
    public void SumBytesAndCountFiles_EmptyRoot_ReturnsZeros()
    {
        var s = Win32Find.SumBytesAndCountFiles(_dir, CancellationToken.None);
        Assert.Equal(0, s.TotalBytes);
        Assert.Equal(0, s.FileCount);
    }

    [Fact]
    public void SumBytesAndCountFiles_NonExistentRoot_ReturnsZeros()
    {
        var s = Win32Find.SumBytesAndCountFiles(
            Path.Combine(_dir, "ghost"), CancellationToken.None);
        Assert.Equal(0, s.TotalBytes);
        Assert.Equal(0, s.FileCount);
    }

    [Fact]
    public void SumBytesAndCountFiles_NullOrEmptyPath_ReturnsZeros()
    {
        Assert.Equal(new Win32Find.FolderSummary(0, 0),
            Win32Find.SumBytesAndCountFiles(null!, CancellationToken.None));
        Assert.Equal(new Win32Find.FolderSummary(0, 0),
            Win32Find.SumBytesAndCountFiles("", CancellationToken.None));
    }

    [Fact]
    public void SumBytesAndCountFiles_FlatFiles_AggregatesCorrectly()
    {
        File.WriteAllBytes(Path.Combine(_dir, "a.bin"), new byte[10]);
        File.WriteAllBytes(Path.Combine(_dir, "b.bin"), new byte[20]);
        File.WriteAllBytes(Path.Combine(_dir, "c.bin"), new byte[30]);

        var s = Win32Find.SumBytesAndCountFiles(_dir, CancellationToken.None);

        Assert.Equal(60, s.TotalBytes);
        Assert.Equal(3, s.FileCount);
    }

    [Fact]
    public void SumBytesAndCountFiles_NestedDirs_DeeplyAggregates()
    {
        File.WriteAllBytes(Path.Combine(_dir, "a.bin"), new byte[10]);
        Directory.CreateDirectory(Path.Combine(_dir, "sub"));
        File.WriteAllBytes(Path.Combine(_dir, "sub", "b.bin"), new byte[20]);
        Directory.CreateDirectory(Path.Combine(_dir, "sub", "deep"));
        File.WriteAllBytes(Path.Combine(_dir, "sub", "deep", "c.bin"), new byte[30]);

        var s = Win32Find.SumBytesAndCountFiles(_dir, CancellationToken.None);

        Assert.Equal(60, s.TotalBytes);
        Assert.Equal(3, s.FileCount);
    }

    [Fact]
    public void SumBytesAndCountFiles_DoesNotCountDirectories()
    {
        // Directories have no bytes in the FileSummary sense and
        // don't count as "files" for FolderStats.FileCount.
        File.WriteAllBytes(Path.Combine(_dir, "a.bin"), new byte[10]);
        Directory.CreateDirectory(Path.Combine(_dir, "empty1"));
        Directory.CreateDirectory(Path.Combine(_dir, "empty2"));

        var s = Win32Find.SumBytesAndCountFiles(_dir, CancellationToken.None);

        Assert.Equal(10, s.TotalBytes);
        Assert.Equal(1, s.FileCount);
    }

    [Fact]
    public void SumBytesAndCountFiles_JunctionSkipped_NotCounted()
    {
        // External target outside _dir so the recursive walk from
        // _dir sees the junction as the only entry point.
        var external = Path.Combine(Path.GetTempPath(),
            "FluentCleaner.W32BCExt." + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(external);
        File.WriteAllBytes(Path.Combine(external, "external.bin"), new byte[99]);

        File.WriteAllBytes(Path.Combine(_dir, "real.bin"), new byte[10]);
        var junction = Path.Combine(_dir, "link");
        CreateJunction(junction, external);
        try
        {
            var s = Win32Find.SumBytesAndCountFiles(_dir, CancellationToken.None);
            // Only real.bin counted; junction's external target NOT.
            Assert.Equal(10, s.TotalBytes);
            Assert.Equal(1, s.FileCount);
        }
        finally
        {
            try { Directory.Delete(junction, recursive: false); } catch { /* ignore */ }
            try { Directory.Delete(external, recursive: true); } catch { /* ignore */ }
        }
    }

    [Fact]
    public void SumBytesAndCountFiles_PreCancelled_Throws()
    {
        File.WriteAllBytes(Path.Combine(_dir, "a.bin"), new byte[10]);
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        Assert.Throws<OperationCanceledException>(
            () => Win32Find.SumBytesAndCountFiles(_dir, cts.Token));
    }

    // Parity: the new combined method produces the same result as
    // the two-pass alternative (SumDirectoryBytes + CountFilesRecursive).
    // This is the contract: anyone switching from the two-pass
    // to the single-pass gets identical observable output.
    [Fact]
    public void SumBytesAndCountFiles_MatchesTwoPassVersion()
    {
        File.WriteAllBytes(Path.Combine(_dir, "a.bin"), new byte[10]);
        Directory.CreateDirectory(Path.Combine(_dir, "sub"));
        File.WriteAllBytes(Path.Combine(_dir, "sub", "b.bin"), new byte[20]);

        var combined = Win32Find.SumBytesAndCountFiles(_dir, CancellationToken.None);
        var bytesOnly = Win32Find.SumDirectoryBytes(_dir, CancellationToken.None);
        var countOnly = Win32Find.CountFilesRecursive(_dir, CancellationToken.None);

        Assert.Equal(bytesOnly, combined.TotalBytes);
        Assert.Equal(countOnly, combined.FileCount);
    }

    // Stress: a moderately deep, wide tree to confirm the single
    // walk handles realistic workloads. 200 files across 4 levels.
    [Fact]
    public void SumBytesAndCountFiles_WideDeepTree_HandlesAll()
    {
        var current = _dir;
        for (int level = 0; level < 4; level++)
        {
            current = Path.Combine(current, $"level{level}");
            Directory.CreateDirectory(current);
            for (int f = 0; f < 50; f++)
                File.WriteAllBytes(Path.Combine(current, $"f{f}.bin"), new byte[10]);
        }

        var s = Win32Find.SumBytesAndCountFiles(_dir, CancellationToken.None);

        // 4 levels * 50 files = 200 files, 10 bytes each = 2000 bytes
        Assert.Equal(200, s.FileCount);
        Assert.Equal(2000, s.TotalBytes);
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
