using FluentCleaner.Core.Configuration;
using FluentCleaner.Operations.FileSystem;
using FluentCleaner.Services;
using Xunit;

namespace FluentCleaner.WinForms.Tests.Core.Configuration;

public class BuiltInSystemWhitelistTests : IDisposable
{
    private readonly string _dir;
    private readonly PathExpander _expander = new();

    public BuiltInSystemWhitelistTests()
    {
        _dir = Path.Combine(Path.GetTempPath(),
            "FluentCleaner.BSW." + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_dir);
    }

    public void Dispose()
    {
        if (Directory.Exists(_dir)) Directory.Delete(_dir, recursive: true);
    }

    private string WriteJson(string content)
    {
        var p = Path.Combine(_dir, "systemWhitelist.json");
        File.WriteAllText(p, content);
        return p;
    }

    [Fact]
    public void Load_HappyPath_ReturnsEntries()
    {
        var path = WriteJson("""
        {
          "entries": [
            { "id": "WindowsDrive.001.000", "normalizedPrefix": "c:\\windows", "reason": "OS" }
          ]
        }
        """);
        var sut = BuiltInSystemWhitelist.Load(path, _expander);
        Assert.Single(sut.All);
        Assert.Equal("WindowsDrive.001.000", sut.All[0].Id);
        Assert.Equal(@"c:\windows", sut.All[0].NormalizedPrefix);
    }

    [Fact]
    public void Load_SubstitutesAppContextBaseDirectoryPlaceholder()
    {
        var path = WriteJson("""
        {
          "entries": [
            { "id": "WindowsDrive.007.000", "normalizedPrefix": "${AppContext.BaseDirectory}", "reason": "running exe" }
          ]
        }
        """);
        var sut = BuiltInSystemWhitelist.Load(path, _expander);
        Assert.Equal(AppContext.BaseDirectory, sut.All[0].NormalizedPrefix);
    }

    [Fact]
    public void Load_RejectsMalformedID()
    {
        var path = WriteJson("""
        {
          "entries": [
            { "id": "no-leading-ordinal", "normalizedPrefix": "c:\\foo", "reason": "bad" }
          ]
        }
        """);
        Assert.Throws<InvalidDataException>(() => BuiltInSystemWhitelist.Load(path, _expander));
    }

    [Fact]
    public void Load_MalformedJson_Throws()
        => Assert.Throws<InvalidDataException>(() => BuiltInSystemWhitelist.Load(WriteJson("not json"), _expander));

    [Fact]
    public void Load_MissingFile_Throws()
        => Assert.Throws<FileNotFoundException>(() => BuiltInSystemWhitelist.Load(
            Path.Combine(_dir, "nope.json"), _expander));

    [Fact]
    public void IsProtected_ExactMatch_ReturnsTrue()
    {
        var path = WriteJson("""
        { "entries": [ { "id": "WindowsDrive.002.000", "normalizedPrefix": "c:\\windows", "reason": "OS" } ] }
        """);
        var sut = BuiltInSystemWhitelist.Load(path, _expander);
        Assert.True(sut.IsProtected(@"c:\windows"));
    }

    [Fact]
    public void IsProtected_SubpathMatch_ReturnsTrue()
    {
        var path = WriteJson("""
        { "entries": [ { "id": "WindowsDrive.002.000", "normalizedPrefix": "c:\\windows", "reason": "OS" } ] }
        """);
        var sut = BuiltInSystemWhitelist.Load(path, _expander);
        Assert.True(sut.IsProtected(@"c:\windows\system32\drivers"));
    }

    [Fact]
    public void IsProtected_PrefixWithoutSeparator_NotProtected()
    {
        // "c:\windows32" starts with "c:\windows" prefix string but is NOT
        // under the protected dir — must reject (this is the path-separator
        // boundary check).
        var path = WriteJson("""
        { "entries": [ { "id": "WindowsDrive.002.000", "normalizedPrefix": "c:\\windows", "reason": "OS" } ] }
        """);
        var sut = BuiltInSystemWhitelist.Load(path, _expander);
        Assert.False(sut.IsProtected(@"c:\windows32"));
    }

    [Fact]
    public void IsProtected_UnrelatedPath_ReturnsFalse()
    {
        var path = WriteJson("""
        { "entries": [ { "id": "WindowsDrive.002.000", "normalizedPrefix": "c:\\windows", "reason": "OS" } ] }
        """);
        var sut = BuiltInSystemWhitelist.Load(path, _expander);
        Assert.False(sut.IsProtected(@"c:\users\me\appdata"));
    }

    [Fact]
    public void Constructor_UsedDirectly_AllSetter()
    {
        var entries = new List<WhitelistEntry>
        {
            new("Foo.Bar.001.000", @"c:\foo", "test"),
        };
        var sut = new BuiltInSystemWhitelist(entries);
        Assert.Equal(entries, sut.All);
    }
}
