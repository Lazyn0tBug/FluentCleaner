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

    // Module 1: process-name lookup moves out of the View.
    private readonly IBrowserDetectionService _browserDetection = new BrowserDetectionService();
    // Module 2: MessageBox wrapping. The View no longer references
    // System.Windows.MessageBox directly (the AI-explanation Window
    // dialog stays inline — it's a streaming dialog, not a confirmation).
    private readonly IDialogService _dialog = new MessageBoxDialogService();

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

            // Module 5: subscribe to each category/entry's events so the
            // dropdown menu items raise them and we dispatch to the page
            // VM's AnalyzeCategoryAsync / CleanCategoryAsync / etc.
            foreach (var cat in ViewModel.Categories)
            {
                cat.AnalyzeCategoryRequested += vm => _ = ViewModel.AnalyzeCategoryAsync(vm);
                cat.CleanCategoryRequested    += async vm =>
                {
                    var selected = vm.Entries.Where(e => e.IsSelected).ToList();
                    if (!await CheckRunningBrowsersAsync(selected)) return;
                    if (!await ConfirmWarningsAsync(ViewModel.GetWarningsForCategory(vm))) return;
                    await ViewModel.CleanCategoryAsync(vm);
                };
                foreach (var entry in cat.Entries)
                {
                    entry.AnalyzeEntryRequested += vm => _ = ViewModel.AnalyzeSingleEntryAsync(vm);
                    entry.CleanEntryRequested    += async vm =>
                    {
                        if (!await CheckRunningBrowsersAsync([vm])) return;
                        if (!await ConfirmWarningsAsync(ViewModel.GetWarningsForEntry(vm))) return;
                        await ViewModel.CleanSingleEntryAsync(vm);
                    };
                    entry.ExplainEntryRequested += vm => ExplainEntry(vm);
                    entry.ShowSourceRequested   += vm => ShowEntrySource(vm);
                }
            }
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

    // Module 7: double-click on a detail-list path row now goes through
    // the VM's OpenInExplorerCommand. The handler just hands the row's
    // text to the command — no business logic in the View.
    private void DetailList_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (DetailList.SelectedItem is DetailLine { IsHeader: false } line)
            ViewModel.OpenInExplorerCommand.Execute(line.Text);
    }

    // Right-click "Exclude file" / "Exclude folder" moved to VM
    // (Module 3: AddFileExclusionCommand / AddFolderExclusionCommand).
    // The ContextMenu in CleanerPage.xaml now binds Command directly.

    // Module 5: per-entry and per-category click handlers are gone. The
    // dropdown menu is driven by the VM's Actions collection (XAML
    // ContextMenu ItemsSource={Binding Actions}); clicking a MenuItem
    // runs its PageAction.OnClick lambda, which either invokes a local
    // [RelayCommand] (SelectAll, etc.) or raises an event that the
    // Loaded handler subscribes to (AnalyzeCategoryRequested -> page
    // VM's AnalyzeCategoryAsync, etc.).

    private void ExplainEntry(CleanerEntryViewModel vm)
    {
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
        // overload via Dispatcher so the dialog stays responsive while
        // the AI streams the response.
        var showTask = System.Threading.Tasks.Task.Run(() =>
            System.Windows.Application.Current.Dispatcher.Invoke(() => dialog.ShowDialog()));
        _ = ShowExplainAsync(vm, textBlock, showTask);
    }

    private async Task ShowExplainAsync(CleanerEntryViewModel vm, TextBlock textBlock, System.Threading.Tasks.Task showTask)
    {
        try
        {
            textBlock.Text = await AiExplainer.ExplainAsync(vm.Entry);
        }
        finally { /* dialog closes via the showTask await */ }
        await showTask;
    }

    private void ShowEntrySource(CleanerEntryViewModel vm)
    {
        var lab = new RuleLabWindow(vm.Entry.Name, vm.Entry.RawText)
        {
            Owner = Window.GetWindow(this),
        };
        lab.ShowDialog();
    }

    // Hover effect moved to XAML DataTrigger (see the RevealOnHover
    // Style in CleanerPage.xaml). MouseEnter/Leave code-behind is gone.

    // Module 5: dropdown-menu click handlers. The ContextMenu is built
    // declaratively from the VM's Actions collection via PageActionMenuItemStyle;
    // the only thing these handlers do is open the menu.
    private void CatActions_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button btn || btn.ContextMenu is null) return;
        btn.ContextMenu.PlacementTarget = btn;
        btn.ContextMenu.IsOpen = true;
    }

    private void EntryActions_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button btn || btn.ContextMenu is null) return;
        btn.ContextMenu.PlacementTarget = btn;
        btn.ContextMenu.IsOpen = true;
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

    private Task<bool> CheckRunningBrowsersAsync(IEnumerable<CleanerEntryViewModel>? selectedEntries = null)
    {
        var selectedCodes = (selectedEntries ?? ViewModel.Categories.SelectMany(c => c.Entries).Where(x => x.IsSelected))
            .Select(x => x.Entry.LangSecRef ?? -1);

        // Module 1: lookup lives in IBrowserDetectionService now. The
        // MessageBox is still inline — Module 2 will wrap it in
        // IDialogService.
        var running = _browserDetection.GetRunning(selectedCodes);

        if (running.Count == 0) return Task.FromResult(true);

        return _dialog.ConfirmAsync(
            ResourceService.Get("DlgBrowsersTitle"),
            ResourceService.Fmt("DlgBrowsersMessage", string.Join(", ", running)),
            DialogSeverity.Warning);
    }

    private Task<bool> ConfirmWarningsAsync(IReadOnlyList<string> warnings)
    {
        if (warnings.Count == 0) return Task.FromResult(true);

        var text = ResourceService.Get("DlgWarningMessage")
            + $"{Environment.NewLine}{Environment.NewLine}"
            + string.Join($"{Environment.NewLine}{Environment.NewLine}", warnings);

        return _dialog.ConfirmAsync(
            ResourceService.Get("DlgWarningTitle"),
            text,
            DialogSeverity.Warning);
    }
}
