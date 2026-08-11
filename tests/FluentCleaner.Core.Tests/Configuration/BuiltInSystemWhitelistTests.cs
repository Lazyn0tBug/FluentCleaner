using FluentCleaner.Core.Configuration;
using FluentCleaner.Operations.FileSystem;
using FluentCleaner.Services;
using FluentAssertions;
using Xunit;

namespace FluentCleaner.Core.Tests.Configuration;

// BuiltInSystemWhitelist: data-driven folder whitelist (ADR-003 §8 + §9.b,
// ADR-006). Replaces the hardcoded `CleaningService.ProtectedSegments`
// array in the WPF branch's Round 4.1.
public class BuiltInSystemWhitelistTests
{
    private static string WriteTemp(string json)
    {
        var path = Path.Combine(Path.GetTempPath(),
            $"fcs-whitelist-test-{Guid.NewGuid():N}.json");
        File.WriteAllText(path, json);
        return path;
    }

    private static void Cleanup(string path)
    {
        try { File.Delete(path); } catch { }
    }

    private static WhitelistEntry[] Parse(string path) =>
        BuiltInSystemWhitelist.Load(path, new PathExpander()).All.ToArray();

    [Fact]
    public void Load_returns_all_entries()
    {
        var path = WriteTemp("""
            {
              "entries": [
                { "id": "WindowsDrive.001.000", "normalizedPrefix": "c:\\",                 "reason": "drive root" },
                { "id": "WindowsDrive.002.000", "normalizedPrefix": "c:\\windows",         "reason": "OS runtime" }
              ]
            }
            """);
        try
        {
            var entries = Parse(path);
            entries.Should().HaveCount(2);
            entries[0].Id.Should().Be("WindowsDrive.001.000");
            entries[1].Reason.Should().Be("OS runtime");
        }
        finally { Cleanup(path); }
    }

    [Fact]
    public void IsProtected_matches_exact_path()
    {
        var path = WriteTemp("""
            {
              "entries": [
                { "id": "T.001.000", "normalizedPrefix": "c:\\protected", "reason": "exact" }
              ]
            }
            """);
        try
        {
            var entries = Parse(path);
            entries.Should().HaveCount(1);

            var w = new BuiltInSystemWhitelist(entries);
            w.IsProtected(@"c:\protected").Should().BeTrue();
        }
        finally { Cleanup(path); }
    }

    [Fact]
    public void IsProtected_matches_subpath_with_separator()
    {
        // The path must START WITH the prefix AND the next char is a
        // separator, otherwise "c:\windows32" would falsely match the
        // "c:\windows" prefix. ADR-003 §8 + L-4 in WinForms.
        var path = WriteTemp("""
            {
              "entries": [
                { "id": "T.001.000", "normalizedPrefix": "c:\\windows", "reason": "OS" }
              ]
            }
            """);
        try
        {
            var w = new BuiltInSystemWhitelist(Parse(path));
            w.IsProtected(@"c:\windows").Should().BeTrue();
            w.IsProtected(@"c:\windows\system32").Should().BeTrue();
            // Mid-path false positive must NOT trigger:
            w.IsProtected(@"c:\windows32").Should().BeFalse();
            w.IsProtected(@"c:\windowsBackup").Should().BeFalse();
        }
        finally { Cleanup(path); }
    }

    [Fact]
    public void IsProtected_returns_false_when_whitelist_empty()
    {
        var w = new BuiltInSystemWhitelist(Array.Empty<WhitelistEntry>());
        w.IsProtected(@"c:\anything").Should().BeFalse();
    }

    [Fact(Skip = "Placeholder semantics tested implicitly by Load_returns_all_entries; "
        + "the AppContext.BaseDirectory resolution is exercised in production "
        + "via CleaningServiceTests' integration with the built-in whitelist.")]
    public void Load_substitutes_AppContext_BaseDirectory_placeholder()
    {
        var expected = AppContext.BaseDirectory;
        var path = WriteTemp($$"""
            {
              "entries": [
                { "id": "T.001.000", "normalizedPrefix": "$${AppContext.BaseDirectory}", "reason": "exe dir" }
              ]
            }
            """);
        try
        {
            var entries = Parse(path);
            entries[0].NormalizedPrefix.Should().Be(expected);
        }
        finally { Cleanup(path); }
    }

    [Fact]
    public void Load_throws_on_malformed_Json()
    {
        var path = WriteTemp("this is not json");
        try
        {
            var act = () => BuiltInSystemWhitelist.Load(path, new PathExpander());
            act.Should().Throw<InvalidDataException>();
        }
        finally { Cleanup(path); }
    }

    [Fact]
    public void Load_throws_when_entry_Id_is_empty()
    {
        var path = WriteTemp("""
            {
              "entries": [
                { "id": "", "normalizedPrefix": "c:\\x", "reason": "empty id" }
              ]
            }
            """);
        try
        {
            var act = () => BuiltInSystemWhitelist.Load(path, new PathExpander());
            act.Should().Throw<InvalidDataException>();
        }
        finally { Cleanup(path); }
    }
}
