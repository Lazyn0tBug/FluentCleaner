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
            // TODO Phase 4b: silent update check (CheckForUpdateAsync(silent: true))
            // TODO Phase 4b: load AI provider state (LoadAiSettings)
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
}
