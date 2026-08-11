# Round 6 — CleanerPage Performance Optimization

> **Status**: Draft (pending user confirmation)
> **Deciders**: Project author
> **Branch**: `feature/round-6-cleanerpage-optimization`
> **Origin**: User-reported; carries forward from the WinForms `OperationsHost` discussion in `docs/PathTrie.md`

## Context

Four CleanerPage operations are time- and resource-heavy on the current WPF build:

| Operation | Where | Cost |
|---|---|---|
| **Get categories** | `CleanerPageViewModel.LoadWinapp2Async` (lines 273–302) | Per-entry `DetectionService.IsInstalled` — Win32 registry/disk hit. ~3,721 entries in bundled `Winapp2.ini` × ~21 database categories = blocking cost paid **before** any UI is shown. |
| **Analyze application** | `CleanerPageViewModel.AnalyzeSingleEntryAsync` (line 493+) + `CleaningService.AnalyzeAsync` (per entry) | Per-entry file enumeration — synchronous over the disk. UI shows aggregate counts only; no streaming. |
| **Whitelist filtering** | `CleaningService.BuildExclusions` → `IFolderWhitelist.IsProtected` | Linear prefix scan per file. 21 prefixes today; would scale linearly when user-customizable whitelist lands. |
| **Size calculation** | `_stats.GetEntry(file).Size` inline during `AnalyzeAsync` | Per-file `FileInfo.Length` syscall. Aggregates take minutes on slow disks when the user just wants the file *count* visible. |

The WinForms branch discussed and partially adopted an incremental-by-category pipeline (see `docs/PathTrie.md`); the WPF branch has not.

## Goals

1. **First category visible in <1 s** after `LoadWinapp2Async` starts. Subsequent categories stream in without blocking.
2. **File counts visible immediately** for each analyzed entry; sizes fill in lazily.
3. **Whitelist check cost drops from O(prefixes) to O(segments)** when the user-customizable whitelist lands.
4. **No regression** in 268/268 existing tests + clean DI graph (Round 5 contracts unchanged).

## Plan

Three commits. Each is independently shippable + revertable. Round 6.1 must land before 6.2 (it surfaces bugs 6.2 depends on).

### Round 6.1 — Quick wins

**Scope:** UI plumbing + cheap wins, ~half-day.

| Item | What | Why |
|---|---|---|
| **6.1a — Per-category SelectAll/None verify** | Trace the XAML `ContextMenu` binding on category rows. Currently `CleanerCategoryViewModel:22-24` defines `SelectAllCommand/None/Defaults` but the Page's `PageActions` collection at `CleanerCategoryViewModel:30-46` builds its own using `MenuSelectAll` etc. If the UI binds the category ContextMenu to `PageActions` instead of `CleanerCategoryViewModel.Actions`, the per-category commands never fire — user reports "they don't work." | Either confirms working or surfaces a real bug. |
| **6.1b — Category-level checkbox** | Add `[ObservableProperty] bool _isSelected` on `CleanerCategoryViewModel`. Toggle handler delegates to `SelectAllCommand/NoneCommand`. XAML binds the new property. | User-visible convenience; matches the [...] menu semantics. |
| **6.1c — Defer size calculation** | Split `AnalyzeAsync` into two passes: (1) enumerate files, populate `FilesToDelete`, **skip** size; (2) background `SizePassAsync` that walks `FilesToDelete` and fills `TotalBytes`. UI binds `ScanResultLine.FileCount` (immediate) and `ScanResultLine.SizeBytes` (lazy). | Decouples fast enumeration from slow stat calls. User sees "1,204 files" instantly, sizes fill in. |

**Files touched:** `CleanerCategoryViewModel.cs`, `CleanerEntryViewModel.cs`, `CleaningService.cs` (`ICleaningService.AnalyzeAsync` returns `ScanResult` — interface change), `CleanerPage.xaml` (checkbox column), `CleanerPageViewModel.cs` (size pipeline wiring).

### Round 6.2 — Incremental by-category pipeline

**Scope:** ~1–2 days. The structural change.

| Phase | What | Cost |
|---|---|---|
| **Parse** | `LoadWinapp2Async` (renamed `LoadWinapp2AndStreamAsync`): parse all INI files via `Task.WhenAll`, dedup by name. ~1 s for bundled DB. | CPU only |
| **Stream** | For each category (sequentially): `IsInstalled` filter for that slice → build `CleanerCategoryViewModel` → push to UI → invoke Analyze per selected entry → update `ScanResultLines`. UI thread only receives VM updates (Dispatcher). | Win32 hit per entry in the slice; one slice at a time |
| **First-category auto** | First category `IsExpanded = true`, entries auto-selected (WinForms precedent: matches user mental model of "I came here to clean something"). | Free |
| **Cancellation** | `CancellationToken` on the Analyze pipeline; switching categories cancels in-flight work. Currently `AnalyzeAsync` accepts a token but the UI never passes one (`CleanerPageViewModel.cs:493` uses `default`). | Negligible code change; large UX win when a category is huge |

**Files touched:** `CleanerPageViewModel.cs` (major restructure of `LoadWinapp2Async`), `CleanerCategoryViewModel.cs` (auto-expand + IsSelected), `CleaningService.cs` (streaming-friendly return type — `IAsyncEnumerable<ScanResultLine>` instead of `ScanResult`).

### Round 6.3 — PathTrie (deferred to user-customizable whitelist)

**Scope:** Design now, implement only when the prefix count grows past ~100 (today: 21).

The `PathTrie.md` design is sound. Rationale to defer:
- Current `BuiltInSystemWhitelist` has 21 prefixes → linear scan is faster than trie (trie pays for `string` allocation per segment lookup).
- Once `WhitelistEntry` becomes user-editable (ADR §Consequences), the count grows and trie wins.
- Keep `PathTrie.md` as the design doc; implement in the round that introduces user whitelist.

**Pre-work this round:** keep `PathTrie` out of Core to avoid unused infrastructure.

## Additional suggestions (not in user's list)

While reading the code I noticed a few wins that fit the same theme:

### S1. Parallel INI parsing (Round 6.2 freeby)

`LoadWinapp2Async` already iterates `foreach (var path in filePaths) allEntries.AddRange(await _parser.ParseFileAsync(path));` — sequential awaits. With Winapp2.ini + Winapp3.ini + custom path, parse time is small but the await chain is unnecessarily serial. `await Task.WhenAll(filePaths.Select(p => _parser.ParseFileAsync(p)))` parallelizes the CPU-bound parse. Net win: trivial for 3 DBs, real for users with many custom DBs.

### S2. Stream results into UI (after 6.2)

Once Analyze is `IAsyncEnumerable<ScanResultLine>`, the UI doesn't need to wait for "all files in entry" before showing the entry. Each file yields as it's found. User sees results trickle in instead of waiting for the full entry. Composes naturally with 6.2.

### S3. Batch SelectedEntries writes

`SaveEnabledState` (line ~897) writes to settings on every entry's IsSelected toggle. With 1,200 selected entries and a user clicking "Select None", this fires 1,200 writes. Coalesce via a debounced dispatcher timer (250 ms). Free with existing infrastructure.

### S4. Cache DetectionService results

`IsInstalled` per entry is repeated on every page load. The result depends only on registry keys that change on app install/uninstall (rare). Cache by entry name + ETW tick. Trivial to add; could pay off for users who reload the Cleaner page frequently.

### S5. StatusText granularity

`StatusText` is one string; rapid updates can thrash the UI. Coalesce similarly to S3.

### S6. Cancellation token plumbing

Not just for category switching — the global `_cts` already exists (`CleanerPageViewModel.cs:39`). Thread it through to all Analyze paths so Cancel button actually cancels in-flight work, not just the next one. (Round 6.2 should land this.)

## Risks

| Risk | Mitigation |
|---|---|
| **`ICleaningService.AnalyzeAsync` interface change** in 6.1c breaks existing callers (SilentRunner, CliCleanerModule). | Change signature to `Task<AnalyzeResult>` where `AnalyzeResult { ScanResult, IAsyncEnumerable<FileEntry> Sizes }`. Update 3 call sites + DI smoke test. |
| **Per-category pipeline** in 6.2 doubles complexity of `LoadWinapp2Async`. | Keep the old method as a fallback for tests; new method is the production path. |
| **Per-category checkbox** conflicts with entry-level IsSelected semantics. | Document the contract: category `IsSelected = true` means "all entries selected"; binding is two-way; entry toggles re-evaluate category state. |
| **PathTrie** is wrong if 99% of paths don't share prefixes. | Defer until data shows it's worth it. |
| **First-category auto** surprises users who want to choose. | Make it configurable in settings (`AutoSelectFirstCategory`, default true). |

## Out of scope (deferred)

- ✗ UI redesign of category tree (Pan/zoom) — separate round
- ✗ Replacing ObservableCollection with `IReadOnlyList` for less UI thrash — depends on perf measurements
- ✗ Removing `AppSettings.Instance` from `App.xaml.cs` bootstrap — orthogonal to this round
- ✗ Full async-lifetime scopes for DI — Round 5 explicitly out-of-scope

## Verification

Each round ships when:
1. `dotnet build` 0 errors
2. `dotnet test` ≥ current 268 green
3. Manual timing: first category visible < 1 s, full load < 5 s on bundled DB
4. Per-category SelectAll/None demonstrated in UI
5. DI smoke test still resolves all 13 services + 4 VMs (Round 5 contract)

## Open questions (your call)

1. **6.1a repro?** Do you have a specific repro for "SelectAll/None don't work" — or did you observe behavior suggesting it? Shapes the fix size.
2. **Auto-select first category on load?** WinForms precedent says yes. Settings toggleable, default on.
3. **Size calculation visibility during compute?** Visible-during (sizes fill in) vs only-after (size appears once entry's done). My recommendation: visible-during — feels faster even when wall-clock is identical.
5. **PathTrie now or later?** My recommendation: later (when user whitelist lands). Confirm.