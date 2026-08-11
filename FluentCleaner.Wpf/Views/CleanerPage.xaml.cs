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
    // Round 5.3: ViewModel is set in the (Bootstrap) ctor. Auto-property
    // without initializer because the constructor decides the source.
    public CleanerPageViewModel ViewModel { get; } = null!;

    // Module 1 + 2: process-name lookup and MessageBox wrapping moved out
    // of the View (BrowserDetectionService / MessageBoxDialogService).
    // The View no longer holds either — both are injected into the VM so
    // the pre-flight gates (CheckRunningBrowsersAsync / ConfirmWarningsAsync)
    // are reusable from any VM-side clean entry-point.

    private bool _loaded;

    // Round 5.3: parameterless ctor stays for XAML reflection. It
    // delegates to the (Bootstrap) ctor via Bootstrap.Current — the
    // typed service-locator façade that App.OnStartup wires during
    // DI setup. Throws if called before App.OnStartup (i.e. outside
    // the production startup path).
    public CleanerPage()
        : this(Bootstrap.GetOrThrow()) { }

    public CleanerPage(Bootstrap boot)
    {
        ViewModel = boot.GetRequiredService<CleanerPageViewModel>();
        InitializeComponent();
        DataContext = ViewModel;

        // Subscribe to the VM's category/entry events. RebuildCategories
        // replaces the VMs on every Refresh, so we wire on the
        // CollectionChanged events instead of a one-shot foreach — otherwise
        // post-Refresh categories/entries have no subscribers and their
        // dropdown menu items become inert.
        ViewModel.Categories.CollectionChanged += (_, e) =>
        {
            if (e.NewItems is null) return;
            foreach (CleanerCategoryViewModel cat in e.NewItems)
                WireCategory(cat);
        };
        foreach (var cat in ViewModel.Categories) WireCategory(cat);

        Loaded += async (_, _) =>
        {
            if (_loaded) return;
            _loaded = true;

            // Round 5.5: database path resolution moved into the VM
            // (CleanerPageViewModel.GetDatabasePaths). The Page just
            // asks for them — settings come from the VM's
            // IAppSettingsProvider, not AppSettings.Instance directly.
            // AppSettings.Reload() is still called here to ensure
            // we re-read the JSON file before the VM resolves paths;
            // the VM's _appSettings.Settings reference sees the
            // in-place mutation.
            AppSettings.Reload();
            await ViewModel.LoadWinapp2Async([.. ViewModel.GetDatabasePaths()]);
        };
    }

    private void WireCategory(CleanerCategoryViewModel cat)
    {
        cat.AnalyzeCategoryRequested += vm => _ = ViewModel.AnalyzeCategoryAsync(vm);
        cat.CleanCategoryRequested   += async vm =>
        {
            var selected = vm.Entries.Where(e => e.IsSelected).ToList();
            if (!await ViewModel.CheckRunningBrowsersAsync(selected)) return;
            if (!await ViewModel.ConfirmWarningsAsync(ViewModel.GetWarningsForCategory(vm))) return;
            await ViewModel.CleanCategoryAsync(vm);
        };
        cat.Entries.CollectionChanged += (_, e) =>
        {
            if (e.NewItems is null) return;
            foreach (CleanerEntryViewModel entry in e.NewItems)
                WireEntry(entry);
        };
        foreach (var entry in cat.Entries) WireEntry(entry);
    }

    private void WireEntry(CleanerEntryViewModel entry)
    {
        entry.AnalyzeEntryRequested += vm => _ = ViewModel.AnalyzeSingleEntryAsync(vm);
        entry.CleanEntryRequested   += async vm =>
        {
            if (!await ViewModel.CheckRunningBrowsersAsync([vm])) return;
            if (!await ViewModel.ConfirmWarningsAsync(ViewModel.GetWarningsForEntry(vm))) return;
            await ViewModel.CleanSingleEntryAsync(vm);
        };
        entry.ExplainEntryRequested += vm => ExplainEntry(vm);
        entry.ShowSourceRequested   += vm => ShowEntrySource(vm);
    }

    // ISearchablePage - wire to the VM's SearchText property
    public void OnSearch(string text) => ViewModel.SearchText = text;

    // Module 8: BuildActions delegates to the VM. The View still
    // implements IPageActions (so MainWindow's PageActions_Click finds
    // it), but the actual menu construction now lives next to the rest
    // of the menu logic in CleanerPageViewModel.
    public void BuildActions(IList<PageAction> actions) =>
        ViewModel.BuildActions(actions);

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
            // Round 5.6: AiExplainer is now instance-based + DI. Resolve
            // via the typed façade — same pattern Pages use.
            textBlock.Text = await Bootstrap.Current.GetRequiredService<AiExplainer>().ExplainAsync(vm.Entry);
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

    // Module 6: Run Cleaner no longer needs a Click handler in the View.
    // The pre-flight checks (browser detection + warning confirm) live
    // inside CleanerPageViewModel.RunCleanerAsync; the View just invokes
    // the command. The button's Command binding in CleanerPage.xaml uses
    // ExecuteAsync implicitly via the AsyncRelayCommand binding.
    private async void RunCleaner_Click(object sender, RoutedEventArgs e)
    {
        if (ViewModel.RunCleanerCommand is IAsyncRelayCommand asyncCmd)
            await asyncCmd.ExecuteAsync(null);
    }
}
