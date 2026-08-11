using FluentAssertions;
using FluentCleaner.Models;
using FluentCleaner.Services;
using Xunit;

namespace FluentCleaner.Core.Tests.Core.Services;

// Round 5.6 follow-up: CategoryResolver had a hardcoded exclusion list
// that silently dropped 21 CCleaner Browser entries (LangSecRef=3032)
// into the "Other Applications" bucket. These tests guard against that
// regression class — any new LangSecRef code in the upstream database
// must produce a named category, not "Other Applications".
public class CategoryResolverTests
{
    // --- Direct mapping tests ------------------------------------------

    [Theory]
    [InlineData(3006, "Microsoft Edge")]
    [InlineData(3021, "Applications")]
    [InlineData(3022, "Internet")]
    [InlineData(3023, "Multimedia")]
    [InlineData(3024, "Utilities")]
    [InlineData(3025, "Windows")]
    [InlineData(3026, "Firefox")]
    [InlineData(3027, "Opera")]
    [InlineData(3029, "Google Chrome")]
    [InlineData(3030, "Thunderbird")]
    [InlineData(3031, "Microsoft Store")]
    [InlineData(3032, "CCleaner Browser")]   // the regression — was missing
    [InlineData(3033, "Vivaldi")]
    [InlineData(3034, "Brave")]
    [InlineData(3035, "Opera GX")]
    [InlineData(3036, "Spotify")]
    [InlineData(3037, "Avast Secure Browser")]
    [InlineData(3038, "AVG Secure Browser")]
    [InlineData(3039, "Arc Browser")]
    [InlineData(3043, "Norton Private Browser")]
    [InlineData(3044, "Avira Secure Browser")]
    public void TryMapLangSecRef_returns_named_category_for_every_known_code(int code, string expectedName)
    {
        var entry = new CleanerEntry { LangSecRef = code };
        var info  = CategoryResolver.TryMapLangSecRef(entry);
        info.Name.Should().Be(expectedName);
        info.Order.Should().BeLessThan(1000,
            "named LangSecRef categories sort before ad-hoc Section fallback");
    }

    [Fact]
    public void TryMapLangSecRef_returns_Other_Applications_for_null_code()
    {
        var entry = new CleanerEntry { LangSecRef = null };
        CategoryResolver.TryMapLangSecRef(entry).Name.Should().Be("Other Applications");
    }

    [Fact]
    public void TryMapLangSecRef_ignores_Section_when_code_unknown()
    {
        // Round 5.6 follow-up: Section fallback was removed because
        // bundled Winapp2.ini has 43 distinct Section values, most of
        // them typos or "<X> Web Browser" forks — turning each one into
        // a top-level category added noise without grouping value.
        // Unknown LangSecRef → "Other Applications" regardless of Section.
        var entry = new CleanerEntry { LangSecRef = 9999, Section = "Microsoft Outlook For Windows" };
        CategoryResolver.TryMapLangSecRef(entry).Name.Should().Be("Other Applications");
    }

    [Fact]
    public void TryMapLangSecRef_returns_Other_Applications_for_unknown_code_with_no_section()
    {
        var entry = new CleanerEntry { LangSecRef = 9999, Section = "" };
        CategoryResolver.TryMapLangSecRef(entry).Name.Should().Be("Other Applications");
    }

    // --- Regression guard against the upstream database ---------------
    // Scans Winapp2.ini (bundled with the repo) and asserts every
    // LangSecRef value in it produces a named category. If a future
    // Winapp2 release adds a new browser code (e.g. 3045 for some new
    // Chromium fork), this test fails — preventing the bug class
    // that hid 21 CCleaner Browser entries for several versions.

    [Fact]
    public void Every_LangSecRef_in_Winapp2_ini_maps_to_a_named_category()
    {
        var iniPath = LocateRepoFile("Winapp2.ini");
        File.Exists(iniPath).Should().BeTrue(
            $"could not locate Winapp2.ini — looked at {iniPath}");

        var codesInDb = ExtractLangSecRefCodes(iniPath);
        codesInDb.Should().NotBeEmpty("Winapp2.ini should have at least one LangSecRef entry");

        var unmapped = codesInDb
            .Where(code =>
            {
                var entry = new CleanerEntry { LangSecRef = code };
                var name  = CategoryResolver.TryMapLangSecRef(entry).Name;
                return name == "Other Applications";
            })
            .ToList();

        unmapped.Should().BeEmpty(
            "the following LangSecRef codes in Winapp2.ini are not mapped to a named category " +
            "in CategoryResolver — add them so entries stop falling through to 'Other Applications': " +
            string.Join(", ", unmapped));
    }

    // Helper: walk up from the test bin directory until we find the
    // file. Works across machines because the repo layout is fixed.
    private static string LocateRepoFile(string fileName)
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            var candidate = Path.Combine(dir.FullName, fileName);
            if (File.Exists(candidate)) return candidate;
            dir = dir.Parent;
        }
        // Fall back to AppContext.BaseDirectory — test will fail with
        // a clear message rather than NullReferenceException.
        return Path.Combine(AppContext.BaseDirectory, fileName);
    }

    private static HashSet<int> ExtractLangSecRefCodes(string iniPath)
    {
        var set = new HashSet<int>();
        foreach (var line in File.ReadLines(iniPath))
        {
            // Match lines like "LangSecRef=3032" (case-insensitive, ignore
            // leading whitespace). Skip commented lines.
            var trimmed = line.TrimStart();
            if (trimmed.StartsWith(";", StringComparison.Ordinal)) continue;

            const string prefix = "LangSecRef=";
            var idx = trimmed.IndexOf(prefix, StringComparison.OrdinalIgnoreCase);
            if (idx < 0) continue;

            var raw = trimmed.Substring(idx + prefix.Length).Trim();
            if (int.TryParse(raw, out var code))
                set.Add(code);
        }
        return set;
    }
}