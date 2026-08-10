namespace FluentCleaner.Services;

// Returns the display names of browsers that are currently running and
// have at least one entry selected whose LangSecRef matches the browser.
// Module 1 of the CleanerPage refactor — moves the Process.GetProcessesByName
// call out of the View so it can be unit-tested in isolation later.
public interface IBrowserDetectionService
{
    IReadOnlyList<string> GetRunning(IEnumerable<int> selectedLangSecRefs);
}
