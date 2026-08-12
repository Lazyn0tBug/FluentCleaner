# Round 6 — CleanerPage Performance Optimization

> **Status**: Rounds 6.1-6.12 shipped (PR open). 2-stage × 3-round pipeline with Filesystem-library-backed phase semantics. 270/270 green.
> **Deciders**: Project author
> **Branch**: `feature/round-6-cleanerpage-optimization`
> **Origin**: User-reported; carries forward from the WinForms `OperationsHost` discussion in `docs/PathTrie.md`

## Core architectural principle — leverage the existing Filesystem library

`FluentCleaner.Core/Operations/FileSystem/` is the canonical filesystem surface. **Every pipeline phase uses one of its existing types** — no rolling our own enumerator, no parallel-stat syscalls, no cache-warming dance.

| Pipeline phase | Library type used | Contract | What we get |
|---|---|---|---|
| **Phase A** — list paths for an entry | `IPathLister.ListFilesAsync(parent, pattern, ct)` | `Task<IReadOnlyList<string>>` | Async, no allocation per file. The production `FileSystemPathLister` excludes reparse points (junctions) — so `Documents → OneDrive` won't recurse into the external target. |
| **Phase B** — cumulative size for an entry | `IEntryStatistics.GetFolder(path, ct)` | `FolderStats { Exists, TotalBytes, FileCount, SubdirectoryCount }` | **One BCL `EnumerateFiles` call** walks the entire subtree in one pass and returns the cumulative byte total. No N per-file `FileInfo` constructions. Replaces the 15,159-syscall per-file loop in the OLD Phase B. |
| **Phase C** — per-path detail on demand | `IEntryStatistics.GetEntry(path)` | `EntryInfo { Exists, IsFile, IsDirectory, Size, LastModifiedUtc }` | One `FileInfo` per click (Phase D). Cheap because the click is rare. |
| **Whitelist** | `IFolderWhitelist.IsProtected(normalizedPath)` | `bool` | Prefix-match; only the path is checked, not each subdir. |

The pipeline body in `CleaningService` calls these in sequence, not in a tight loop. The previous design rolled its own per-file stat which re-instantiated 15,159 `FileInfo` objects. The correct pattern is to ask `IEntryStatistics.GetFolder` once per FileKey root.

```
Before (round 6.10 — wrong):
  foreach (var file in result.FilesToDelete) {            // 15,159 iterations
      var size = _stats.GetEntry(file).Size;              // 15,159 syscalls
      result.TotalBytes += size;
      sizeProgress.Report(...);                            // 15,159 UI events
  }

After (round 6.12 — right):
  foreach (var fk in result.Entry.FileKeys) {            // a few FileKeys
      foreach (var root in _expander.ResolvePaths(fk.Path)) {
          var stats = await Task.Run(() => _stats.GetFolder(root, token), token);
          // ONE BCL EnumerateFiles call inside GetFolder.
          // Recursive walk. Returns cumulative TotalBytes.
          if (stats.Exists) result.TotalBytes += stats.TotalBytes;
      }
  }
  sizeProgress.Report(new SizeProgress(firstPath, result.TotalBytes));  // 1 event
```

**Key insight**: the library already had `GetFolder` (recursive aggregation) — `IEntryStatistics.cs:9-11` calls it "the recursive variant", "linear in file count". The previous per-file `GetEntry` was a misuse of the library, not a library gap.

## Context

Four CleanerPage operations are time- and resource-heavy on the current WPF build:

| Operation | Where | Library type | Cost |
|---|---|---|---|
| **Get categories** | `CleanerPageViewModel.LoadWinapp2Async` | `Winapp2Parser.ParseFileAsync` (Round 1) | Per-entry `DetectionService.IsInstalled` — Win32 registry/disk hit. ~3,721 entries in bundled `Winapp2.ini` × ~21 database categories = blocking cost paid **before** any UI is shown. |
| **Analyze application — paths** | `IPathLister.ListFilesAsync` | per FileKey root | Async enumerator; one BCL call per root. Replaces 15,159-iteration sync loop. |
| **Analyze application — sizes** | `IEntryStatistics.GetFolder` | per FileKey root | **One** BCL `EnumerateFiles` call; cumulative byte total. The fix from 6.12's "use the library" rule. |
| **Whitelist filtering** | `IFolderWhitelist.IsProtected` | per path | Prefix-match; O(prefixes) per call. 21 prefixes today. |
| **Per-path detail (Phase D)** | `IEntryStatistics.GetEntry` | per click | One `FileInfo` per click; rare. |

The WinForms branch discussed and partially adopted an incremental-by-category pipeline (see `docs/PathTrie.md`); the WPF branch has not.

## Goals

1. **First category visible in <1 s** after `LoadWinapp2Async` starts. Subsequent categories stream in without blocking. *(Achieved in 6.2b.)*
2. **File counts visible immediately** for each analyzed entry; sizes fill in asynchronously. *(Achieved in 6.1c + 6.4 + 6.12.)*
3. **Whitelist check cost drops from O(prefixes) to O(segments)** when the user-customizable whitelist lands. *(Deferred — 6.3, see [PathTrie](PathTrie.md).)*
4. **No regression** in 270/270 existing tests + clean DI graph (Round 5 contracts unchanged). *(Verified after every commit.)*
5. **Three-scanner single-active pipeline** so I/O contention stays bounded and the user sees the selected category's data first. *(Round 6.10 + 6.11, design locked.)*
6. **Pipeline body runs on a thread-pool task (`Task.Run`)** with **IProgress<T> callbacks on the UI thread** to avoid "卡住了" perception. *(Round 6.10.)*
7. **Result panel refreshes between phases** (6.11) — selected render / size render / cache-fill at every phase boundary.

## Plan — what shipped

| Round | Title | Commit | Status |
|---|---|---|---|
| **6.1** | UI plumbing: category checkbox + auto-select first + async size streaming + selective UI rendering | `de376cb` | ✅ shipped |
| **6.2** | Structural: parallel INI parsing + per-category pipeline + single-flight cancellation | `cd21f2c` | ✅ shipped |
| **6.3** | Coalescing: debounced `SelectedEntries` writes + status text coalescing | `b92c166` | ✅ shipped |
| **6.4** | Three reported bugs fixed: separate list+size, dedupe XAML, add category checkbox | `5c788d6` | ✅ shipped |
| **6.5** | Menu wiring: `PageAction` Click routed to `OnClick` (per-category menu items work); stop auto-expanding first category | `98bcc04` | ✅ shipped |
| **6.6** | 2-stage × 3-round pipeline: phase 1 selected (render) + phase 2 unselected (cache) | `1271660` + `ec908aa` (refactor to 2-stage per user spec) | ✅ shipped |
| **6.7** | Code review fixes P1+P2 (P1: unobserved exception, ConcurrentDictionary; P2: dead code removal, pre-commit hook, WPF gotcha comment) | `41a4420` | ✅ shipped |
| **6.8** | Fix `SizeFormatted` binding — `[NotifyPropertyChangedFor]` on `SizeBytes` so the size text refreshes | `e3c500c` | ✅ shipped |
| **6.9** | Revert (still on UI dispatcher) → 6.10 background-thread pipeline | `9066b71` (revert) | reverted |
| **6.10** | Background-thread pipeline via `Task.Run` + IProgress<T> | `ec908aa` | ✅ shipped |
| **6.11** | Refresh result panel between phases (the "render" step) | `79ee850` | ✅ shipped |
| **6.12** | Use `IEntryStatistics.GetFolder` for cumulative size (the library's recursive aggregation; one BCL EnumerateFiles call replaces 15,159 per-file syscalls) | `446744e` | ✅ shipped |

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

### Round 6.6 — 2-stage × 3-round pipeline (shipped)

- **2-stage pipeline per user spec**: stage 1 = selected categories (render), stage 2 = unselected categories (cache). Each stage runs the 3 scanners in sequence (category → pathsize → files).
- **Background-thread body via `Task.Run`** so the UI thread stays free during the scan. `IProgress<T>` callbacks auto-marshal to the captured UI `SynchronizationContext` (constructed on the UI thread at `AnalyzeAsync` entry).
- **Result panel refreshes between phases** (6.11) — explicit `RefreshVisibleResultLinesOnUiAsync` between Phase A and Phase B, so the user sees entries appear in real time, not at the very end.
- **2 bridge helpers**: `RefreshVisibleResultLinesOnUiAsync` and `UpdateTotalsFromLastScanOnUiAsync` — `Task.Run`-style async dispatching to the UI thread without blocking the message pump.
- **Cache writes (background thread) use lock**: `_lastScan.Add` and `_entryToLine[…] = …` are guarded by `lock(_lastScan)` / `lock(_entryToLine)` so the UI thread's reads via the IProgress callbacks don't race.

### Round 6.7 — Code review fixes (shipped)

- **P1 (unobserved exception)**: `EnsurePathEntryAsync` continuation checks `t.IsFaulted` first; on fault, `MarkError()` instead of letting `AggregateException` escape unobserved.
- **P1 (ConcurrentDictionary)**: `_pathEntries` changed from `Dictionary<>` to `ConcurrentDictionary<>`. Caller switched from `_pathEntries.Remove(path)` to `_pathEntries.TryRemove(path, out _)`.
- **P2 (dead code removal)**: deleted `ValidatePathAsync` from `ICleaningService` + `CleaningService` + 3 unit tests. Was never called by the VM; same signal conveyed by `AnalyzePathAsync` returning null on missing path.
- **P2 (pre-commit hook)**: `.git/hooks/pre-commit` rejects staged `*.swp` files. Tested by force-adding a `.swp` and committing.
- **P2 (WPF gotcha comment)**: lowercase `isHeader:` documented — compiler rejects `IsHeader:` (CS1739) in this version; workaround is lowercase.

### Round 6.8 — SizeFormatted binding fix (shipped)

- **Bug: per-line `Size` text never refreshed**: `[NotifyPropertyChangedFor(nameof(SizeFormatted))]` added to `_sizeBytes` so the source generator fires `OnPropertyChanged(nameof(SizeFormatted))` whenever `SizeBytes` is set. Without it, `SizeFormatted` (a get-only computed property) never sees the change.

### Round 6.9 — Revert (shipped)

- **Reverted 6.9 (per-entry A→B→C interleaved) because it kept the pipeline on the UI dispatcher.** The await chain released the message pump during I/O, but the synchronous parts AND the I/O continuations still ran on the UI thread — the "卡住了" perception came from this. New commit (6.10) puts the body in `Task.Run` to truly decouple.

### Round 6.10 — Background-thread pipeline (shipped)

- `await Task.Run(async () => { ... RunThreeRoundsAsync(...) ... }, cts.Token)` keeps the pipeline body on a thread-pool task. The await inside stays on the thread pool (no `SynchronizationContext` capture inside `Task.Run`).
- `IProgress<PipelineProgress>` and `IProgress<SizeProgress>` — created on the UI thread in `AnalyzeAsync` so the captured `SynchronizationContext` is the UI dispatcher; `.Report` auto-marshals.

### Round 6.11 — Refresh result panel between phases (shipped)

- `RunThreeRoundsAsync` calls `RefreshVisibleResultLinesOnUiAsync()` and `UpdateTotalsFromLastScanOnUiAsync()` between every phase boundary (Phase A → B, Phase B → C, Phase C → done). 6 round-trips per full Analyze call.
- The user now sees the result panel populate as each phase completes — not just at the very end.

### Round 6.12 — Use `IEntryStatistics.GetFolder` for cumulative size (shipped)

- **Bug fix per user feedback**: "IEntryStatistics.GetFolder walks the tree in ONE BCL enumerator call; the per-file `GetEntry` loop was 15,159 individual `FileInfo` constructions for the Microsoft Edge Caches entry."
- **`ComputeSizesAsyncInternal`** now calls `_stats.GetFolder(root, token)` per `FileKey` root path via `Task.Run` (GetFolder is sync). Cumulative `TotalBytes` lands in `Result.TotalBytes`. One `IProgress<SizeProgress>` event per result (not per file) carrying the final cumulative.
- **VM `OnSizeProgress` callback** updates `line.Size` from `Result.TotalBytes` (cumulative) instead of whichever file's stat happened to fire last — fixes the "12 files, 0 B" display bug (the old code overwrote `Size` per-file, and the last file's stat happened to be 0 bytes).
- **FakeEntryStatistics.GetFolder** implemented (was throwing `NotSupportedException: CleaningService doesn't use GetFolder`); aggregates `Setup`-ed files under the queried path.
- Tests updated: `SetupCalls` assertion removed (Phase B no longer uses per-file `GetEntry`); validates `TotalBytes == 300` via `GetFolder` instead.

---

## Round 6.6 — 2-stage × 3-round pipeline (design)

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

### Library backing per phase

Each phase delegates to the Filesystem library — no rolling our own enumerator or stat-loop:

| Phase | Library type | Method | Why |
|---|---|---|---|
| **A** | `IPathLister` | `ListFilesAsync(parent, pattern, ct)` | Async enumerator. Excludes reparse points. The `FakePathLister` in tests returns the same file list as production. |
| **B** | `IEntryStatistics` | `GetFolder(path, ct)` | **Recursive** size aggregation. One BCL `EnumerateFiles` call per FileKey root. The `FakeEntryStatistics.GetFolder` aggregates `Setup`-ed files under the queried path. |
| **C** | `IEntryStatistics` | `GetEntry(path)` | One `FileInfo` per click (Phase D). Cheap because clicks are rare. |
| **D** | `IEntryStatistics` | `GetEntry(path)` → `PathEntry` | Same as C; the click handler reads from `_pathEntries` cache when warm, or calls `GetEntry` + caches. |

### Why this fixes the size display bug

Round 6.10's per-file `GetEntry` produced per-file `SizeProgress` events. The VM's `OnSizeProgress` callback was:

```csharp
// Round 6.10 — buggy: overwrites per-file
foreach (var kv in _entryToLine)
    if (kv.Value.Result?.FilesToDelete.Contains(sp.Path) == true)
    {
        kv.Value.Size = ScanResult.FormatBytes(sp.SizeBytes);  // ← file's size, not cumulative!
        break;
    }
```

The line's `Size` was the last file's stat. If the 15,159th file was 0 bytes (stale path from Phase A), the user saw "Microsoft Edge Autofill Data — 12 files, 0 B". Race.

Round 6.12's fix uses `GetFolder` (cumulative `TotalBytes`) and one `SizeProgress` event carrying the final total. The VM's `OnSizeProgress` now:

```csharp
// Round 6.12 — correct: cumulative total
if (_entryToLine.TryGetValue(sp.Entry, out var line))
    line.Size = ScanResult.FormatBytes(sp.SizeBytes);   // TotalBytes-derived
```

The user sees "Microsoft Edge Caches — 8.5 KB" only if the actual cumulative size is 8.5 KB (a nearly-empty cache directory). With 15,159 real files it shows MB or GB, not 8.5 KB.

### Design decisions

| Decision | Choice | Rationale |
|---|---|---|
| Scanner scope | **One scanner at a time** | Avoids I/O contention on HDD; SSD parallelism isn't worth the complexity. |
| Pipeline phase ordering | **Phase 1 selected → Phase 2 unselected → Idle** | User mental model: "I see selected first; rest caches in the background." |
| Cancellation | **Single CTS per pipeline run** | Simpler than per-stage CTS; user toggle sets new, queues restart. |
| Queue on user toggle mid-pipeline | **Yes — flag-based** | `BeginScan()` cancels current, sets `_phase2Pending`. Pipeline checks the flag at each stage boundary. |
| Phase D validation | **`File.Exists` on click, async** | One cheap syscall; if missing, invalidate cache + re-run Phase C for that single path. |
| Cache storage | **In-memory for all three caches** | Session-scoped work; disk cache adds invalidation complexity without reward. |
| **Phase B size** | **`IEntryStatistics.GetFolder`** | One BCL call per FileKey root; cumulative `TotalBytes`. Replaces 15,159 per-file `GetEntry` calls. **Library was already there — was a misuse, not a library gap.** |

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

The pipeline body runs on a thread-pool task (Task.Run) so the UI thread stays free. `IProgress<T>` callbacks were created on the UI thread (in `AnalyzeAsync`'s scope), so they auto-marshal.

```newcsharp
public string ScannerLabel => _scannerState switch {
    ScannerState.Idle             => "",
    ScannerState.ScanningCategory => "Scanning paths…",
    ScannerState.ScanningSize      => "Computing sizes…",
    ScannerState.ScanningFiles     => "Analyzing files…",
};
```

(Updated 6.10: dropped the `ScannerState` enum; replaced with a single `string _pipelinePhase` field set directly. User feedback: state-machine was overkill for a sequential pipeline.)

### Pipeline implementation sketch

```newcsharp
private async Task RunThreeRoundsAsync(
    List<CleanerEntry> entries, double progressBase, double totalSpan,
    IProgress<SizeProgress> sizeProgress, IProgress<PipelineProgress> pipelineProgress,
    CancellationToken token)
{
    if (entries.Count == 0) return;

    // Phase A — IPathLister.ListFilesAsync per entry.
    var results = new List<ScanResult>(entries.Count);
    for (int i = 0; i < entries.Count; i++) {
        if (token.IsCancellationRequested) return;
        var result = await ScanEntryPathsCoreAsync(entries[i], token);
        results.Add(result);
        lock (_lastScan) _lastScan.Add(result);
        lock (_entryToLine) _entryToLine[result.Entry] = new ScanResultLine(...);
        pipelineProgress.Report(new PipelineProgress("Scanning paths…", ...));
    }
    await RefreshVisibleResultLinesOnUiAsync();   // 6.11: render panel between phases

    // Phase B — IEntryStatistics.GetFolder per entry (one BCL EnumerateFiles each).
    for (int i = 0; i < results.Count; i++) {
        if (token.IsCancellationRequested) return;
        await ComputeEntrySizesCoreAsync(results[i], sizeProgress, token);
        pipelineProgress.Report(new PipelineProgress("Computing sizes…", ...));
    }
    await RefreshVisibleResultLinesOnUiAsync();
    await UpdateTotalsFromLastScanOnUiAsync();

    // Phase C — IEntryStatistics.GetEntry per path (Phase D data).
    for (int i = 0; i < results.Count; i++) {
        if (token.IsCancellationRequested) return;
        await AnalyzeEntryPathsCoreAsync(results[i], token);
        pipelineProgress.Report(new PipelineProgress("Analyzing files…", ...));
    }
    await RefreshVisibleResultLinesOnUiAsync();
}
```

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

### Files touched (Round 6.6 → 6.12)

- `ICleaningService.cs` — add `AnalyzePathAsync`, `ValidatePathAsync` (6.6); **Phase B** switched to `IEntryStatistics.GetFolder` (6.12)
- `CleaningService.cs` — implement both (6.6); **Phase B** uses `_stats.GetFolder` via `Task.Run` (6.12)
- `Core/Models/ScanResult.cs` — add `PathEntry` record
- `CleanerPageViewModel.cs` — `_pathEntries` cache, `ScannerState` (later replaced with `_pipelinePhase`), pipeline orchestration, Phase D handler, `EnsurePathEntryAsync`, `OnSizeProgress` corrected (6.12)
- `CleanerPage.xaml.cs` — wire DetailLines to the new state
- `CleanerPage.xaml` — DetailLines template updated; `SizeFormatted` binding fixed (6.8)
- Tests: add tests for `AnalyzePathAsync`; **FakeEntryStatistics.GetFolder** real impl (6.12); `CleaningServiceTests` updated for cumulative TotalBytes (6.12)

### Verification (Round 6.6 → 6.12)

Each step ships when:
1. `dotnet build` 0 errors
2. `dotnet test` ≥ 270 green
3. Phase 1 selected render verified (ResultLines populates between phases)
4. Phase 2 unselected cache verified (`_pathEntries` populated; nothing visible)
5. Phase D click loads from cache in <50 ms; validation miss triggers single-path refresh
6. DI smoke test still resolves all 13 services + 4 VMs
7. Cumulative size for 15,159-file entries is correct (no more 8.5 KB / 0 B races)

### Risks

| Risk | Mitigation |
|---|---|
| Pipeline gets stuck in a stage due to I/O hang | Single CTS with periodic `token.ThrowIfCancellationRequested()` between iterations of each stage loop. Cancel button cancels the entire pipeline. |
| `PathEntry` cache grows unbounded | Cap at ~10K entries with LRU eviction (deferred — likely unnecessary in practice). |
| Phase D validation miss in a tight loop | Phase D re-trigger is per-click; no batching needed. |
| The "single active" rule + the existing per-entry Analyze path collide | Round 6.5 already merged category-level scan with per-entry `AnalyzeAsync`. Round 6.6 replaces per-entry with per-path inside the same scanner loop. |
| **Pipeline runs on background thread** (Round 6.10) | `Task.Run` body, `ConfigureAwait(false)` on each await inside, `IProgress<T>` marshals back. `Dispatcher.InvokeAsync` only for the ObservableCollection updates between phases. |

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

## Verification (cumulative across 6.1–6.12)

Each round ships when:
1. `dotnet build` 0 errors
2. `dotnet test` ≥ 270 green (incremented to 270 after 6.6's new tests)
3. Manual timing: first category visible < 1 s; full pipeline < 5 s on bundled DB
4. Per-category menu (`SelectAll/None/Defaults`) demonstrated working
5. Phase 1 / Phase 2 / Phase D demonstrated via UI pass
6. DI smoke test still resolves all 13 services + 4 VMs
7. Cumulative size for 15,159-file entries is correct (Phase B uses `IEntryStatistics.GetFolder`)

## Open questions (resolved)

1. **6.1a repro**: User confirmed no specific repro; treated as feature add (landed in 6.5).
2. **Auto-select first category**: Yes, default-on, no setting (landed in 6.1b, removed in 6.5 per user).
3. **Size visibility**: visible-during-compute, streamed (landed in 6.1c; refined in 6.4 to Phase A + B split; fixed in 6.12 to use `IEntryStatistics.GetFolder`).
4. **PathTrie**: later, when user whitelist lands.
5. **Round 6.6 phase4 scope**: lazy compute + cache (Option C).
6. **Round 6.6 cache storage**: in-memory.
7. **Round 6.6 scanner scope**: all categories' paths, render-selected-first.
8. **Validation on click**: every click; no debounce.
9. **Phase 2 sequential after Phase 1**: yes (single-active rule).
10. **Phase B size implementation**: `IEntryStatistics.GetFolder` (6.12) — one BCL call replaces N per-file syscalls; was a library misuse, not a library gap.