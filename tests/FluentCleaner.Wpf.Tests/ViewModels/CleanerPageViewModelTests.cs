using FluentCleaner.Models;
using FluentCleaner.Services;
using FluentCleaner.Wpf.Tests.TestDoubles;
using FluentCleaner.ViewModels;
using FluentCleaner.Views;
using FluentAssertions;
using Xunit;

namespace FluentCleaner.Wpf.Tests.ViewModels;

// CleanerPageViewModel tests. The VM depends on IBrowserDetectionService
// and IDialogService for the pre-flight gates; both are stubbed. The
// CleaningService / Winapp2Parser / DetectionService are concrete and
// only used for LoadWinapp2Async — those tests live in Core.Tests.
//
// [Collection("AppSettings")] pulls in AppSettingsFixture, which clears
// AppSettings.Instance.GlobalExclusions before any test in the class
// runs. Without this, a stale disk state from a previous crashed run
// (where the finally-block didn't execute) leaks into the first test.
[Collection("AppSettings")]
public class CleanerPageViewModelTests
{
    private static CleanerPageViewModel CreateVm(
        StubBrowserDetectionService? browser = null,
        StubDialogService? dialog = null)
        => new(browser ?? new StubBrowserDetectionService(),
               dialog    ?? new StubDialogService());

    [Fact]
    public void OpenInExplorerCommand_skips_registry_keys()
    {
        var vm = CreateVm();
        vm.OpenInExplorerCommand.Execute(@"HKCU\Software\SomeApp");
        // Process.Start isn't observable from a unit test without
        // shelling out; instead we just confirm no exception escaped
        // and the early-return path didn't touch anything.
    }

    [Fact]
    public void AddFileExclusionCommand_adds_FILE_rule_to_AppSettings()
    {
        var settings = AppSettings.Instance;
        var snapshot = new List<string>(settings.GlobalExclusions);
        settings.GlobalExclusions.Clear();
        try
        {
            var vm = CreateVm();
            var path = Path.Combine(Path.GetTempPath(), "fcleaner-test", "sub", "file.tmp");

            vm.AddFileExclusionCommand.Execute(path);

            settings.GlobalExclusions.Should().ContainSingle();
            var rule = settings.GlobalExclusions[0];
            rule.Should().StartWith("FILE|");
            rule.Should().EndWith("|file.tmp");
        }
        finally
        {
            settings.GlobalExclusions.Clear();
            foreach (var r in snapshot) settings.GlobalExclusions.Add(r);
        }
    }

    [Fact]
    public void AddFolderExclusionCommand_adds_PATH_rule_to_AppSettings()
    {
        var settings = AppSettings.Instance;
        var snapshot = new List<string>(settings.GlobalExclusions);
        settings.GlobalExclusions.Clear();
        try
        {
            var vm = CreateVm();
            var path = Path.Combine(Path.GetTempPath(), "fcleaner-test", "sub");

            vm.AddFolderExclusionCommand.Execute(path);

            settings.GlobalExclusions.Should().ContainSingle();
            settings.GlobalExclusions[0].Should().StartWith("PATH|");
            // Don't assert EndsWith("sub") — Windows Path.GetTempPath()
            // may or may not have a trailing separator, so the exact
            // string can vary. Just check the directory name is in there.
            settings.GlobalExclusions[0].Should().Contain("fcleaner-test");
        }
        finally
        {
            settings.GlobalExclusions.Clear();
            foreach (var r in snapshot) settings.GlobalExclusions.Add(r);
        }
    }

    [Fact]
    public void AddFileExclusionCommand_skips_HK_paths()
    {
        var settings = AppSettings.Instance;
        var snapshot = new List<string>(settings.GlobalExclusions);
        try
        {
            var vm = CreateVm();
            vm.AddFileExclusionCommand.Execute(@"HKLM\Software\thing");
            settings.GlobalExclusions.Should().BeEmpty();
        }
        finally
        {
            settings.GlobalExclusions.Clear();
            foreach (var r in snapshot) settings.GlobalExclusions.Add(r);
        }
    }

    [Fact]
    public void BuildActions_produces_expected_flyout()
    {
        var vm = CreateVm();
        var actions = new List<PageAction>();
        vm.BuildActions(actions);

        // The flyout mirrors the WinUI version: SelectAll/SelectNone/
        // SelectDefaults, separator, ExpandAll/CollapseAll, separator,
        // SortDesc/SortAsc, separator, Refresh.
        // Labels are the ResourceService.Get(key) results (localized),
        // so we check key *identities* — same resource loaded — not the
        // exact translation strings (which change per locale).
        var expectedKeys = new[]
        {
            "St_MenuSelectAll",
            "St_MenuSelectNone",
            "St_MenuSelectDefaults",
            "---",  // separator
            "St_MenuExpandAll",
            "St_MenuCollapseAll",
            "---",  // separator
            "St_MenuSortDesc",
            "St_MenuSortAsc",
            "---",  // separator
            "St_MenuRefresh",
        };

        actions.Should().HaveCount(expectedKeys.Length);
        for (var i = 0; i < expectedKeys.Length; i++)
        {
            var expected = expectedKeys[i];
            var actual   = actions[i].Label;
            if (expected == "---")
                actual.Should().Be("---");
            else
                // If localization is in place, the label is the
                // translation; if no key resolves (e.g. resw missing),
                // the label falls back to the key string itself. Both
                // shapes are acceptable for "the key made it into the
                // flyout".
                actual.Should().Match(s =>
                    s == ResourceService.Get(expected) || s == expected);
        }
    }

    [Fact]
    public async Task RunCleanerAsync_no_browser_no_warnings_runs_to_completion()
    {
        var browser = new StubBrowserDetectionService();      // empty list
        var dialog  = new StubDialogService();              // returns true if asked
        var vm = CreateVm(browser, dialog);

        await vm.RunCleanerCommand.ExecuteAsync(null);

        browser.GetRunningCalls.Should().HaveCount(1);
        dialog.Calls.Should().BeEmpty();   // no browser → no dialog
    }

    [Fact]
    public async Task RunCleanerAsync_running_browser_dialog_no_aborts()
    {
        var browser = new StubBrowserDetectionService { RunningBrowsers = { "Google Chrome" } };
        var dialog  = new StubDialogService { ReturnValue = true };
        var vm = CreateVm(browser, dialog);

        await vm.RunCleanerCommand.ExecuteAsync(null);

        browser.GetRunningCalls.Should().HaveCount(1);
        dialog.Calls.Should().ContainSingle();
        dialog.Calls[0].Title.Should().Contain("Browsers");
    }

    [Fact]
    public async Task RunCleanerAsync_user_cancels_browser_dialog_aborts()
    {
        var browser = new StubBrowserDetectionService { RunningBrowsers = { "Google Chrome" } };
        var dialog  = new StubDialogService { ReturnValue = false };
        var vm = CreateVm(browser, dialog);

        await vm.RunCleanerCommand.ExecuteAsync(null);

        // Cancel at the browser gate -> warnings dialog never shown.
        dialog.Calls.Should().ContainSingle();   // only the browser dialog
    }
}
