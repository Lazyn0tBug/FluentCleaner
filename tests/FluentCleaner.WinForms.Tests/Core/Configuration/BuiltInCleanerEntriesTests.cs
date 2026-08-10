using FluentCleaner.Core.Configuration;
using Xunit;

namespace FluentCleaner.WinForms.Tests.Core.Configuration;

public class BuiltInCleanerEntriesTests : IDisposable
{
    private readonly string _dir;

    public BuiltInCleanerEntriesTests()
    {
        _dir = Path.Combine(Path.GetTempPath(),
            "FluentCleaner.BCET." + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_dir);
    }

    public void Dispose()
    {
        if (Directory.Exists(_dir)) Directory.Delete(_dir, recursive: true);
    }

    private string WriteJson(string content)
    {
        var p = Path.Combine(_dir, "cleanerEntries.json");
        File.WriteAllText(p, content);
        return p;
    }

    [Fact]
    public void Load_HappyPath_ReturnsSections()
    {
        var path = WriteJson("""
        {
          "entries": [
            { "section": "Microsoft Edge", "ordinal": 17 },
            { "section": "Google Chrome",  "ordinal": 42 }
          ]
        }
        """);
        var dict = BuiltInCleanerEntries.Load(path);
        Assert.Equal(17, dict["Microsoft Edge"]);
        Assert.Equal(42, dict["Google Chrome"]);
    }

    [Fact]
    public void Load_EmptyFile_Throws()
        => Assert.Throws<InvalidDataException>(() => BuiltInCleanerEntries.Load(WriteJson("")));

    [Fact]
    public void Load_MalformedJson_Throws()
        => Assert.Throws<InvalidDataException>(() => BuiltInCleanerEntries.Load(WriteJson("not json")));

    [Fact]
    public void Load_MissingFile_Throws()
    {
        var ghost = Path.Combine(_dir, "nonexistent.json");
        Assert.Throws<FileNotFoundException>(() => BuiltInCleanerEntries.Load(ghost));
    }

    [Fact]
    public void Load_OrdinalOutOfRange_Throws()
    {
        var path = WriteJson("""
        { "entries": [ { "section": "X", "ordinal": 1000 } ] }
        """);
        Assert.Throws<InvalidDataException>(() => BuiltInCleanerEntries.Load(path));
    }

    [Fact]
    public void Load_NullEntrySection_Skipped()
    {
        var path = WriteJson("""
        { "entries": [
          { "section": null, "ordinal": 5 },
          { "section": "Good", "ordinal": 1 }
        ] }
        """);
        var dict = BuiltInCleanerEntries.Load(path);
        Assert.Single(dict);
        Assert.Equal(1, dict["Good"]);
    }

    [Fact]
    public void ResolveOrdinal_KnownSection_ReturnsRegisteredOrdinal()
    {
        var dict = new Dictionary<string, int> { ["Edge"] = 17 };
        int auto = 0;
        Assert.Equal(17, BuiltInCleanerEntries.ResolveOrdinal(dict, "Edge", ref auto));
        Assert.Equal(0, auto);   // untouched
    }

    [Fact]
    public void ResolveOrdinal_UnknownSection_AssignsAutoIncrementing()
    {
        var dict = new Dictionary<string, int>();
        int auto = 0;
        Assert.Equal(900, BuiltInCleanerEntries.ResolveOrdinal(dict, "Unknown1", ref auto));
        Assert.Equal(901, BuiltInCleanerEntries.ResolveOrdinal(dict, "Unknown2", ref auto));
        Assert.Equal(902, auto);
    }

    [Fact]
    public void ResolveOrdinal_AutoFloorResetsCallerCounter()
    {
        // If caller has a high counter (e.g. from seeded data), the
        // helper bumps to at least the floor.
        var dict = new Dictionary<string, int>();
        int auto = 500;
        Assert.Equal(900, BuiltInCleanerEntries.ResolveOrdinal(dict, "X", ref auto));
    }
}
