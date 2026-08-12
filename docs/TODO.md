# TODO — FluentCleaner.WinForms

> Logged during code reviews. Each item has: severity, origin, action plan, and which phase should address it.

## High priority (P1) — should fix before merge

### [Phase 6 review] OnSearch uses `_statusLabel.Tag` as hidden state
- **File**: `FluentCleaner.WinForms/Forms/CustomForm.cs:112,120` *(also mirrored in `Controls/CustomControl.cs`)*
- **Severity**: P1
- **Problem**: `Tag` is `object?`, no type safety, any other code can clobber it.
- **Fix**: Introduce `private string _searchQuery = "";` and use that.
- **Target phase**: 9 (navigation shell — when search wiring becomes real) — **DONE in Phase 9.1**

### [Phase 6 review] `IniTemplate` const in Program.cs is dead code
- **File**: `FluentCleaner.WinForms/Program.cs:9-18`
- **Severity**: P1
- **Problem**: Leftover from the RuleLabForm smoke test in Phase 5/6. Zero references after CustomForm became the default.
- **Fix**: Delete the const.
- **Target phase**: 9 (start of phase) — **DONE in commit 0722eaf**

## Medium priority (P2) — fix in this phase or create follow-up

### [Phase 6 review] `BuildCard` is 100+ lines mixing layout, event wiring, behavior
- **File**: `FluentCleaner.WinForms/Forms/CustomForm.cs:170+`
- **Severity**: P2
- **Problem**: Three responsibilities in one method.
- **Fix**: Split into `BuildCard` (layout), `BuildCardMenu` (context menu), `WireMenuHandlers` (event wiring).
- **Target phase**: when menu grows beyond 3 items (probably 7+)

### [Phase 6 review] Search filter ignores FilePath / IsScript
- **File**: `FluentCleaner.WinForms/Forms/CustomForm.cs:120`
- **Severity**: P2
- **Problem**: Only matches Name + Description. Users can't search by file path or type.
- **Fix**: When real data flows in (Phase 7+), add `FilePath` and a friendly "ini"/"ps1" tag to the match.
- **Target phase**: 7+ (real file I/O wiring)

### [REVIEW_4_FORMS P1.1] CleanerForm category click no-op
- **File**: `FluentCleaner.WinForms/Forms/CleanerForm.cs:131`
- **Severity**: P1
- **Problem**: Click handler discarded the Panel returned by `BuildLeftPanel()`. UI never updated.
- **Fix**: Toggle `entriesPanel.Visible` on a stored `List<Control> rows`.
- **Target phase**: — **DONE in commit 4ed9d60**

### [REVIEW_4_FORMS P1.2] Page disposal drops state
- **File**: `FluentCleaner.WinForms/Forms/MainForm.cs:170-185`
- **Severity**: P1
- **Problem**: `SwitchToPage` calls `Dispose()` on the previous Form. User state (search, checkbox selections, expand/collapse) is lost on every page switch.
- **Fix**: Cache per slot (`Dictionary<int, Form>` keyed by page index). Hide old one, show cached one for new index. Dispose only on `MainForm.FormClosed`.
- **Target phase**: 10 (app polish) — **in progress on `ui-refactor/usercontrol-based` branch** (see docs/UI_REFACTOR_PLAN.md)

### [smoke test] Hardcoded layout math can't adapt to window-size changes
- **File**: All Forms
- **Severity**: P2
- **Problem**: Every page has `ClientSize = (W, H)` + absolute-positioned children. Resizing MainForm leaves empty space or clips content.
- **Fix**: Refactor Forms → UserControls + TableLayoutPanel (one nesting level). 6 commits, one per page. See `docs/UI_REFACTOR_PLAN.md`.
- **Target phase**: **in progress on `ui-refactor/usercontrol-based` branch**

### [REVIEW_4_FORMS P2.1] `CleanerForm` and `TerminalForm` lack `OnSearch`
- **File**: `FluentCleaner.WinForms/Forms/{CleanerForm,TerminalForm}.cs`
- **Severity**: P2
- **Problem**: `CustomForm.OnSearch` exists (deferred from earlier review). Other Forms don't.
- **Fix**: Add `public void OnSearch(string? text)` to all three, with filter logic specific to each.
- **Target phase**: 10 (search wiring)

### [REVIEW_4_FORMS P2.2] `OnSearch` still uses `_statusLabel.Tag` as state
- **File**: `FluentCleaner.WinForms/Forms/CustomForm.cs:112`
- **Severity**: P2
- **Problem**: Carryover from Phase 6 review.
- **Fix**: Use `private string _searchQuery = "";`.
- **Target phase**: 10 (search wiring)

### [REVIEW_SERVICES_VIEWMODELS P1.1] SettingsPageViewModel collapsed-line residue
- **File**: `FluentCleaner.WinForms/ViewModels/SettingsPageViewModel.cs`
- **Severity**: P1
- **Problem**: Phase 3 partial→field regex conversion put two `[ObservableProperty]` declarations on the same line. Missed by `d05b4c8` and Phase 6 review.
- **Fix**: Split onto separate lines (same as `CleanerEntryViewModel` fix in d05b4c8).
- **Target phase**: 8 (SettingsPage)

### [REVIEW_SERVICES_VIEWMODELS P2.1] 8 silent `catch { }` blocks
- **File**: `AppSettings.cs:122`, `CleaningService.cs:{66,72,182,193,245}`, `SilentRunner.cs:{106,118}`
- **Severity**: P2
- **Problem**: Exceptions swallowed with no logging. Pre-existing from Classic.
- **Fix**: Wire `ILogger<T>` to `AppSettings` and `SilentRunner` (CleaningService already done). Add `_log.LogWarning(ex, ...)` to each silent catch.
- **Target phase**: next logging pass (per Phase 7 TODO "add ILogger to more services")

### [REVIEW_SERVICES_VIEWMODELS P3.x] Pre-existing code, not in migration scope
- `PathExpander.BuildVarMap` re-allocates dict on every construction (perf, defer)
- `Winapp2Parser` doesn't dedupe sections with the same name (correctness, defer)
- `AppSettings.Instance` static singleton (testability, defer)

### [Phase 6 review] `Delete` click handler is fire-and-forget
- **File**: `FluentCleaner.WinForms/Forms/CustomForm.cs` (BuildCard)
- **Severity**: P2
- **Problem**: No try/catch around `_allEntries.Remove(entry)`. Safe today (in-memory) but the pattern is wrong for future file-based delete.
- **Fix**: Wrap in try/catch with `_log.LogError` + `MessageBox.Show` on failure.
- **Target phase**: 7+ (when delete hits disk)

### [Earlier review] `CustomEntryInfo` record co-located in `NewCleanerDialog.cs`
- **File**: `FluentCleaner.WinForms/Forms/NewCleanerDialog.cs:8`
- **Severity**: P2
- **Problem**: Awkward namespace top-level DTO; will be shared with `CustomPage` later.
- **Fix**: Move to `Models/CustomEntryInfo.cs` when `CustomPage` is migrated.
- **Target phase**: 7 (CleanerPage)

## Low priority (P3) — style / naming / minor

### [Phase 6 review] `CustomForm._log` only logs at startup
- **File**: `FluentCleaner.WinForms/Forms/CustomForm.cs`
- **Severity**: P3
- **Problem**: User actions (delete, edit, toggle, new) don't emit log events.
- **Fix**: Add `_log.LogInformation` per action.
- **Target phase**: when Search is wired in 9 — **DONE in Phase 9.5**

### [Phase 6 review] `RuleLabForm.DryRun_Click` is `async void`
- **File**: `FluentCleaner.WinForms/Forms/RuleLabForm.cs:90+`
- **Severity**: P3
- **Problem**: Carried over from WinUI port. Acceptable for WinForms event-source, but exceptions post-await become `Application.ThreadException` unless caught.
- **Fix**: Already catches in `try/catch`. No action needed.
- **Target phase**: none

### [Phase 6 review] `LoggingService` static factory is not thread-safe
- **File**: `FluentCleaner.WinForms/Services/LoggingService.cs`
- **Severity**: P3
- **Problem**: `Init()` can clobber `_factory` if called from multiple threads. Safe today (single call from `Program.Main`).
- **Fix**: Add `lock` if logging is ever initialized from background code.
- **Target phase**: if background init becomes a real scenario

## Roadmap-level TODOs (from earlier docs)

### [LOGGING_STRATEGY.md] "Open log folder" button in Settings
- **File**: `FluentCleaner.WinForms/Forms/SettingsPage.cs` (Phase 8)
- **Action**: Add button + `Process.Start("explorer.exe", LoggingService.LogDirectory)`

### [LOGGING_STRATEGY.md] Log level toggle in Settings
- **Action**: Add toggle to switch MinimumLevel between Information / Debug

### [LOGGING_STRATEGY.md] AppDomain.UnhandledException fatal handler
- **Action**: Hook `AppDomain.CurrentDomain.UnhandledException` to call `Log.Fatal` and flush

### [DPI_DECISION.md] Phase 13: switch back to PerMonitorV2
- **Action**: Introduce `DpiHelper.S(c, n)` that multiplies every literal by `DeviceDpi/96`. Refactor all Forms to use it. Change csproj to `<ApplicationHighDpiMode>PerMonitorV2</ApplicationHighDpiMode>`.

### [LOGGING_STRATEGY.md] Add `ILogger<T>` to more services
- **Action**: Wire `AppxService`, `PathExpander`, `SilentRunner` (per Phase 7 TODO)

---

## Round 6 — CleanerPage performance optimization (WPF branch)

**Status:** Rounds 6.1-6.5 shipped. Round 6.6 design locked, awaiting implementation kickoff.
**Branch:** `feature/round-6-cleanerpage-optimization` (PR open).
**Design:** [`docs/OPTIMIZATION_CLEANERPAGE.md`](OPTIMIZATION_CLEANERPAGE.md) (now includes Round 6.6 design + the 5 corrections noted below).

**Goal:** first category visible < 1 s, file counts immediate, sizes async-streamed, whitelist O(segments) when user-customizable whitelist lands. Plus the new Round 6.6: 3-scanner single-active pipeline that scans ALL categories (rendering selected first) and lazy-renders per-path details on click.

**Shipped sub-rounds:**

| Round | Title | Commit | Status |
|---|---|---|---|
| **6.1** | UI plumbing: category checkbox + auto-select first + async size streaming + selective UI rendering | `de376cb` | ✅ shipped |
| **6.2** | Structural: parallel INI parsing + per-category pipeline + single-flight cancellation | `cd21f2c` | ✅ shipped |
| **6.3** | Coalescing: debounced `SelectedEntries` writes + status text coalescing | `b92c166` | ✅ shipped |
| **6.4** | Three reported bugs fixed: separate list+size, dedupe XAML, add category checkbox | `5c788d6` | ✅ shipped |
| **6.5** | Menu wiring (PageAction Click → OnClick) + stop auto-expanding first category | `98bcc04` | ✅ shipped |

**Corrections applied during the rounds (captured in the design doc):**
- 6.1c: split `AnalyzeAsync` into Phase A (list) + Phase B (sizes). Size progress no longer theater (Phase A no longer does the size I/O).
- 6.1c fix-up (6.4): `File.Exists` check removed from both phases — files that vanished between phases contribute 0 bytes, and Clean step surfaces the missing-file error honestly.
- 6.4: duplicate `TextBlock Text="{Binding Size}"` removed.
- 6.4: category-level `CheckBox` added to `Expander.Header` (column 0).
- 6.5: `PageActionMenuItemStyle` now wires `MenuItem.Click` to `PageAction.OnClick` via `EventSetter` → `AppResources.OnPageActionClick`. **WPF gotcha**: `EventSetter` requires an instance method on the XAML's code-behind; static isn't allowed.
- 6.5: removed auto-expand first category (`catVm.IsExpanded = true` → default false).

**Next round:**

| Round | Title | Status |
|---|---|---|
| **6.6** | 3-scanner single-active pipeline: category → pathsize → files; Phase 1 selected (render) + Phase 2 unselected (cache); Phase D on-click with validation-refresh | 🔲 design locked, awaiting kickoff |

**Round 6.6 implementation outline** (full design in `OPTIMIZATION_CLEANERPAGE.md`):

```csharp
// New in Core/Models/ScanResult.cs
public record PathEntry(string Path, bool IsFile, bool IsDirectory, long SizeBytes);

// New in ICleaningService.cs
Task<PathEntry> AnalyzePathAsync(string path, CancellationToken token = default);
Task<bool>      ValidatePathAsync(string path, CancellationToken token = default);

// VM additions
public enum ScannerState { Idle, ScanningCategory, ScanningSize, ScanningFiles }
[ObservableProperty] private ScannerState _scannerState = ScannerState.Idle;
private readonly Dictionary<string, PathEntry> _pathEntries = new();

private async Task RunScannerPipelineAsync() {
    // Phase 1: selected
    foreach (var entry in SelectedEntries()) {
        SetScannerState(ScannerState.ScanningCategory);
        await ScanCategoryPathsAsync(entry);   // + render
    }
    foreach (var path in SelectedPaths()) {
        SetScannerState(ScannerState.ScanningSize);
        await ComputeSizeAsync(path);          // + render sizes live
    }
    foreach (var path in SelectedPaths()) {
        SetScannerState(ScannerState.ScanningFiles);
        await AnalyzeFileAsync(path);          // cache only
    }
    // Phase 2: unselected (cache only)
    foreach (var entry in UnselectedEntries()) { /* same 3 stages */ }
    SetScannerState(ScannerState.Idle);
}
```

**Round 6.6 design decisions** (all confirmed by user):
- Phase 4 scope: scan ALL categories' paths; render-selected-first; per-path metadata (no child count v1).
- Cache storage: **in-memory** (session-scoped; "cache, but not load" — render only on user click).
- Single CTS per pipeline; new run starts from scratch on user toggle.
- Phase D: lazy compute on click + cache; validation miss → invalidate cache entry + single-path re-scan.

**Additional suggestions (status):**
- S1: Parallel INI parsing — shipped in 6.2.
- S2: Stream results into UI — shipped in 6.1c + 6.4 (Phase A + B split).
- S3: Batch SelectedEntries writes — shipped in 6.3.
- S4: Cache `DetectionService.IsInstalled` — deferred (ETW tick invalidation adds complexity; not pursued).
- S5: StatusText coalescing — shipped in 6.3.
- S6: Cancellation threading — shipped in 6.2c as `BeginScan()`. Round 6.6 extends to the pipeline state machine.

**Open questions (resolved):**
1. Per-category SelectAll/None repro: User confirmed no specific repro; treated as feature add → landed in 6.5.
2. Auto-select first category: Yes, default-on, no setting toggle → landed in 6.1b, removed in 6.5 per user spec.
3. Size visibility: visible-during-compute, streamed → landed in 6.1c; refined in 6.4 (Phase A + B split).
4. PathTrie: later, when user whitelist lands (Round 6.3 deferred in original plan).
5. Phase 4 scope: lazy compute + cache (user's specification).
6. Cache storage: in-memory.
7. Phase D validation: every click; no debounce.

**Verification each round:** build 0 errors, ≥ current 268 tests green, manual timing on bundled DB, DI smoke test unchanged.

**Out of scope for Round 6:**
- PathTrie (6.3 in original plan) — wait for user whitelist to land
- Folder drill-down (Phase E) — Phase D's `ChildCount` deferred; full child listing is a separate round
- Disk-backed path cache — not pursuing without a "Resume where you left off" feature
- All Round 5 + Phase 11 + Operations Layer items — separate TODOs

---

## Phase 11+ — Logic layer separation (architecture/logic-layer branch, v0.2+)

---

## Phase 11+ — Logic layer separation (architecture/logic-layer branch, v0.2+)

**User's framing** (2026-08-04 discussion): WinForms service code is tied to UI types and in-memory state. Future webview migration needs Logic to be independent. Proposed 4-layer cake (UI / Logic / Domain / DataAccess), with Domain types as the boundary contract.

### Step 1 — ADR + Domain types POCO refactor
- **Branch**: `architecture/logic-layer` (cut from v0.2, 2026-08-04)
- **Action**:
  1. Write `docs/ADR-001-logic-layer.md` capturing Context / Decision / Alternatives / Consequences / Rollback
  2. Convert domain types (CleanerEntry / ScanResult / CleanerCategory / ScanResultLineData / etc.) to immutable `record` types with `IReadOnlyList<T>` collections
  3. NO repository interface yet, NO in-memory repo — just POCO
- **Target phase**: Phase 11 step 1 (right after this commit)
- **Estimate**: 0.5-1 day
- **User confirmed**: option A, then wait for confirmation

### Step 2 — `IRepository<T>` + `InMemoryRepository` (after Step 1 confirmed)
- **Action**:
  1. Define `IRepository<T>` (CRUD-ish: Add / Remove / GetAll / Find / etc.)
  2. Implement `InMemoryRepository<T>` for now
  3. Update Logic services to take `IRepository<T>` via DI or factory
  4. Update Forms to read from the same repositories (no business state in UI)
- **Target phase**: Phase 11 step 2

### Step 3 — Service-level tests
- **Action**: Add 30+ tests for CleaningService / CustomEntryService / DetectionService using InMemoryRepository + temp file fixtures
- **Target phase**: Phase 11 step 3
- **Estimate**: 1 day

### Step 4 (deferred) — persistence
- **Action**: After Step 3, evaluate SQLite vs LiteDB vs JSON for actual storage. Decision made at Phase 12.
- **Target phase**: Phase 12 (do NOT decide now)

### Step 5 (deferred) — process wrapper / webview host
- **Action**: When webview is actually needed, wrap Logic in ASP.NET Core minimal API. WinForms becomes HTTP client.
- **Target phase**: TBD (only if webview is requested)

#
## Removed-from-API items

- **IDeleteJournal.StreamAsync (v4)**: Considered in v1 for live observer consumer; removed after consumer analysis showed live UI progress flows through `IProgress<T>` on the executor, not via journal streaming. Re-introduce as `IDeleteJournal.TailAsync(IAsyncConsumer<DeleteRecord>)` with **real** `FileStream + FileShare.ReadWrite` semantics when a v2+ consumer surfaces (cross-process observation, long-running debug tail, etc.). Net9.0-windows has `IAsyncEnumerable<T>` natively, so this is implementation-only cost when the time comes.

## Out of scope for Phase 11+
- WinForms UI code itself (no changes beyond `using` namespace renames)
- IPC / process separation (only if webview)
- Concrete persistence (SQLite etc.)
- Existing Forms refactoring (CustomForm, NewCleanerDialog, etc. — already responsive from Phase 10)

---

## Operations Layer (Phase 8+ — branch `feature/operations-layer`)

Source of truth for these items: `docs/ADR-003-operations-layer.md`. This
list is the discrete-step breakdown. Each step = one commit.

### Step 1 — FileSystem foundation  ✅ DONE
- `IPathLister` (ListDirectories / ListFiles, single-glob pattern, async)
- `FolderSizeFormatter` (IEC binary units; whole-byte <KiB, F.K KiB+)
- Tests: 14 (8 formatter + 5 lister + 1 helper)

### Step 2 — Delete + statistics  ⏸ DESIGNING (no code yet)

- `IBatchRemover` (async, IProgress<DeleteProgress>, CT)
- `IEntryStatistics` (per-entry + per-folder)
- Records: `DeleteOptions` (no maxParallel), `DeleteProgress`, `DeleteSummary` (already shaped with `SkippedProtected` field for Step 5), `EntryInfo`, `FolderStats`
- Sequential-only (no parallel; profile first)
- Entry carries `IsFile/IsDirectory` captured by IEntryStatistics at Analysis-time, not re-probed at delete
- Per-path try/catch; failures isolated into `DeleteSummary.Failures`
- Progress emitted *after* each successful delete (no "promised-but-not-finished" race)
- Cancellation aborts immediately; partial DeleteSummary returned
- **Mass-folder handling**: v1 uses `Directory.Delete(path, true)` unconditionally. Robocopy fallback is a future-proof decorator (ADR-003 §d); do not implement now.
- **Whitelist**: NOT in Step 2 — defer to Step 5 where the executor enforces policy. `DeleteSummary.SkippedProtected` is reserved as a field but populated only from Step 5.
- Tests: dry-run no-op, IsFile vs IsDirectory dispatch, mid-batch cancellation, per-path failure isolation
- ⛔ PAUSE: write ADR-003 + this todo BEFORE coding. User reviewing now.

### Step 3 — IAnalysisStore (snapshot mode)
- Backed by `JsonRepository<T>` (whole-snapshot rewrite on update)
- Per-FileKey granularity (one Entry = one candidate path; path may be file or folder)
- **`Entry.Id = "<SanitizedStableKey>.<Ordinal>.<NNN>"` deterministic from `(Section, Name, FileKeyIndex, Ordinal)`** — human-readable, sortable, prefix-matchable; slots into `AppSettings.SelectedEntries : HashSet<string>` with no migration (ADR-003 §6, revised after user feedback away from GUID)
- **`GetByIdAsync(string, CT)`** — back by an in-memory dictionary index built at load and invalidated on Add/Update; API signature unchanged from L4 cross-references
- ID-generation helper `EntryId.For(CleanerEntry, ordinal, fileKeyIndex)` lives in Core; sanitization rule (replace `[^A-Za-z0-9._-]` with `_`) and format spec documented in ADR-003 §6
- `GetPendingAsync(InstructionPlan)` returns entries not in journal (path-keyed join)
- Uses `IEntryStatistics.GetEntry` at write time to capture `IsFile/IsDirectory`
- Tests: snapshot round-trip, GUID stability across restart, pending-set derivation, GetById O(1), empty-state

### Step 4 — IDeleteJournal (append-only)  ✅ DONE (line-delimited JSON; V4 YAGNI removed StreamAsync)
- Backed by line-delimited JSON (one `DeleteRecord` per line); O(1) per append
- `AppendAsync(DeleteRecord, CT)` — single-record per line
- `GetAllAsync(CT)` returns `Task<IReadOnlyList<DeleteRecord>>` (one-shot snapshot)
- No `StreamAsync` in v1 (V4 design review: live progress is `IProgress<T>` on the executor, not journal streaming; cross-process live tail via `TailAsync` deferred to v2+)
- File format: one line per record; partial-last-line handled by `JsonException` skip on read
- DeleteRecord schema: `{ EntryId: string, NormalizedPath: string, BytesFreed: long, DeletedAt: DateTime, Outcome: enum { Deleted, Failed, SkippedProtected } }`
- Tests: ordering, append-then-read, idempotency, ID validation, partial-line skip, 100-parallel appends all-survive (concurrency)

### Step 2a — Data files + EntryId validator  (cross-cutting, lands before Step 3)  *(new after user feedback)*
- **Data files**: `FluentCleaner.Core/Configuration/BuiltInData/cleanerEntries.json` + `systemWhitelist.json` (ADR-003 §9)
  - `cleanerEntries.json` schema: `{ "entries": [{section, ordinal}] }`
  - `systemWhitelist.json` schema: `{ "entries": [{id, normalizedPrefix, reason}] }`
  - Both `CopyToOutputDirectory=PreserveNewest` in csproj
- **Loaders**: `BuiltInCleanerEntries.Load(path)` (returns `IReadOnlyDictionary<string, int>`); `BuiltInSystemWhitelist.Load(path, IPathExpander)` (returns `IReadOnlyList<WhitelistEntry>`)
- **`AppContext.BaseDirectory` placeholder** resolved at load time (no executable can ever delete its own folder)
- **`EntryId` helper** (Core/Operations/Scanning/EntryId.cs): regex `^[A-Za-z0-9._-]+\.\d{3}\.\d{3}$` + `Build`/`Parse`/`For(entry, ordinal, idx)`/`IsWellFormed`
- Auto-assigned ordinal fallback: unregistered Winapp2 sections get ordinal `900+` (avoids curated-registry collision)
- Tests: loader happy path, fallback ordinal, EntryId regex (positive + negative cases including Unicode injection), `${AppContext.BaseDirectory}` substitution
- Why this lands before Step 3: Step 3's `IAnalysisStore.Add` generates IDs; the ID-generation helper is in Step 2a. Dependency order.

### Step 3 — IAnalysisStore (snapshot mode)
- Backed by `JsonRepository<T>` (whole-snapshot rewrite on update)
- Per-FileKey granularity (one Entry = one candidate path; path may be file or folder)
- **`Entry.Id = "<SanitizedStableKey>.<Ordinal>.<NNN>"` deterministic from `(Section, Name, FileKeyIndex)` plus Ordinal looked up via `BuiltInCleanerEntries.Load`** (ADR-003 §6, §9; revised after user feedback away from GUID and away from parser-implicit ordinals)
- **`GetByIdAsync(string, CT)`** — back by an in-memory dictionary index built at load and invalidated on Add/Update; ID-string pattern same as whitelist
- `GetPendingAsync(InstructionPlan)` returns entries not in journal (path-keyed join)
- Uses `IEntryStatistics.GetEntry` at write time to capture `IsFile/IsDirectory`
- ID validation: refuse to Add an Entry whose `Id` doesn't pass `EntryId.IsWellFormed`
- Tests: snapshot round-trip, ID stability across restart, pending-set derivation, GetById O(1), empty-state, ID-rejection

### Step 4 — IDeleteJournal (append-only)
- Backed by `JsonRepository<T>` with append semantics (no merge)
- `AppendAsync(DeleteRecord, CT)` — single-record per Save
- `IAsyncEnumerable<DeleteRecord> StreamAsync(CT)` for live UI updates
- Single JSON file per repository; one record per line? Or full-overwrite
  with dedup on timestamp? Decide in Step 4 (file format question)
- DeleteRecord schema: `{ EntryId: string, NormalizedPath: string, BytesFreed: long, DeletedAt: DateTime, Outcome: enum { Deleted, Failed, SkippedProtected } }`
- ID format: same `<StableKey>.<Ordinal>.<NNN>` validator check before append
- Tests: ordering, append-then-read, idempotency if a duplicate AppendAsync is called, ID-validation gate

### Step 5 — IInstructionPlanner + IBatchExecutor + Whitelist  (the bridge)  ✅ DONE
- `IInstructionPlanner.PlanAsync(IReadOnlyList<Subcategory> uiPlan, CT)` -> `BatchPlan` (jagged-2D)
- **Plan-time dedup**: drop any Entry whose normalized path is contained under another Entry's normalized path; the folder Entry absorbs the file Entries (ADR-003 §7)
- **`IFolderWhitelist`** interface: `bool IsProtected(string normalizedPath)` + `IReadOnlyList<WhitelistEntry> All` for UI display (ADR-003 §8)
- **`WhitelistEntry = (Id, NormalizedPrefix, Reason)`** record — whitelist entries are first-class, carry their own IDs in the same shape as cleaner Entries (so the ID validator covers both populations)
- `BuiltInSystemWhitelist : IFolderWhitelist` reads from `systemWhitelist.json` (loaded in Step 2a)
- Optional user-configurable additions: deferred to a later phase (per ADR §Consequences)
- `IBatchExecutor.ExecuteAsync(BatchPlan, IProgress<BatchProgress>, CT)` -> `Task` taking `IFolderWhitelist` via constructor
- Walks Subcategory-by-Subcategory, **folders FIRST then files** within each subcategory
- Emits `BatchProgress { Done, Total, CurrentSubcategory, LastPath, BytesFreedSoFar }`
- Internally: IBatchRemover.DeleteAsync + IDeleteJournal.AppendAsync per Entry; whitelist skip → `SkippedProtected` record + Warning log with the matching whitelist Entry's ID
- Tests: planner dedup, executor folder-first ordering, executor whitelist skip recorded in `SkippedProtected` (with matching ID), executor cancellation mid-bullet, executor with empty Subcategory

### Step 6 — End-to-end pipeline  ✅ DONE
- Stub analysis data → planner → executor → assert journal contains expected
- Validates the whole pipeline against a tempdir, no WinForms dependency
- Tests: full e2e (analyze -> select -> delete -> journal round-trip)
- Last commit before merge of `feature/operations-layer`

### Out of scope for the layer (deliberately deferred)
- Recycle Bin (would need SHFileOperation P/Invoke; revisit when user reports accidental loss)
- maxParallel deletion (sequential is simpler + safer; profile if it bites)
- `IAsyncEnumerable<T>` for List/Delete (deferred per V4 — only adopt if a real live-observer consumer surfaces)
- SQLite storage (Phase 12 per migration roadmap)

---

## Policy notes

### Directory.Delete — where it's acceptable, where it's not

`Directory.Delete(path, recursive: true)` follows junctions / symlinks into their
external targets. This is the dangerous overload — a junction at
`Documents -> OneDrive` would nuke the user's OneDrive data. We removed
this call shape at L-4 (commit `7f688d1`: `FileSystemBatchRemover` retired).
All production directory deletion now goes through `RobocopyBatchRemover` +
explicit `/XD` junction-exclusion (L-4) or stays non-recursive on
verified-empty leaves only.

**Acceptable sites as of M-6:**

| Caller | Overload | Target | Verdict |
|---|---|---|---|
| `CleaningService.TryPruneEmptyDirs` (× 4 — 2 active + 2 legacy) | non-recursive | verified-empty leaf dir | ✅ keep (Win32 `RemoveDirectory`, no traversal) |
| `RobocopyBatchRemover.DeleteDirectoryAsync` | non-recursive | `%TEMP%\FCEmpty-{guid}` | ✅ keep (per-call temp source cleanup) |
| Test fixture `Dispose` (× 21) | recursive | test-controlled temp dirs under `%TEMP%` | ✅ keep (fixture cleanup, not user data) |

**Forbidden (would warrant a re-review):**

- `Directory.Delete(<user-controlled path>, recursive: true)` anywhere
  in production. Use `IBatchRemover.DeleteAsync` (which routes to
  `RobocopyBatchRemover`) instead.
- `Directory.Delete(<dir>` where `<dir>` has not been explicitly
  emptiness-checked first. Verify emptiness via
  `Directory.GetFileSystemEntries(path).Length == 0` AND the
  reparse-point skip (`Win32Find.IsReparsePoint(path)`) before any
  non-recursive `Directory.Delete`.

**Audit command:**
```
grep -rnE "Directory\.Delete\([^)]*recursive\s*:\s*true" --include="*.cs" .
```
Verified clean as of the L-6 sweep (`2b9d8bb`, etc.); 21 fixture-only hits.

### File-system operations — operations-layer is the canonical owner

Per M-5: `IPathLister` + `Win32Find` are the canonical primitives.
`CleaningService` (and any future file-walking code) routes through
these rather than `System.IO.Directory.*` directly. Exceptions:

- `Directory.Exists(leaf path)` — leaf probe, no abstraction needed.
- `Directory.CreateDirectory(parent)` — storage setup; needs
  `DirectoryInfo.Parent` semantics only.
- Test fixtures — direct `Directory.Delete(dir, recursive: true)`
  for `IDisposable.Dispose()` cleanup.

### LoggingService init in test fixtures

Operations-layer and analyzer-path code holds `LoggingService.For<T>()`
fields. The factory throws if `Init()` hasn't run. Test fixtures that
exercise such code MUST call `LoggingService.Init()` in their ctor
(unless the field is lazy-resolved — same trick `AppSettings` and
`CleaningService` use).

---

## M-7 — Close the System.IO bypass surface (operations-layer unification)

**Status:** ✅ DONE (commits `784c19a`, `3e063ab`, `3882cc4`, `5ecd922`, `fccb8cf`)

**Why now:** M-5 declared "operations-layer is the canonical owner", but a
follow-up audit found four hot-path call sites that still call
`System.IO.Directory.*` / `File.*` directly. The gap was papered over
by tactical choices (`Directory.GetFileSystemEntries` for glob expand,
direct `Directory.Delete` for empty-leaf removal) — every one of those is
a place where a future optimisation (Win32Find-based, robocopy-based, or
symlink-safe) has to be hand-applied instead of library-applied.

**Goal:** zero direct `System.IO.Directory.*` / `File.*` calls in the
cleaning / scanning / pruning hot paths. All such calls route through
the operations layer; the layer's implementations are the only place
that touches the BCL.

**Scope (in priority order):**

| # | Bypass | File | Plan | Status |
|---|--------|------|------|--------|
| 1 | `Directory.GetFileSystemEntries` / `GetDirectories` (glob expand) | `Services/PathExpander.cs` (× 2 variants) | Add `IPathLister.ListEntriesAsync(parent, pattern, ct)`; `PathExpander` delegates | ✅ |
| 2 | `Directory.EnumerateFiles` / `EnumerateDirectories` + `Directory.Delete` (empty-prune loop) | `Services/CleaningService.cs` (× 2 copies, Fluent + WinForms) | New `IEmptyDirectoryPruner.PruneAsync(path, ct)`; both copies migrate to one call site | ✅ |
| 3 | `File.Exists` (3× in one method) | `Operations/Scanning/DatabasePathResolver.cs` | Fold into `IEntryStatistics.GetEntry(p).Exists`; collapse the 3 if-branches | ⚠️ Re-scoped (see Step 1.3 below) |
| 4 | Documentation mentions of `File.Delete` (no actual call) | `Operations/Analysis/BatchExecutor.cs` (line 75 comment) | Comment-only fix, free | ✅ (no change needed — was already accurate) |

**Cold paths explicitly OUT of scope** (do not abstract — abstraction
cost > benefit):
- `AppSettings` / `JsonRepository` / `JsonSettingsStore` / `ResourceService` —
  one-shot config / resource loads, no cancellation or progress needs.
- `LoggingService` — file append, not file-walk.
- All test fixtures — direct `Directory.Delete(dir, recursive: true)` in
  `IDisposable.Dispose()` is correct (test-controlled temp dirs).

**Audit findings (post-M-7):** the follow-up grep
`\b(Directory|File)\.(GetFiles|GetDirectories|GetFileSystemEntries|Enumerate\w+)`
returns only the **expected** call sites:
- `FluentCleaner.Core/Operations/FileSystem/*` (the library — by design)
- `ResourceService` (cold path — language folder enumeration, one-shot)
- `CustomPage.xaml.cs` / `CustomEntryService` (cold path — user-config
  enumeration, one-shot)
- `CliExtensionsModule` (cold path — extension script enumeration, one-shot)
- Test fixtures (`*Tests.cs` `IDisposable.Dispose` recursive delete)
All of these match the "cold path" exemption list above. The M-7 hot
path is now uniformly library-routed.

### Step 1 — IEmptyDirectoryPruner + CleaningService migration ✅ DONE

- [x] Implement `EmptyDirectoryPruner` (Core) using same per-path
      try/catch + `Path.GetFullPath + ToLower` normalization as
      `RobocopyBatchRemover`
- [x] Decision: bottom-up vs top-down traversal. **bottom-up** (delete
      leaves first, then ascend) so partial-failure leaves the
      most-empty state
- [x] Decision: handle reparse points inside prune. **`AttributesToSkip
      = ReparsePoint` at enumeration level** (prevents following
      junctions into external targets) + **top-level diagnostic scan**
      records each junction as `PruneFailure(reason: "reparse point")`.
      The per-entry `IsReparsePoint` check stays as a race-only
      belt-and-suspenders for junctions created between enumeration
      and delete
- [x] Wire `EmptyDirectoryPruner` into both `FluentCleaner` and
      `FluentCleaner.WinForms` (Fluent via linked source)
- [x] Replace `TryPruneEmptyDirs` (× 2 copies) with single
      `_pruner.PruneAsync(path, ct).GetAwaiter().GetResult()` call
- [x] Tests: headless, 6 tests in `EmptyDirectoryPrunerTests`
  - [x] Prune removes all subdirs and files, keeps `path` itself
  - [x] Prune on already-empty path: zero counts, no failures
  - [x] Prune on non-existent path: zero counts, no exception
  - [x] Prune on file (not dir): recorded as failure, doesn't throw
  - [x] Prune pre-cancelled: throws (matches IBatchRemover convention)
  - [x] Prune with reparse point inside: child skipped + recorded,
        no infinite loop, no external-target removal

### Step 1.3 — DatabasePathResolver File.Exists consolidation ⚠️ RE-SCOPED

The original plan was to route 3 `File.Exists` calls through
`IEntryStatistics.GetEntry(p).Exists`. **Re-evaluated during Step 4:
rejected as a regression.** `GetEntry` constructs a `FileInfo` and
reads `Size` + `LastModified` — strictly more expensive than
`File.Exists` (single syscall). The 3 calls are leaf probes (per TODO
policy: "Directory.Exists(leaf path) — leaf probe, no abstraction
needed"), one-shot at startup, no cancellation/progress needs.

**Substituted with** `YieldIfExists(path)` helper: the 3 sites read as
a single intent (foreach-yield) instead of 3 copies of `if (File.Exists(p))
yield return p;`. Same behaviour (verified by existing
`DatabasePathResolverTests`), slightly cleaner. ADR-003 Amendment 1
will note the re-scope when it lands.

### Step 2 — IPathLister.ListEntriesAsync + PathExpander migration ✅ DONE

- [x] Add `ListEntriesAsync(parent, pattern, ct)` to `IPathLister` and
      `FileSystemPathLister` (returns directories + files in one pass)
- [x] Update XML doc: "use this for glob expansion where caller needs
      both kinds" (distinguishes from the existing non-recursive list
      helpers)
- [x] `PathExpander.ResolveRecursive` delegates to the new method
      (sync caller inside `Task.Run` → safe `.GetAwaiter().GetResult()`)
- [x] Tests: 3 new tests in `FileSystemPathListerTests`
      (combined dirs+files, glob filter, non-existent parent)
- [x] `FakePathLister` (test fake in `CleaningServiceTests`) updated
      to satisfy the new interface method
- [x] Fluent csproj: added `IPathLister.cs` + `FileSystemPathLister.cs`
      to linked-source list

### Step 3 — DatabasePathResolver `File.Exists` consolidation ⚠️ RE-SCOPED → ✅ DONE

- [x] ~~Replace 3 `File.Exists` checks with `_stats.GetEntry(p).Exists`~~
      **Rejected**: `GetEntry` is strictly more expensive than
      `File.Exists` (constructs `FileInfo`, reads `Size` +
      `LastModified`). The 3 calls are leaf probes (per TODO policy
      exemption), one-shot at startup, no cancellation/progress.
- [x] Extract `YieldIfExists(path)` helper so the 3 call sites read
      as a single intent (foreach-yield) instead of 3 copies of
      `if (File.Exists(p)) yield return p;`
- [x] Tests: 5 existing `DatabasePathResolverTests` continue to pass
      (no test churn, no new test needed)

### Step 4 — Verification ✅ DONE

- [x] `grep -rnE '\b(Directory|File)\.(GetFiles|GetDirectories|GetFileSystemEntries|Enumerate\w+|Delete)' --include='*.cs' .`
      shows: only library (`Core/Operations/FileSystem/*` by design) +
      cold paths (ResourceService / CustomPage / CustomEntryService /
      CliExtensionsModule — explicitly out of scope) + test fixtures
- [x] All 320 tests pass (`dotnet test` — 9 net new vs pre-M-7: 6
      `EmptyDirectoryPrunerTests` + 3 `FileSystemPathListerTests`)
- [x] Build green on `FluentCleaner.WinForms` and `FluentCleaner.Core`;
      `FluentCleaner` (legacy WinUI 3, .NET 10) cannot be built on
      this machine (no .NET 10 SDK installed) but its linked-source
      list is correct and complete

### Out of scope for M-7

- Whitelist policy integration (stays in Step 5's executor; pruner is
  mechanical)
- Symlink-loop detection beyond reparse-point skip (BCL's
  `Directory.Delete` throws on loop; we capture as failure; that's enough
  for v1)
- IAsyncEnumerable streaming (V4 deferred; revisit if a live-progress
  consumer surfaces for the prune step)
- Migration of `PathNormalizer` callers (already centralized; nothing
  to do)


