using System.Windows;
using System.Windows.Controls;
using FluentCleaner.Services;
using FluentCleaner.ViewModels;
using Microsoft.Win32;

namespace FluentCleaner.Views;

public partial class SettingsPage : UserControl, IPageActions
{
    // Round 5.3: ViewModel is set in the (Bootstrap) ctor.
    public SettingsPageViewModel ViewModel { get; } = null!;
    public string AppVersion => AppInfo.DisplayVersion;

    // Round 5.3: parameterless ctor stays for XAML reflection; the
    // (Bootstrap) ctor is what MainWindow uses so the VM is resolved
    // through the typed service-locator façade.
    public SettingsPage()
        : this(Bootstrap.GetOrThrow()) { }

    public SettingsPage(Bootstrap boot)
    {
        ViewModel = boot.GetRequiredService<SettingsPageViewModel>();
        InitializeComponent();
        DataContext = ViewModel;

        Loaded += async (_, _) =>
        {
            ViewModel.Refresh();
            await ViewModel.LoadSchedulerAsync();
            ViewModel.LoadAiSettings();
            // TODO Phase 4b: silent update check
            await Task.CompletedTask;
        };
    }

    // ---- Module 8: delegate to VM -----------------------------------
    public void BuildActions(IList<PageAction> actions) =>
        ViewModel.BuildActions(actions);

    // ---- Module 7: file pickers --------------------------------------
    // The View owns the WPF dialogs (Microsoft.Win32 is WPF-specific);
    // it shows them and hands the chosen path to the VM command. All
    // business logic — error handling, status updates — lives in the VM.

    private void BrowseButton_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog
        {
            Filter          = "INI files (*.ini)|*.ini|All files (*.*)|*.*",
            Title           = ResourceService.Get("DlgBrowseTitle"),
            CheckFileExists = true,
        };
        if (dlg.ShowDialog() == true)
            ViewModel.BrowseCustomPathCommand.Execute(dlg.FileName);
    }

    private void ExportSettings_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new SaveFileDialog
        {
            Filter       = "JSON (*.json)|*.json",
            Title        = ResourceService.Get("DlgExportTitle"),
            FileName     = "settings.json",
            AddExtension = true,
        };
        if (dlg.ShowDialog() == true)
            ViewModel.ExportSettingsCommand.Execute(dlg.FileName);
    }

    private void ImportSettings_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog
        {
            Filter          = "JSON (*.json)|*.json",
            Title           = ResourceService.Get("DlgImportTitle"),
            CheckFileExists = true,
        };
        if (dlg.ShowDialog() == true)
            ViewModel.ImportSettingsCommand.Execute(dlg.FileName);
    }

    // ---- AI provider (Module 2-ish) --------------------------------
    // PasswordBox.Password is not bindable, so the View reads it on
    // click and hands the typed string to VM commands.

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
            ? AppSettings.Instance.AiProvider
            : "Groq";
        ApplyProviderToUi();
    }

    private void AiProvider_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!IsLoaded) return;
        StashCurrentKey();
        _currentProvider = AiProviderBox.SelectedItem as string ?? "Groq";
        ApplyProviderToUi();
        ViewModel.SetAiProvider(_currentProvider);
    }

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

    private void ApplyProviderToUi()
    {
        ApiKeyBox.Password = _currentProvider == "OpenAI"   ? _openAiKey
                           : _currentProvider == "Anthropic" ? _anthropicKey
                           : _groqKey;
        btnGetApiKey.Tag = _currentProvider;
    }

    private void ApiKeySave_Click(object sender, RoutedEventArgs e)
    {
        StashCurrentKey();
        ViewModel.ApiKeySaveCommand.Execute(null);
    }

    private async void ApiKeyTest_Click(object sender, RoutedEventArgs e)
    {
        btnTestKey.IsEnabled = false;
        ViewModel.ApiKeyTestCommand.Execute(ApiKeyBox.Password.Trim());
        btnTestKey.IsEnabled = true;
    }

    private async void Link_AIDiscussion(object sender, RoutedEventArgs e) =>
        await AppLinks.OpenAsync(AppLinks.Issues);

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

    // ---- Navigation links (open external URLs) -------------------

    private async void Link_GitHub(object sender, RoutedEventArgs e)     => await AppLinks.OpenAsync(AppLinks.GitHub);
    private async void Link_Issues(object sender, RoutedEventArgs e)     => await AppLinks.OpenAsync(AppLinks.Issues);
    private async void Link_IconCredit(object sender, RoutedEventArgs e) => await AppLinks.OpenAsync(AppLinks.IconCredit);
    private async void Link_Faq(object sender, RoutedEventArgs e)        => await AppLinks.OpenAsync(AppLinks.Faq);
}
