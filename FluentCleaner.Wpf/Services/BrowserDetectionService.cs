using System.Diagnostics;

namespace FluentCleaner.Services;

// Concrete IBrowserDetectionService. Knows the 6 browsers the
// CleanerPage cares about and the Winapp2.ini LangSecRef codes that
// belong to each. Module 1 — extracted verbatim from CleanerPage's
// static KnownBrowsers array.
public sealed class BrowserDetectionService : IBrowserDetectionService
{
    // ProcessName -> DisplayName + LangSecRef codes. Kept private so
    // the table can grow without leaking shape to callers; only the
    // GetRunning() result is public.
    private static readonly BrowserInfo[] KnownBrowsers =
    [
        new("chrome",  "Google Chrome",    [3029]),
        new("firefox", "Mozilla Firefox",  [3026]),
        new("msedge",  "Microsoft Edge",   [3006]),
        new("opera",   "Opera",            [3027, 3035]),
        new("brave",   "Brave",            [3034]),
        new("vivaldi", "Vivaldi",          [3033]),
    ];

    public IReadOnlyList<string> GetRunning(IEnumerable<int> selectedLangSecRefs)
    {
        var selected = selectedLangSecRefs.ToHashSet();

        return KnownBrowsers
            .Where(b => b.LangSecRefs.Any(selected.Contains))
            .Where(b => Process.GetProcessesByName(b.ProcessName).Length > 0)
            .Select(b => b.DisplayName)
            .ToList();
    }
}
