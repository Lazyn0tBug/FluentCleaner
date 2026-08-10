using System.Windows;
using System.Windows.Controls;
using FluentCleaner.Services;
using FluentCleaner.ViewModels;
using Microsoft.Win32;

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
            // TODO Phase 4b: silent update check (CheckForUpdateAsync(silent: true))
            // TODO Phase 4b: load scheduler state (LoadSchedulerSettingsAsync)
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
}
