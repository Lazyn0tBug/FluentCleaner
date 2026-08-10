using FluentCleaner.Operations.FileSystem;
using Xunit;

namespace FluentCleaner.WinForms.Tests.Core.Operations.FileSystem;

public class FileSystemEntryStatisticsTests : IDisposable
{
    private readonly string _dir;
    private readonly FileSystemEntryStatistics _sut = new();

    public FileSystemEntryStatisticsTests()
    {
        _dir = Path.Combine(Path.GetTempPath(),
            "FluentCleaner.ESTests." + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_dir);
    }

    public void Dispose()
    {
        if (Directory.Exists(_dir)) Directory.Delete(_dir, recursive: true);
    }

    private string Place(string name, string content = "x")
    {
        var p = Path.Combine(_dir, name);
        File.WriteAllText(p, content);
        return p;
    }

    private string MakeSub(string name)
    {
        var p = Path.Combine(_dir, name);
        Directory.CreateDirectory(p);
        return p;
    }

    [Fact]
    public void GetEntry_FilePopulatesFileAttributes()
    {
        var path = Place("a.txt", "hello");
        var info = _sut.GetEntry(path);
        Assert.True(info.Exists);
        Assert.True(info.IsFile);
        Assert.False(info.IsDirectory);
        Assert.Equal(5L, info.Size);
        Assert.NotNull(info.LastModifiedUtc);
    }

    [Fact]
    public void GetEntry_FolderHasZeroSizeAndIsDir()
    {
        var sub = MakeSub("docs");
        var info = _sut.GetEntry(sub);
        Assert.True(info.Exists);
        Assert.True(info.IsDirectory);
        Assert.False(info.IsFile);
        Assert.Equal(0L, info.Size);
    }

    [Fact]
    public void GetEntry_MissingPathReturnsMissingShape()
    {
        var info = _sut.GetEntry(Path.Combine(_dir, "nope"));
        Assert.False(info.Exists);
        Assert.False(info.IsFile);
        Assert.False(info.IsDirectory);
    }

    [Fact]
    public void GetEntry_NullOrEmptyPathReturnsMissing()
    {
        Assert.Equal(EntryInfo.Missing(""), _sut.GetEntry(""));
        Assert.Equal(EntryInfo.Missing(""), _sut.GetEntry("   "));
    }

    [Fact]
    public void GetFolder_EmptyFolder_ZeroBytesZeroFiles()
    {
        var sub = MakeSub("empty");
        var stats = _sut.GetFolder(sub, CancellationToken.None);
        Assert.True(stats.Exists);
        Assert.Equal(0L, stats.TotalBytes);
        Assert.Equal(0, stats.FileCount);
        Assert.Equal(0, stats.SubdirectoryCount);
    }

    [Fact]
    public void GetFolder_RecursiveAggregation()
    {
        var root = MakeSub("root");
        File.WriteAllText(Path.Combine(root, "a.txt"), "abcd");        // 4
        File.WriteAllText(Path.Combine(root, "b.txt"), "12345");       // 5
        var sub = Path.Combine(root, "deep");
        Directory.CreateDirectory(sub);
        File.WriteAllText(Path.Combine(sub, "c.txt"), "zz");           // 2
        Directory.CreateDirectory(Path.Combine(root, "more"));

        var stats = _sut.GetFolder(root, CancellationToken.None);

        Assert.Equal(11L, stats.TotalBytes);
        Assert.Equal(3, stats.FileCount);
        Assert.Equal(2, stats.SubdirectoryCount);   // "deep" + "more"
    }

    [Fact]
    public void GetFolder_MissingPathReturnsMissing()
        => Assert.False(_sut.GetFolder(Path.Combine(_dir, "x"), CancellationToken.None).Exists);

    [Fact]
    public void GetFolder_PrecancelledToken_ThrowsImmediately()
    {
        // Most reliable test of cancellation: pre-cancel the token so
        // the very first ThrowIfCancellationRequested() inside the impl
        // trips. Avoids depending on race timing (the walk may finish
        // before a CancelAfter(1) fires on tiny fixtures).
        var root = MakeSub("precancel");
        File.WriteAllText(Path.Combine(root, "a.txt"), "data");
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        Assert.Throws<OperationCanceledException>(
            () => _sut.GetFolder(root, cts.Token));
    }
}
