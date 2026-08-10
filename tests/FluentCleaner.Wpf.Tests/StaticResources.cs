using FluentCleaner.Services;
using FluentCleaner.Models;
using FluentCleaner.Models.Abstractions;
using FluentAssertions;
using Xunit;

namespace FluentCleaner.Wpf.Tests;

// Static resource integrity checks. Run these once on every CI build
// to catch the kind of bug where someone adds a new locale or a new
// JSON data file but breaks the format. Tests are cheap (under 100ms
// total) and don't touch any state.
public class StaticResourcesTests
{
    [Fact]
    public void Every_embedded_resw_file_is_well_formed_xml()
    {
        var dir = Path.Combine(AppContext.BaseDirectory, "Strings");
        var files = Directory.Exists(dir)
            ? Directory.GetFiles(dir, "Resources.resw", SearchOption.AllDirectories)
            : Array.Empty<string>();

        files.Should().NotBeEmpty("at least the en-US resw must ship with the binary");

        foreach (var f in files)
        {
            // XDocument.Load throws XmlException on malformed XML. The
            // xUnit assert catches it as a test failure.
            var doc = System.Xml.Linq.XDocument.Load(f);
            doc.Root.Should().NotBeNull();
            doc.Root!.Name.LocalName.Should().Be("root");
        }
    }

    [Fact]
    public void Every_resw_has_at_least_one_data_node()
    {
        var dir = Path.Combine(AppContext.BaseDirectory, "Strings");
        var files = Directory.Exists(dir)
            ? Directory.GetFiles(dir, "Resources.resw", SearchOption.AllDirectories)
            : Array.Empty<string>();

        foreach (var f in files)
        {
            var doc = System.Xml.Linq.XDocument.Load(f);
            var dataCount = doc.Descendants("data").Count();
            dataCount.Should().BeGreaterThan(0,
                $"resw file {Path.GetFileName(Path.GetDirectoryName(f))} has zero <data> entries");
        }
    }

    [Fact]
    public void LocExtension_table_has_at_least_en_US()
    {
        ResourceService.SetLanguage("en-US");
        ResourceService.Get("DlgBrowseTitle").Should().NotBeNullOrEmpty();
        ResourceService.Get("DlgBrowsersTitle").Should().NotBeNullOrEmpty();
        ResourceService.Get("St_CustomMenuNew").Should().NotBeNullOrEmpty();
    }

    [Fact]
    public void ResourceService_returns_key_as_fallback_for_missing_keys()
    {
        // Force-load the en-US table by switching language
        ResourceService.SetLanguage("en-US");
        // Query an almost-certainly-missing key (no key with this name
        // exists in en-US Resources.resw)
        var bogus = ResourceService.Get("DefinitelyNotARealKey_xyz_123");
        bogus.Should().Be("DefinitelyNotARealKey_xyz_123");
    }

    [Fact]
    public void Winapp2_ini_exists_and_is_non_empty()
    {
        var path = Path.Combine(AppContext.BaseDirectory, "Winapp2.ini");
        File.Exists(path).Should().BeTrue();
        new FileInfo(path).Length.Should().BeGreaterThan(1024);
    }

    [Fact]
    public void AppSettings_roundtrips_via_JsonSettingsStore()
    {
        // A lightweight smoke test: write a value through the store,
        // reload, confirm the value is still there.
        var tempPath = Path.Combine(Path.GetTempPath(),
            $"fcleaner-settings-test-{Guid.NewGuid():N}.json");
        try
        {
            var store = new JsonSettingsStore<TestShape>(tempPath);
            store.Save(new TestShape { Theme = "Dark", GlobalExclusions = new[] { "PATH|/tmp" } });
            var store2 = new JsonSettingsStore<TestShape>(tempPath);
            var loaded = store2.Load();
            loaded.Should().NotBeNull();
            loaded!.Theme.Should().Be("Dark");
            loaded.GlobalExclusions.Should().Contain("PATH|/tmp");
        }
        finally
        {
            if (File.Exists(tempPath)) File.Delete(tempPath);
        }
    }

    private sealed class TestShape
    {
        public string Theme { get; set; } = "";
        public string[] GlobalExclusions { get; set; } = [];
    }
}
