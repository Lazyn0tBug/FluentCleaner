namespace FluentCleaner.Services;

// Browser metadata: process name + display name + the LangSecRef values
// from Winapp2.ini that this browser is responsible for cleaning.
public sealed record BrowserInfo(string ProcessName, string DisplayName, int[] LangSecRefs);

// Returns the display names of browsers that are currently running and
// have at least one entry selected whose LangSecRef matches the browser.
// Module 1 of the CleanerPage refactor — moves the Process.GetProcessesByName
// call out of the View so it can be unit-tested in isolation later.
public interface IBrowserDetectionService
{
    IReadOnlyList<string> GetRunning(IEnumerable<int> selectedLangSecRefs);
}
