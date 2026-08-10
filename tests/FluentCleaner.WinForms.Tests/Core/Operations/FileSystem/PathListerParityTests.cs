using FluentCleaner.Operations.FileSystem;
using Xunit;

namespace FluentCleaner.WinForms.Tests.Core.Operations.FileSystem;

// CRITICAL: parity test for the two IPathLister implementations.
// Both Win32FindPathLister and FileSystemPathLister are valid
// defaults; this test pins the contract that they produce
// identical observable outputs for every input shape. If a future
// change to either implementation causes the two to drift, this
// test fails and the interface contract is re-evaluated.
//
// Parity is tested at the OBSERVABLE level (the IReadOnlyList<string>
// returned, the per-kind filter behaviour, the reparse-point
// exclusion) -- not the syscall count or kernel round-trip count.
// Black-box contract.
public class PathListerParityTests : IDisposable
{
    private readonly string _dir;
    private readonly FileSystemPathLister _bcl = new();
    private readonly Win32FindPathLister _native = new();

    public PathListerParityTests()
    {
        _dir = Path.Combine(Path.GetTempPath(),
            "FluentCleaner.ListerParity." + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_dir);
    }

    public void Dispose()
    {
        if (Directory.Exists(_dir))
            try { Directory.Delete(_dir, recursive: true); } catch { /* ignore */ }
    }

    // --- ListDirectoriesAsync --------------------------------------

    [Fact]
    public async Task ListDirectoriesAsync_Matches_Empty()
    {
        var bcl = await _bcl.ListDirectoriesAsync(_dir, CancellationToken.None);
        var native = await _native.ListDirectoriesAsync(_dir, CancellationToken.None);
        Assert.Equal(bcl, native);
    }

    [Fact]
    public async Task ListDirectoriesAsync_Matches_DirsAndFiles()
    {
        Directory.CreateDirectory(Path.Combine(_dir, "a"));
        Directory.CreateDirectory(Path.Combine(_dir, "b"));
        File.WriteAllText(Path.Combine(_dir, "f.txt"), "x");

        var bcl = await _bcl.ListDirectoriesAsync(_dir, CancellationToken.None);
        var native = await _native.ListDirectoriesAsync(_dir, CancellationToken.None);

        // Sort to be order-independent -- the BCL doesn't promise
        // order and neither does the P/Invoke layer.
        Assert.Equal(bcl.OrderBy(p => p), native.OrderBy(p => p));
    }

    [Fact]
    public async Task ListDirectoriesAsync_Matches_NonExistentParent()
    {
        var ghost = Path.Combine(_dir, "missing");
        var bcl = await _bcl.ListDirectoriesAsync(ghost, CancellationToken.None);
        var native = await _native.ListDirectoriesAsync(ghost, CancellationToken.None);
        Assert.Empty(bcl);
        Assert.Empty(native);
    }

    [Fact]
    public async Task ListDirectoriesAsync_Matches_ExcludesJunction()
    {
        Directory.CreateDirectory(Path.Combine(_dir, "realdir"));
        var external = Path.Combine(_dir, "external");
        Directory.CreateDirectory(external);
        var link = Path.Combine(_dir, "link");
        CreateJunction(link, external);
        try
        {
            var bcl = await _bcl.ListDirectoriesAsync(_dir, CancellationToken.None);
            var native = await _native.ListDirectoriesAsync(_dir, CancellationToken.None);
            Assert.Equal(bcl.OrderBy(p => p), native.OrderBy(p => p));
            // Both must exclude the junction.
            Assert.DoesNotContain(bcl, p => p.EndsWith("link"));
            Assert.DoesNotContain(native, p => p.EndsWith("link"));
        }
        finally
        {
            try { Directory.Delete(link, recursive: false); } catch { /* ignore */ }
        }
    }

    // --- ListFilesAsync --------------------------------------------

    [Fact]
    public async Task ListFilesAsync_Matches_GlobFilter()
    {
        File.WriteAllText(Path.Combine(_dir, "a.ini"), "x");
        File.WriteAllText(Path.Combine(_dir, "b.log"), "y");
        File.WriteAllText(Path.Combine(_dir, "c.ini"), "z");

        var bcl = await _bcl.ListFilesAsync(_dir, "*.ini", CancellationToken.None);
        var native = await _native.ListFilesAsync(_dir, "*.ini", CancellationToken.None);

        Assert.Equal(2, bcl.Count);
        Assert.Equal(2, native.Count);
        Assert.Equal(bcl.OrderBy(p => p), native.OrderBy(p => p));
    }

    [Fact]
    public async Task ListFilesAsync_Matches_NullPatternTreatedAsStar()
    {
        File.WriteAllText(Path.Combine(_dir, "a.txt"), "x");
        File.WriteAllText(Path.Combine(_dir, "b.ini"), "y");

        var bcl = await _bcl.ListFilesAsync(_dir, null!, CancellationToken.None);
        var native = await _native.ListFilesAsync(_dir, null!, CancellationToken.None);

        Assert.Equal(bcl.OrderBy(p => p), native.OrderBy(p => p));
    }

    // --- ListEntriesAsync ------------------------------------------

    [Fact]
    public async Task ListEntriesAsync_Matches_All()
    {
        Directory.CreateDirectory(Path.Combine(_dir, "sub"));
        File.WriteAllText(Path.Combine(_dir, "f.txt"), "x");
        var external = Path.Combine(_dir, "external");
        Directory.CreateDirectory(external);
        var link = Path.Combine(_dir, "link");
        CreateJunction(link, external);
        try
        {
            var bcl = await _bcl.ListEntriesAsync(_dir, "*", CancellationToken.None);
            var native = await _native.ListEntriesAsync(_dir, "*", CancellationToken.None);
            // Both exclude reparse-point dirs (the junction).
            // They may or may not include the external-dir's contents
            // (since BCL follows junctions during enumeration but
            // the P/Invoke layer's ListEntriesAsync also excludes
            // them). The contract: both return the SAME set.
            Assert.Equal(bcl.OrderBy(p => p), native.OrderBy(p => p));
        }
        finally
        {
            try { Directory.Delete(link, recursive: false); } catch { /* ignore */ }
        }
    }

    [Fact]
    public async Task ListEntriesAsync_Matches_GlobFilter()
    {
        Directory.CreateDirectory(Path.Combine(_dir, "sub1"));
        Directory.CreateDirectory(Path.Combine(_dir, "sub2"));
        Directory.CreateDirectory(Path.Combine(_dir, "other"));
        File.WriteAllText(Path.Combine(_dir, "match.ini"), "x");
        File.WriteAllText(Path.Combine(_dir, "skip.log"), "y");

        var bcl = await _bcl.ListEntriesAsync(_dir, "*1*", CancellationToken.None);
        var native = await _native.ListEntriesAsync(_dir, "*1*", CancellationToken.None);

        Assert.Equal(bcl.OrderBy(p => p), native.OrderBy(p => p));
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
