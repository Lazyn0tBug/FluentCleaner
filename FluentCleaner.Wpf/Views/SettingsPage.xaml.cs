using System.Windows;
using System.Windows.Controls;
using FluentCleaner.Services;
using FluentCleaner.ViewModels;
using Microsoft.Win32;
using System.Diagnostics;

namespace FluentCleaner.Views;

public partial class SettingsPage : UserControl, IPageActions
{
    public SettingsPageViewModel ViewModel { get; } = new();
    public string AppVersion => AppInfo.DisplayVersion;

    public SettingsPage()
    {
        InitializeComponent();
        DataContext = ViewModel;
        Loaded += async (_, _) =>
        {
            ViewModel.Refresh();           // sync database toggles, paths, theme from settings
            await LoadSchedulerSettingsAsync();
            LoadAiSettings();
            // TODO Phase 4b: silent update check (CheckForUpdateAsync(silent: true))
            await Task.CompletedTask;
        };
    }

    // --- IPageActions -------------------------------------------------

    public void BuildActions(IList<PageAction> actions)
    {
        // TODO Phase 4b: surface an "Update available" action when _updateVersion is set;
        // fall back to "Check for updates" otherwise.
        actions.Add(new PageAction(
            Label: ResourceService.Get("St_MenuCheckUpdates"),
            OnClick: () => { /* TODO Phase 4b */ },
            IsEnabled: false));
    }

    // --- Navigation links (open external URLs) -------------------------

    private async void Link_GitHub(object sender, RoutedEventArgs e)     => await AppLinks.OpenAsync(AppLinks.GitHub);
    private async void Link_Issues(object sender, RoutedEventArgs e)     => await AppLinks.OpenAsync(AppLinks.Issues);
    private async void Link_IconCredit(object sender, RoutedEventArgs e) => await AppLinks.OpenAsync(AppLinks.IconCredit);
    private async void Link_Faq(object sender, RoutedEventArgs e)        => await AppLinks.OpenAsync(AppLinks.Faq);

    // --- File pickers --------------------------------------------------

    // BrowseButton_Click replaces the WinUI FileOpenPicker. WPF uses the
    // OpenFileDialog from Microsoft.Win32 — same UX, no extra window handle
    // dance needed.
    private void BrowseButton_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog
        {
            Filter        = "INI files (*.ini)|*.ini|All files (*.*)|*.*",
            Title         = ResourceService.Get("DlgBrowseTitle"),
            CheckFileExists = true,
        };
        if (dlg.ShowDialog() == true)
            ViewModel.CustomPath = dlg.FileName;
    }

    private void ExportSettings_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new SaveFileDialog
        {
            Filter            = "JSON (*.json)|*.json",
            Title             = ResourceService.Get("DlgExportTitle"),
            FileName          = "settings.json",
            AddExtension      = true,
        };
        if (dlg.ShowDialog() != true) return;

        try
        {
            AppSettings.ExportTo(dlg.FileName);
            ViewModel.StatusText = ResourceService.Fmt("St_ExportSuccess", System.IO.Path.GetFileName(dlg.FileName));
        }
        catch (Exception ex)
        {
            ViewModel.StatusText = ResourceService.Fmt("St_ExportFailed", ex.Message);
        }
    }

    private void ImportSettings_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog
        {
            Filter        = "JSON (*.json)|*.json",
            Title         = ResourceService.Get("DlgImportTitle"),
            CheckFileExists = true,
        };
        if (dlg.ShowDialog() != true) return;

        try
        {
            AppSettings.ImportFrom(dlg.FileName);
            ViewModel.Refresh();
            ViewModel.StatusText = ResourceService.Fmt("St_ImportSuccess", System.IO.Path.GetFileName(dlg.FileName));
        }
        catch (Exception ex)
        {
            ViewModel.StatusText = ResourceService.Fmt("St_ImportFailed", ex.Message);
        }
    }

    // --- Scheduled cleaning ----------------------------------------------

    private bool _pageReady;
    private bool _schedulerBusy;

    private async Task LoadSchedulerSettingsAsync()
    {
        // Populate ComboBoxes once (3 frequencies + 24 hours + 12 five-minute steps)
        SchedulerFrequencyBox.ItemsSource = new[]
        {
            ResourceService.Get("Scheduler_FreqDaily"),
            ResourceService.Get("Scheduler_FreqWeekly"),
            ResourceService.Get("Scheduler_FreqLogon"),
        };

        var hours   = Enumerable.Range(0, 24).Select(h => h.ToString("D2")).ToArray();
        var minutes = Enumerable.Range(0, 12).Select(m => (m * 5).ToString("D2")).ToArray();
        SchedulerHourBox.ItemsSource   = hours;
        SchedulerMinuteBox.ItemsSource = minutes;

        var settings = AppSettings.Instance;
        SchedulerFrequencyBox.SelectedIndex = settings.ModernSchedulerFrequency switch
        {
            "Weekly" => 1,
            "Logon"  => 2,
            _        => 0,
        };

        if (TimeSpan.TryParse(settings.ModernSchedulerTime, out var time))
        {
            SchedulerHourBox.SelectedIndex   = time.Hours;
            SchedulerMinuteBox.SelectedItem  = ((time.Minutes / 5) * 5).ToString("D2");
        }
        else
        {
            SchedulerHourBox.SelectedIndex   = 3;
            SchedulerMinuteBox.SelectedItem  = "00";
        }

        SchedulerShutdownCheck.IsChecked = settings.ModernSchedulerShutdownAfter;

        var exists = await Task.Run(TaskSchedulerService.Exists);
        SchedulerEnabledToggle.IsChecked = exists;
        SetSchedulerStatus(exists);
        SchedulerResultText.Text = "";

        _pageReady = true;
        UpdateSchedulerControls();
    }

    private void SchedulerEnabled_Toggled(object sender, RoutedEventArgs e)
    {
        if (_pageReady) UpdateSchedulerControls();
    }

    private void SchedulerFrequency_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_pageReady) UpdateSchedulerControls();
    }

    private void UpdateSchedulerControls()
    {
        var enabled = SchedulerEnabledToggle.IsChecked == true;
        SchedulerFrequencyBox.IsEnabled = enabled;
        // Time is irrelevant when the trigger is 'Logon' (index 2)
        var timeEnabled = enabled && SchedulerFrequencyBox.SelectedIndex != 2;
        SchedulerHourBox.IsEnabled   = timeEnabled;
        SchedulerMinuteBox.IsEnabled = timeEnabled;
        SchedulerShutdownCheck.IsEnabled = enabled;
    }

    private void SaveSchedulerSettings()
    {
        var settings = AppSettings.Instance;
        settings.ModernSchedulerFrequency = SchedulerFrequencyBox.SelectedIndex switch
        {
            1 => "Weekly",
            2 => "Logon",
            _ => "Daily",
        };
        var h = SchedulerHourBox.SelectedIndex is var hh && hh >= 0 ? hh : 3;
        var m = int.TryParse(SchedulerMinuteBox.SelectedItem as string, out var mm) ? mm : 0;
        settings.ModernSchedulerTime = $"{h:D2}:{m:D2}";
        settings.ModernSchedulerShutdownAfter = SchedulerShutdownCheck.IsChecked == true;
        settings.Save();
    }

    private void SetSchedulerStatus(bool active) =>
        SchedulerStatusText.Text = ResourceService.Get(
            active ? "Scheduler_StatusActive" : "Scheduler_StatusInactive");

    private async void SchedulerApply_Click(object sender, RoutedEventArgs e)
    {
        if (_schedulerBusy) return;
        _schedulerBusy = true;
        SchedulerApplyButton.IsEnabled = false;
        SaveSchedulerSettings();
        SchedulerResultText.Text = ResourceService.Get("Scheduler_Applying");

        (bool Ok, string Message) result;
        try
        {
            if (SchedulerEnabledToggle.IsChecked != true)
            {
                result = await Task.Run(TaskSchedulerService.Delete);
            }
            else
            {
                var frequency = SchedulerFrequencyBox.SelectedIndex switch
                {
                    1 => SchedulerFrequency.Weekly,
                    2 => SchedulerFrequency.Logon,
                    _ => SchedulerFrequency.Daily,
                };
                var h = SchedulerHourBox.SelectedIndex >= 0 ? SchedulerHourBox.SelectedIndex : 3;
                var m = int.TryParse(SchedulerMinuteBox.SelectedItem as string, out var mm) ? mm : 0;
                var scheduledTime = new TimeSpan(h, m, 0);
                var shutdownAfter = SchedulerShutdownCheck.IsChecked == true;
                result = await Task.Run(() => TaskSchedulerService.CreateOrUpdate(
                    frequency, scheduledTime, shutdownAfter));
            }
        }
        catch (Exception ex)
        {
            result = (false, ex.Message);
        }

        SchedulerResultText.Text = $"{(result.Ok ? "✓" : "✗")} {result.Message}";
        SetSchedulerStatus(await Task.Run(TaskSchedulerService.Exists));
        SchedulerApplyButton.IsEnabled = true;
        _schedulerBusy = false;
    }

    private void SchedulerOpen_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            Process.Start(new ProcessStartInfo("taskschd.msc") { UseShellExecute = true });
        }
        catch { }
    }

    // --- AI provider ------------------------------------------------------

    private string _groqKey     = "";
    private string _openAiKey   = "";
    private string _anthropicKey = "";
    private string _currentProvider = "Groq";

    private void LoadAiSettings()
    {
        _groqKey       = AppSettings.Instance.GroqApiKey     ?? "";
        _openAiKey     = AppSettings.Instance.OpenAiApiKey    ?? "";
        _anthropicKey  = AppSettings.Instance.AnthropicApiKey ?? "";
        _currentProvider = AppSettings.Instance.AiProvider is "OpenAI" or "Anthropic"
            ? AppSettings.Instance.AiProvider : "Groq";

        AiProviderBox.ItemsSource = new[] { "Groq", "OpenAI", "Anthropic" };
        AiProviderBox.SelectedItem = _currentProvider;
        ApplyProviderToUi();
    }

    private void AiProvider_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_pageReady) return;

        StashCurrentKey();
        _currentProvider = AiProviderBox.SelectedItem as string ?? "Groq";
        ApplyProviderToUi();

        AppSettings.Instance.AiProvider = _currentProvider;
        AppSettings.Instance.Save();
    }

    // Saves the in-memory key for the *previous* provider so switching tabs
    // never drops an unsaved edit before the user hits Save.
    private void StashCurrentKey()
    {
        var typed = ApiKeyBox.Password.Trim();
        switch (_currentProvider)
        {
            case "OpenAI":   _openAiKey    = typed; break;
            case "Anthropic": _anthropicKey = typed; break;
            default:          _groqKey      = typed; break;
        }
    }

    // Updates placeholder + Get-Key link target to match the active provider.
    private void ApplyProviderToUi()
    {
        ApiKeyBox.Password       = _currentProvider == "OpenAI"   ? _openAiKey
                                  : _currentProvider == "Anthropic" ? _anthropicKey
                                  : _groqKey;
        btnGetApiKey.Tag         = _currentProvider;   // used by Link_GetApiKey handler

        lblApiTestResult.Text = "";
        lblApiTestResult.Visibility = Visibility.Collapsed;
    }

    private void ApiKeySave_Click(object sender, RoutedEventArgs e)
    {
        StashCurrentKey();
        AppSettings.Instance.AiProvider       = _currentProvider;
        AppSettings.Instance.GroqApiKey       = _groqKey.Length       == 0 ? null : _groqKey;
        AppSettings.Instance.OpenAiApiKey     = _openAiKey.Length     == 0 ? null : _openAiKey;
        AppSettings.Instance.AnthropicApiKey  = _anthropicKey.Length  == 0 ? null : _anthropicKey;
        AppSettings.Instance.Save();
    }

    // Sends one short request instead of accepting a key based on its prefix.
    private async void ApiKeyTest_Click(object sender, RoutedEventArgs e)
    {
        var key = ApiKeyBox.Password.Trim();
        if (string.IsNullOrWhiteSpace(key))
        {
            lblApiTestResult.Text = ResourceService.Get("St_ApiKeyMissing");
            lblApiTestResult.Visibility = Visibility.Visible;
            return;
        }

        btnTestKey.IsEnabled        = false;
        lblApiTestResult.Text       = ResourceService.Get("St_ApiKeyTesting");
        lblApiTestResult.Visibility = Visibility.Visible;
        lblApiTestResult.Text       = await AiExplainer.TestKeyAsync(key, _currentProvider);
        btnTestKey.IsEnabled        = true;
    }

    private async void Link_AIDiscussion(object sender, RoutedEventArgs e) =>
        await AppLinks.OpenAsync(AppLinks.Issues);   // reuse Issues URL for the AI discussion link

    private async void Link_GetApiKey(object sender, RoutedEventArgs e)
    {
        var url = (btnGetApiKey.Tag as string) switch
        {
            "OpenAI"    => "https://platform.openai.com/api-keys",
            "Anthropic" => "https://console.anthropic.com/settings/keys",
            _           => "https://console.groq.com/keys",
        };
        await AppLinks.OpenAsync(url);
    }
}
