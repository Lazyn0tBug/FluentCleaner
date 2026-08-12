# Round 6 — CleanerPage Performance Optimization

> **Status**: Rounds 6.1-6.5 shipped (PR open); 6.6 (3-scanner pipeline) design locked, awaiting implementation kickoff.
> **Deciders**: Project author
> **Branch**: `feature/round-6-cleanerpage-optimization`
> **Origin**: User-reported; carries forward from the WinForms `OperationsHost` discussion in `docs/PathTrie.md`

## Context

Four CleanerPage operations are time- and resource-heavy on the current WPF build:

| Operation | Where | Cost |
|---|---|---|
| **Get categories** | `CleanerPageViewModel.LoadWinapp2Async` | Per-entry `DetectionService.IsInstalled` — Win32 registry/disk hit. ~3,721 entries in bundled `Winapp2.ini` × ~21 database categories = blocking cost paid **before** any UI is shown. |
| **Analyze application** | `CleaningService.AnalyzeAsync` (per entry) | Per-entry file enumeration — synchronous over the disk. UI shows aggregate counts only; no streaming. |
| **Whitelist filtering** | `CleaningService.BuildExclusions` → `IFolderWhitelist.IsProtected` | Linear prefix scan per file. 21 prefixes today; would scale linearly when user-customizable whitelist lands. |
| **Size calculation** | `_stats.GetEntry(file).Size` | Per-file `FileInfo.Length` syscall. Aggregates take minutes on slow disks when the user just wants the file *count* visible. |

The WinForms branch discussed and partially adopted an incremental-by-category pipeline (see `docs/PathTrie.md`); the WPF branch has not.

## Goals

1. **First category visible in <1 s** after `LoadWinapp2Async` starts. Subsequent categories stream in without blocking. *(Achieved in 6.2b.)*
2. **File counts visible immediately** for each analyzed entry; sizes fill in asynchronously. *(Achieved in 6.1c + 6.4.)*
3. **Whitelist check cost drops from O(prefixes) to O(segments)** when the user-customizable whitelist lands. *(Deferred — 6.3, see [PathTrie](PathTrie.md).)*
4. **No regression** in 268/268 existing tests + clean DI graph (Round 5 contracts unchanged). *(Verified after every commit.)*
5. **Three-scanner single-active pipeline** so I/O contention stays bounded and the user sees the selected category's data first. *(Round 6.6, design locked.)*

## Plan — what shipped, what's next

| Round | Title | Commit | Status |
|---|---|---|---|
| **6.1** | UI plumbing: category checkbox + auto-select first + async size streaming + selective UI rendering | `de376cb` | ✅ shipped |
| **6.2** | Structural: parallel INI parsing + per-category pipeline + single-flight cancellation | `cd21f2c` | ✅ shipped |
| **6.3** | Coalescing: debounced `SelectedEntries` writes + status text coalescing | `b92c166` | ✅ shipped |
| **6.4** | Three reported bugs fixed: separate list+size, dedupe XAML, add category checkbox | `5c788d6` | ✅ shipped |
| **6.5** | Menu wiring: `PageAction` Click routed to `OnClick` (per-category menu items work); stop auto-expanding first category | `98bcc04` | ✅ shipped |
| **6.6** | 3-scanner single-active pipeline: category → pathsize → files; phase 1 selected (render) + phase 2 unselected (cache); phase D on-click with validation-refresh | — | 🔲 next |

### Round 6.1 — UI plumbing (shipped)

- **`CleanerCategoryViewModel.IsSelected`** ObservableProperty. Toggling propagates to every entry via `partial void OnIsSelectedChanged`. `[...]` menu's SelectAll/SelectNone/SelectDefaults now flow through `IsSelected`. `SetIsSelectedSilent` writes the backing field directly (with `MVVMTK0034` suppressed) for the visual-state-only path.
- **First category auto-selected on fresh load**, no saved selection. Saved selection still wins per-entry.
- **`ScanResult.SizeByFile`** + **`SizeProgress`** record. **`ICleaningService.AnalyzeAsync`** gained `IProgress<SizeProgress>?` parameter.
- **`ScanResultLine`** converted from `record` to `ObservableObject` class so `Size` can update live.
- **`RefreshVisibleResultLines`** rebuilds `ResultLines` from `_entryToLine`, filtered by `category.IsSelected`.
- **`AnalyzeCategoryAsync`** scans ALL entries regardless of `IsSelected` (per user's clarified vision: "未选择的内容也会扫描和计算，但不渲染").

### Round 6.2 — Structural (shipped)

- **Parallel INI parsing** (S1): `LoadWinapp2Async` uses `Task.WhenAll(filePaths.Select(p => _parser.ParseFileAsync(p)))` instead of sequential `foreach await`.
- **Per-category pipeline**: `RebuildCategories` splits into `BuildSingleCategory` (pure builder) + sync `RebuildCategories` (search path) + async `StreamBuildCategoriesAsync` (initial-load path). The async variant yields to the dispatcher (`DispatcherPriority.Background`) between categories so the first one renders before the rest finish.
- **Single-flight cancellation** (`BeginScan()` helper): cancels any in-flight scan/clean and starts a new one.

### Round 6.3 — Coalescing (shipped)

- **Debounced `SelectedEntries` writes** (S3): `RequestSaveSelection()` schedules a 250 ms `DispatcherTimer`; the timer's Tick handler fires one `.Save()` call. In-memory `SelectedEntries` updates synchronously; only the disk write is deferred. `FlushSaveSelection()` retained for shutdown paths.
- **StatusText coalescing** (S5): `RequestStatusText(text)` writes `_pendingStatusText` and schedules a 50 ms timer; latest wins.

### Round 6.4 — Three reported bugs (shipped)

- **Bug 1 — list + size loaded synchronously**: Split `ICleaningService.AnalyzeAsync` into Phase A (list, no size I/O) + Phase B (sizes, streamed via `SizeProgress`). Periodic `Task.Yield` in Phase B so the `IProgress<T>` callback fires + UI repaints. Periodic access to `File.Exists` removed — files that vanished between phases are now honestly reported with size 0 (Clean step surfaces the error).
- **Bug 2 — duplicate `TextBlock Text="{Binding Size}"` in `ScanResultLine` DataTemplate**: removed the first; second is the intended display.
- **Bug 3 — no category checkbox in UI**: added `CheckBox` in `Expander.Header` Grid (column 0, before the Name TextBlock). Button column shifted from 1 to 2. `IsChecked="{Binding IsSelected, Mode=TwoWay}"` binds to `CleanerCategoryViewModel.IsSelected`.

### Round 6.5 — Menu wiring + no auto-expand (shipped)

- **Per-category `[...]` menu items (SelectAll/None/Defaults, Analyze, Clean) now work.** Root cause: `PageActionMenuItemStyle` set `Header` and `IsEnabled` but never wired `Click`. Fix: `EventSetter` on `MenuItem.Click` → `AppResources.OnPageActionClick` (instance method on the XAML's code-behind; reads `MenuItem.DataContext` as `PageAction` and invokes `OnClick`). Required creating `AppResources.xaml.cs` as the XAML's code-behind.
- **First category no longer auto-expands.** Removed `IsExpanded = true` from `BuildSingleIsSelected`. The constructor was already default-false.

---

## Round 6.6 — 3-scanner single-active pipeline (design)

### Architecture

Three scanners, **only one active at a time**. Others wait (or enqueue if user toggles mid-scan). Avoids I/O contention; gives the user a clear "what's happening now" status.

```
┌─ Phase 1 (selected categories) ────────────────────────────────────┐
│ ┌─ category ─► render paths (ResultLines visible)                  │
│  ┌─ pathsize ─► render sizes live for selected paths             │
│  ┌─ files    ─► cache _pathEntries for selected paths             │
└────────────────────────────────────────────────────────────────────┘
   │
   ▼ (pipeline continuation, single CTS)
┌─ Phase 2 (unselected categories) ──────────────────────────────────┐
│  ┌─ category ─► cache only                                          │
│  ┌─ pathsize ─► cache only                                          │
│  ┌─ files    ─► cache _pathEntries for unselected paths           │
└────────────────────────────────────────────────────────────────────┘
   │
   ▼
ScannerState.Idle
   │
   ▼ (on user click — Phase D, parallel to pipeline)
┌─ Phase D ────────────────────────────────────────────────────────┐
│  load _pathEntries[clickedPath]                                   │
│  ValidatePathAsync(clickedPath) ─► exists?                       │
│     ├─ yes: render DetailLines immediately                        │
│     └─ no:  invalidate _pathEntries[clickedPath], schedule       │
│             single-path Phase C re-run, then render               │
└────────────────────────────────────────────────────────────────────┘
```

### Design decisions

| Decision | Choice | Rationale |
|---|---|---|
| Scanner scope | **One scanner at a time** | Avoids I/O contention on HDD; SSD parallelism isn't worth the complexity. |
| Pipeline phase ordering | **Phase 1 selected → Phase 2 unselected → Idle** | User mental model: "I see selected first; rest caches in the background." |
| Cancellation | **Single CTS per pipeline run** | Simpler than per-stage CTS; user toggle sets new, queues restart. |
| Queue on user toggle mid-pipeline | **Yes — flag-based** | `BeginScan()` cancels current, sets `_phase2Pending`. Pipeline checks the flag at each stage boundary. |
| Phase D validation | **`File.Exists` on click, async** | One cheap syscall; if missing, invalidate cache + re-run Phase C for that single path. |
| Cache storage | **In-memory for all three caches** | Session-scoped work; disk cache adds invalidation complexity without reward. See [Cache decisions](#cache-decisions). |

### Data shapes

```newcsharp
// New in Core/Models/ScanResult.cs
public record PathEntry(string Path, bool IsFile, bool IsDirectory, long SizeBytes);
// ChildCount deliberately omitted in v1 — saves a full directory enumeration per folder. Folder listing is a separate drill-down (future round).

// DetailLines as ObservableObject (same pattern as Round 6.1c's ScanResultLine)
public partial class DetailLine : ObservableObject {
 public string Path { get; }
    public bool   IsFile    { get; }
    public bool   IsDir     { get; }
    public long   SizeBytes { get; set; }
    public string SizeFormatted => FormatBytes(SizeBytes);
    public PathEntryState State { get; set; }   // Pending | Loaded | Error
}
```

### Service additions

```newcsharp
// ICleaningService.cs
Task<PathEntry> AnalyzePathAsync(string path, CancellationToken token = default);
Task<bool>      ValidatePathAsync(string path, CancellationToken token = default);
```

### VM state machine

```newcsharp
public enum ScannerState { Idle, ScanningCategory, ScanningSize, ScanningFiles }
[ObservableProperty] private ScannerState _scannerState = ScannerState.Idle;

public string ScannerLabel => _scannerState switch {
 ScannerState.Idle            => "",
 ScannerState.ScanningCategory => "Scanning paths…",
    ScannerState.ScanningSize     => "Computing sizes…",
    ScannerState.ScanningFiles    => "Analyzing files…",
};
```

### Pipeline implementation sketch

```newcsharp
private async Task RunScannerPipelineAsync()
{
    // Phase 1: selected
    foreach (var entry in SelectedEntries())
        {
            SetScannerState(ScannerState.ScanningCategory);
            await ScanCategoryPathsAsync(entry);   // + render selected paths
        }
    foreach (var path in SelectedPaths())
        {
            SetScannerState(ScannerState.ScanningSize);
            await ComputeSizeAsync(path);          // + render selected sizes live
        }
    foreach (var path in SelectedPaths())
        {
            SetScannerState(ScannerState.ScanningFiles);
            await AnalyzeFileAsync(path);          // cache only
        }

    // Phase 2: unselected (only after Phase 1 fully done)
    foreach (var entry in UnselectedEntries())
        {
            SetScannerState(ScannerState.ScanningCategory);
            await ScanCategoryPathsAsync(entry);   // cache only
        }
    // ... same for pathsize + files ...

    SetScannerState(ScannerState.Idle);
}
```

The "single active" property falls out of the synchronous `foreach` loops — the next scanner can't start until the previous returns.

### Cache decisions

**In-memory for all three caches**:

| Criterion | In-memory | Disk file |
|---|---|---|
| Access latency | µs (dict lookup) | ms (file I/O + deserialize) |
| Survives app close | No | Yes |
| Survives app upgrade | No | No (schema changes anyway) |
| Invalidation complexity | Reset on rescan | Reset + file delete on upgrade |
| Memory cost | ~100 bytes/PathEntry × clicked paths | ~0 RAM, but I/O |
| Worst case | 100K clicked paths → ~10MB | — |

**Why in-memory wins**:
1. Phases are session-scoped — user refreshes each session; stale cross-session data is risky on upgrade.
2. Phase D's whole point is *instant* click — file I/O on click defeats the "from cache, render" guarantee.
3. Invalidation is trivial — `_pathEntries.Clear()` on rescan. No "is this cache file from an old version?" check.
4. Memory is bounded by user behavior — cache size = paths the user actually clicked, not paths we pre-scanned.

When disk would win (not now): if we wanted to ship "Resume where you left off" — restore last scan + path cache on app launch. That's a future feature.

### Cancellation contract

- User toggles selection while pipeline running → `BeginScan()` is called; current CTS cancels; new pipeline starts from scratch
- User clicks Cancel button → cancels current pipeline (all stages)
- Phase D validation miss → does NOT cancel the pipeline; just invalidates one cache entry

### Files touched (Round 6.6)

- `ICleaningService.cs` — add `AnalyzePathAsync`, `ValidatePathAsync`
- `CleaningService.cs` — implement both
- `Core/Models/ScanResult.cs` — add `PathEntry` record
- `CleanerPageViewModel.cs` — `ScannerState`, `_pathEntries`, pipeline orchestration, Phase D handler
- `CleanerPage.xaml.cs` — wire DetailLines to the new state
- `CleanerPage.xaml` — DetailLines template updated
- Tests: add tests for `AnalyzePathAsync` (FakeEntryStatistics stub for ChildCount-free path)

### Verification (Round 6.6)

Each step ships when:
1. `dotnet build` 0 errors
2. `dotnet test` ≥ current 268 green
3. Phase 1 selected render verified (ResultLines populates)
4. Phase 2 unselected cache verified (`_pathEntries` populated; nothing visible)
5. Phase D click loads from cache in <50 ms; validation miss triggers single-path refresh
6. DI smoke test still resolves all 13 services + 4 VMs (Round 5 contract)

### Risks

| Risk | Mitigation |
|---|---|
| Pipeline gets stuck in a stage due to I/O hang | Single CTS with periodic `token.ThrowIfCancellationRequested()` between iterations of each stage loop. Cancel button cancels the entire pipeline. |
| `PathEntry` cache grows unbounded | Cap at ~10K entries with LRU eviction (deferred — likely unnecessary in practice). |
| Phase D validation miss in a tight loop | Phase D re-trigger is per-click; no batching needed. |
| The "single active" rule + the existing per-entry Analyze path collide | Round 6.5 already merged category-level scan with per-entry `AnalyzeAsync`. Round 6.6 replaces per-entry with per-path inside the same scanner loop. |

---

## Additional suggestions (status)

### Shipped
- **S1** Parallel INI parsing — landed in 6.2a.
- **S3** Debounced `SelectedEntries` writes — landed in 6.3.
- **S5** StatusText coalescing — landed in 6.3.

### Deferred
- **S2** Stream results into UI — landed in 6.1c (per-file `SizeProgress`) and 6.4 (Phase A + B split).
- **S4** Cache `DetectionService.IsInstalled` per entry — ETW tick invalidation adds complexity; not pursued.
- **S6** Cancellation plumbing — landed in 6.2c as `BeginScan()` helper. Round 6.6 extends it to the pipeline state machine.

---

## Out of scope (deferred)

- ✗ UI redesign of category tree (Pan/zoom) — separate round
- ✗ Replacing ObservableCollection with `IReadOnlyList` for less UI thrash — depends on perf measurements
- ✗ Removing `AppSettingsInstance` from `App.xaml.cs` bootstrap — orthogonal to this round
- ✗ Full async-lifetime scopes for DI — Round 5 explicitly out-of-scope
- ✗ PathTrie (Round 6.3 in original plan) — wait for user whitelist to land
- ✗ Folder drill-down (Phase E) — Phase D's `ChildCount` deferred; full child listing is a separate round
- ✗ Disk-backed path cache — not pursuing without a "Resume where you left off" feature

---

## Verification (cumulative across 6.1–6.6)

Each round ships when:
1. `dotnet build` 0 errors
2. `dotnet test` ≥ 268 green (incremented to 268 after 6.1 with the new tests)
3. Manual timing: first category visible < 1 s; full pipeline < 5 s on bundled DB
4. Per-category menu (`SelectAll/None/Defaults`) demonstrated working
5. Phase 1 / Phase 2 / Phase D demonstrated via UI pass
6. DI smoke test still resolves all 13 services + 4 VMs

## Open questions (resolved)

1. **6.1a repro**: User confirmed no specific repro; treated as feature add (landed in 6.5).
2. **Auto-select first category**: Yes, default-on, no setting (landed in 6.1b, removed in 6.5 per user).
3. **Size visibility**: visible-during-compute, streamed (landed in 6.1c; refined in 6.4 to Phase A + B split).
4. **PathTrie**: later, when user whitelist lands.
5. **Round 6.6 phase4 scope**: lazy compute + cache (Option C).
6. **Round 6.6 cache storage**: in-memory.
7. **Round 6.6 scanner scope**: all categories' paths, render-selected-first.
9. **Validation on click**: every click; no debounce.
10. **Phase 2 sequential after Phase 1**: yes (single-active rule).