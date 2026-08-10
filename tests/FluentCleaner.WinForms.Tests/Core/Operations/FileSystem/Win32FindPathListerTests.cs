using FluentCleaner.Operations.FileSystem;
using Xunit;

namespace FluentCleaner.WinForms.Tests.Core.Operations.FileSystem;

// P/Invoke lister tests. Same fixture pattern as FileSystemPathListerTests
// (per-test temp dir + Dispose cleanup). These tests are the only place
// in the suite that actually exercises the Win32FindPathLister code
// path -- the CleaningService default ctor wires it, but the production
// analyze loop is covered by CleaningServiceTests with a FakePathLister
// (those don't touch the real lister).
public class Win32FindPathListerTests : IDisposable
{
    private readonly string _dir;
    private readonly Win32FindPathLister _sut = new();

    public Win32FindPathListerTests()
    {
        _dir = Path.Combine(Path.GetTempPath(),
            "FluentCleaner.W32PL." + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_dir);
    }

    public void Dispose()
    {
        if (Directory.Exists(_dir))
            try { Directory.Delete(_dir, recursive: true); } catch { /* ignore */ }
    }

    private string PlaceDir(string name) =>
        Directory.CreateDirectory(Path.Combine(_dir, name)).FullName;

    private string PlaceFile(string name) {
        var p = Path.Combine(_dir, name);
        File.WriteAllText(p, "x"); return p;
    }

    [Fact]
    public async Task ListDirectoriesAsync_ExcludesReparsePoint()
    {
        PlaceDir("realdir");
        PlaceFile("a.txt");

        // Create a real junction: "link" -> external dir outside _dir.
        var external = Path.Combine(Path.GetTempPath(),
            "FluentCleaner.W32Ext." + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(external);
        var link = Path.Combine(_dir, "link");
        CreateJunction(link, external);
        try
        {
            var dirs = await _sut.ListDirectoriesAsync(_dir, CancellationToken.None);
            Assert.Single(dirs);
            Assert.Equal(Path.Combine(_dir, "realdir"), dirs[0]);
            Assert.DoesNotContain(dirs, d => d.EndsWith("link"));
        }
        finally
        {
            try { Directory.Delete(link, recursive: false); } catch { /* ignore */ }
            try { Directory.Delete(external, recursive: true); } catch { /* ignore */ }
        }
    }

    [Fact]
    public async Task ListFilesAsync_RespectsGlob()
    {
        PlaceDir("sub");
        PlaceFile("keep.ini");
        PlaceFile("drop.log");
        PlaceFile("keep-too.ini");

        var files = await _sut.ListFilesAsync(_dir, "*.ini", CancellationToken.None);

        Assert.Equal(2, files.Count);
        Assert.All(files, f => Assert.True(
            f.EndsWith(".ini", StringComparison.OrdinalIgnoreCase),
            $"expected .ini, got: {f}"));
    }

    [Fact]
    public async Task ListEntriesAsync_IncludesFilesAndDirs_ExcludesJunctions()
    {
        PlaceDir("realdir");
        PlaceFile("f.txt");
        var external = Path.Combine(Path.GetTempPath(),
            "FluentCleaner.W32Ext2." + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(external);
        var link = Path.Combine(_dir, "link");
        CreateJunction(link, external);
        try
        {
            var all = await _sut.ListEntriesAsync(_dir, "*", CancellationToken.None);
            Assert.Equal(2, all.Count); // realdir + f.txt, NOT the junction
        }
        finally
        {
            try { Directory.Delete(link, recursive: false); } catch { /* ignore */ }
            try { Directory.Delete(external, recursive: true); } catch { /* ignore */ }
        }
    }

    [Fact]
    public async Task ListDirectoriesAsync_NonExistentParent_ReturnsEmpty()
        => Assert.Empty(await _sut.ListDirectoriesAsync(
            Path.Combine(_dir, "missing"), CancellationToken.None));

    [Fact]
    public async Task ListFilesAsync_CancellationRequested_Throws()
    {
        PlaceFile("f.txt");
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        // ThrowsAnyAsync (not ThrowsAsync) because Task.Run(action, ct)
        // with a pre-cancelled CT returns a TaskCanceledException, which
        // inherits from OperationCanceledException. ThrowsAnyAsync
        // matches the subclass; ThrowsAsync requires exact type.
        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => _sut.ListFilesAsync(_dir, "*", cts.Token));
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
