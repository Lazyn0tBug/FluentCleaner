using FluentCleaner.Models;
using FluentCleaner.Services;
using FluentCleaner.Views;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using System.Collections.ObjectModel;
using System.Diagnostics;

namespace FluentCleaner.ViewModels;

// Main state holder for the Cleaner page.
// It keeps the page dumb: XAML binds to plain properties, services do the actual work.
public partial class CleanerPageViewModel : ObservableObject, IPageActions
{
    // --- Services & fields --------------------------------------------------
    private readonly Winapp2Parser      _parser        = new();
    private readonly DetectionService  _detection     = new();
    private readonly CustomEntryService _customService = new();

    // Round 5.3: CleaningService is consumed through the ICleaningService
    // interface so DI can supply a fully-composed implementation. The
    // parameterless ctor below builds a default for tests + the legacy
    // XAML-reflection path.
    private readonly ICleaningService   _cleaner;

    // Module 6: pre-flight checks now live inside RunCleanerAsync.
    // Constructors default to the production services; tests pass stubs.
    private readonly IBrowserDetectionService _browserDetection;
    private readonly IDialogService            _dialog;

    // Held for Round 5.4 (which replaces AppSettings.Instance reads in
    // this VM with _appSettings.Settings.X). Captured now so the DI
    // ctor's contract matches the registration.
    private readonly IAppSettingsProvider _appSettings;

    // Round 5.3: 4-arg DI ctor — App.xaml.cs registers this exact
    // signature so the CleanerPage resolves a VM whose dependencies
    // are all wired through the composition root. Existing 2-arg ctor
    // stays for the 234-test suite (tests still new up the VM by hand).
    public CleanerPageViewModel(
        IAppSettingsProvider appSettings,
        ICleaningService cleaner,
        IBrowserDetectionService browserDetection,
        IDialogService dialog)
    {
        _appSettings      = appSettings;
        _cleaner          = cleaner;
        _browserDetection = browserDetection;
        _dialog           = dialog;
    }

    public CleanerPageViewModel()
        : this(new AppSettingsProvider(AppSettings.Instance),
               new CleaningService(),
               new BrowserDetectionService(),
               new MessageBoxDialogService()) { }

    public CleanerPageViewModel(IBrowserDetectionService browserDetection, IDialogService dialog)
        : this(new AppSettingsProvider(AppSettings.Instance),
               new CleaningService(),
               browserDetection,
               dialog) { }

    private readonly List<ScanResult> _lastScan = [];       // hand-off between "Analyze" and "Clean"

    // Round 6.1c: per-entry ScanResultLine cache. Keyed by entry so the
    // SizeProgress callback can update the matching line's Size field
    // live without scanning _lastScan. RefreshVisibleResultLines reads
    // from this dict (filtered by category.IsSelected) to build the
    // user-visible ResultLines collection.
    private readonly Dictionary<CleanerEntry, ScanResultLine> _entryToLine = new();
    // Round 6.6: per-path detail cache (PathEntry). Populated eagerly
    // by Phase C of the pipeline (during AnalyzeEntryInternalAsync).
    // Phase D's click handler in CleanerPage.xaml.cs reads from this
    // cache; missing entries trigger a single-path AnalyzePathAsync.
    // Per-path dictionary — keyed by absolute path string.
    //
    // Round 6.7 P1 fix: ConcurrentDictionary (not Dictionary) because
    // the fire-and-forget Phase D path in AddDetailGroup runs
    // EnsurePathEntryAsync on the UI thread but the post-await write
    // back to the cache can interleave with Phase C writes. A
    // Dictionary could throw on concurrent reads + writes; the
    // ConcurrentDictionary's lock-free reads + fine-grained writes
    // handle this without explicit locking.
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, PathEntry> _pathEntries =
        new(StringComparer.OrdinalIgnoreCase);
    private List<CleanerEntry> _loadedEntries    = [];      // installed main-DB entries + all enabled custom entries (custom skips IsInstalled)
    private List<string> _lastPaths = [];                   // stored so Refresh can reload without the paths being passed again
    private bool _suppressSave;                             // prevents N disk writes when SelectAll/SelectNone fires per-entry callbacks
    private CancellationTokenSource? _cts;                  // lives only during an active scan or clean; null = nothing running

    // Round 6.3 (S3 + S5): debounce timers for batched disk writes
    // (SelectedEntries) and batched UI updates (StatusText). Each timer
    // resets on every input event; the actual write happens once the
    // user pauses for the configured interval. Avoids:
    //   - 1,200 disk writes when the user clicks "Select None" across
    //     a populated category (every per-entry SaveSelection used to
    //     hit the JSON file synchronously)
    //   - UI thrash from per-entry status progress on long scans
    private System.Windows.Threading.DispatcherTimer? _saveDebounceTimer;
    private System.Windows.Threading.DispatcherTimer? _statusDebounceTimer;
    private string _pendingStatusText = "";
    private const int SaveDebounceMs    = 250;   // batched disk writes
    private const int StatusDebounceMs  = 50;    // batched UI updates

    // Round 6.2c: cancel any in-flight scan/clean and start a new one.
    // Single-flight semantics — clicking Analyze on a different category
    // (or hitting Cancel, then Analyze) cancels the previous operation
    // cleanly so its `finally` block runs (resets IsBusy etc.).
    private CancellationTokenSource BeginScan()
    {
        var prev = _cts;
        _cts = new CancellationTokenSource();
        prev?.Cancel();
        prev?.Dispose();
        return _cts;
    }

    // --- Observable state ---------------------------------------------------
    [ObservableProperty]
    private ObservableCollection<CleanerCategoryViewModel> _categories = [];    // left panel: category tree
    [ObservableProperty]
    private ObservableCollection<ScanResultLine> _resultLines = [];    // right panel: per-app results after Analyze
    [ObservableProperty]
    private ObservableCollection<DetailLine> _detailLines = [];    // right panel: file/registry paths when a result row is open
    [ObservableProperty]
    private ScanResultLine? _selectedResultLine;   // which result row is currently open in detail view
    [ObservableProperty]
    private string _searchText = "";                                            // search box
    [ObservableProperty]
    private string _statusText = ResourceService.Get("St_Loading");                     // status bar at the bottom
    [ObservableProperty]
    private string _totalSize = "";                                        // sum of all scan results
    [ObservableProperty]
    private double _scanProgress;                                               // 0–100; drives the real progress bar
    [ObservableProperty]
    private bool _isBusy;                                               // locked while a scan or clean is running
    public string ProgressLabel => $"{ScanProgress:0}%";                                                                   // text next to progress bar

    // Round 6.6b-fixup: dropped the ScannerPhase/ScannerState enum +
    // SetScannerState helper. The 3-stage pipeline is a single string
    // the pipeline sets before each phase. The status bar binds to
    // PipelinePhase directly — no label mapping. The string itself
    // is the human-readable label ("Scanning paths…" / "Computing
    // sizes…" / "Analyzing files…").
    //
    // Simpler than the state-machine pattern: one field, three
    // assignments in the pipeline code, no place to forget a
    // transition. User feedback: state-trigger complexity was a smell
    // — "需要调整状态触发的复杂性" (need to adjust state-trigger
    // complexity). Channel-based scheduler / pipeline is simpler.
    [ObservableProperty] private string _pipelinePhase = "";

    // Derived; no own state, everything computed from the observable properties above
    public bool   IsEmpty       => Categories.Count == 0;                          // left panel is empty (nothing loaded yet)
    public bool   IsNotEmpty    => Categories.Count > 0;                           // left panel has content
    public bool   HasSearchText => !string.IsNullOrWhiteSpace(SearchText);         // search box is filled
    public bool   IsShowingDetail  => SelectedResultLine is not null;              // right panel: detail view showing file paths for one entry
    public bool   IsShowingList    => SelectedResultLine is null;                  // right panel: normal results list after Analyze
    public string SelectedAppName  => SelectedResultLine?.AppName ?? "";           // name of the open entry shown in the detail header
    public bool   CanRunCleaner    => !IsBusy && Categories.Count > 0;            // bound to IsEnabled on Run Cleaner: Click handler can't disable the button itself
    public bool   IsNotBusy        => !IsBusy;                                     // flips the Analyze/Cancel button: true =show Analyze, false =show Cancel

    // --- Property change hooks ----------------------------------------------

    // When the user clicks a result row, the right panel flips from summary mode to detail mode.
    partial void OnSelectedResultLineChanged(ScanResultLine? value)
    {
        OnPropertyChanged(nameof(IsShowingDetail));
        OnPropertyChanged(nameof(IsShowingList));
        OnPropertyChanged(nameof(SelectedAppName));
        RebuildDetailLines(value);
    }

    // Search rebuilds the visible category list from scratch; just simple, no weird state to debug
    partial void OnSearchTextChanged(string value)
    {
        RebuildVisibleCategories();
        if (!string.IsNullOrWhiteSpace(value)) SetAllExpanded(true); //results are useless if they're all collapsed
        RefreshCategoryState();
        StatusText = Categories.Count > 0
            ? ResourceService.Fmt("St_SearchFound", CountVisibleEntries())
            : ResourceService.Get("St_SearchNone");
        OnPropertyChanged(nameof(HasSearchText));
    }

    // keep the progress/1-100 label in sync with the bar
    partial void OnScanProgressChanged(double value) => OnPropertyChanged(nameof(ProgressLabel));

    partial void OnIsBusyChanged(bool value)
    {
        AnalyzeCommand.NotifyCanExecuteChanged();
        RunCleanerCommand.NotifyCanExecuteChanged();
        RefreshCommand.NotifyCanExecuteChanged();
        OnPropertyChanged(nameof(CanRunCleaner));
        OnPropertyChanged(nameof(IsNotBusy));   // flips the Analyze<>Cancel button pair in the XAML
    }

    // --- Commands -----------------------------------------------------------
    [RelayCommand] private void Cancel() => _cts?.Cancel();  // Abort the active scan or clean; the running async method catches OperationCanceledException and resets IsBusy
    [RelayCommand] private void SelectAll()      => SetAllSelected(true);
    [RelayCommand] private void SelectNone()     => SetAllSelected(false);
    [RelayCommand] private void SelectDefaults() => SetAllDefaults();
    [RelayCommand] private void ExpandAll()   => SetAllExpanded(true);
    [RelayCommand] private void CollapseAll() => SetAllExpanded(false);
    [RelayCommand] private void SortResultsDesc() => SortResultLinesBySize(descending: true);
    [RelayCommand] private void SortResultsAsc()  => SortResultLinesBySize(descending: false);

    // Back button in the detail pane.
    [RelayCommand] private void ClearDetail() => SelectedResultLine = null;

    // Module 7: extracted from CleanerPage's DetailList_MouseDoubleClick.
    // Highlights the given file in Explorer. Registry keys (HK*) are
    // skipped — there's no filesystem path to highlight.
    [RelayCommand]
    private void OpenInExplorer(string? path)
    {
        if (string.IsNullOrWhiteSpace(path) || path.StartsWith("HK", StringComparison.OrdinalIgnoreCase)) return;
        Process.Start("explorer.exe", $"/select,\"{path}\"");
    }

    // Module 3: global-exclusion mutations extracted from CleanerPage's
    // ExcludeFile_Click / ExcludeFolder_Click. Both commands route through
    // AddGlobalExclusionCore with the Winapp2 exclude-syntax ("FILE|dir|name"
    // or "PATH|dir"). AppSettings.Instance is still the singleton — the
    // Round 2 JsonSettingsStore will replace it later.

    // Module 8: the [..] flyout's action list (driven by MainWindow's
    // PageActions_Click). The View still implements IPageActions but
    // delegates here so the body lives with the rest of the menu logic.
    public void BuildActions(IList<PageAction> actions)
    {
        void Add(string label, IRelayCommand command)
            => actions.Add(new PageAction(label, () => command.Execute(null)));

        Add(ResourceService.Get("St_MenuSelectAll"),     SelectAllCommand);
        Add(ResourceService.Get("St_MenuSelectNone"),    SelectNoneCommand);
        Add(ResourceService.Get("St_MenuSelectDefaults"),SelectDefaultsCommand);
        actions.Add(new PageAction("---", null!, IsEnabled: false));
        Add(ResourceService.Get("St_MenuExpandAll"),     ExpandAllCommand);
        Add(ResourceService.Get("St_MenuCollapseAll"),   CollapseAllCommand);
        actions.Add(new PageAction("---", null!, IsEnabled: false));
        Add(ResourceService.Get("St_MenuSortDesc"),      SortResultsDescCommand);
        Add(ResourceService.Get("St_MenuSortAsc"),       SortResultsAscCommand);
        actions.Add(new PageAction("---", null!, IsEnabled: false));
        Add(ResourceService.Get("St_MenuRefresh"),       RefreshCommand);
    }
    [RelayCommand]
    private void AddFileExclusion(string? path)
    {
        if (string.IsNullOrWhiteSpace(path) || path.StartsWith("HK", StringComparison.OrdinalIgnoreCase)) return;
        var dir  = Path.GetDirectoryName(path);
        var file = Path.GetFileName(path);
        if (string.IsNullOrEmpty(dir) || string.IsNullOrEmpty(file)) return;
        AddGlobalExclusionCore($"FILE|{dir}|{file}", ResourceService.Fmt("St_ExcludedFile", file));
    }

    [RelayCommand]
    private void AddFolderExclusion(string? path)
    {
        if (string.IsNullOrWhiteSpace(path) || path.StartsWith("HK", StringComparison.OrdinalIgnoreCase)) return;
        var dir = Path.GetDirectoryName(path);
        if (string.IsNullOrEmpty(dir)) return;
        AddGlobalExclusionCore($"PATH|{dir}", ResourceService.Fmt("St_ExcludedFolder", dir));
    }

    private void AddGlobalExclusionCore(string rule, string status)
    {
        var settings = _appSettings.Settings;
        if (settings.GlobalExclusions.Contains(rule, StringComparer.OrdinalIgnoreCase)) return;

        settings.GlobalExclusions.Add(rule);
        settings.GlobalExclusionsEnabled = true;
        settings.Save();
        StatusText = status;
    }

    // Cleans only the entry currently shown in the detail pane.
    [RelayCommand] private async Task CleanSelected()
    {
        var entry = Categories.SelectMany(c => c.Entries)
                              .FirstOrDefault(e => e.Name == SelectedResultLine?.AppName);
        if (entry is null) return;
        // Same pre-flight as the row [..] menu's "Clean Entry" so the
        // user can't bypass the running-browser / warning gate by using
        // the right-pane button instead.
        if (!await CheckRunningBrowsersAsync([entry])) return;
        if (!await ConfirmWarningsAsync(GetWarningsForEntry(entry))) return;
        await CleanSingleEntryAsync(entry);
    }

    // Shared pre-flight: any caller about to invoke a clean entry-point
    // (single, category, full) goes through here. Returns true on proceed.
    public Task<bool> CheckRunningBrowsersAsync(IEnumerable<CleanerEntryViewModel>? selectedEntries = null)
    {
        var codes = (selectedEntries ?? Categories.SelectMany(c => c.Entries).Where(x => x.IsSelected))
            .Select(x => x.Entry.LangSecRef ?? -1);
        var running = _browserDetection.GetRunning(codes);
        if (running.Count == 0) return Task.FromResult(true);
        return _dialog.ConfirmAsync(
            ResourceService.Get("DlgBrowsersTitle"),
            ResourceService.Fmt("DlgBrowsersMessage", string.Join(", ", running)),
            DialogSeverity.Warning);
    }

    public Task<bool> ConfirmWarningsAsync(IReadOnlyList<string> warnings)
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

    // --- Load ---------------------------------------------------------------
    // Round 5.5: moved out of CleanerPage.xaml.cs. The Page used to call
    // AppSettings.Instance.ResolveDatabasePaths() directly; now it asks
    // the VM. The VM reads through _appSettings.Settings (testable) and
    // falls back to the bundled Winapp2.ini when no databases resolve.
    public IReadOnlyList<string> GetDatabasePaths()
    {
        var paths = _appSettings.Settings.ResolveDatabasePaths().ToList();
        if (paths.Count == 0)
            paths.Add(Path.Combine(AppContext.BaseDirectory, "Winapp2.ini"));
        return paths;
    }

    // Parse Winapp2, keep only installed apps, then build the left pane from that.
    [RelayCommand(CanExecute = nameof(CanRefresh))]
    private async Task RefreshAsync() => await LoadWinapp2Async(_lastPaths);  // reloads from disk
    private bool CanRefresh() => !IsBusy && _lastPaths.Count > 0;

    public async Task LoadWinapp2Async(IList<string> filePaths)
    {
        _lastPaths = [.. filePaths];
        IsBusy     = true;
        StatusText = ResourceService.Get("St_ParsingDatabases");

        // Round 6.2a (S1): parse multiple databases in parallel — each
        // Winapp2Parser.ParseFileAsync is CPU-bound (regex + INI parsing),
        // so concurrent parsing scales with the number of databases the
        // user has configured (typically 1-3; up to ~5 with Winapp2 + Winapp3
        // + Winappx + custom .ini files).
        var perDb = await Task.WhenAll(filePaths.Select(p => _parser.ParseFileAsync(p)));
        var allEntries = perDb.SelectMany(e => e).ToList();

        // Deduplicate entries that appear in multiple databases (by name)
        allEntries = allEntries.DistinctBy(e => e.Name, StringComparer.OrdinalIgnoreCase).ToList();

        _loadedEntries = await Task.Run(() => allEntries.Where(_detection.IsInstalled).ToList());

        // Layer the user's custom entries on top (skip IsInstalled)
        _loadedEntries.RemoveAll(e => e.IsCustom);
        _loadedEntries.AddRange(await _customService.LoadEnabledEntriesAsync());

        // Round 6.2b: build categories one at a time, yielding to the
        // dispatcher between each so the first category renders before
        // subsequent ones finish building. Without this, all categories
        // land in one frame and the user waits the full rebuild time
        // before seeing anything.
        var groups = _loadedEntries
            .Select(e => (Entry: e, Category: CategoryResolver.TryMapLangSecRef(e)))
            .GroupBy(x => x.Category)
            .OrderBy(g => g.Key.Order)
            .ThenBy(g => g.Key.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();

        var saved = new HashSet<string>(_appSettings.Settings.SelectedEntries, StringComparer.OrdinalIgnoreCase);
        await StreamBuildCategoriesAsync(groups, saved);

        StatusText = ResourceService.Fmt("St_AnalysisReady", _loadedEntries.Count, allEntries.Count);
        RefreshCategoryState();
        IsBusy = false;
    }

    // --- Custom Entries (.ini only;ps1 scripts stay in CustomPage) ----------------
    // Re-reads only the Custom/folder;skips the full Winapp2 reload.
    // CleanerPage calls this on every visit so changes from CustomPage show up immediately
    public async Task RefreshCustomEntriesAsync()
    {
        if (IsBusy) return;
        _loadedEntries.RemoveAll(e => e.IsCustom);
        _loadedEntries.AddRange(await _customService.LoadEnabledEntriesAsync());
        RebuildVisibleCategories();
        RefreshCategoryState();
    }

    // --- Analyze & Clean ----------------------------------------------------
    //  Same two operations (Analyze / Clean) exist at three scopes:
    //
    //    All entries   >>  AnalyzeAsync()             RunCleanerAsync()       << toolbar buttons
    //    Single entry  >>  AnalyzeSingleEntryAsync()  CleanSingleEntryAsync() << row context menu
    //    Category      >>  AnalyzeCategoryAsync()     CleanCategoryAsync()    << category context menu
    //
    //  All six ultimately route through:
    //    AnalyzeEntryInternalAsync()  — one entry at a time, builds the ScanResult
    //    EnsureEntryScanAsync()       — scans on demand if not yet done
    //    CleanResultsAsync()          — shared delete loop

    // --- All entries --------------------------------------------------------

    // Full scan over whatever is currently checked.
    //
    // 2-stage × 3-round pipeline (per user spec):
    //   Stage 1 (selected categories):   A → B → C    render
    //   Stage 2 (unselected categories): A → B → C    cache only
    //
    // The pipeline body runs on a thread-pool task (Task.Run) so the
    // UI thread stays free. Status text and per-line size come back
    // to the UI thread via IProgress<T> — the Progress<T> is created
    // on the UI thread (VM ctor) so its captured SynchronizationContext
    // is the UI dispatcher; .Report auto-marshals.
    //
    // Cache writes (_lastScan, _entryToLine) are guarded by a lock:
    //   - Background thread is the sole writer (single producer)
    //   - UI thread reads via IProgress callbacks (single consumer)
    //   - ObservableCollection writes (ResultLines) must happen on the
    //     UI thread; RefreshVisibleResultLines is invoked from the
    //     pipeline's outer try/finally so it always runs on the UI
    //     thread.
    [RelayCommand(CanExecute = nameof(CanAnalyze))]
    private async Task AnalyzeAsync()
    {
        // Per-category selection drives both stages:
        //   - Selected: render
        //   - Unselected: cache only
        // Per-entry IsSelected still matters for Clean (which entries
        // to actually delete) but not for Analyze.
        var selectedEntries   = GetSelectedCategoryEntries();
        var unselectedEntries = GetUnselectedCategoryEntries();

        if (selectedEntries.Count == 0 && unselectedEntries.Count == 0)
        {
            StatusText = ResourceService.Get("St_NothingSelected");
            return;
        }

        BeginResultsRun(ResourceService.Get("St_Scanning"));
        var cts = BeginScan();

        // IProgress<PipelineProgress> auto-marshals to the UI context
        // captured at construction (the VM ctor runs on the UI thread).
        var pipelineProgress = new Progress<PipelineProgress>(OnPipelineProgress);
        var sizeProgress = new Progress<SizeProgress>(sp =>
        {
            // Round 6.12: cumulative size. Production fires this event
            // ONCE per result (not per file); sp.SizeBytes is the
            // Result.TotalBytes for the entry whose path is sp.Path.
            // We just update the matching line's Size to the cumulative
            // total — which is what the user expects to see in the
            // right panel ("Microsoft Edge Caches — 8.5 KB" for 15159
            // files, not the last-file's 0 bytes).
            //
            // The path is the first file in FilesToDelete (set by
            // production). The lookup walks the cache once per event;
            // 11 entries × 1 event each = 11 O(n) passes for a full
            // analyze. Acceptable.
            lock (_entryToLine)
            {
                foreach (var kv in _entryToLine)
                {
                    if (kv.Value.Result?.FilesToDelete.Contains(sp.Path) == true)
                    {
                        kv.Value.Size = ScanResult.FormatBytes(sp.SizeBytes);
                        break;
                    }
                }
            }
        });

        try
        {
            // Run the 2-stage × 3-round pipeline on a thread-pool task.
            // The await chain inside Task.Run stays on the thread pool
            // (no SynchronizationContext captured inside Task.Run).
            // The IProgress<T> callbacks above are the only way the
            // background work reaches the UI.
            await Task.Run(async () =>
            {
                // Stage 1: selected categories. 0% → 50% of progress.
                if (selectedEntries.Count > 0)
                {
                    await RunThreeRoundsAsync(
                        selectedEntries, progressBase: 0.0,
                        totalSpan: 50.0,
                        sizeProgress: sizeProgress,
                        pipelineProgress: pipelineProgress,
                        token: cts.Token);
                }

                // Stage 2: unselected categories. 50% → 100% of progress.
                if (unselectedEntries.Count > 0)
                {
                    await RunThreeRoundsAsync(
                        unselectedEntries, progressBase: 50.0,
                        totalSpan: 50.0,
                        sizeProgress: sizeProgress,
                        pipelineProgress: pipelineProgress,
                        token: cts.Token);
                }
            }, cts.Token);
        }
        catch (OperationCanceledException)
        {
            StatusText = ResourceService.Get("St_ScanCancelled");
            TotalSize  = "";
        }
        finally
        {
            // Back on the UI thread (the Task.Run continuation is
            // captured on the original SynchronizationContext at the
            // await point — the UI dispatcher).
            SortResultLinesBySize(true);
            UpdateTotalsFromLastScan();
            ScanProgress = 100;
            if (!cts.IsCancellationRequested)
            {
                int totalFiles = _lastScan.Sum(r => r.FilesToDelete.Count);
                int totalReg   = _lastScan.Sum(r => r.RegistryToDelete.Count);
                StatusText = ResourceService.Fmt(
                    "St_ScanComplete", totalFiles, totalReg, TotalSize);
            }
            _cts   = null;
            IsBusy = false;
        }
    }

    // One batched 3-round pass: A then B then C for the given entry
    // list. progressBase + totalSpan express where in the overall
    // progress bar this batch lives (e.g. 0/50 for stage 1, 50/50
    // for stage 2). The pipeline body is single-flight per batch:
    // A for all entries, then B for all, then C for all.
    //
    // Runs on a thread-pool task inside Task.Run. The supplied
    // IProgress<T> handles UI marshaling for status text + per-line
    // size. Cache writes (_lastScan, _entryToLine) are guarded by a
    // lock; the UI thread reads them via the IProgress callbacks
    // and via RefreshVisibleResultLines (called from the outer
    // try/finally on the UI thread).
    //
    // Between phases, the result panel is REFRESHED on the UI thread
    // so the user sees entries appear in real time. This is the
    // explicit "render paths / render path size" step in the user's
    // pipeline spec. Each phase boundary does one round-trip to
    // the dispatcher; 3 round-trips per stage × 2 stages = 6
    // round-trips per Analyze call.
    private async Task RunThreeRoundsAsync(
        List<CleanerEntry> entries,
        double progressBase,
        double totalSpan,
        IProgress<SizeProgress> sizeProgress,
        IProgress<PipelineProgress> pipelineProgress,
        CancellationToken token)
    {
        if (entries.Count == 0) return;

        // Phase A — list every entry's files.
        var results = new List<ScanResult>(entries.Count);
        for (int i = 0; i < entries.Count; i++)
        {
            if (token.IsCancellationRequested) return;
            var result = await ScanEntryPathsCoreAsync(entries[i], token);
            results.Add(result);
            // Cache writes on the background thread. The lock makes
            // the read in OnSizeProgress + RefreshVisibleResultLines
            // wait briefly if the pipeline is mid-write.
            lock (_lastScan)
                _lastScan.Add(result);
            var line = new ScanResultLine(
                result.Entry.Name,
                result.FilesToDelete.Count,
                result.RegistryToDelete.Count,
                result.FormattedSize,
                result);
            lock (_entryToLine)
                _entryToLine[result.Entry] = line;
            pipelineProgress.Report(new PipelineProgress(
                "Scanning paths…",
                progressBase + totalSpan * (i + 1) / entries.Count / 3.0));
        }
        // Phase A done — render paths on the UI thread. This is
        // the explicit "render paths" step in the user's pipeline
        // spec; the result panel now shows file counts for this batch.
        await RefreshVisibleResultLinesOnUiAsync();

        // Phase B — compute sizes for every entry. Each entry's
        // size phase streams SizeProgress; the IProgress callback
        // updates the matching ScanResultLine.Size on the UI thread.
        for (int i = 0; i < results.Count; i++)
        {
            if (token.IsCancellationRequested) return;
            await ComputeEntrySizesCoreAsync(results[i], sizeProgress, token);
            pipelineProgress.Report(new PipelineProgress(
                "Computing sizes…",
                progressBase + totalSpan * (entries.Count + (i + 1)) / entries.Count / 3.0));
        }
        // Phase B done — render path sizes on the UI thread. The
        // "render path size" step in the spec.
        await RefreshVisibleResultLinesOnUiAsync();
        UpdateTotalsFromLastScanOnUiAsync();

        // Phase C — per-path detail for every entry. Pure cache
        // write into _pathEntries (concurrent-safe).
        for (int i = 0; i < results.Count; i++)
        {
            if (token.IsCancellationRequested) return;
            await AnalyzeEntryPathsCoreAsync(results[i], token);
            pipelineProgress.Report(new PipelineProgress(
                "Analyzing files…",
                progressBase + totalSpan * (2 * entries.Count + (i + 1)) / entries.Count / 3.0));
        }
        // Phase C done — the cache is now populated for this batch.
        // No visible UI change (Phase D reads the cache, but the
        // user only sees the result panel after a click). Still, do
        // a final refresh to make sure new entries appear filtered
        // (e.g. if a category toggle happened mid-pipeline).
        await RefreshVisibleResultLinesOnUiAsync();
    }

    // Round 6.11: bridge helpers for the background pipeline body
    // to touch the UI thread. These are async because Dispatcher.
    // InvokeAsync is async; the background thread awaits the posted
    // delegate without blocking the message pump.
    private Task RefreshVisibleResultLinesOnUiAsync() =>
        Application.Current.Dispatcher.InvokeAsync(
            () => RefreshVisibleResultLines()).Task;

    private Task UpdateTotalsFromLastScanOnUiAsync() =>
        Application.Current.Dispatcher.InvokeAsync(
            () => UpdateTotalsFromLastScan()).Task;

    // Per-phase UI callback. Runs on the UI thread (SynchronizationContext
    // captured at Progress<T> construction in AnalyzeAsync).
    private void OnPipelineProgress(PipelineProgress p)
    {
        StatusText   = p.PhaseLabel;
        ScanProgress  = p.Percent;
    }

    // Snapshot the entries whose category checkbox is checked.
    // Per-category selection drives Stage 1 of the 2-stage pipeline;
    // per-entry IsSelected still matters for Clean (which entries to
    // actually delete when user clicks Clean).
    private List<CleanerEntry> GetSelectedCategoryEntries() =>
        Categories.Where(c => c.IsSelected)
                  .SelectMany(c => c.Entries)
                  .Select(e => e.Entry)
                  .ToList();

    private List<CleanerEntry> GetUnselectedCategoryEntries() =>
        Categories.Where(c => !c.IsSelected)
                  .SelectMany(c => c.Entries)
                  .Select(e => e.Entry)
                  .ToList();

    // "Core" suffix = pure background work, no UI calls. The
    // 2-stage pipeline runs these on a thread-pool task via Task.Run;
    // the await chain inside doesn't capture the UI
    // SynchronizationContext. The VM coordinates via IProgress<T> and
    // post-pipeline UI updates.
    private async Task<ScanResult> ScanEntryPathsCoreAsync(
        CleanerEntry entry, CancellationToken token)
    {
        return await _cleaner.AnalyzeAsync(entry, progress: null, token);
    }

    private async Task ComputeEntrySizesCoreAsync(
        ScanResult result, IProgress<SizeProgress> sizeProgress,
        CancellationToken token)
    {
        await _cleaner.ComputeSizesAsync(result, sizeProgress, token);
    }

    private async Task AnalyzeEntryPathsCoreAsync(
        ScanResult result, CancellationToken token)
    {
        foreach (var path in result.FilesToDelete)
        {
            if (token.IsCancellationRequested) return;
            var entry = await _cleaner.AnalyzePathAsync(path, token);
            if (entry is not null) _pathEntries[path] = entry;
        }
    }

    // Analyze is only useful once we actually have something loaded.
    private bool CanAnalyze() => !IsBusy && Categories.Count > 0;

    // Full clean pass over the last scan results.
    [RelayCommand(CanExecute = nameof(CanClean))]
    private async Task RunCleanerAsync()
    {
        // Module 6: pre-flight checks live here. The user can cancel at
        // either gate (running browser, warned entries); a 'No' answer
        // aborts the clean without touching disk.
        var running = _browserDetection.GetRunning(
            Categories.SelectMany(c => c.Entries)
                      .Where(e => e.IsSelected)
                      .Select(e => e.Entry.LangSecRef ?? -1));
        if (running.Count > 0 && !await _dialog.ConfirmAsync(
                ResourceService.Get("DlgBrowsersTitle"),
                ResourceService.Fmt("DlgBrowsersMessage", string.Join(", ", running)),
                DialogSeverity.Warning))
            return;

        var warnings = GetWarningsForSelectedEntries();
        if (!await ConfirmWarningsAsync(warnings)) return;

        // Hitting Clean without a scan first is okay.
        // We quietly do the scan and then continue.
        if (_lastScan.Count == 0)
            await AnalyzeAsync();

        // If analyze was cancelled (or found nothing), bail out before we start deleting.
        if (_lastScan.Count == 0) return;

        IsBusy             = true;
        SelectedResultLine = null;
        ScanProgress       = 0;                                                     // reset from Analyze's 100%
        StatusText         = ResourceService.Get("St_Cleaning");

        var cts = BeginScan();

        long freedBytes = 0;
        int  removed    = 0;
        try
        {
            var scannedBytes          = _lastScan.Sum(r => r.TotalBytes);
            (removed, freedBytes)     = await CleanResultsAsync(_lastScan.ToList(), new Progress<string>(msg => RequestStatusText(msg)), cts.Token);
            var skippedBytes          = scannedBytes - freedBytes;

            _lastScan.Clear();
            ResultLines.Clear();
            ResultLines.Add(new ScanResultLine("Done", removed, 0, "", null));
            ClearAllEntrySizes();

            TotalSize  = "";
            StatusText = skippedBytes > 0
                ? ResourceService.Fmt("St_CleanDone", ScanResult.FormatBytes(freedBytes), ScanResult.FormatBytes(skippedBytes))
                : ResourceService.Fmt("St_CleanDoneSimple", removed, ScanResult.FormatBytes(freedBytes));
        }
        catch (OperationCanceledException)
        {
            //Partial clean is fine;whatever got deleted is gone.
            //just leaving the remaining results in the list so the user can see what was not cleaned yet
            UpdateTotalsFromLastScan();
            StatusText = freedBytes > 0
                ? ResourceService.Fmt("St_CleanCancelledBytes", ScanResult.FormatBytes(freedBytes))
                : ResourceService.Get("St_CleanCancelled");
        }
        finally
        {
            _cts   = null;
            IsBusy = false;
        }

        // Log the clean run in HISTORY so the user can track their junk growth over time if they want
        if (_appSettings.Settings.CleanHistoryEnabled && freedBytes > 0)
        {
            var history = _appSettings.Settings.CleanHistory;
            history.Add(new CleanHistoryEntry(DateTime.Now, freedBytes, removed));
            while (history.Count > 50) history.RemoveAt(0);             // cap at 50; oldest out
            _appSettings.Settings.Save();
        }

        // After the clean run, if the user configured any post-clean commands
        await RunPostCleanTasksAsync();
    }

    // --- Post-clean tasks -----------------------------------------------------

    // Splits the free-text command box and runs each line via cmd so pipes work
    private async Task RunPostCleanTasksAsync()
    {
        if (!_appSettings.Settings.PostCleanEnabled)
            return;

        var lines = _appSettings.Settings.PostCleanCommands
            .Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

        if (lines.Length == 0)
            return;

        foreach (var line in lines)
        {
            try
            {
                using var process = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
                {
                    FileName    = "cmd.exe",
                    Arguments   = $"/c {line}",
                    UseShellExecute = false,
                    CreateNoWindow = true
                });

                if (process is not null)
                    await process.WaitForExitAsync();
            }
            catch { /* broken command never crashes the app */ }
        }
    }

    // Same rule as Analyze: no loaded entries, no cleaning.
    private bool CanClean() => !IsBusy && Categories.Count > 0;

    // --- Single entry -------------------------------------------------------

    // Quick scan for a single entry from the little context menu, here [...] button
    public async Task AnalyzeSingleEntryAsync(CleanerEntryViewModel entryVm)
    {
        if (IsBusy) return;

        IsBusy             = true;
        SelectedResultLine = null;

        var cts = BeginScan();

        try
        {
            var result = await AnalyzeEntryInternalAsync(entryVm.Entry,
                new Progress<string>(msg => RequestStatusText(msg)), keepDetailSelection: true, sizeProgress: null, cts.Token);

            StatusText = ResourceService.Fmt("St_EntryScanned", entryVm.Name, result.FilesToDelete.Count, result.RegistryToDelete.Count);
            UpdateTotalsFromLastScan();
        }
        catch (OperationCanceledException)
        {
            StatusText = ResourceService.Get("St_ScanCancelled");
        }
        finally
        {
            _cts   = null;
            IsBusy = false;
        }
    }

    // Clean one entry. If it was never scanned, we scan it on the fly first
    public async Task CleanSingleEntryAsync(CleanerEntryViewModel entryVm)
    {
        if (IsBusy) return;

        IsBusy             = true;
        SelectedResultLine = null;

        var cts = BeginScan();

        try
        {
            var result = await EnsureEntryScanAsync(entryVm, new Progress<string>(msg => RequestStatusText(msg)));

            if (result.FilesToDelete.Count == 0 && result.RegistryToDelete.Count == 0)
            {
                StatusText = ResourceService.Fmt("St_EntryNothingToClean", entryVm.Name);
                return;
            }

            var (removed, freedBytes) = await _cleaner.CleanAsync(result, new Progress<string>(msg => RequestStatusText(msg)), cts.Token);
            RemoveScanResult(result);
            entryVm.SizeText = "";

            UpdateTotalsFromLastScan();
            StatusText = ResourceService.Fmt("St_EntryCleanDone", entryVm.Name, removed, ScanResult.FormatBytes(freedBytes));
        }
        catch (OperationCanceledException)
        {
            UpdateTotalsFromLastScan();
            StatusText = ResourceService.Get("St_CleanCancelled");
        }
        finally
        {
            _cts   = null;
            IsBusy = false;
        }
    }

    // --- Category -----------------------------------------------------------

    // Batch scan for one whole category.
    //
    // Round 6.1c: scans ALL entries in the category regardless of IsSelected.
    // The user's clarified vision is that background data for unselected
    // categories should still be computed — toggling a category's checkbox
    // then re-renders its already-cached results instantly. We do pay the
    // I/O cost up-front, but on slow disks the user sees the entry list
    // immediately when toggling a category (the cache hits).
    public async Task AnalyzeCategoryAsync(CleanerCategoryViewModel categoryVm)
    {
        if (IsBusy) return;

        BeginResultsRun(ResourceService.Fmt("St_CategoryScanning", categoryVm.Name));

        var cts = BeginScan();

        try
        {
            var allEntries = categoryVm.Entries.ToList();  // all, not just selected
            int done = 0, total = allEntries.Count;
            var progress = new Progress<string>(msg =>
                StatusText = msg);

            foreach (var entryVm in allEntries)
            {
                await AnalyzeEntryInternalAsync(entryVm.Entry, progress, keepDetailSelection: false, sizeProgress: null, cts.Token);
                ScanProgress = ++done * 100.0 / total;
            }

            UpdateTotalsFromLastScan();
            StatusText = ResourceService.Fmt("St_CategoryScanned", categoryVm.Name, allEntries.Count);
        }
        catch (OperationCanceledException)
        {
            StatusText = ResourceService.Get("St_ScanCancelled");
        }
        finally
        {
            _cts   = null;
            IsBusy = false;
        }
    }

    // Batch clean for one category. Missing scans are generated first so the user can stay lazy.
    public async Task CleanCategoryAsync(CleanerCategoryViewModel categoryVm)
    {
        if (IsBusy) return;

        IsBusy             = true;
        SelectedResultLine = null;
        StatusText         = ResourceService.Fmt("St_CategoryCleaning", categoryVm.Name);
        var progress       = new Progress<string>(msg => RequestStatusText(msg));

        try
        {
            var selected = categoryVm.Entries.Where(e => e.IsSelected).ToList();
            foreach (var vm in selected.Where(vm => !_lastScan.Any(r => r.Entry == vm.Entry)))
                await AnalyzeEntryInternalAsync(vm.Entry, progress, keepDetailSelection: false, sizeProgress: null);

            var results               = _lastScan.Where(r => selected.Any(vm => vm.Entry == r.Entry)).ToList();
            var (removed, freedBytes) = await CleanResultsAsync(results, progress);

            UpdateTotalsFromLastScan();
            StatusText = ResourceService.Fmt("St_CategoryCleanDone", categoryVm.Name, removed, ScanResult.FormatBytes(freedBytes));
        }
        finally
        {
            IsBusy = false;
        }
    }

    // --- Warnings -----------------------------------------------------------

    // Warnings for the main "Run Cleaner" button.
    public IReadOnlyList<string> GetWarningsForSelectedEntries() =>
        BuildWarnings(Categories.SelectMany(c => c.Entries).Where(e => e.IsSelected));

    // Warnings for a single entry clean action.
    public IReadOnlyList<string> GetWarningsForEntry(CleanerEntryViewModel entryVm) =>
        BuildWarnings([entryVm]);

    // Warnings for a category clean action (selected entries only).
    public IReadOnlyList<string> GetWarningsForCategory(CleanerCategoryViewModel categoryVm) =>
        BuildWarnings(categoryVm.Entries.Where(e => e.IsSelected));

    // Collect warning text once and dedupe it so the dialog does not spam duplicates.
    private static IReadOnlyList<string> BuildWarnings(IEnumerable<CleanerEntryViewModel> entries) =>
        entries
            .Where(e => !string.IsNullOrWhiteSpace(e.Warning))
            .Select(e => $"{e.Name}{Environment.NewLine}{e.Warning}")
            .Distinct(StringComparer.Ordinal)
            .ToList();

    // --- Private helpers ----------------------------------------------------

    private void SortResultLinesBySize(bool descending = true)
    {
        var sorted = descending
            ? ResultLines.OrderByDescending(l => l.Result?.TotalBytes ?? 0).ToList()
            : ResultLines.OrderBy(l => l.Result?.TotalBytes ?? 0).ToList();
        for (int i = 0; i < sorted.Count; i++)
        {
            int from = ResultLines.IndexOf(sorted[i]);
            if (from != i) ResultLines.Move(from, i);
        }
    }

    // Search just rebuilds the category list from the original loaded entries.
    // That sounds brute-force, but at this scale it is simple and fast enough
    private void RebuildVisibleCategories()
    {
        var visible = string.IsNullOrWhiteSpace(SearchText)
            ? _loadedEntries
            : _loadedEntries.Where(e => e.Name.Contains(SearchText.Trim(), StringComparison.OrdinalIgnoreCase)).ToList();

        RebuildCategories(visible);
    }

    // Turn a flat entry list into grouped view models for the left pane.
    //
    // Round 6.2b: Build each category one at a time, awaiting the message
    // pump between categories so the UI sees the first category's rows
    // rendered before the next one starts building. Saved-state
    // aggregation + first-category defaults (Round 6.1b) live in
    // BuildSingleCategory so both the streaming path and the search
    // path (RebuildVisibleCategories) get identical behavior.
    private void RebuildCategories(List<CleanerEntry> entries)
    {
        Categories.Clear();

        var groups = entries
            .Select(e => (Entry: e, Category: CategoryResolver.TryMapLangSecRef(e)))
            .GroupBy(x => x.Category)
            .OrderBy(g => g.Key.Order)
            .ThenBy(g => g.Key.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();

        var saved = _appSettings.Settings.SelectedEntries;

        // Round 6.2b: synchronous path — used by search where we already
        // have a small visible set. Streaming path (LoadWinapp2Async) uses
        // StreamBuildCategoriesAsync below to yield between groups.
        foreach (var group in groups)
            Categories.Add(BuildSingleCategory(group, saved, isFirst: false));
    }

    // Round 6.2b: build categories one at a time, yielding to the message
    // pump between each so the first category renders before subsequent
    // ones start building. Used by LoadWinapp2Async — the initial-load
    // path where the full 3,721-entry build dominates the perceived
    // startup time. For the search path (small filtered slice), the
    // synchronous RebuildCategories is sufficient.
    private async Task StreamBuildCategoriesAsync(
        List<IGrouping<FluentCleaner.Services.CategoryResolver.CategoryInfo, (CleanerEntry Entry, FluentCleaner.Services.CategoryResolver.CategoryInfo Category)>> groups,
        HashSet<string> saved)
    {
        Categories.Clear();

        bool isFirst = true;
        foreach (var group in groups)
        {
            Categories.Add(BuildSingleCategory(group, saved, isFirst));
            isFirst = false;
            // Yield to the dispatcher so the UI can render the category
            // we just added before we start the next one. Without this,
            // all categories appear in one frame.
            await System.Windows.Application.Current.Dispatcher
                .InvokeAsync(() => { }, System.Windows.Threading.DispatcherPriority.Background);
        }
    }

    // Round 6.2b: shared builder for one category — VM + per-entry
    // wiring + IsSelected aggregation + first-category defaults.
    // Returns the fully-configured CleanerCategoryViewModel; caller
    // decides when to add it to the ObservableCollection.
    private CleanerCategoryViewModel BuildSingleCategory(
        IGrouping<FluentCleaner.Services.CategoryResolver.CategoryInfo, (CleanerEntry Entry, FluentCleaner.Services.CategoryResolver.CategoryInfo Category)> group,
        HashSet<string> saved,
        bool isFirst)
    {
        var catVm = new CleanerCategoryViewModel(group.Key.Name);
        foreach (var (entry, _) in group.OrderBy(x => x.Entry.Name, StringComparer.OrdinalIgnoreCase))
        {
            var entryVm = new CleanerEntryViewModel(entry);

            entryVm.IsSelected = saved.Count > 0
                ? saved.Contains(entry.Name)
                : entry.Default;

            entryVm.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName == nameof(CleanerEntryViewModel.IsSelected))
                    SaveSelection(entryVm);
            };

            catVm.Entries.Add(entryVm);
        }

        // Round 6.1c: re-filter visible results when category checkbox toggles
        catVm.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(CleanerCategoryViewModel.IsSelected))
                RefreshVisibleResultLines();
        };

        // Round 6.1b: aggregate checkbox + first-category defaults
        catVm.SetIsSelectedSilent(catVm.Entries.All(e => e.IsSelected));

        if (isFirst)
        {
            // Round 6.4: per user spec — first category is selected by
            // default but the tree stays collapsed. The user explicitly
            // clicks the expander chevron to see the entries. We removed
            // the IsExpanded = true line that Round 6.1b added.
            if (saved.Count == 0)
                catVm.IsSelected = true;   // fresh load — propagate to entries
        }

        return catVm;
    }

    // All the little "derived state" toggles live here so we do not forget one
    private void RefreshCategoryState()
    {
        OnPropertyChanged(nameof(IsEmpty));
        OnPropertyChanged(nameof(IsNotEmpty));
        OnPropertyChanged(nameof(HasSearchText));
        OnPropertyChanged(nameof(CanRunCleaner));
        AnalyzeCommand.NotifyCanExecuteChanged();
        RunCleanerCommand.NotifyCanExecuteChanged();
    }

    // Resets all result state before a new scan or clean run
    private void BeginResultsRun(string status)
    {
        IsBusy             = true;
        SelectedResultLine = null;
        ResultLines.Clear();
        _lastScan.Clear();
        TotalSize    = "0 B";                                                           // visible immediately so the user sees the counter start
        ScanProgress = 0;                                                               // reset progress bar to zero
        StatusText   = status;
    }

    // Snapshot the currently checked entries from the visible list
    private List<CleanerEntry> GetSelectedEntries() =>
        Categories.SelectMany(c => c.Entries).Where(e => e.IsSelected).Select(e => e.Entry).ToList();

    // Tiny helper for the search status text.
    private int CountVisibleEntries() =>
        Categories.Sum(c => c.Entries.Count);

    // --- Engine (shared by all three scopes above) --------------------------

    // Central scan method; called by single-entry, category, and full analyze flows.
    // keepDetailSelection: if true, opens the detail view for this entry after scanning.
    //
    // Round 6.1c:
    //   - sizeProgress streams per-file sizes to the matching ScanResultLine
    //     so the UI shows file counts immediately and sizes fill in live.
    //   - Cache (in _lastScan) is populated regardless of category selection;
    //     UI rendering is filtered by category.IsSelected via
    //     RefreshVisibleResultLines. Scanned but not rendered = hidden
    //     from the user but kept in memory for instant toggle.
    //
    // Round 6.6: the per-entry pipeline now has 3 stages —
    //   - Phase A: AnalyzeAsync   (path enumeration)
    //   - Phase B: ComputeSizesAsync (size syscalls)
    //   - Phase C: per-path AnalyzePathAsync  → _pathEntries cache
    // Phase C runs in-line after Phase B; each path is a single
    // IEntryStatistics.GetEntry (in-memory after the first hit) plus
    // a copy into the dictionary. No separate I/O so the 3-scanner
    // rule isn't violated.
    private async Task<ScanResult> AnalyzeEntryInternalAsync(
        CleanerEntry entry,
        IProgress<string> progress,
        bool keepDetailSelection,
        IProgress<SizeProgress>? sizeProgress = null,
        CancellationToken token = default)
    {
        RemoveScanResult(entry);        // Re-analyzing an entry should replace the old result, not stack duplicates forever

        // Build a per-file size progress that streams into the cached line.
        // Phase A (AnalyzeAsync) populates FilesToDelete; Phase B
        // (ComputeSizesAsync) emits SizeProgress per file as it
        // computes each size. The line is created lazily on first
        // size arrival so empty entries (no files found) still get a
        // result line.
        ScanResultLine? line = null;
        var sizeCallback = new Progress<SizeProgress>(sp =>
        {
            if (line is null) line = new ScanResultLine(entry.Name, 0, 0, "");
            // The result is captured by closing over `line` only;
            // TotalBytes and FormattedSize read from the same ScanResult
            // instance that Phase A returned, which Phase B mutates.
            line.Size = line.Result?.FormattedSize ?? "";
        });
        if (sizeProgress is null) sizeProgress = sizeCallback;

        // Phase A: list files (fast, no per-file size I/O).
        _pipelinePhase = "Scanning paths…";
        var result = await _cleaner.AnalyzeAsync(entry, progress, token);
        _lastScan.Add(result);
        UpdateEntrySize(entry, result.FormattedSize);

        // Phase B: compute sizes (slow, one syscall per file, streamed
        // via sizeCallback). Wire the result to the line first so the
        // callback's line.Size = line.Result?.FormattedSize expression
        // can find it.
        if (line is null && (result.FilesToDelete.Count > 0 || result.RegistryToDelete.Count > 0))
        {
            line = new ScanResultLine(entry.Name, result.FilesToDelete.Count, result.RegistryToDelete.Count,
                                      result.FormattedSize, result);
        }
        if (line is not null)
        {
            line.Result = result;
            // Trigger an initial size update (TotalBytes is 0 right now
            // — FormatBytes renders as "0 B" which the callback will
            // overwrite on each Phase B tick).
            line.Size = result.FormattedSize;
            _entryToLine[entry] = line;
        }

        // Phase B: stream sizes per file. Safe to await even on
        // entries with empty FilesToDelete (the loop is a no-op).
        _pipelinePhase = "Computing sizes…";
        await _cleaner.ComputeSizesAsync(result, sizeProgress, token);

        // Phase C: per-path detail — populates _pathEntries cache.
        // Phase D's click handler (in 6.6c) reads from this dict.
        // Each path's IEntryStatistics.GetEntry is in-memory after
        // the first hit, so this is fast even for big entries.
        _pipelinePhase = "Analyzing files…";
        await RunPhaseCAsync(result, token);

        // Re-render visible rows from cache (filtered by selection).
        RefreshVisibleResultLines();

        if (keepDetailSelection && line is not null)
            SelectedResultLine = line;

        _pipelinePhase = "";
        return result;
    }

    // Round 6.6: Phase C — per-path detail (file/dir, size). Pure
    // cache-write; no UI render. Cancels cleanly on token.
    // Existing cache entries with the same path are overwritten (handles
    // re-scan case: RemoveScanResult cleared the entry's old paths).
    private async Task RunPhaseCAsync(ScanResult result, CancellationToken token)
    {
        foreach (var path in result.FilesToDelete)
        {
            if (token.IsCancellationRequested) return;

            var entry = await _cleaner.AnalyzePathAsync(path, token);
            if (entry is not null) _pathEntries[path] = entry;
        }
    }

    // Round 6.6: Phase D lookup. Returns the cached PathEntry or null.
    // Caller (CleanerPage.xaml.cs in 6.6c) is responsible for kicking
    // EnsurePathEntryAsync if the cache misses.
    public PathEntry? GetCachedPathEntry(string path) =>
        _pathEntries.GetValueOrDefault(path);

    // Round 6.6: Phase D lazy fetch + cache. Returns null if the
    // path no longer exists. Designed to be called from the click
    // handler in CleanerPage.xaml.cs (6.6c).
    public async Task<PathEntry?> EnsurePathEntryAsync(string path, CancellationToken token = default)
    {
        if (_pathEntries.TryGetValue(path, out var cached)) return cached;

        var entry = await _cleaner.AnalyzePathAsync(path, token);
        if (entry is not null) _pathEntries[path] = entry;
        return entry;
    }

    // Round 6.6: small helper to flip the state machine and notify.
    // REMOVED in 6.6b-fixup: state machine pattern was overkill (user
    // feedback). The pipeline just sets _pipelinePhase directly.

    // Round 6.1c: rebuild ResultLines from _entryToLine cache, filtered
    // by each entry's parent category's IsSelected. Called after every
    // scan AND every category IsSelected toggle — keeps the visible list
    // in lock-step with the selection state without re-running any I/O.
    private void RefreshVisibleResultLines()
    {
        // Map each entry → its category for selection lookup.
        var entryToCategory = Categories
            .SelectMany(c => c.Entries.Select(e => (Entry: e.Entry, Category: c)))
            .ToDictionary(t => t.Entry, t => t.Category);

        ResultLines.Clear();
        foreach (var (entry, line) in _entryToLine)
        {
            if (!entryToCategory.TryGetValue(entry, out var category)) continue;
            if (!category.IsSelected) continue;        // hidden until selected

            // Lines for empty results aren't created (see AnalyzeEntry
            // gate) — already filtered.
            ResultLines.Add(line);
        }
    }

    // "Clean" without prior "Analyze"; scans on the fly before deleting.
    // Already have a result? Use it directly.
    private async Task<ScanResult> EnsureEntryScanAsync(CleanerEntryViewModel entryVm, IProgress<string> progress)
    {
        var existing = _lastScan.FirstOrDefault(r => r.Entry == entryVm.Entry);
        if (existing is not null) return existing;

        StatusText = ResourceService.Fmt("St_EntryScanningProgress", entryVm.Name);
        return await AnalyzeEntryInternalAsync(entryVm.Entry, progress, keepDetailSelection: false, sizeProgress: null);
    }

    // Shared clean loop; used by single-entry, category, and full RunCleaner flows.
    private async Task<(int count, long bytes)> CleanResultsAsync(List<ScanResult> results, IProgress<string> progress, CancellationToken token = default)
    {
        int  count = 0;
        long bytes = 0;
        int  done  = 0;
        int  total = results.Count;
        foreach (var result in results)
        {
            var (c, b) = await _cleaner.CleanAsync(result, progress, token);
            count += c;
            bytes += b;
            ScanProgress = ++done * 100.0 / total;                                  //live clean progress
            RemoveScanResult(result);
            UpdateEntrySize(result.Entry, "");
        }
        return (count, bytes);
    }

    // Convenience overload when all we have is the entry object.
    private void RemoveScanResult(CleanerEntry entry)
    {
        var existing = _lastScan.FirstOrDefault(r => r.Entry == entry);
        if (existing is not null) RemoveScanResult(existing);
    }

    // Remove a stale scan result from both backing stores; memory and visible results list.
    private void RemoveScanResult(ScanResult result)
    {
        _lastScan.Remove(result);
        // Round 6.1c: also drop from _entryToLine so a re-scan starts fresh.
        _entryToLine.Remove(result.Entry);
        // Round 6.6: invalidate _pathEntries for the deleted entry's
        // paths so a re-scan (or just-released cached entry) starts
        // from scratch. Cached paths from OTHER entries are untouched.
        // Round 6.7: ConcurrentDictionary lacks a single-arg Remove;
        // use TryRemove with a discard for the value.
        foreach (var path in result.FilesToDelete)
            _pathEntries.TryRemove(path, out _);
        var line = ResultLines.FirstOrDefault(l => l.Result == result);
        if (line is not null) ResultLines.Remove(line);
    }

    // Keep the little size label next to a checkbox in sync with the latest scan.
    private void UpdateEntrySize(CleanerEntry entry, string sizeText)
    {
        var vm = Categories.SelectMany(c => c.Entries).FirstOrDefault(e => e.Entry == entry);
        if (vm is not null) vm.SizeText = sizeText;
    }

    // After a full clean pass, all per-entry size badges are stale anyway.
    private void ClearAllEntrySizes()
    {
        foreach (var entry in Categories.SelectMany(c => c.Entries))
            entry.SizeText = "";
    }

    // Recompute the big total on the right from the current in-memory scan list.
    private void UpdateTotalsFromLastScan()
    {
        TotalSize = _lastScan.Count > 0
            ? ScanResult.FormatBytes(_lastScan.Sum(r => r.TotalBytes))
            : "";
    }

    // Build the detail panel rows from a selected result line.
    //
    // Round 6.6c: each path row carries a Phase D state. If the
    // _pathEntries cache hit, we populate ApplyEntry immediately; if
    // miss, we mark the row as Loading and fire EnsurePathEntryAsync
    // to backfill. The State property is observable so the XAML's
    // "Loading…" placeholder turns into the size once the lookup
    // returns.
    private void RebuildDetailLines(ScanResultLine? line)
    {
        DetailLines.Clear();
        if (line?.Result is not { } result) return;

        AddDetailGroup(ResourceService.Get("SuffixFiles"),    result.FilesToDelete);
        AddDetailGroup(ResourceService.Get("SuffixRegistry"), result.RegistryToDelete.Select(r => r.ToString()));
    }

    // The detail panel is just header rows plus plain text rows.
    private void AddDetailGroup(string title, IEnumerable<string> lines)
    {
        var list = lines.ToList();
        if (list.Count == 0) return;
        //header wants a capital;the raw suffix is lowercase for the "3988 files" line
        if (title.Length > 0) title = char.ToUpper(title[0]) + title[1..];
        // Round 6.7 P2: keep the named-arg 'isHeader' LOWERCASE here. The
        // DetailLine ctor's parameter is 'bool isHeader' (camelCase); the
        // auto-generated 'IsHeader' property is PascalCase. C# named-arg
        // matching should be case-insensitive, but the compiler we ran
        // into rejects 'IsHeader:' with CS1739 ("no parameter named
        // IsHeader"). Workaround: lowercase it. If you migrate to a
        // newer compiler that accepts PascalCase, this can revert.
        DetailLines.Add(new DetailLine($"{title} ({list.Count})", isHeader: true));
        foreach (var path in list)
        {
            var dl = new DetailLine(path, isHeader: false, path: path);
            var cached = GetCachedPathEntry(path);
            if (cached is not null)
            {
                // Cache hit — populate metadata immediately.
                dl.ApplyEntry(cached);
            }
            else
            {
                // Cache miss — fire-and-forget async lookup. The
                // continuation marshals back to the UI thread via the
                // captured DispatcherSynchronizationContext (we're on
                // the UI thread when RebuildDetailLines runs).
                //
                // Round 6.7 P1 fix: check t.IsFaulted FIRST. Otherwise
                // an OperationCanceledException (or any other fault)
                // in EnsurePathEntryAsync's await chain would throw
                // AggregateException from t.Result access, leaking the
                // exception as unobserved-task unhandled.
                _ = EnsurePathEntryAsync(path).ContinueWith(
                    t =>
                    {
                        if (t.IsFaulted) { dl.MarkError(); return; }
                        if (t.Result is { } e) dl.ApplyEntry(e);
                        else dl.MarkError();
                    },
                    TaskScheduler.FromCurrentSynchronizationContext());
            }
            DetailLines.Add(dl);
        }
    }

    private void SetAllSelected(bool value)
    {
        _suppressSave = true;
        foreach (var entry in Categories.SelectMany(c => c.Entries))
            entry.IsSelected = value;
        _suppressSave = false;
        SaveSelection();
    }

    // Restores every entry to its Default=True/False value from the database.
    // Uses the same suppress-save pattern as SetAllSelected to avoid N disk writes.
    private void SetAllDefaults()
    {
        _suppressSave = true;
        foreach (var entry in Categories.SelectMany(c => c.Entries))
            entry.IsSelected = entry.Entry.Default;
        _suppressSave = false;
        SaveSelection();
    }

    private void SetAllExpanded(bool value)
    {
        foreach (var cat in Categories)
            cat.IsExpanded = value;
    }

    // Round 6.3 (S3): debounced entry point. The 1,200-entry "Select None"
    // click would fire 1,200 SaveSelection calls; this collapses them
    // to one disk write after the user pauses for SaveDebounceMs.
    //
    // The caller is responsible for updating the in-memory SelectedEntries
    // set BEFORE calling this (either full re-snapshot from Categories
    // or targeted add/remove). We just schedule the disk write.
    private void RequestSaveSelection()
    {
        if (_suppressSave) return;

        if (_saveDebounceTimer is null)
        {
            _saveDebounceTimer = new System.Windows.Threading.DispatcherTimer
            {
                Interval = TimeSpan.FromMilliseconds(SaveDebounceMs),
            };
            _saveDebounceTimer.Tick += (_, _) =>
            {
                _saveDebounceTimer?.Stop();
                _appSettings.Settings.Save();
            };
        }
        _saveDebounceTimer.Stop();
        _saveDebounceTimer.Start();
    }

    // Round 6.3 (S5): coalesce rapid StatusText updates. Scan/Analyze
    // fires many short-lived progress messages; without coalescing the
    // status bar repaints dozens of times per second. The latest text
    // wins — we just overwrite pending text on every call.
    private void RequestStatusText(string text)
    {
        _pendingStatusText = text;

        if (_statusDebounceTimer is null)
        {
            _statusDebounceTimer = new System.Windows.Threading.DispatcherTimer
            {
                Interval = TimeSpan.FromMilliseconds(StatusDebounceMs),
            };
            _statusDebounceTimer.Tick += (_, _) =>
            {
                _statusDebounceTimer?.Stop();
                StatusText = _pendingStatusText;
            };
        }
        _statusDebounceTimer.Stop();
        _statusDebounceTimer.Start();
    }

    private void FlushSaveSelection()
    {
        // Force-flush used by shutdown paths. Skips the debounce.
        _saveDebounceTimer?.Stop();
        _appSettings.Settings.SelectedEntries = Categories
            .SelectMany(c => c.Entries)
            .Where(e => e.IsSelected)
            .Select(e => e.Name)
            .ToHashSet();
        _appSettings.Settings.Save();
    }

    private void SaveSelection()
    {
        // Pre-Round 6.3 callers used SaveSelection() directly. They now go
        // through FlushSaveSelection (immediate) for callers that want
        // a synchronous write (e.g. shutdown). Most paths now use
        // RequestSaveSelection (debounced) — see lines that subscribe
        // to per-entry IsSelected changes.
        FlushSaveSelection();
    }

    // Single-entry save, in think this is the only correct way to persist a checkbox toggle
    // Search decouples whats **visible* (Categories) from whats *saved* (AppSettings).
    // During a search, Categories only holds the matching subset, so writing back
    // Categories.SelectMany(...) would silently drop every entry not in the results.
    // Instead we read here the full persisted set, apply exactly one add/remove, write it back.
    // The visible list is never used as the source of truth, only the one changed row is.
    private void SaveSelection(CleanerEntryViewModel entry)
    {
        if (_suppressSave) return;

        //No custom selection saved yet >> seed from Winapp2 defaults so the first
        //manual toggle doesn't wipe every entry that was on by default
        var selected = _appSettings.Settings.SelectedEntries.Count > 0
            ? _appSettings.Settings.SelectedEntries.ToHashSet(StringComparer.OrdinalIgnoreCase)
            : _loadedEntries.Where(e => e.Default).Select(e => e.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);

        if (entry.IsSelected) selected.Add(entry.Name);
        else                  selected.Remove(entry.Name);

        // Round 6.3 (S3): in-memory update happens immediately so
        // subsequent reads see the latest state; the actual disk write
        // is debounced (RequestSaveSelection) so 1,200 quick toggles
        // coalesce into one .Save() call.
        _appSettings.Settings.SelectedEntries = selected;
        RequestSaveSelection();
    }
}

// Round 6.1c: changed from `record` to `class` so Size can update
// live as SizeProgress callbacks fire. Record positional parameters
// are init-only — could not support per-file size streaming without
// this change. CountSummary / Summary are unchanged in behavior;
// just shaped to read from properties instead of positional fields.
public partial class ScanResultLine : ObservableObject
{
    public ScanResultLine(string appName, int fileCount, int regCount, string size, ScanResult? result = null)
    {
        AppName  = appName;
        FileCount = fileCount;
        RegCount  = regCount;
        _size     = size;
        Result    = result;
    }

    public string AppName   { get; }
    public int    FileCount { get; }
    public int    RegCount  { get; }
    public ScanResult? Result { get; set; }       // settable: line is created before result is known, then wired up

    [ObservableProperty]
    private string _size;

    // "3988 files | 2 registry"
    public string CountSummary
    {
        get
        {
            var parts = new List<string>();
            if (FileCount > 0) parts.Add($"{FileCount} {ResourceService.Get("SuffixFiles")}");
            if (RegCount  > 0) parts.Add($"{RegCount} {ResourceService.Get("SuffixRegistry")}");
            return string.Join(" · ", parts);
        }
    }

    // Compact single-line used in the detail panel header
    public string Summary => FileCount > 0 || RegCount > 0
        ? $"{FileCount} {ResourceService.Get("SuffixFilesSingular")}, {RegCount} {ResourceService.Get("SuffixRegistryItems")}  {Size}"
        : ResourceService.Get("LabelCleaningComplete");
}

// Round 6.6c: DetailLine was a record; converted to ObservableObject
// so the per-path metadata (file/dir + size) can update live. Same
// pattern as ScanResultLine in 6.1c.
//
// Two kinds of rows share the class:
//   - Header rows: Text = "Files (1234)" / "Registry (5)", IsHeader=true.
//     Path/IsFile/SizeBytes are not set.
//   - Data rows: Text = the path string, IsHeader=false. IsFile/
//     IsDirectory/SizeBytes populate from the _pathEntries cache
//     (Round 6.6b). State is Loading until the cache lookup resolves.
//
// The XAML template (CleanerPage.xaml) shows the size only on data
// rows; the State field drives a "Loading…" placeholder when the
// cache misses and EnsurePathEntryAsync is in flight.
public partial class DetailLine : ObservableObject
{
    public enum PathState { Loading, Loaded, Error }

    public DetailLine(string text, bool isHeader, string path = "")
    {
        Text     = text;
        IsHeader = isHeader;
        Path     = path;
    }

    public string Text { get; }
    public bool   IsHeader   { get; }
    public string Path       { get; }
    public bool   IsNotHeader => !IsHeader;

    // Live metadata for data rows. Headers leave these at defaults.
    [ObservableProperty] private bool      _isFile;
    [ObservableProperty] private bool      _isDirectory;
    // Round 6.7 fix: NotifyPropertyChangedFor tells the source generator
    // to also call OnPropertyChanged(nameof(SizeFormatted)) whenever
    // _sizeBytes is set. Without it, the XAML `Text="{Binding SizeFormatted}"`
    // never refreshes — SizeFormatted is a get-only computed property
    // and the [ObservableProperty] generator only fires property
    // change notifications for the field's own name.
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SizeFormatted))]
    private long _sizeBytes;
    [ObservableProperty] private PathState _state = PathState.Loading;

    public string SizeFormatted => ScanResult.FormatBytes(SizeBytes);

    // Round 6.6: Phase D lookup. Caller passes the PathEntry from
    // either the _pathEntries cache hit OR the async EnsurePathEntryAsync
    // result. Sets all observable fields at once.
    public void ApplyEntry(PathEntry entry)
    {
        IsFile      = entry.IsFile;
        IsDirectory = entry.IsDirectory;
        SizeBytes   = entry.SizeBytes;
        State       = PathState.Loaded;
    }

    public void MarkError()
    {
        IsFile      = false;
        IsDirectory = false;
        SizeBytes   = 0;
        State       = PathState.Error;
    }
}

// Round 6.10: pipeline progress event (status text + percent).
// Flows from the background-thread pipeline body to the UI thread
// via IProgress<PipelineProgress>. The progress callback runs on
// the UI thread (SynchronizationContext captured at Progress<T>
// construction in AnalyzeAsync).
public record PipelineProgress(string PhaseLabel, double Percent);
