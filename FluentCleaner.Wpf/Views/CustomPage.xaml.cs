using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using FluentCleaner.Services;
using FluentCleaner.ViewModels;

namespace FluentCleaner.Views;

public partial class CustomPage : UserControl, IPageActions, ISearchablePage
{
    private static string CustomDir => CustomEntryService.CustomDir;

    private readonly ObservableCollection<CustomEntryVm> _entries = [];
    private readonly List<CustomEntryVm> _allEntries = [];
    private string _search = "";

    public CustomPage()
    {
        InitializeComponent();
        listCustom.ItemsSource = _entries;
        _ = LoadEntriesAsync();
    }

    // --- Loading -----------------------------------------------------------

    private async Task LoadEntriesAsync()
    {
        _allEntries.Clear();

        var loaded = await Task.Run(() =>
        {
            if (!Directory.Exists(CustomDir)) return new List<CustomEntryVm>();

            var allFiles = Directory.GetFiles(CustomDir, "*.ini")
                .Concat(Directory.GetFiles(CustomDir, "*.ini.disabled"))
                .Concat(Directory.GetFiles(CustomDir, "*.ps1")
                    .Where(f => !f.EndsWith(".disabled", StringComparison.OrdinalIgnoreCase)))
                .OrderBy(Path.GetFileName);

            var list = new List<CustomEntryVm>();
            foreach (var file in allFiles)
            {
                var isPs1 = file.EndsWith(".ps1", StringComparison.OrdinalIgnoreCase);
                var isOn  = isPs1 || !file.EndsWith(".disabled", StringComparison.OrdinalIgnoreCase);

                var name = isOn
                    ? Path.GetFileNameWithoutExtension(file)
                    : Path.GetFileNameWithoutExtension(Path.GetFileNameWithoutExtension(file));

                list.Add(new CustomEntryVm
                {
                    Name        = name,
                    FilePath    = file,
                    IsScript    = isPs1,
                    EntryCount  = isPs1 ? 0 : CountEntries(file),
                    Description = isPs1 ? ReadScriptDescription(file) : null,
                    IsEnabled   = isOn
                });
            }
            return list;
        });

        foreach (var vm in loaded)
        {
            vm.IsEnabledChanged += OnEntryToggled;
            _allEntries.Add(vm);
        }

        ApplyFilter();
    }

    private void LoadEntries() => _ = LoadEntriesAsync();

    // --- ISearchablePage --------------------------------------------------

    public void OnSearch(string text)
    {
        _search = text ?? "";
        ApplyFilter();
    }

    private void ApplyFilter()
    {
        var q = _search.Trim();
        _entries.Clear();

        var filtered = string.IsNullOrEmpty(q)
            ? _allEntries
            : _allEntries.Where(e =>
                e.Name.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                (e.Description?.Contains(q, StringComparison.OrdinalIgnoreCase) ?? false));

        foreach (var e in filtered) _entries.Add(e);
        UpdateUi();
    }

    private void UpdateUi()
    {
        var any = _entries.Count > 0;
        panelEmpty.Visibility = any ? Visibility.Collapsed : Visibility.Visible;
        panelList.Visibility  = any ? Visibility.Visible   : Visibility.Collapsed;

        var iniEntries = _entries.Where(e => !e.IsScript).ToList();
        var scriptCount = _entries.Count(e => e.IsScript);
        var enabledCount = iniEntries.Count(e => e.IsEnabled);

        var parts = new List<string>();
        if (iniEntries.Count > 0) parts.Add(ResourceService.Fmt("St_CustomStatus", iniEntries.Count, enabledCount));
        if (scriptCount > 0)      parts.Add(ResourceService.Fmt("St_CustomStatusScripts", scriptCount));

        lblStatus.Text = parts.Count > 0 ? string.Join(" · ", parts) : "";
    }

    // --- IPageActions -----------------------------------------------------

    public void BuildActions(IList<PageAction> actions)
    {
        actions.Add(new PageAction(ResourceService.Get("St_CustomMenuNew"), () => BtnNew_Click(this, new RoutedEventArgs())));
        actions.Add(new PageAction(ResourceService.Get("St_CustomMenuOpenFolder"), () =>
        {
            Directory.CreateDirectory(CustomDir);
            Process.Start(new ProcessStartInfo { FileName = CustomDir, UseShellExecute = true });
        }));
        // AppLinks.OpenAsync returns a Task we don't need to await here —
        // the lambda is Action-typed, so explicitly discard to silence CS4014
        actions.Add(new PageAction(ResourceService.Get("St_CustomMenuReddit"),    () => { _ = AppLinks.OpenAsync(AppLinks.Reddit); }));
        actions.Add(new PageAction(ResourceService.Get("St_CustomMenuNeowin"),    () => { _ = AppLinks.OpenAsync(AppLinks.Neowin); }));
        actions.Add(new PageAction(ResourceService.Get("St_CustomMenuDeskmodder"),() => { _ = AppLinks.OpenAsync(AppLinks.Deskmodder); }));
        actions.Add(new PageAction(ResourceService.Get("St_CustomMenuShare"),     () => { _ = AppLinks.OpenAsync(AppLinks.ShareCleaner); }));
    }

    // --- Helpers ----------------------------------------------------------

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

    // --- Toggle -----------------------------------------------------------

    private void OnEntryToggled(object? sender, bool isEnabled)
    {
        if (sender is not CustomEntryVm vm || vm.IsScript) return;

        var newPath = isEnabled
            ? Path.Combine(CustomDir, vm.Name + ".ini")
            : Path.Combine(CustomDir, vm.Name + ".ini.disabled");

        if (string.Equals(newPath, vm.FilePath, StringComparison.OrdinalIgnoreCase))
            return;

        try
        {
            File.Move(vm.FilePath, newPath, overwrite: true);
            vm.FilePath = newPath;
            UpdateUi();
        }
        catch (Exception ex)
        {
            lblStatus.Text = ResourceService.Fmt("St_CustomToggleFailed", ex.Message);
        }
    }

    // --- Card actions -----------------------------------------------------

    private void More_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: CustomEntryVm vm } btn) return;

        var menu = new ContextMenu();
        var editItem = new MenuItem { Header = ResourceService.Get("MenuEditEntry") };
        editItem.Click += (_, _) => ShowEditorAsync(vm);
        menu.Items.Add(editItem);

        if (!vm.IsScript)
        {
            // ini only — scripts can't be dry-run in RuleLab
            var testItem = new MenuItem { Header = ResourceService.Get("MenuTestEntry") };
            testItem.Click += (_, _) => TestInLabAsync(vm);
            menu.Items.Add(testItem);
        }

        menu.Items.Add(new Separator());

        var deleteItem = new MenuItem { Header = ResourceService.Get("MenuDeleteEntry") };
        deleteItem.Click += (_, _) => DeleteAsync(vm);
        menu.Items.Add(deleteItem);

        btn.ContextMenu = menu;
        menu.IsOpen = true;
    }

    private void BtnNew_Click(object sender, RoutedEventArgs e) => ShowEditorAsync(null);

    private void DeleteAsync(CustomEntryVm vm)
    {
        var result = MessageBox.Show(
            ResourceService.Fmt("St_CustomDeleteMessage", vm.Name),
            ResourceService.Fmt("St_CustomDeleteTitle", vm.Name),
            MessageBoxButton.YesNo,
            MessageBoxImage.Question);
        if (result != MessageBoxResult.Yes) return;

        try { File.Delete(vm.FilePath); } catch { }
        LoadEntries();
    }

    private async void TestInLabAsync(CustomEntryVm vm)
    {
        // TODO Phase 4b: open RuleLabWindow with the ini content.
        // Currently the RuleLabWindow is itself a WinUI Window; a WPF
        // equivalent is queued for the next pass.
        try
        {
            var content = await File.ReadAllTextAsync(vm.FilePath);
            System.Windows.MessageBox.Show(
                content.Length > 2000 ? content[..2000] + "…" : content,
                vm.Name,
                MessageBoxButton.OK,
                MessageBoxImage.Information);
        }
        catch (Exception ex)
        {
            lblStatus.Text = ResourceService.Fmt("St_CustomScriptError", vm.Name, ex.Message);
        }
    }

    private async void RunScript_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: CustomEntryVm vm } || !vm.IsScript) return;

        lblStatus.Text = ResourceService.Fmt("St_CustomRunning", vm.Name);
        int exitCode = -1;

        try
        {
            var scriptContent = await File.ReadAllTextAsync(vm.FilePath);

            var psi = new ProcessStartInfo(
                "powershell.exe",
                "-NoProfile -ExecutionPolicy Bypass -Command -")
            {
                RedirectStandardInput  = true,
                RedirectStandardOutput = true,
                RedirectStandardError  = true,
                UseShellExecute        = false,
                CreateNoWindow         = true
            };

            using var p = new Process { StartInfo = psi };
            p.OutputDataReceived += (_, ev) => { if (ev.Data is not null) Dispatcher.Invoke(() => lblStatus.Text = ev.Data); };
            p.ErrorDataReceived  += (_, ev) => { if (ev.Data is not null) Dispatcher.Invoke(() => lblStatus.Text = "ERR: " + ev.Data); };
            p.Start();
            p.BeginOutputReadLine();
            p.BeginErrorReadLine();

            await p.StandardInput.WriteAsync(scriptContent);
            p.StandardInput.Close();

            await p.WaitForExitAsync();
            exitCode = p.ExitCode;
        }
        catch (Exception ex)
        {
            lblStatus.Text = $"{vm.Name}: error — {ex.Message}";
            return;
        }

        lblStatus.Text = exitCode == 0
            ? ResourceService.Fmt("St_CustomCompleted", vm.Name)
            : ResourceService.Fmt("St_CustomFailed", vm.Name, exitCode);
    }

    private void ShowEditorAsync(CustomEntryVm? existing)
    {
        var dialog = new NewCleanerDialog(existing)
        {
            Owner = Window.GetWindow(this)   // parent so ShowInTaskbar=False + CenterOwner works
        };

        if (dialog.ShowDialog() != true) return;

        var name    = dialog.EntryName;
        var content = dialog.EntryContent;
        if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(content)) return;

        var ext = dialog.IsScript ? ".ps1" : ".ini";

        try
        {
            Directory.CreateDirectory(CustomDir);
            if (existing is not null && File.Exists(existing.FilePath))
                File.Delete(existing.FilePath);
            File.WriteAllText(Path.Combine(CustomDir, name + ext), content);
            LoadEntries();
        }
        catch (Exception ex)
        {
            lblStatus.Text = ResourceService.Fmt("St_CustomToggleFailed", ex.Message);
        }
    }
}
