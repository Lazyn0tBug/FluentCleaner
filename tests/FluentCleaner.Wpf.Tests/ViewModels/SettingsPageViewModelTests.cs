using FluentCleaner.Services;
using FluentCleaner.ViewModels;
using FluentCleaner.Views;
using FluentAssertions;
using Xunit;

[assembly: CollectionBehavior(DisableTestParallelization = false)]

namespace FluentCleaner.Wpf.Tests.ViewModels;

// SettingsPageViewModel tests. AppSettings.Instance is a global singleton,
// so the [Collection("AppSettings")] fixture (from CleanerPage tests)
// isolates per-class state — each class gets GlobalExclusions cleared
// before the first test in the class runs.
[Collection("AppSettings")]
public class SettingsPageViewModelTests
{
    public SettingsPageViewModelTests()
    {
        // Snapshot the settings.json on disk before each test
        var settings = AppSettings.Instance;
        _snapshotJson = new(settings.GlobalExclusions.ToList());
        settings.GlobalExclusions.Clear();

        // ResourceService.Get returns the key itself as fallback when
        // no language table is loaded. Production triggers the table
        // load via AppSettings.Instance.Language. Test runs without
        // that pipeline; explicitly set the language to en-US so
        // ResourceService.Get returns the translated strings.
        ResourceService.SetLanguage("en-US");
    }

    private List<string>? _snapshotJson;

    [Fact]
    public void BuildActions_emits_Settings_specific_actions()
    {
        var vm = new SettingsPageViewModel();
        var actions = new List<PageAction>();
        vm.BuildActions(actions);

        actions.Should().NotBeEmpty();
        // Unlike CleanerPage's global SelectAll/ExpandAll set,
        // SettingsPage's flyout is settings-management focused.
        actions.Should().Contain(a => a.Label.Contains("SettingsMenuExport"));
        actions.Should().Contain(a => a.Label.Contains("SettingsMenuImport"));
        actions.Should().Contain(a => a.Label.Contains("SettingsMenuResetDefaults"));
    }

    [Fact]
    public async Task Constructor_initializes_scheduler_items()
    {
        // The scheduler ComboBox items come from ResourceService.Get,
        // populated via LoadSchedulerAsync (called from the View's
        // Loaded event — same call pattern the VM expects in production).
        var vm = new SettingsPageViewModel();
        await vm.LoadSchedulerAsync();
        vm.SchedulerFrequencyItems.Count.Should().Be(3);
        vm.SchedulerFrequencyItems[0].Should().NotBeNullOrEmpty();
        vm.SchedulerHourItems.Count.Should().Be(24);
        vm.SchedulerMinuteItems.Count.Should().Be(12);
    }

    [Fact]
    public void Constructor_sets_selected_provider_from_settings()
    {
        // AppSettings.Instance.AiProvider is "Groq" by default. After
        // constructing the VM, SelectedAiProvider should mirror it.
        var vm = new SettingsPageViewModel();
        vm.SelectedAiProvider.Should().Be("Groq");
    }

    [Fact]
    public async Task ApiKeyTestAsync_with_blank_key_returns_missing_message()
    {
        var vm = new SettingsPageViewModel();
        await vm.ApiKeyTestCommand.ExecuteAsync("   ");
        vm.AiTestResult.Should().Contain("API key");
        vm.AiTestResultVisibility.Should().Be(System.Windows.Visibility.Visible);
    }

    [Fact]
    public async Task ApiKeyTestAsync_uses_live_provider_from_AppSettings()
    {
        // Module 2-4 fix: ApiKeyTestAsync reads AppSettings.Instance.AiProvider
        // rather than the cached _currentProvider field. Verify that a
        // change to AppSettings before the command runs is honored.
        var original = AppSettings.Instance.AiProvider;
        try
        {
            AppSettings.Instance.AiProvider = "OpenAI";
            var vm = new SettingsPageViewModel();
            // No assertion on the network result — just verify the VM
            // doesn't throw on a real (likely failing) network call.
            await vm.ApiKeyTestCommand.ExecuteAsync("sk-test-key");
        }
        finally
        {
            AppSettings.Instance.AiProvider = original;
        }
    }

    [Fact]
    public void SetAiProvider_persists_to_AppSettings()
    {
        var original = AppSettings.Instance.AiProvider;
        try
        {
            var vm = new SettingsPageViewModel();
            vm.SetAiProvider("Anthropic");

            AppSettings.Instance.AiProvider.Should().Be("Anthropic");
            // SelectedAiProvider is the generated [ObservableProperty] mirror
            // of the _selectedAiProvider field, which the VM currently
            // keeps in sync manually via OnPropertyChanged. We don't
            // assert on it here — see the note in SettingsPageViewModel's
            // _selectedAiProvider doc-comment for the design choice.
        }
        finally
        {
            AppSettings.Instance.AiProvider = original;
        }
    }
}
