using FluentCleaner.Operations.FileSystem;
using Xunit;

namespace FluentCleaner.WinForms.Tests.Core.Operations.FileSystem;

// Async lister tests. Use a per-test temp directory and Dispose cleanup
// so the suite doesn't leak files between runs.
public class FileSystemPathListerTests : IDisposable
{
    private readonly string _dir;
    private readonly FileSystemPathLister _sut = new();

    public FileSystemPathListerTests()
    {
        _dir = Path.Combine(Path.GetTempPath(),
            "FluentCleaner.PLTests." + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_dir);
    }

    public void Dispose()
    {
        if (Directory.Exists(_dir))
            Directory.Delete(_dir, recursive: true);
    }

    private string PlaceFile(string name, string content = "stub")
    {
        var p = Path.Combine(_dir, name);
        File.WriteAllText(p, content);
        return p;
    }

    private string PlaceDir(string name)
    {
        var p = Path.Combine(_dir, name);
        Directory.CreateDirectory(p);
        return p;
    }

    [Fact]
    public async Task ListFilesAsync_MatchesPattern()
    {
        PlaceFile("Winapp2.ini");
        PlaceFile("Winapp3.ini");
        PlaceFile("readme.txt");

        var files = await _sut.ListFilesAsync(_dir, "Winapp*.ini", CancellationToken.None);

        Assert.Equal(2, files.Count);
        Assert.Contains(Path.Combine(_dir, "Winapp2.ini"), files);
        Assert.Contains(Path.Combine(_dir, "Winapp3.ini"), files);
        Assert.DoesNotContain(files, f => f.EndsWith("readme.txt"));
    }

    [Fact]
    public async Task ListFilesAsync_EmptyOrNullPattern_IsStar()
    {
        PlaceFile("a.ini");
        PlaceFile("b.ini");
        var files = await _sut.ListFilesAsync(_dir, "", CancellationToken.None);
        Assert.Equal(2, files.Count);
    }

    [Fact]
    public async Task ListFilesAsync_NonExistentParent_ReturnsEmpty()
        => Assert.Empty(await _sut.ListFilesAsync(
            Path.Combine(_dir, "missing"), "*.ini", CancellationToken.None));

    [Fact]
    public async Task ListDirectoriesAsync_NonExistentParent_ReturnsEmpty()
        => Assert.Empty(await _sut.ListDirectoriesAsync(
            Path.Combine(_dir, "missing"), CancellationToken.None));

    [Fact]
    public async Task ListDirectoriesAsync_ReturnsImmediateChildren()
    {
        var a = PlaceDir("a");
        PlaceDir("b");
        // file shouldn't appear in directory list
        PlaceFile("not-a-dir.txt");

        var dirs = await _sut.ListDirectoriesAsync(_dir, CancellationToken.None);

        Assert.Equal(2, dirs.Count);
        Assert.Contains(a, dirs);
        Assert.DoesNotContain(dirs, d => d.EndsWith(".txt"));
    }

    // M-7.2: ListEntriesAsync is the combined directories+files pass
    // that PathExpander's last-segment glob branch now delegates to.
    [Fact]
    public async Task ListEntriesAsync_ReturnsDirectoriesAndFiles()
    {
        var a = PlaceDir("a");
        var b = PlaceDir("b");
        var f1 = PlaceFile("one.txt");
        var f2 = PlaceFile("two.log");

        var all = await _sut.ListEntriesAsync(_dir, "*", CancellationToken.None);

        Assert.Equal(4, all.Count);
        Assert.Contains(a, all);
        Assert.Contains(b, all);
        Assert.Contains(f1, all);
        Assert.Contains(f2, all);
    }

    [Fact]
    public async Task ListEntriesAsync_GlobFilter_AppliesToBoth()
    {
        PlaceDir("keep");
        PlaceDir("drop-other");
        PlaceFile("keep.txt");
        PlaceFile("drop.txt");

        var all = await _sut.ListEntriesAsync(_dir, "keep*", CancellationToken.None);

        Assert.Equal(2, all.Count);
        Assert.All(all, p => Assert.True(
            Path.GetFileName(p).StartsWith("keep", StringComparison.OrdinalIgnoreCase),
            $"unexpected entry: {p}"));
    }

    [Fact]
    public async Task ListEntriesAsync_NonExistentParent_ReturnsEmpty()
        => Assert.Empty(await _sut.ListEntriesAsync(
            Path.Combine(_dir, "missing"), "*", CancellationToken.None));
}
