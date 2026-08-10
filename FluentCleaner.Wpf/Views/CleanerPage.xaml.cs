using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using CommunityToolkit.Mvvm.Input;
using FluentCleaner.Services;
using FluentCleaner.ViewModels;

namespace FluentCleaner.Views;

public partial class CleanerPage : UserControl, ISearchablePage, IPageActions
{
    public CleanerPageViewModel ViewModel { get; } = new();

    private bool _loaded;

    public CleanerPage()
    {
        InitializeComponent();
        DataContext = ViewModel;

        Loaded += async (_, _) =>
        {
            if (_loaded) return;
            _loaded = true;

            AppSettings.Reload();
            var paths = AppSettings.Instance.ResolveDatabasePaths().ToList();
            if (paths.Count == 0) paths.Add(Path.Combine(AppContext.BaseDirectory, "Winapp2.ini"));
            await ViewModel.LoadWinapp2Async(paths);
        };
    }

    // ISearchablePage - wire to the VM's SearchText property
    public void OnSearch(string text) => ViewModel.SearchText = text;

    // IPageActions - drives the MainWindow's [...] flyout
    public void BuildActions(IList<PageAction> actions)
    {
        void Add(string label, IRelayCommand command)
        {
            actions.Add(new PageAction(label, () => command.Execute(null)));
        }

        Add(ResourceService.Get("St_MenuSelectAll"),     ViewModel.SelectAllCommand);
        Add(ResourceService.Get("St_MenuSelectNone"),    ViewModel.SelectNoneCommand);
        Add(ResourceService.Get("St_MenuSelectDefaults"),ViewModel.SelectDefaultsCommand);
        actions.Add(new PageAction("---", null!, IsEnabled: false));
        Add(ResourceService.Get("St_MenuExpandAll"),     ViewModel.ExpandAllCommand);
        Add(ResourceService.Get("St_MenuCollapseAll"),   ViewModel.CollapseAllCommand);
        actions.Add(new PageAction("---", null!, IsEnabled: false));
        Add(ResourceService.Get("St_MenuSortDesc"),      ViewModel.SortResultsDescCommand);
        Add(ResourceService.Get("St_MenuSortAsc"),       ViewModel.SortResultsAscCommand);
        actions.Add(new PageAction("---", null!, IsEnabled: false));
        Add(ResourceService.Get("St_MenuRefresh"),       ViewModel.RefreshCommand);
    }

    // Click on a results list row -> open the detail view
    private void ResultsList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (ResultsList.SelectedItem is ScanResultLine line && line.Result is not null)
            ViewModel.SelectedResultLine = line;
    }

    // Double-click on a path row in the detail list - open in Explorer
    private void DetailList_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (DetailList.SelectedItem is not DetailLine { IsHeader: false } line) return;
        var path = line.Text;
        if (string.IsNullOrWhiteSpace(path) || path.StartsWith("HK", StringComparison.OrdinalIgnoreCase)) return;

        Process.Start("explorer.exe", $"/select,\"{path}\"");
    }

    // Right-click "Exclude file" - protects just this one file (FILE|dir|name)
    private void ExcludeFile_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not MenuItem { Tag: string path } || string.IsNullOrWhiteSpace(path)) return;
        if (path.StartsWith("HK", StringComparison.OrdinalIgnoreCase)) return;

        var dir = Path.GetDirectoryName(path);
        var file = Path.GetFileName(path);
        if (string.IsNullOrEmpty(dir) || string.IsNullOrEmpty(file)) return;

        AddGlobalExclusion($"FILE|{dir}|{file}", ResourceService.Fmt("St_ExcludedFile", file));
    }

    // Right-click "Exclude folder" - protects the entire parent folder tree (PATH|dir)
    private void ExcludeFolder_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not MenuItem { Tag: string path } || string.IsNullOrWhiteSpace(path)) return;
        if (path.StartsWith("HK", StringComparison.OrdinalIgnoreCase)) return;

        var dir = Path.GetDirectoryName(path);
        if (string.IsNullOrEmpty(dir)) return;

        AddGlobalExclusion($"PATH|{dir}", ResourceService.Fmt("St_ExcludedFolder", dir));
    }

    private void AddGlobalExclusion(string rule, string status)
    {
        var settings = AppSettings.Instance;
        if (settings.GlobalExclusions.Contains(rule, StringComparer.OrdinalIgnoreCase)) return;

        settings.GlobalExclusions.Add(rule);
        settings.GlobalExclusionsEnabled = true;
        settings.Save();
        ViewModel.StatusText = status;
    }

    // Per-entry actions. Tag={Binding} on the menu Button passes the VM directly.
    private async void EntryAnalyze_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: CleanerEntryViewModel vm })
            await ViewModel.AnalyzeSingleEntryAsync(vm);
    }

    private async void EntryClean_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: CleanerEntryViewModel vm }) return;

        if (!await CheckRunningBrowsersAsync([vm])) return;
        if (!await ConfirmWarningsAsync(ViewModel.GetWarningsForEntry(vm))) return;

        await ViewModel.CleanSingleEntryAsync(vm);
    }

    // AI explanation dialog - show immediately, then stream the answer in
    private async void EntryExplain_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: CleanerEntryViewModel vm }) return;

        var textBlock = new TextBlock
        {
            Text = ResourceService.Get("DlgExplainThinking"),
            TextWrapping = TextWrapping.Wrap,
            MaxWidth = 400,
        };

        var dialog = new Window
        {
            Title = vm.Name,
            Width = 480,
            Height = 320,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            ShowInTaskbar = false,
            Content = new ScrollViewer
            {
                Margin = new Thickness(14),
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                Content = textBlock,
            },
        };

        // Show immediately (ShowDialog blocks until the user closes the
        // window in WPF), then fill the answer in. We use the Task-based
        // overload via Dispatcher so the dialog stays responsive while the
        // AI streams the response.
        var showTask = System.Threading.Tasks.Task.Run(() =>
            System.Windows.Application.Current.Dispatcher.Invoke(() => dialog.ShowDialog()));
        try
        {
            textBlock.Text = await AiExplainer.ExplainAsync(vm.Entry);
        }
        finally { /* dialog closes via the showTask await */ }
        await showTask;
    }

    // Show source - open in Rule Lab
    private void EntrySource_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: CleanerEntryViewModel vm }) return;
        var lab = new RuleLabWindow(vm.Entry.Name, vm.Entry.RawText)
        {
            Owner = Window.GetWindow(this),
        };
        lab.ShowDialog();
    }

    // Category-level actions
    private async void CatAnalyze_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: CleanerCategoryViewModel vm })
            await ViewModel.AnalyzeCategoryAsync(vm);
    }

    private async void CatClean_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: CleanerCategoryViewModel vm }) return;

        var selected = vm.Entries.Where(x => x.IsSelected).ToList();
        if (!await CheckRunningBrowsersAsync(selected)) return;
        if (!await ConfirmWarningsAsync(ViewModel.GetWarningsForCategory(vm))) return;

        await ViewModel.CleanCategoryAsync(vm);
    }

    // Hover effect: show/hide the [...] button.
    // Replaces WinUI's PointerEntered/Exited; same logic, WPF event types.
    private void CatHeader_MouseEnter(object sender, MouseEventArgs e) => SetMenuButtonOpacity(sender, 1);
    private void CatHeader_MouseLeave(object sender, MouseEventArgs e) => SetMenuButtonOpacity(sender, 0);
    private void EntryRow_MouseEnter(object sender, MouseEventArgs e) => SetMenuButtonOpacity(sender, 1);
    private void EntryRow_MouseLeave(object sender, MouseEventArgs e) => SetMenuButtonOpacity(sender, 0);

    private static void SetMenuButtonOpacity(object sender, double opacity)
    {
        if (sender is System.Windows.Controls.Grid g)
            foreach (var btn in g.Children.OfType<Button>())
                btn.Opacity = opacity;
    }

    // Pop the [...] menu - same UX as WinUI's MenuFlyout, built in code so
    // each card gets its own MenuItem with the right Tag (the VM).
    private void CatActions_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: CleanerCategoryViewModel cat } btn) return;
        var menu = BuildMenu(
            (ResourceService.Get("MenuSelectAll"),      new RelayCommand(() => cat.SelectAllCommand.Execute(null))),
            (ResourceService.Get("MenuSelectNone"),     new RelayCommand(() => cat.SelectNoneCommand.Execute(null))),
            (ResourceService.Get("MenuSelectDefaults"), new RelayCommand(() => cat.SelectDefaultsCommand.Execute(null))),
            ("", null!), // separator
            (ResourceService.Get("MenuAnalyzeCategory"),new RelayCommand(() => CatAnalyze_Click(sender, e!))),
            (ResourceService.Get("MenuCleanCategory"),  new RelayCommand(() => CatClean_Click(sender, e!))));
        btn.ContextMenu = menu;
        menu.IsOpen = true;
    }

    private void EntryActions_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: CleanerEntryViewModel entry } btn) return;
        var menu = BuildMenu(
            (ResourceService.Get("MenuAnalyzeEntry"), new RelayCommand(() => EntryAnalyze_Click(sender, e!))),
            (ResourceService.Get("MenuCleanEntry"),   new RelayCommand(() => EntryClean_Click(sender, e!))),
            (ResourceService.Get("MenuExplainEntry"), new RelayCommand(() => EntryExplain_Click(sender, e!))),
            (ResourceService.Get("MenuShowSource"),   new RelayCommand(() => EntrySource_Click(sender, e!))));
        btn.ContextMenu = menu;
        menu.IsOpen = true;
    }

    // Build a context menu from (label, RelayCommand) tuples. A null command
    // inserts a separator.
    private static ContextMenu BuildMenu(params (string Label, RelayCommand Command)[] items)
    {
        var menu = new ContextMenu();
        foreach (var (label, cmd) in items)
        {
            if (cmd is null) { menu.Items.Add(new Separator()); continue; }
            var item = new MenuItem { Header = label };
            item.Click += (_, _) => cmd.Execute(null);
            menu.Items.Add(item);
        }
        return menu;
    }

    // Run Cleaner button - uses Click (not Command) because of the warning flows.
    // IAsyncRelayCommand.ExecuteAsync must be awaited explicitly in WPF; CT.Mvvm's
    // Command binding would otherwise fire-and-forget it.
    private async void RunCleaner_Click(object sender, RoutedEventArgs e)
    {
        if (!ViewModel.RunCleanerCommand.CanExecute(null)) return;
        if (!await CheckRunningBrowsersAsync()) return;
        if (!await ConfirmWarningsAsync(ViewModel.GetWarningsForSelectedEntries())) return;

        if (ViewModel.RunCleanerCommand is IAsyncRelayCommand asyncCmd)
            await asyncCmd.ExecuteAsync(null);
    }

    // ----- Confirmation dialogs (WPF has no ContentDialog; use MessageBox) -----

    private static readonly (string Process, string DisplayName, int[] LangSecRefs)[] KnownBrowsers =
    [
        ("chrome",  "Google Chrome",    [3029]),
        ("firefox", "Mozilla Firefox",  [3026]),
        ("msedge",  "Microsoft Edge",   [3006]),
        ("opera",   "Opera",            [3027, 3035]),
        ("brave",   "Brave",            [3034]),
        ("vivaldi", "Vivaldi",          [3033]),
    ];

    private Task<bool> CheckRunningBrowsersAsync(IEnumerable<CleanerEntryViewModel>? selectedEntries = null)
    {
        var selectedCodes = (selectedEntries ?? ViewModel.Categories.SelectMany(c => c.Entries).Where(x => x.IsSelected))
            .Select(x => x.Entry.LangSecRef ?? -1)
            .ToHashSet();

        var running = KnownBrowsers
            .Where(b => b.LangSecRefs.Any(selectedCodes.Contains))
            .Where(b => Process.GetProcessesByName(b.Process).Length > 0)
            .Select(b => b.DisplayName)
            .ToList();

        if (running.Count == 0) return Task.FromResult(true);

        var result = MessageBox.Show(
            ResourceService.Fmt("DlgBrowsersMessage", string.Join(", ", running)),
            ResourceService.Get("DlgBrowsersTitle"),
            MessageBoxButton.YesNo,
            MessageBoxImage.Warning,
            MessageBoxResult.No);

        return Task.FromResult(result == MessageBoxResult.Yes);
    }

    private Task<bool> ConfirmWarningsAsync(IReadOnlyList<string> warnings)
    {
        if (warnings.Count == 0) return Task.FromResult(true);

        var text = ResourceService.Get("DlgWarningMessage")
            + $"{Environment.NewLine}{Environment.NewLine}"
            + string.Join($"{Environment.NewLine}{Environment.NewLine}", warnings);

        var result = MessageBox.Show(
            text,
            ResourceService.Get("DlgWarningTitle"),
            MessageBoxButton.YesNo,
            MessageBoxImage.Warning,
            MessageBoxResult.No);

        return Task.FromResult(result == MessageBoxResult.Yes);
    }
}
