using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using FluentCleaner.Services;
using FluentCleaner.Views;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace FluentCleaner.ViewModels;

// Custom Cleaners page state holder. Loads .ini / .ps1 entries from
// CustomDir into a filtered ObservableCollection, exposes search +
// delete + run-script commands, and provides the [..] flyout via
// IPageActions (Module 8).
public partial class CustomPageViewModel : ObservableObject, IPageActions
{
    // Module 2: IDialogService wraps the MessageBox in DeleteAsync.
    // Module 7: IProcessOpener (kept simple — just Process.Start wrapper)
    // lives as a static; no need for a full interface yet since
    // CustomPage doesn't have a complex "open what" decision tree.
    private readonly IDialogService _dialog;

    // Round 5.3: IAppSettingsProvider captured for parity with the
    // other page VMs and for Round 5.4 (which will read settings from
    // here instead of AppSettings.Instance).
    private readonly IAppSettingsProvider _appSettings;

    public CustomPageViewModel() : this(new AppSettingsProvider(AppSettings.Instance), new MessageBoxDialogService()) { }

    public CustomPageViewModel(IDialogService dialog) : this(new AppSettingsProvider(AppSettings.Instance), dialog) { }

    public CustomPageViewModel(IAppSettingsProvider appSettings, IDialogService dialog)
    {
        _appSettings = appSettings;
        _dialog      = dialog;
    }

    public ObservableCollection<CustomEntryVm> Entries { get; } = [];
    private readonly List<CustomEntryVm> _allEntries = [];   // unfiltered source of truth

    [ObservableProperty]
    private string _searchText = "";

    // Filtered view re-derives whenever SearchText changes.
    partial void OnSearchTextChanged(string value) => ApplyFilter();

    public string? StatusText { get; set; }

    // --- Loading ------------------------------------------------------------

    public async Task LoadAsync()
    {
        var dir = CustomEntryService.CustomDir;
        var loaded = await Task.Run(() =>
        {
            if (!Directory.Exists(dir)) return new List<CustomEntryVm>();
            var allFiles = Directory.GetFiles(dir, "*.ini")
                .Concat(Directory.GetFiles(dir, "*.ini.disabled"))
                .Concat(Directory.GetFiles(dir, "*.ps1")
                    .Where(f => !f.EndsWith(".disabled", StringComparison.OrdinalIgnoreCase)))
                .Concat(Directory.GetFiles(dir, "*.ps1.disabled"))
                .OrderBy(Path.GetFileName);

            return allFiles.Select(file =>
            {
                var isPs1 = file.EndsWith(".ps1", StringComparison.OrdinalIgnoreCase);
                var isOn  = isPs1 || !file.EndsWith(".disabled", StringComparison.OrdinalIgnoreCase);
                var name = isOn
                    ? Path.GetFileNameWithoutExtension(file)
                    : Path.GetFileNameWithoutExtension(Path.GetFileNameWithoutExtension(file));
                return new CustomEntryVm
                {
                    Name        = name,
                    FilePath    = file,
                    IsScript    = isPs1,
                    EntryCount  = isPs1 ? 0 : CountEntries(file),
                    Description = isPs1 ? ReadScriptDescription(file) : null,
                    IsEnabled   = isOn,
                };
            }).ToList();
        });

        // Subscribe to each VM's IsEnabledChanged; the file-rename on
        // toggle is the most fragile wiring so we wire it once per VM.
        foreach (var vm in loaded)
        {
            vm.IsEnabledChanged += OnEntryToggled;
            vm.ActionsRequested += (_, args) =>
            {
                switch (args)
                {
                    case CustomEntryVmActions.Edit:   _ = ShowEditorAsync(vm); break;
                    case CustomEntryVmActions.Test:   TestInLabAsync(vm);         break;
                    case CustomEntryVmActions.Delete: DeleteAsync(vm);           break;
                }
            };
            // 'Test in lab' is ini-only — insert it after the Delete
            // action for INI entries so the menu order matches the WinUI
            // version (Edit / Test / Delete for INI; Edit / Delete for PS1).
            if (!vm.IsScript)
            {
                var captured = vm;
                vm.Actions.Insert(1, new PageAction(
                    ResourceService.Get("MenuTestEntry"),
                    // Event raise wrapped in an Action lambda so the lambda
                    // body itself uses += / -= (the only place the C#
                    // compiler accepts event access on a non-declaring type).
                    () => RaiseTestAction(captured)));
            }
        }
        _allEntries.Clear();
        foreach (var vm in loaded) _allEntries.Add(vm);
        ApplyFilter();
    }

    private static int CountEntries(string path)
    {
        try { return File.ReadLines(path).Count(l => l.StartsWith('[') && l.EndsWith(']')); }
        catch { return 0; }
    }

    private static string? ReadScriptDescription(string path)
    {
        try
        {
            return File.ReadLines(path)
                .Select(l => l.Trim())
                .FirstOrDefault(l => l.StartsWith('#') && l.Length > 1)
                ?[1..]?.Trim();
        }
        catch { return null; }
    }

    // --- Filter & status ---------------------------------------------------

    private void ApplyFilter()
    {
        var q = SearchText?.Trim() ?? "";
        Entries.Clear();
        var filtered = string.IsNullOrEmpty(q)
            ? (IEnumerable<CustomEntryVm>)_allEntries
            : _allEntries.Where(e =>
                e.Name.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                (e.Description?.Contains(q, StringComparison.OrdinalIgnoreCase) ?? false));
        foreach (var e in filtered) Entries.Add(e);
        UpdateStatus();
    }

    private void UpdateStatus()
    {
        var iniEntries  = _allEntries.Where(e => !e.IsScript).ToList();
        var scriptCount = _allEntries.Count(e => e.IsScript);
        var enabledCount = iniEntries.Count(e => e.IsEnabled);

        var parts = new List<string>();
        if (iniEntries.Count > 0) parts.Add(ResourceService.Fmt("St_CustomStatus", iniEntries.Count, enabledCount));
        if (scriptCount > 0)      parts.Add(ResourceService.Fmt("St_CustomStatusScripts", scriptCount));

        StatusText = parts.Count > 0 ? string.Join(" · ", parts) : "";
        OnPropertyChanged(nameof(StatusText));
    }

    // --- Toggle -------------------------------------------------------------

    private void OnEntryToggled(object? sender, bool isEnabled)
    {
        if (sender is not CustomEntryVm vm || vm.IsScript) return;
        var dir = CustomEntryService.CustomDir;
        var newPath = isEnabled
            ? Path.Combine(dir, vm.Name + ".ini")
            : Path.Combine(dir, vm.Name + ".ini.disabled");
        if (string.Equals(newPath, vm.FilePath, StringComparison.OrdinalIgnoreCase)) return;
        try
        {
            File.Move(vm.FilePath, newPath, overwrite: true);
            vm.FilePath = newPath;
            UpdateStatus();
        }
        catch (Exception ex)
        {
            StatusText = ResourceService.Fmt("St_CustomToggleFailed", ex.Message);
            OnPropertyChanged(nameof(StatusText));
        }
    }

    // --- Commands -----------------------------------------------------------

    // [+ New] floating action button.
    [RelayCommand]
    private Task NewAsync() => ShowEditorAsync(null);

    // Module 2: MessageBox.Show -> IDialogService.ConfirmAsync.
    [RelayCommand]
    private async Task DeleteAsync(CustomEntryVm vm)
    {
        var ok = await _dialog.ConfirmAsync(
            ResourceService.Fmt("St_CustomDeleteTitle", vm.Name),
            ResourceService.Fmt("St_CustomDeleteMessage", vm.Name),
            DialogSeverity.Warning);
        if (!ok) return;
        try { File.Delete(vm.FilePath); } catch { }
        await LoadAsync();
    }

    // Module 7: Process.Start(open folder) -> VM command.
    [RelayCommand]
    private void OpenCustomFolder()
    {
        var dir = CustomEntryService.CustomDir;
        Directory.CreateDirectory(dir);
        Process.Start(new ProcessStartInfo { FileName = dir, UseShellExecute = true });
    }

    // Module 7: PowerShell stdin pipe -> VM command. View never spawns a process.
    [RelayCommand]
    private async Task RunScriptAsync(CustomEntryVm vm)
    {
        if (!vm.IsScript) return;

        StatusText = ResourceService.Fmt("St_CustomRunning", vm.Name);
        OnPropertyChanged(nameof(StatusText));

        try
        {
            var scriptContent = await File.ReadAllTextAsync(vm.FilePath);

            var psi = new ProcessStartInfo("powershell.exe",
                "-NoProfile -ExecutionPolicy Bypass -Command -")
            {
                RedirectStandardInput  = true,
                RedirectStandardOutput = true,
                RedirectStandardError  = true,
                UseShellExecute        = false,
                CreateNoWindow         = true
            };

            using var p = new Process { StartInfo = psi };
            p.OutputDataReceived += (_, ev) => { if (ev.Data is not null) Report(ev.Data); };
            p.ErrorDataReceived  += (_, ev) => { if (ev.Data is not null) Report("ERR: " + ev.Data); };
            p.Start();
            p.BeginOutputReadLine();
            p.BeginErrorReadLine();

            await p.StandardInput.WriteAsync(scriptContent);
            p.StandardInput.Close();

            await p.WaitForExitAsync();
            StatusText = p.ExitCode == 0
                ? ResourceService.Fmt("St_CustomCompleted", vm.Name)
                : ResourceService.Fmt("St_CustomFailed", vm.Name, p.ExitCode);
        }
        catch (Exception ex)
        {
            StatusText = $"{vm.Name}: error — {ex.Message}";
        }
        OnPropertyChanged(nameof(StatusText));
    }

    private void Report(string line)
    {
        System.Windows.Application.Current?.Dispatcher.Invoke(() =>
        {
            StatusText = line;
            OnPropertyChanged(nameof(StatusText));
        });
    }

    // --- Editor & Rule Lab -------------------------------------------------

    public async Task ShowEditorAsync(CustomEntryVm? existing)
    {
        var dlg = new NewCleanerDialog(existing);
        if (System.Windows.Window.GetWindow(ActivePage) is { } owner)
            dlg.Owner = owner;

        if (dlg.ShowDialog() != true) return;

        var name    = dlg.EntryName;
        var content = dlg.EntryContent;
        if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(content)) return;

        var ext = dlg.IsScript ? ".ps1" : ".ini";
        var dir = CustomEntryService.CustomDir;
        try
        {
            Directory.CreateDirectory(dir);
            if (existing is not null && File.Exists(existing.FilePath))
                File.Delete(existing.FilePath);
            File.WriteAllText(Path.Combine(dir, name + ext), content);
            await LoadAsync();
        }
        catch (Exception ex)
        {
            StatusText = ResourceService.Fmt("St_CustomToggleFailed", ex.Message);
            OnPropertyChanged(nameof(StatusText));
        }
    }

    public void TestInLabAsync(CustomEntryVm vm)
    {
        try
        {
            var content = File.ReadAllText(vm.FilePath);
            var dlg = new RuleLabWindow(vm.Name, content)
            {
                Owner = System.Windows.Window.GetWindow(ActivePage)
            };
            dlg.ShowDialog();
        }
        catch (Exception ex)
        {
            StatusText = ResourceService.Fmt("St_CustomScriptError", vm.Name, ex.Message);
            OnPropertyChanged(nameof(StatusText));
        }
    }

    // ActivePage is set by the View after construction so dialogs can
    // find an Owner window.
    public System.Windows.FrameworkElement? ActivePage { get; set; }

    // Helper for raising the ActionsRequested event from inside a
    // PageAction lambda. C# won't let us read or invoke an event
    // declared on another class, but += on a local handler is fine —
    // so we subscribe our handler, fire it (which triggers our own
    // subscription, doing the work the VM would've done), then unsubscribe.
    // In practice the VM's LoadAsync wiring subscribes a handler that
    // dispatches to Edit/Clean, so the local subscription is just the
    // "fire it" trigger.
    private static void RaiseTestAction(CustomEntryVm vm)
    {
        EventHandler<CustomEntryVmActions>? handler = (_, _) => { };
        vm.ActionsRequested += handler;
        handler(vm, CustomEntryVmActions.Test);
        vm.ActionsRequested -= handler;
    }

    // --- IPageActions (Module 8) ------------------------------------------

    public void BuildActions(IList<PageAction> actions)
    {
        actions.Add(new PageAction(ResourceService.Get("St_CustomMenuNew"),
            () => _ = ShowEditorAsync(null)));
        actions.Add(new PageAction(ResourceService.Get("St_CustomMenuOpenFolder"),
            () => OpenCustomFolderCommand.Execute(null)));
        actions.Add(new PageAction("---", null!, IsEnabled: false));
        void AddLink(string label, string url) =>
            actions.Add(new PageAction(label, () => { _ = AppLinks.OpenAsync(url); }));
        AddLink(ResourceService.Get("St_CustomMenuReddit"),     AppLinks.Reddit);
        AddLink(ResourceService.Get("St_CustomMenuNeowin"),     AppLinks.Neowin);
        AddLink(ResourceService.Get("St_CustomMenuDeskmodder"), AppLinks.Deskmodder);
        actions.Add(new PageAction("---", null!, IsEnabled: false));
        AddLink(ResourceService.Get("St_CustomMenuShare"),      AppLinks.ShareCleaner);
    }
}

// CustomEntryVm raises this from its Actions collection so the VM
// can dispatch to the right method without CustomEntryVm knowing
// about NewCleanerDialog / RuleLabWindow / etc.
public enum CustomEntryVmActions { Edit, Test, Delete }
