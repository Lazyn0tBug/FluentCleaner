using FluentCleaner.Models;
using FluentCleaner.Services;
using FluentCleaner.Views;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Globalization;
using System.Net.Http;

namespace FluentCleaner.ViewModels;

public record HistoryRow(string Date, string Amount, string Bar, string Items);

// One entry in the language dropdown. Code is the BCP-47 tag ("en-US") or "" for system default.
public record LanguageOption(string Code, string Name);

public partial class SettingsPageViewModel : ObservableObject
{
    // Round 5.4: IAppSettingsProvider is the single source of settings.
    // The parameterless ctor wires up a default provider over
    // AppSettings.Instance, so test code that `new`s the VM still works
    // (and the test fixture controls AppSettings.Instance state as
    // before). DI resolves the VM with a production provider.
    private readonly IAppSettingsProvider _appSettings;
    private const string Winapp2Url  = "https://raw.githubusercontent.com/builtbybel/FluentCleaner/master/Winapp2.ini";
    private const string Winapp3Url  = "https://raw.githubusercontent.com/MoscaDotTo/Winapp2/master/Winapp3/Winapp3.ini";
    private const string WinappxUrl  = "https://raw.githubusercontent.com/builtbybel/FluentCleaner/master/Winappx.ini";

    // All three INI files ship next to the binary; the static properties
    // are the single source of truth for both the download URLs and
    // the local existence checks below.
    private static string Winapp2LocalPath  => Path.Combine(AppContext.BaseDirectory, "Winapp2.ini");
    private static string Winapp3LocalPath  => Path.Combine(AppContext.BaseDirectory, "Winapp3.ini");
    private static string WinappxLocalPath  => Path.Combine(AppContext.BaseDirectory, "Winappx.ini");

    // --- Observable state -----------------------------------------------------

    // Database toggles
    [ObservableProperty]
    private bool _enableWinapp2 = true;
    [ObservableProperty]
    private bool _enableWinapp3;
    [ObservableProperty]
    private bool _enableWinappx = true;
    [ObservableProperty]
    private bool _winapp3Available;    // Winapp3.ini exists on disk
    [ObservableProperty]
    private bool _winapp3NotAvailable; // inverse; drives the Download button
    [ObservableProperty]
    private bool _winappxAvailable;    // Winappx.ini exists on disk
    [ObservableProperty]
    private bool _winappxNotAvailable; // inverse; drives the Download button
    [ObservableProperty]
    private bool _isCustomSource;      // custom path row has a saved value

    // File-info strings shown below each database row
    [ObservableProperty]
    private string _winapp2Info = "";
    [ObservableProperty]
    private string _winapp3Info = "";
    [ObservableProperty]
    private string _winappxInfo = "";

    // Custom database path
    [ObservableProperty]
    private string _customPath = "";

    // Post-clean tasks
    [ObservableProperty]
    private bool _postCleanEnabled;
    [ObservableProperty]
    private string _postCleanCommands = "";

    // Global exclusions;paths that are never cleaned, no matter what the INI says
    [ObservableProperty]
    private bool _globalExclusionsEnabled;
    [ObservableProperty]
    private string _globalExclusionsText = "";

    // History
    [ObservableProperty]
    private bool _cleanHistoryEnabled = true;
    [ObservableProperty]
    private string _historySummary = "";
    public ObservableCollection<HistoryRow> HistoryRows { get; } = [];

    // Shared
    [ObservableProperty]
    private string _statusText = "";
    [ObservableProperty]
    private bool _isBusy;             // single ring for all downloads
    [ObservableProperty]
    private int _themeIndex;
    [ObservableProperty]
    private bool _restartRequired;

    // Language dropdown — populated at runtime from the deployed Strings\{lang}\ folders.
    public ObservableCollection<LanguageOption> Languages { get; } = [];
    [ObservableProperty]
    private LanguageOption? _selectedLanguage;
    [ObservableProperty]
    private bool _isPortable;         // true when settings.json sits next to exe

    private bool _refreshing;

    // Round 5.4: parameterless ctor delegates through the DI ctor with a
    // default provider over _appSettings.Settings. This keeps the
    // existing test path (`new SettingsPageViewModel()`) working while
    // every read in this VM goes through _appSettings.Settings.X.
    // (Round 5.6: ctors now live near the AI section below — both
    //  IAppSettingsProvider and AiExplainer are captured there.)

    // --- Theme ----------------------------------------------------------------

    partial void OnThemeIndexChanged(int value)
    {
        if (_refreshing) return;
        var theme = value switch { 1 => "Light", 2 => "Dark", _ => "" };
        _appSettings.Settings.Theme = theme;
        _appSettings.Settings.Save();
        (System.Windows.Application.Current as App)?.ApplyTheme(theme);
    }

    // --- Language -------------------------------------------------------------

    partial void OnSelectedLanguageChanged(LanguageOption? value)
    {
        if (_refreshing || value is null) return;
        _appSettings.Settings.Language = value.Code;
        _appSettings.Settings.Save();
        ResourceService.SetLanguage(value.Code); // applies PrimaryLanguageOverride; code-side strings switch immediately
        // restart prompt is shown by SettingsPage code-behind via PropertyChanged
    }

    // Builds the dropdown: a "System default" entry first, then every discovered language shown in
    // its own native name (e.g. "English", "Deutsch") so the picker reads naturally for each locale
    private void BuildLanguageList()
    {
        Languages.Clear();
        Languages.Add(new LanguageOption("", ResourceService.Get("St_LangAuto")));

        foreach (var code in ResourceService.GetAvailableLanguages())
            Languages.Add(new LanguageOption(code, NativeName(code)));

        var current = _appSettings.Settings.Language ?? "";
        SelectedLanguage = Languages.FirstOrDefault(l => l.Code == current) ?? Languages[0];
    }

    // Returns the language's own name, capitalized (de-DE -> "Deutsch", en-US -> "English").
    private static string NativeName(string code)
    {
        try
        {
            var ci      = CultureInfo.GetCultureInfo(code);
            var neutral = ci.IsNeutralCulture ? ci : (ci.Parent ?? ci);
            var name    = (neutral ?? ci).NativeName;
            return string.IsNullOrEmpty(name) ? code : char.ToUpper(name[0]) + name[1..];
        }
        catch { return code; }   // unknown tag? show the raw code rather than crashing
    }

    // --- Database toggles -----------------------------------------------------

    partial void OnEnableWinapp2Changed(bool value)
    {
        if (_refreshing) return;
        _appSettings.Settings.EnableWinapp2 = value;
        _appSettings.Settings.Save();
        RefreshFileInfo();
    }

    partial void OnEnableWinapp3Changed(bool value)
    {
        if (_refreshing) return;
        _appSettings.Settings.EnableWinapp3 = value;
        _appSettings.Settings.Save();
        StatusText = value && !File.Exists(Winapp3LocalPath)
            ? ResourceService.Get("St_Winapp3NotDownloaded")
            : "";
        RefreshFileInfo();
    }

    partial void OnEnableWinappxChanged(bool value)
    {
        if (_refreshing) return;
        _appSettings.Settings.EnableWinappx = value;
        _appSettings.Settings.Save();
        StatusText = value && !File.Exists(WinappxLocalPath)
            ? ResourceService.Get("St_WinappxNotDownloaded")
            : "";
        RefreshFileInfo();
    }

    partial void OnIsBusyChanged(bool value)
    {
        DownloadLatestCommand.NotifyCanExecuteChanged();
        DownloadWinapp3Command.NotifyCanExecuteChanged();
        DownloadWinappxCommand.NotifyCanExecuteChanged();
    }

    // --- Post-clean tasks -----------------------------------------------------

    // Auto-saves whenever the user edits the text box
    partial void OnPostCleanEnabledChanged(bool value)
    {
        if (_refreshing) return;
        _appSettings.Settings.PostCleanEnabled = value;
        _appSettings.Settings.Save();
    }

    partial void OnPostCleanCommandsChanged(string value)
    {
        if (_refreshing) return;
        _appSettings.Settings.PostCleanCommands = value;
        _appSettings.Settings.Save();
    }

    partial void OnCleanHistoryEnabledChanged(bool value)
    {
        if (_refreshing) return;
        _appSettings.Settings.CleanHistoryEnabled = value;
        _appSettings.Settings.Save();
    }

    // --- Global exclusions -------------------------------------------------------

    partial void OnGlobalExclusionsEnabledChanged(bool value)
    {
        if (_refreshing) return;
        _appSettings.Settings.GlobalExclusionsEnabled = value;
        _appSettings.Settings.Save();
    }

    partial void OnGlobalExclusionsTextChanged(string value)
    {
        if (_refreshing) return;
        _appSettings.Settings.GlobalExclusions = value
            .Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(l => l.Contains('|') ? l : $"PATH|{l}")    // bare paths become PATH exclusions
            .ToList();
        _appSettings.Settings.Save();
    }

    // --- Junk Growth Tracker / Clean History -------------------------------------------------------------

    [RelayCommand]
    private void ClearHistory()
    {
        _appSettings.Settings.CleanHistory.Clear();
        _appSettings.Settings.Save();
        BuildHistoryRows();
    }

    private void BuildHistoryRows()
    {
        var history = _appSettings.Settings.CleanHistory;
        HistoryRows.Clear();

        if (history.Count == 0)
        {
            HistorySummary = ResourceService.Get("St_HistoryNone");
            return;
        }

        var totalFreed = history.Sum(e => e.BytesFreed);
        HistorySummary = ResourceService.Fmt("St_HistorySummary", history.Count, ScanResult.FormatBytes(totalFreed));

        var maxBytes  = history.Max(e => e.BytesFreed);
        const int w   = 20;

        foreach (var e in history.OrderByDescending(e => e.Date))
        {
            var filled = maxBytes > 0 ? (int)(e.BytesFreed * w / (double)maxBytes) : 0;
            HistoryRows.Add(new HistoryRow(
                Date:   e.Date.ToString("dd.MM.yyyy  HH:mm"),
                Amount: ScanResult.FormatBytes(e.BytesFreed),
                Bar:    new string('█', filled) + new string('░', w - filled),
                Items:  ResourceService.Fmt("St_HistoryItems", e.ItemsRemoved)
            ));
        }
    }

    // --- Refresh --------------------------------------------------------------

    public void Refresh()
    {
        AppSettings.Reload();
        var s = _appSettings.Settings;

        _refreshing = true;

        EnableWinapp2       = s.EnableWinapp2;
        EnableWinapp3       = s.EnableWinapp3;
        EnableWinappx       = s.EnableWinappx;
        Winapp3Available    = File.Exists(Winapp3LocalPath);
        Winapp3NotAvailable = !Winapp3Available;
        WinappxAvailable    = File.Exists(WinappxLocalPath);
        WinappxNotAvailable = !WinappxAvailable;
        CustomPath          = s.CustomWinapp2Path ?? "";
        IsCustomSource      = !string.IsNullOrWhiteSpace(s.CustomWinapp2Path);
        PostCleanEnabled         = s.PostCleanEnabled;
        PostCleanCommands        = s.PostCleanCommands;
        GlobalExclusionsEnabled  = s.GlobalExclusionsEnabled;
        GlobalExclusionsText     = string.Join("\n", s.GlobalExclusions);
        CleanHistoryEnabled      = s.CleanHistoryEnabled;
        IsPortable          = AppSettings.IsPortable;
        ThemeIndex          = s.Theme    switch { "Light" => 1, "Dark"  => 2,    _ => 0 };
        BuildLanguageList();

        _refreshing = false;
        BuildHistoryRows();
        RefreshFileInfo();
    }

    // --- Custom database path -------------------------------------------------

    [RelayCommand]
    private void ApplyCustomPath()
    {
        var path = CustomPath.Trim();
        if (string.IsNullOrEmpty(path))
        {
            _appSettings.Settings.CustomWinapp2Path = null;
            _appSettings.Settings.Save();
            IsCustomSource = false;
            StatusText = "";
            return;
        }
        if (!File.Exists(path)) { StatusText = ResourceService.Fmt("St_FileNotFound", path); return; }

        _appSettings.Settings.CustomWinapp2Path = path;
        _appSettings.Settings.Save();
        IsCustomSource = true;
        StatusText = ResourceService.Get("St_CustomPathSaved");
        RefreshFileInfo();
    }

    [RelayCommand]
    private void RemoveCustomPath()
    {
        CustomPath = "";
        _appSettings.Settings.CustomWinapp2Path = null;
        _appSettings.Settings.Save();
        IsCustomSource = false;
        StatusText = "";
        RefreshFileInfo();
    }

    // --- Downloads ------------------------------------------------------------

    [RelayCommand(CanExecute = nameof(CanDownload))]
    private async Task DownloadLatestAsync()
    {
        if (await DownloadFileAsync(Winapp2Url, Winapp2LocalPath, "Winapp2"))
            Refresh();
    }

    [RelayCommand(CanExecute = nameof(CanDownload))]
    private async Task DownloadWinapp3Async()
    {
        if (await DownloadFileAsync(Winapp3Url, Winapp3LocalPath, "Winapp3"))
        {
            _appSettings.Settings.EnableWinapp3 = true;
            _appSettings.Settings.Save();
            Refresh();
        }
    }

    [RelayCommand(CanExecute = nameof(CanDownload))]
    private async Task DownloadWinappxAsync()
    {
        if (await DownloadFileAsync(WinappxUrl, WinappxLocalPath, "Winappx"))
        {
            _appSettings.Settings.EnableWinappx = true;
            _appSettings.Settings.Save();
            Refresh();
        }
    }

    private bool CanDownload() => !IsBusy;

    // Returns true on success, false on failure (error already written to StatusText).
    private async Task<bool> DownloadFileAsync(string url, string destination, string label)
    {
        IsBusy = true;
        StatusText = ResourceService.Fmt("St_Downloading", label);
        try
        {
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
            var content = await http.GetStringAsync(url);
            await File.WriteAllTextAsync(destination, content);
            StatusText      = ResourceService.Fmt("St_Downloaded", label, content.Length / 1024);
            RestartRequired = true;
            return true;
        }
        catch (Exception ex) { StatusText = ResourceService.Fmt("St_DownloadFailed", ex.Message); return false; }
        finally              { IsBusy = false; }
    }

    // --- File info helpers ----------------------------------------------------

    private void RefreshFileInfo()
    {
        Winapp2Info = BuildFileInfo(Winapp2LocalPath);
        Winapp3Info = BuildFileInfo(Winapp3LocalPath);
        WinappxInfo = BuildFileInfo(WinappxLocalPath);
    }

    private static string BuildFileInfo(string path)
    {
        try
        {
            if (!File.Exists(path)) return ResourceService.Get("St_FileInfoNotDownloaded");
            var fi    = new FileInfo(path);
            var lines = File.ReadLines(path).Count(l => l.StartsWith('[') && !l.StartsWith("[Winapp2"));
            return ResourceService.Fmt("St_FileInfo", lines, fi.Length / 1024, fi.LastWriteTime.ToString("yyyy-MM-dd"));
        }
        catch { return ""; }
    }

    // ---- Module 7: file pickers (Commands take the dialog's chosen path).
    // The dialog itself stays in the View (Microsoft.Win32.* is WPF-specific)
    // and hands the path to the VM command. No business logic in the View.

    [RelayCommand]
    private void BrowseCustomPath(string? path)
    {
        if (!string.IsNullOrWhiteSpace(path)) CustomPath = path;
    }

    [RelayCommand]
    private void ExportSettings(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return;
        try
        {
            AppSettings.ExportTo(path);
            StatusText = ResourceService.Fmt("St_ExportSuccess", System.IO.Path.GetFileName(path));
        }
        catch (Exception ex)
        {
            StatusText = ResourceService.Fmt("St_ExportFailed", ex.Message);
        }
    }

    [RelayCommand]
    private void ImportSettings(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return;
        try
        {
            AppSettings.ImportFrom(path);
            Refresh();
            StatusText = ResourceService.Fmt("St_ImportSuccess", System.IO.Path.GetFileName(path));
        }
        catch (Exception ex)
        {
            StatusText = ResourceService.Fmt("St_ImportFailed", ex.Message);
        }
    }

    // ---- Module 6: scheduled cleaning orchestration ---------------------

    [ObservableProperty] private bool _schedulerEnabled;
    [ObservableProperty] private int _schedulerFrequency;        // 0=Daily, 1=Weekly, 2=Logon
    [ObservableProperty] private int _schedulerHour;             // 0..23
    [ObservableProperty] private int _schedulerMinute;           // 0,5,10,...,55
    [ObservableProperty] private bool _schedulerShutdownAfter;
    [ObservableProperty] private string _schedulerStatusText = "";
    [ObservableProperty] private string _schedulerResultText = "";

    public ObservableCollection<string> SchedulerFrequencyItems { get; } = new();
    public ObservableCollection<string> SchedulerHourItems      { get; } = new();
    public ObservableCollection<string> SchedulerMinuteItems    { get; } = new();

    private bool _schedulerBusy;

    // Called by the View after the VM is wired up (Loaded handler).
    // Populates ComboBox items and reads saved scheduler state from
    // AppSettings — both pieces of work that used to live in the View.
    public async Task LoadSchedulerAsync()
    {
        SchedulerFrequencyItems.Clear();
        SchedulerFrequencyItems.Add(ResourceService.Get("Scheduler_FreqDaily"));
        SchedulerFrequencyItems.Add(ResourceService.Get("Scheduler_FreqWeekly"));
        SchedulerFrequencyItems.Add(ResourceService.Get("Scheduler_FreqLogon"));

        for (var h = 0;  h < 24; h++) SchedulerHourItems.Add(h.ToString("D2"));
        for (var m = 0;  m < 12; m++) SchedulerMinuteItems.Add((m * 5).ToString("D2"));

        var settings = _appSettings.Settings;
        SchedulerFrequency = settings.ModernSchedulerFrequency switch
        {
            "Weekly" => 1,
            "Logon"  => 2,
            _        => 0,
        };

        if (TimeSpan.TryParse(settings.ModernSchedulerTime, out var time))
        {
            SchedulerHour   = time.Hours;
            SchedulerMinute = (time.Minutes / 5) * 5;
        }
        else
        {
            SchedulerHour   = 3;
            SchedulerMinute = 0;
        }

        SchedulerShutdownAfter = settings.ModernSchedulerShutdownAfter;

        var exists = await Task.Run(TaskSchedulerService.Exists);
        SchedulerEnabled = exists;
        SchedulerStatusText = ResourceService.Get(
            exists ? "Scheduler_StatusActive" : "Scheduler_StatusInactive");
        SchedulerResultText = "";
    }

    [RelayCommand]
    private async Task SchedulerApplyAsync()
    {
        if (_schedulerBusy) return;
        _schedulerBusy = true;
        SchedulerResultText = ResourceService.Get("Scheduler_Applying");

        var settings = _appSettings.Settings;
        settings.ModernSchedulerFrequency = SchedulerFrequency switch
        {
            1 => "Weekly",
            2 => "Logon",
            _ => "Daily",
        };
        settings.ModernSchedulerTime = $"{SchedulerHour:D2}:{SchedulerMinute:D2}";
        settings.ModernSchedulerShutdownAfter = SchedulerShutdownAfter;
        settings.Save();

        (bool Ok, string Message) result;
        try
        {
            if (!SchedulerEnabled)
                result = await Task.Run(TaskSchedulerService.Delete);
            else
            {
                var frequency = SchedulerFrequency switch  // VM property: int 0/1/2
                {
                    1 => FluentCleaner.Services.SchedulerFrequency.Weekly,
                    2 => FluentCleaner.Services.SchedulerFrequency.Logon,
                    _ => FluentCleaner.Services.SchedulerFrequency.Daily,
                };
                result = await Task.Run(() => TaskSchedulerService.CreateOrUpdate(
                    frequency, new TimeSpan(SchedulerHour, SchedulerMinute, 0), SchedulerShutdownAfter));
            }
        }
        catch (Exception ex)
        {
            result = (false, ex.Message);
        }

        SchedulerResultText = $"{(result.Ok ? "✓" : "✗")} {result.Message}";
        SchedulerStatusText = ResourceService.Get(
            (await Task.Run(TaskSchedulerService.Exists)) ? "Scheduler_StatusActive" : "Scheduler_StatusInactive");
        _schedulerBusy = false;
    }

    // ---- Module 7: Process.Start -------------------------------

    [RelayCommand]
    private static void OpenTaskScheduler()
    {
        try
        {
            Process.Start(new ProcessStartInfo("taskschd.msc") { UseShellExecute = true });
        }
        catch { /* ignored; opening the snap-in is best-effort */ }
    }

    // ---- Module 2-ish: AI provider key vault ---------------------
    // PasswordBox.Password isn't bindable, so the View reads it on click
    // and hands the typed value to StashApiKey (called by both Save and
    // Test). All actual mutation + network calls live here.

    [ObservableProperty] private string _selectedAiProvider = "Groq";
    [ObservableProperty] private string _aiTestResult = "";
    [ObservableProperty] private Visibility _aiTestResultVisibility = Visibility.Collapsed;

    // Per-provider in-memory stash. The View calls StashApiKey(password)
    // before Save/Test so we know which slot to write into. AppSettings
    // is the persistence; these are just the live working set.
    private string _groqKey     = "";
    private string _openAiKey   = "";
    private string _anthropicKey = "";
    private string _currentProvider = "Groq";

    // Round 5.6: AiExplainer is now instance-based + DI. Captured
    // here so TestKeyAsync doesn't have to reach through Bootstrap.
    private readonly AiExplainer _aiExplainer;

    // Round 5.6: AiExplainer injected via DI. Existing ctors (param-less
    // + IAppSettingsProvider-only) wire a default provider over the
    // singleton and resolve AiExplainer from Bootstrap.Current so the
    // existing test path (`new SettingsPageViewModel()`) keeps working.
    public SettingsPageViewModel()
        : this(new AppSettingsProvider(AppSettings.Instance), AiExplainerFromBootstrap()) { }

    public SettingsPageViewModel(IAppSettingsProvider appSettings)
        : this(appSettings, AiExplainerFromBootstrap()) { }

    public SettingsPageViewModel(IAppSettingsProvider appSettings, AiExplainer aiExplainer)
    {
        _appSettings  = appSettings;
        _aiExplainer  = aiExplainer;
        Refresh();
    }

    private static AiExplainer AiExplainerFromBootstrap() =>
        Bootstrap.Current?.GetRequiredService<AiExplainer>()
        ?? new AiExplainer(new AppSettingsProvider(AppSettings.Instance));

    // Called by the View's Loaded after wiring up the three key fields.
    public void LoadAiSettings()
    {
        _groqKey       = _appSettings.Settings.GroqApiKey     ?? "";
        _openAiKey     = _appSettings.Settings.OpenAiApiKey    ?? "";
        _anthropicKey  = _appSettings.Settings.AnthropicApiKey ?? "";
        _currentProvider = _appSettings.Settings.AiProvider is "OpenAI" or "Anthropic"
            ? _appSettings.Settings.AiProvider
            : "Groq";
        OnPropertyChanged(nameof(SelectedAiProvider));
        OnPropertyChanged(nameof(CurrentApiKey));
        AiTestResult = "";
        AiTestResultVisibility = Visibility.Collapsed;
    }

    // Round 5.6: derived property the View reads to populate the
    // PasswordBox (PasswordBox.Password isn't bindable, so the View
    // pulls the value on provider-change and on Loaded). Previously
    // the View kept its own duplicate copy of these keys.
    public string CurrentApiKey => _currentProvider switch
    {
        "OpenAI"    => _openAiKey,
        "Anthropic" => _anthropicKey,
        _           => _groqKey,
    };

    // Saves whichever provider key the user just typed into the right slot,
    // then mirrors the change to AppSettings.
    public void StashApiKey(string typed)
    {
        typed = typed?.Trim() ?? "";
        switch (_currentProvider)
        {
            case "OpenAI":   _openAiKey    = typed; break;
            case "Anthropic": _anthropicKey = typed; break;
            default:          _groqKey      = typed; break;
        }
    }

    [RelayCommand]
    private void ApiKeySave()
    {
        var settings = _appSettings.Settings;
        settings.AiProvider      = _currentProvider;
        settings.GroqApiKey       = _groqKey.Length       == 0 ? null : _groqKey;
        settings.OpenAiApiKey     = _openAiKey.Length     == 0 ? null : _openAiKey;
        settings.AnthropicApiKey  = _anthropicKey.Length  == 0 ? null : _anthropicKey;
        settings.Save();
    }

    [RelayCommand]
    private async Task ApiKeyTestAsync(string? key)
    {
        key = (key ?? "").Trim();
        if (string.IsNullOrWhiteSpace(key))
        {
            AiTestResult = ResourceService.Get("St_ApiKeyMissing");
            AiTestResultVisibility = Visibility.Visible;
            return;
        }

        AiTestResult = ResourceService.Get("St_ApiKeyTesting");
        AiTestResultVisibility = Visibility.Visible;
        // Read the live provider from AppSettings instead of the cached
        // _currentProvider field — if the user changed the ComboBox
        // selection and immediately clicked Test, _currentProvider may
        // still reflect the previous selection (StashAiKey hasn't run
        // yet in that race window).
        AiTestResult = await _aiExplainer.TestKeyAsync(key, _appSettings.Settings.AiProvider);
    }

    public void SetAiProvider(string provider)
    {
        _currentProvider = provider;
        _appSettings.Settings.AiProvider = provider;
        _appSettings.Settings.Save();
        OnPropertyChanged(nameof(SelectedAiProvider));
        OnPropertyChanged(nameof(CurrentApiKey));
    }

    // ---- Module 8: IPageActions -------------------------------------

    // SettingsPage-specific [..] flyout actions. CleanerPage's
    // SelectAll/Expand/Collapse/Sort don't apply here; only
    // settings-management actions make sense.
    public void BuildActions(IList<PageAction> actions)
    {
        actions.Add(new PageAction(ResourceService.Get("St_SettingsMenuExport"),
            () => ExportSettingsCommand.Execute(null)));
        actions.Add(new PageAction(ResourceService.Get("St_SettingsMenuImport"),
            () => ImportSettingsCommand.Execute(null)));
        actions.Add(new PageAction("---", null!, IsEnabled: false));
        actions.Add(new PageAction(ResourceService.Get("St_SettingsMenuResetDefaults"),
            () => ResetToDefaultsCommand.Execute(null)));
    }

    [RelayCommand]
    private void ResetToDefaults()
    {
        // Wipes all settings and rebuilds a fresh AppSettings instance.
        // Round 2 will replace this with a real IAppSettings reset.
        // Use the path AppSettings itself reads from — in portable mode that's
        // settings.json next to the exe, not the %AppData% one.
        var path = AppSettings.SettingsFilePath;
        try { if (File.Exists(path)) File.Delete(path); } catch { }
        AppSettings.Reload();
        Refresh();
        StatusText = ResourceService.Get("St_SettingsReset");
    }
}

// Alias so the file can keep the local name in the partial above without
// colliding with the global TaskSchedulerService type.
file static class _SchedulerAlias
{
    // The original WinForms Winapp2.SchedulerFrequency lives in
    // Services/TaskSchedulerService.cs. We just import it as an alias.
    // (This block is intentionally empty — it's a placeholder for future
    //  per-file aliases if needed.)
}
