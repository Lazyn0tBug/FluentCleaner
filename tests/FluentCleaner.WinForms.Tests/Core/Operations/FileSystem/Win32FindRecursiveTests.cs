using FluentCleaner.Operations.FileSystem;
using Xunit;

namespace FluentCleaner.WinForms.Tests.Core.Operations.FileSystem;

// Direct tests for the two recursive Win32Find primitives that
// are only INDIRECTLY covered by the entry-statistics / pruner
// tests:
//   - EnumerateEntriesRecursive: returns every entry under a
//     root, depth-first, skipping reparse points. Used by
//     Win32DeletePruner for the bottom-up walk.
//   - CountFilesRecursive: counts every FILE under a root
//     recursively, skipping reparse points. Used by
//     Win32FindEntryStatistics.GetFolder for the file count
//     (paired with SumDirectoryBytes for the byte total).
//
// Pinning these here means: any future change to the walk logic
// (e.g. switching to callback-based iteration, adding cancellation
// granularity) catches a regression in its own dedicated file
// rather than as a side effect of a higher-level test.
public class Win32FindRecursiveTests : IDisposable
{
    private readonly string _dir;
    public Win32FindRecursiveTests()
    {
        _dir = Path.Combine(Path.GetTempPath(),
            "FluentCleaner.W32Rec." + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_dir);
    }

    public void Dispose()
    {
        if (Directory.Exists(_dir))
            try { Directory.Delete(_dir, recursive: true); } catch { /* ignore */ }
    }

    // --- EnumerateEntriesRecursive ----------------------------------

    [Fact]
    public void EnumerateEntriesRecursive_EmptyRoot_ReturnsEmpty()
    {
        var entries = Win32Find.EnumerateEntriesRecursive(_dir, CancellationToken.None);
        Assert.Empty(entries);
    }

    [Fact]
    public void EnumerateEntriesRecursive_FlatFiles_AllReturned()
    {
        File.WriteAllText(Path.Combine(_dir, "a.txt"), "x");
        File.WriteAllText(Path.Combine(_dir, "b.txt"), "y");
        File.WriteAllText(Path.Combine(_dir, "c.log"), "z");

        var entries = Win32Find.EnumerateEntriesRecursive(_dir, CancellationToken.None);

        Assert.Equal(3, entries.Count);
        Assert.All(entries, p => Assert.True(p.EndsWith(".txt") || p.EndsWith(".log")));
    }

    [Fact]
    public void EnumerateEntriesRecursive_NestedDirs_AllReturned()
    {
        File.WriteAllText(Path.Combine(_dir, "a.txt"), "x");
        Directory.CreateDirectory(Path.Combine(_dir, "sub"));
        File.WriteAllText(Path.Combine(_dir, "sub", "b.txt"), "y");
        Directory.CreateDirectory(Path.Combine(_dir, "sub", "deep"));
        File.WriteAllText(Path.Combine(_dir, "sub", "deep", "c.txt"), "z");

        var entries = Win32Find.EnumerateEntriesRecursive(_dir, CancellationToken.None);

        // 3 files + 2 subdirs = 5 entries
        Assert.Equal(5, entries.Count);
        Assert.Contains(entries, p => p.EndsWith("a.txt"));
        Assert.Contains(entries, p => p.EndsWith("b.txt"));
        Assert.Contains(entries, p => p.EndsWith("c.txt"));
        Assert.Contains(entries, p => p.EndsWith("sub"));
        Assert.Contains(entries, p => p.EndsWith("deep"));
    }

    [Fact]
    public void EnumerateEntriesRecursive_ReparsePoint_Skipped()
    {
        // External target OUTSIDE _dir so the recursive walk from
        // _dir only sees the junction as an entry point.
        var external = Path.Combine(Path.GetTempPath(),
            "FluentCleaner.W32Ext." + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(external);
        File.WriteAllText(Path.Combine(external, "external.bin"), "data");
        var junction = Path.Combine(_dir, "link");
        CreateJunction(junction, external);
        File.WriteAllText(Path.Combine(_dir, "real.bin"), "x");
        try
        {
            var entries = Win32Find.EnumerateEntriesRecursive(_dir, CancellationToken.None);
            // Only real.bin; the junction is skipped (its external
            // target is not ours to enumerate).
            Assert.Single(entries);
            Assert.EndsWith("real.bin", entries[0]);
        }
        finally
        {
            try { Directory.Delete(junction, recursive: false); } catch { /* ignore */ }
            try { Directory.Delete(external, recursive: true); } catch { /* ignore */ }
        }
    }

    [Fact]
    public void EnumerateEntriesRecursive_DeepNesting_AllReturned()
    {
        // 8 levels deep, 1 file at each level.
        string current = _dir;
        var leafFiles = new List<string>();
        for (int i = 0; i < 8; i++)
        {
            current = Path.Combine(current, $"level{i}");
            Directory.CreateDirectory(current);
            var f = Path.Combine(current, $"f{i}.bin");
            File.WriteAllText(f, "x");
            leafFiles.Add(f);
        }

        var entries = Win32Find.EnumerateEntriesRecursive(_dir, CancellationToken.None);
        // 8 files + 8 subdirs (including level0..level7) = 16
        Assert.Equal(16, entries.Count);
        foreach (var leaf in leafFiles)
            Assert.Contains(leaf, entries);
    }

    // --- CountFilesRecursive ---------------------------------------

    [Fact]
    public void CountFilesRecursive_EmptyRoot_ReturnsZero()
    {
        Assert.Equal(0, Win32Find.CountFilesRecursive(_dir, CancellationToken.None));
    }

    [Fact]
    public void CountFilesRecursive_FlatFiles_ReturnsCount()
    {
        File.WriteAllText(Path.Combine(_dir, "a.bin"), "x");
        File.WriteAllText(Path.Combine(_dir, "b.bin"), "y");
        File.WriteAllText(Path.Combine(_dir, "c.bin"), "z");

        Assert.Equal(3, Win32Find.CountFilesRecursive(_dir, CancellationToken.None));
    }

    [Fact]
    public void CountFilesRecursive_NestedDirs_CountsAll()
    {
        File.WriteAllText(Path.Combine(_dir, "a.bin"), "x");
        Directory.CreateDirectory(Path.Combine(_dir, "sub"));
        File.WriteAllText(Path.Combine(_dir, "sub", "b.bin"), "y");
        Directory.CreateDirectory(Path.Combine(_dir, "sub", "deep"));
        File.WriteAllText(Path.Combine(_dir, "sub", "deep", "c.bin"), "z");

        // Counts FILES only, not subdirs.
        Assert.Equal(3, Win32Find.CountFilesRecursive(_dir, CancellationToken.None));
    }

    [Fact]
    public void CountFilesRecursive_ReparsePoint_Skipped()
    {
        var external = Path.Combine(Path.GetTempPath(),
            "FluentCleaner.W32Ext." + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(external);
        File.WriteAllText(Path.Combine(external, "external.bin"), "x");
        var junction = Path.Combine(_dir, "link");
        CreateJunction(junction, external);
        File.WriteAllText(Path.Combine(_dir, "real.bin"), "x");
        try
        {
            // Real file counted; junction's external target NOT.
            Assert.Equal(1, Win32Find.CountFilesRecursive(_dir, CancellationToken.None));
        }
        finally
        {
            try { Directory.Delete(junction, recursive: false); } catch { /* ignore */ }
            try { Directory.Delete(external, recursive: true); } catch { /* ignore */ }
        }
    }

    [Fact]
    public void CountFilesRecursive_DeepNesting_AllCounted()
    {
        string current = _dir;
        for (int i = 0; i < 8; i++)
        {
            current = Path.Combine(current, $"level{i}");
            Directory.CreateDirectory(current);
            File.WriteAllText(Path.Combine(current, $"f{i}.bin"), "x");
        }

        Assert.Equal(8, Win32Find.CountFilesRecursive(_dir, CancellationToken.None));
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
