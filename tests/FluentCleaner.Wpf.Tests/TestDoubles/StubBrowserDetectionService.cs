using FluentCleaner.Services;

namespace FluentCleaner.Wpf.Tests.TestDoubles;

// Hand-rolled IBrowserDetectionService mock. Tests set RunningBrowsers
// before invoking the VM command; assertions check that GetRunning was
// asked for the right LangSecRef codes.
public sealed class StubBrowserDetectionService : IBrowserDetectionService
{
    public List<string> RunningBrowsers { get; } = new();

    public List<IEnumerable<int>> GetRunningCalls { get; } = new();

    public IReadOnlyList<string> GetRunning(IEnumerable<int> selectedLangSecRefs)
    {
        GetRunningCalls.Add(selectedLangSecRefs.ToList());
        return RunningBrowsers;
    }
}
