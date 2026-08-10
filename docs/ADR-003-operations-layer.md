# ADR-003: Operations Layer (FileSystem + Analysis)

> **Status**: ACCEPTED — implementation in progress on `feature/operations-layer`
> **Date**: 2026-08-04
> **Supersedes**: ad-hoc file IO scattered across `CleaningService` / `SilentRunner` / `AppSettings.*` / page code-behind

---

## Context

The winforms migration (Phase 7-8) ported the disk-touching actions away from the
WinUI 3 paths one page at a time. Each consumer grew its own private helpers:

- `AppSettings.ResolveDatabasePaths` — yields active DB INIs (yield method, synchronous)
- `CleaningService` — file/folder inspection + deletion + size aggregation
- `SilentRunner` — execution of post-clean shell commands
- `CustomEntryService` — load/save custom entries via `JsonRepository<T>`

Three problems with this scattering:

1. **No async + no progress**. UI thread blocks on synchronous IO; the user sees
   a frozen window during long deletes. WinForms provides `BackgroundWorker`,
   `Task`, `IProgress<T>` — we use none of them.
2. **No retry / no per-entry failure isolation**. One locked file aborts the
   whole batch. There is no place to put a `DeleteFile(FileInfo, attempts: 3)`
   helper.
3. **No abstraction for "list + delete + record + emit"**. The flow
   `scan -> select -> delete -> journal -> UI update` is rebuilt by hand each
   time it appears.

This ADR captures the Operations Layer: a Core-namespaced set of interfaces
that own the "what to do with disk" boundary, with all four properties above.

---

## Decision

### Layer shape

```
FluentCleaner.Core/Operations/
├─ FileSystem/
│  ├─ IPathLister          (directories + files, glob, async)
│  ├─ IBatchRemover        (delete in batch, async + IProgress + CT)
│  ├─ IEntryStatistics     (per-entry / per-folder stats)
│  └─ FolderSizeFormatter  (long -> "1.4 KiB")
│
└─ Analysis/
   ├─ IAnalysisStore       (snapshot of "what was found")
   ├─ IDeleteJournal       (append-only record of "what was deleted")
   ├─ IInstructionPlanner  (UI 2D instruction -> 2D batch plan)
   └─ IBatchExecutor       (bridge: plan -> BatchRemover -> Journal)
```

### Locked design choices

The eight points below resolve "should we" disagreements that surfaced
during the design discussion (state-shape, dimensionality, storage,
granularity, key normalization, async dispatch, identifier, ordering,
whitelist, mass-folder policy).

#### 1. State derived from journal, not stored on Entry

`Entry` carries no `Status` field. Whether an entry is `Pending | Deleted`
is decided at query time by `entry ∉ journal`. Rationale:

- restart-safe: replay journal to derive current state
- no mutable in-place state on Entry; stores are write-once
- one source of truth (`IDeleteJournal`)

Tradeoff: "is this path deleted right now?" requires looking at the journal,
which is O(records) per query unless we add a path -> record index. Add the
index only when a real caller needs it; current UI shows the journal stream,
not per-path lookups.

#### 2. Dimensionality: jagged-2D `IReadOnlyList<Subcategory>`

```csharp
public sealed record Subcategory(string Name, IReadOnlyList<Entry> Entries);
public sealed record InstructionPlan(IReadOnlyList<Subcategory> Subcategories);
```

UI organizes by Subcategory (its display unit). The planner accepts the
same shape and returns the same shape. `IBatchExecutor` walks
Subcategory-by-Subcategory and reports progress with `CurrentSubcategory`,
so the UI can refresh in section-sized chunks.

#### 3. Storage: JSON snapshot + journal-append (v1)

- `IAnalysisStore` = `JsonRepository<AnalysisSnapshot>` (whole-file rewrite)
- `IDeleteJournal` = `JsonRepository<DeleteRecord>` with **append semantics**:
  every Save() appends one record; no merge logic

SQLite deferred to Phase 12 per migration roadmap. Rationale: scan history
hasn't grown large yet; the append-only journal can survive long even on JSON
because each record is small and Save is O(1)-record.

#### 4. Granularity: per-FileKey (per candidate path)

`Entry = one (CleanerEntry, FileKey) pair` — atomic delete unit. The
FileKey can be a file **or** a directory (Winapp2 grammar lets a FileKey
target a folder). Rationale: deletion is a single-shot for a single path;
the journal needs the exact path that was deleted. Tradeoff: a CleanerEntry
with N FileKeys produces N Entries. Acceptable.

#### 5. Entry.Key normalization: at the IBatchRemover boundary

`Path.GetFullPath(rawPath) + ToLowerInvariant()`. Done **only** in the
`IBatchRemover.DeleteAsync` path, not at write time. Rationale:

- IAnalysisStore can carry paths in any form the lister produced
- normalization is a delete-time concern, not a store-time concern
- one place to change rules (e.g. add `\\?\` long-path prefix on Windows)

#### 6. Entry.Id = `<StableKey>.<Ordinal>.<NNN>`, ASCII-only, ordinal from data file  *(revised twice after user feedback)*

Pure GUID was reconsidered. The human-readable composite wins for our
domain because:

1. **Self-documenting**: `Microsoft.Edge.007.002` reads as "Edge cleanup,
   7th entry in source, 2nd FileKey" — visible in logs, JSON, selection
   lists without a side-channel explanation.
2. **Prefix-matchable**: `HashSet<string>.Where(id => id.StartsWith("Chrome."))`
   finds all Chrome-related Entries in one scan. UI grouping by ID prefix
   is essentially free.
3. **Sortable**: alphabetical sort groups Entries by CleanerEntry
   naturally. UI scan-look is friendly to by-id sorting.
4. **Piggybacks on `AppSettings.SelectedEntries`**: that field is already
   `HashSet<string>`. GUIDs would have required migrating to `HashSet<Guid>`
   (which JSON serializers don't all support out of the box). Composite
   string slots in with zero ceremony.
5. **Stable across snapshot rewrite**: same input → same ID, deterministically.

**Format (always 3 components, separator `.`)**:

```
<SanitizedStableKey>.<Ordinal>.<NNN>
```

| Component | Origin | Encoding |
|---|---|---|
| `SanitizedStableKey` | `CleanerEntry.Section ?? CleanerEntry.Name` | `[^A-Za-z0-9._-]` → `_`; spaces become dots; **ASCII-only** (no Unicode fold) |
| `Ordinal` | lookup table (see L9) — explicit assignment, not parser-implicit | 3-digit zero-padded `001..999` |
| `NNN` | FileKey index within parent CleanerEntry; **000** is reserved for system/whitelist entries with no FileKey | 3-digit zero-padded `000..999` |

**ASCII-only** (per user): "易于阅读" means a human reads the ID at a glance
without Unicode-related confusion. Unicode handling is a sources of bugs
(combining marks, RTL, full-width chars that look like ASCII). All chars in
ID are `[A-Za-z0-9._-]`. Length cap implicitly enforced by Ordinal being
3 digits and NNN being 3 digits.

Examples:

| Domain | ID | Notes |
|---|---|---|
| Winapp2 entry | `Microsoft.Edge.017.002` | section "Microsoft Edge", ordinal 017, 2nd FileKey |
| Whitelist entry | `Windows.001.000` | system path whitelist; NNN=000 reserved marker |
| Custom user entry | `MyApp.Cache.004.001` | user-added; lookup-table fallback if not in registry |
| Analysis-only | `Scan.TempFiles.001.001` | synthetic prefix `Scan.` |

**Stability**: ID = deterministic from `(SanitizedStableKey, Ordinal, NNN)`
all of which come from data-file lookups OR parser output. Restart-safe.

**Ordinal lookup**: see L9 (data file) — ordinals are **not** implicit
parser order. They come from `CleanerEntries.json` so renaming/renumbering
doesn't require parser surgery.

**Limitation**: if a future feature lets the user reorder entries in the
loader (no such feature today), ordinals stay stable but FileKey index
shifts; selection list semantics unchanged because both elements
participate in the ID. Acceptable.

**Indexer**: `IAnalysisStore.GetByIdAsync(string, CT)` resolves an ID back
to its Entry in O(1) via an in-memory Dictionary built at load and
invalidated on Add/Update. API name unchanged so the L4 cross-references
hold.

Out of scope: per-ID secondaries (`Entry.ParentCleanerKey` accessor).
Single-string `id.Split('.')[0]` answers "what cleaner does this come from"
for now; add a typed accessor when UI formalises the question.

#### 7. Folder-first deletion order  *(user feedback)*

`IBatchExecutor.ExecuteAsync` walks the BatchPlan in this order:

1. **Plan-time dedup**: IInstructionPlanner drops any Entry whose normalized
   path is contained in another Entry's normalized path. Result: a folder
   Entry implies all files under it (assuming lister captures them); the
   executor never deletes file-by-file inside a folder that will be deleted
   recursively.
2. **Execute-time ordering**: per Subcategory, all `IsDirectory = false`
   (wait — directories first) Entries before all `IsDirectory = true`
   files. Placeholder corrected:
   **per Subcategory, all `IsDirectory = true` Entries FIRST**, then
   `IsDirectory = false` files.

   Result: a folder like `%LocalAppData%\Google\Chrome\User Data` is deleted
   in a single `Directory.Delete(p, true)` before any sibling file Entry is
   touched. Saves N syscalls and prevents the "child file is locked because
   another tool has it open" footgun.

3. **Per-path failure isolation unchanged** (see Step 2c): one folder failure
   doesn't abort the batch.

#### 8. Folder whitelist  *(user feedback)*

`IFolderWhitelist.IsProtected(string normalizedPath)` returns true for paths
that must **never** be deleted. The whitelist is **a registry of records**,
each with its own ID in the same shape as cleaner Entry IDs
(see L6 + L9), so a single ID validator covers both populations and the
whitelist entries show up alongside cleaner entries in logs / JSON.

Built-in registry is loaded from `FluentCleaner.Core/Configuration/BuiltInData/systemWhitelist.json`
at startup (see L9). The static seed list:

| ID | Prefix | Why |
|---|---|---|
| `WindowsDrive.001.000` | `c:\` | drive root |
| `WindowsDrive.002.000` | `c:\windows` | OS runtime |
| `WindowsDrive.003.000` | `c:\program files` | per-machine installs |
| `WindowsDrive.004.000` | `c:\program files (x86)` | 32-bit per-machine installs |
| `WindowsDrive.005.000` | `c:\programdata` | shared machine state |
| `WindowsDrive.006.000` | `c:\users` | user profile root |
| `WindowsDrive.007.000` | `%WINDIR%` resolved | OS runtime (overlaps with #2) |
| `WindowsDrive.008.000` | `AppContext.BaseDirectory` | the running exe itself |

When `IsProtected(path)` returns true:

- Path is **skipped**, not failed (different signal in `DeleteSummary`)
- Recorded in `DeleteSummary.SkippedProtected : IReadOnlyList<SkippedProtectedRecord>`
  where `SkippedProtectedRecord = (Id, NormalizedPath, Reason)`
- `DeleteSummary.SkippedProtectedCount` for at-a-glance counters
- `IBatchExecutor` logs at Warning level for each skip with the matching
  whitelist Entry's ID (operators can grep "WHITELIST" in logs)

Whitelist is **injected** into the executor so tests can stub it.
The interface is:

```csharp
public interface IFolderWhitelist
{
    bool IsProtected(string normalizedPath);
    IReadOnlyList<WhitelistEntry> All { get; }   // for UI display
}

public sealed record WhitelistEntry(string Id, string NormalizedPrefix, string Reason);
```

#### 9. Data files as source of truth  *(user feedback)*

Ordinal assignments and the built-in whitelist both come from **data
files** shipped under `FluentCleaner.Core/Configuration/BuiltInData/`:

```
FluentCleaner.Core/
  Configuration/
    BuiltInData/
      cleanerEntries.json     <- Ordinal registry for known sections
      systemWhitelist.json    <- Built-in protected path prefixes
```

Both files are `CopyToOutputDirectory=PreserveNewest` in the csproj so they
ship next to the binary. Loading is a one-shot at static-init time.

**Why data files over hard-coded literals or DB**:

| Alternative | Why rejected |
|---|---|
| Hard-coded C# arrays | No way to audit / fix without rebuilding. Operators can't fix typos or add entries. |
| `AppSettings` field | Configuration is fixed at compile/install time, not at user-edit time. Wrong layer. |
| SQLite (Phase 12) | Overkill for seed data of <100 rows. Deferred to Phase 12 per migration roadmap. |
| **JSON data files** (this ADR) | Editable with text editor; diffable in PRs; source-of-truth before SQLite; matches the migration roadmap plan. |

#### 9.a `cleanerEntries.json` schema

```json
{
  "$schema": "fcs/cleaner-entries/v1",
  "entries": [
    { "section": "Microsoft Edge", "ordinal": 17 },
    { "section": "Google Chrome",  "ordinal": 8  },
    { "section": "Firefox",        "ordinal": 4  }
  ]
}
```

- One entry per known Winapp2 section. The section name is the lookup key.
- `Ordinal` is **explicit**, never implicit parser order. Renumbering is
  an edit to this file, no code change.
- Unregistered sections (rare; can happen in field-deployed Winapp2
  versions) get an auto-assigned ordinal starting at `900` to avoid
  collision with the curated registry.
- Loader: `BuiltInCleanerEntries.Load(string path)` returns
  `IReadOnlyDictionary<string, int>` (section → ordinal). Pure function;
  no statics; tested as a unit.

#### 9.b `systemWhitelist.json` schema

```json
{
  "$schema": "fcs/system-whitelist/v1",
  "entries": [
    { "id": "WindowsDrive.001.000", "normalizedPrefix": "c:\\",                                       "reason": "drive root" },
    { "id": "WindowsDrive.002.000", "normalizedPrefix": "c:\\windows",                               "reason": "OS runtime" },
    { "id": "WindowsDrive.003.000", "normalizedPrefix": "c:\\program files",                         "reason": "per-machine installs" },
    { "id": "WindowsDrive.004.000", "normalizedPrefix": "c:\\program files (x86)",                   "reason": "32-bit per-machine installs" },
    { "id": "WindowsDrive.005.000", "normalizedPrefix": "c:\\programdata",                           "reason": "shared machine state" },
    { "id": "WindowsDrive.006.000", "normalizedPrefix": "c:\\users",                                 "reason": "user profile root" },
    { "id": "WindowsDrive.007.000", "normalizedPrefix": "%WINDIR%",                                  "reason": "OS runtime (overlaps with #002)" },
    { "id": "WindowsDrive.008.000", "normalizedPrefix": "${AppContext.BaseDirectory}",                "reason": "the running exe" }
  ]
}
```

- One record per protected path. `Id` and `NormalizedPrefix` are the two
  functional fields; `reason` is for operator-facing logs / UI.
- `${AppContext.BaseDirectory}` is a placeholder resolved at load time;
  the loader substitutes the actual exe directory so the running process
  can never delete itself.
- Loader: `BuiltInSystemWhitelist.Load(string path, IPathExpander env)`
  returns `IReadOnlyList<WhitelistEntry>`. The path-expander dependency is
  another seam (existing `PathExpander` from Core/Services fits).

#### 9.c ID validator

Both files give IDs in the same `<SanitizedStableKey>.<Ordinal>.<NNN>`
shape. A single validator covers both:

```csharp
public static class EntryId
{
    private static readonly Regex Shape = new(@"^[A-Za-z0-9._-]+\.\d{3}\.\d{3}$", RegexOptions.Compiled);

    public static bool IsWellFormed(string id) => Shape.IsMatch(id);
    public static (string StableKey, int Ordinal, int Index) Parse(string id);
    public static string Build(string stableKey, int ordinal, int index);
    public static string For(CleanerEntry entry, int ordinal, int fileKeyIndex);
}
```

`EntryId.IsWellFormed(...)` is the gate that L8 talks about — used by
ID-validity check requests from the UI/API ("is this ID one of mine?").

#### 9.d Phase 12 migration

Both files map directly to SQLite tables:

```sql
CREATE TABLE cleaner_entries (section VARCHAR PRIMARY KEY, ordinal INTEGER NOT NULL);
CREATE TABLE whitelist       (id VARCHAR PRIMARY KEY, normalized_prefix VARCHAR NOT NULL, reason VARCHAR);
```

The migration is a one-shot SQL bulk-insert from each JSON file. No
shape change needed; SQLite data is canonical (BLOB preservation
guaranteed). Step **before** Phase 12 starts: deprecate the JSON files
behind the same loader interface — production reads from SQLite, tests
still feed JSON.

### Step 2 specifics (the one we paused for this ADR)

#### a. IsFile / IsDirectory is an attribute captured at Analysis time

`IEntryStatistics.GetEntry(string)` returns `EntryInfo` with the file/dir
attribute. The Analysis layer sets `Entry.IsFile` once at write time. The
BatchRemover **does not re-probe**; it dispatches on the stored attribute.
Rationale: avoids an I/O syscall per delete; makes Entry truly self-describing.

#### b. Sequential deletion (no maxParallel)

`DeleteOptions` has no `MaxParallel`. Default and only behaviour is sequential.
Rationale:

- HDD: concurrent seeks thrash
- SSD: contention buys little
- USB: unpredictable latency
- failure isolation simpler when one path at a time
- profile first; only add parallel when real workload shows IO-bound

If profiling later shows the bottleneck is wall-clock not contention, revisit
in a follow-up ADR.

#### c. Async contract — explicit

| Concern | Decision |
|---|---|
| Return type | `Task<T>` for every async method. No `void`-returning async helpers. |
| Thread offload | `Task.Run` wraps blocking `File.*` / `Directory.*` calls inside the BCL implementation. The interface makes no promise about which thread. |
| Cancellation | `CancellationToken` on every method. Cancellation aborts **immediately** — the partial `DeleteSummary` is returned, not "finish current then stop". |
| Failure isolation | Per-path `try { } catch (Exception)`. Failures collected into `DeleteSummary.Failures`. One bad file never aborts the batch. |
| Memory bound | Implementations handle paths one at a time; no internal buffering beyond what `IReadOnlyList<string>` already holds. |
| Progress shape | `IProgress<DeleteProgress>` with `{ Done, Total, CurrentPath, BytesFreedSoFar }`. Reported **after** each successful delete, not before. |
| Recycle Bin | Out of scope for v1. P/Invoke `SHFileOperation` is platform-specific and adds ~50 lines + testing surface. Re-add when a user reports accidental loss. |

`DeleteProgress` is emitted **after** the operation completes (success or
recorded failure). This avoids a "I told you it would but didn't" race where
the user cancels based on a promised-but-not-finished delete.

#### d. Mass-folder deletion policy  *(user feedback)*

For folders with very large contents (10k+ files, possibly millions):

| Mechanism | Speed | Notes |
|---|---|---|
| `Directory.Delete(path, true)` (BCL) | Baseline, ~5-50k files/sec depending on disk | Single syscall per file — N syscalls for N files. OK for the typical "Clean User Data" run. |
| `cmd /c rd /s /q` | Slightly faster | Shell-spawn overhead per call; same algorithm internally. |
| `robocopy empty dst /MIR /NFL /NDL /NJH /NJS /NP /NS /NC` | 5-20x faster on HDD, less on SSD | Industry-known fastest path for massive trees on Windows. Issues batch Win32 calls. |

**v1 decision**: use `Directory.Delete(path, true)` unconditionally. If a real
user workload shows it's the bottleneck, switch to `robocopy` in Step 5's
`IBatchExecutor` (or a future refactor introduces a `IRobustDirectoryRemover`
decorator that auto-detects large folders and dispatches to robocopy).

Rationale:

- Profiling-first: don't pre-optimize
- One BCL call = one place to mock in tests
- Adding robocopy later is additive; old API stays

The Step 5 executor receives `IBatchRemover` via constructor. A future
"RobocopyBackedBatchRemover : IBatchRemover" can replace it transparently.

---

## Alternatives considered

### A. SQLite-first (was: replace `JsonRepository<T>` outright)

Rejected for v1. Phase 12 (migration roadmap) holds the SQLite cut for when
scan history actually becomes large. Today, snapshot size is small and
journal is small; JSON append-only is enough.

### B. `IAsyncEnumerable<T>` for List/Delete results

**Status: REJECTED for journal surface (Step 4 landed).** During Step 4
implementation, V4 design review reconsidered whether `IDeleteJournal`
should expose streaming. Consumer analysis showed live UI progress flows
through `IProgress<T>` on the executor, not by streaming the journal.
Post-run analysis uses the `GetAllAsync` snapshot.

Concrete shape that landed:
- `IDeleteJournal.GetAllAsync(ct)` returns `Task<IReadOnlyList<DeleteRecord>>`
  — one-shot snapshot for "what got deleted"
- `IDeleteJournal.AppendAsync(record, ct)` writes one line
- `IDeleteJournal.ClearAsync(ct)` dev/test reset

No `IAsyncEnumerable<T>` in v1's journal. The `IAsyncEnumerable<T>`
type IS available in the BCL (net9.0-windows) and stays in the layer
for **future** use, when a real v2+ consumer needs cross-process live
observation. When that surfaces, add `IDeleteJournal.TailAsync(...)`
with REAL `FileStream + FileShare.ReadWrite` semantics — name the new
method for what it actually does, not under a generic "Stream" label.

The reason this matters: `IAsyncEnumerable<T>` carries an implicit
contract (each yield is "new data"); a snapshot-then-yield impl breaks
that contract silently. Cleanest path is to not expose the type until
something justifies it.

### C. `Interface for IDatabasePathResolver`

Rejected. Single implementation today; interface just to be a single
implementation is YAGNI. Interface added when a second host (Phase 14
webview) needs to swap the implementation.

### D. Drop Entry.IsFile, probe at IBatchRemover.DeleteAsync time

Rejected. User feedback during design: "is file or directory should be known
at analysis time, not retried at deletion". Re-probing costs an `I/O syscall
per delete` and re-introduces the kind of "what if the file changed shape
since analysis" bug we'd rather not have. Entry carries it once.

---

## Consequences

### Positive

- Async + cancellation + progress unblock live UI feedback for any consumer
- Failure isolation means one bad path doesn't kill a 1000-item batch
- Sequential deletion is predictable; failure-mode behavior matches tests
- Entry attribute set means the Delete path can be `if Entry.IsFile File.Delete else Directory.Delete(r, true)` — no I/O probes
- Storage strategy (snapshot + append-only) is restart-safe and simple
- **Composite `<StableKey>.<Ordinal>.<NNN>` ASCII-only IDs are self-documenting + sortable + prefix-matchable + ID-validator-handleable** (three user-feedback rounds refined this from GUID → ordinal-from-implicit → ordinal-from-data-file)
- **Folder-first ordering + planner dedup eliminates 90% of redundant syscalls** in the typical "clean User Data folder" run
- **Whitelist makes accidental catastrophic deletion impossible** at the architectural level (not just policy)
- **Whitelist entries are first-class records with their own IDs** — operators can grep `WindowsDrive.002.000` in logs; UI can show "this path is protected by rule <id>"
- **Data files are the canonical source of truth for ordinals + whitelist** — editable without code change, diff-friendly in PRs, and the seed dataset for the Phase 12 SQLite migration
- **Single ID validator covers both populations** (cleaner Entries + whitelist records) because they share the same shape

### Negative

- Sequential deletion slower than parallel on hot hardware (acceptable: profile first)
- JSON snapshot rewrite for IAnalysisStore updates gets slower as analysis grows (Phase 12 to address)
- Entry carries IsFile flag — if multiple analyses change a path between
  runs, the flag could go stale. Mitigation: re-detect on snap-to-archive
  bounds (out of scope for this ADR; deferred to follow-up)
- **Mass-folder deletes use the slow path** (BCL `Directory.Delete`). Add robocopy only when profile shows it's a real bottleneck
- **User-configurable whitelist** deferred (operators can edit
  `systemWhitelist.json` on disk; runtime UI to add prefixes is a later phase)
- **Data files ship with the binary** — first-run timing of Load is not
  zero. Acceptable because both are <1ms JSON parse. (If ever not: ship
  as embedded resources via `[EmbeddedResource] csproj`.)

### Neutral

- Storage split (snapshot + journal) means UI needs to know which file is
  authoritative for what — documented in IAnalysisStore / IDeleteJournal
  comments

---

## Rollback plan

- `feature/operations-layer` is the only branch carrying the new code.
  Until merge, the main branch is unaffected.
- Old call sites (e.g. `AppSettings.ResolveDatabasePaths`) keep their
  existing API; the new types are purely additive in Core.
- If the layer is abandoned, `git revert` of the merge commit brings the
  branch back to clean state. No data migrations needed because the journal
  format is internal.
- IAnalysisStore journal uses a stable JSON schema (single-record appends);
  if the design changes mid-flight, the migration is "read old, write new".

---

## Migration plan (commits)

| # | What | Files | Tests added |
|---|------|-------|------------|
| 1 | IPathLister + FolderSizeFormatter | 3 src + 2 tests | 14 |
| 2 | IBatchRemover + IEntryStatistics | ~6 src + 2 tests | ~10 |
| 3 | IAnalysisStore (snapshot) | ~3 src + 1 test | ~5 |
| 4 | IDeleteJournal (append-only) | ~3 src + 1 test | ~5 |
| 5 | IInstructionPlanner + IBatchExecutor | ~5 src + 1 test | ~8 |
| 6 | End-to-end pipeline test | 1 test file | ~6 |

Total: ~10 days of work. Each commit compiles + passes 99 existing + new tests.

---

## Amendment 1 — `IEmptyDirectoryPruner` and the close-the-bypass plan (M-7)

**Date**: 2026-08-05
**Status**: ACCEPTED — interface landed, implementation in progress
**Commit (interface)**: this amendment
**Commit (impl + migration)**: pending

### Why this amendment

M-5 declared "operations-layer is the canonical owner" of filesystem
operations. A follow-up audit found four production call sites that still
bypass the layer by calling `System.IO.Directory.*` / `File.*` directly
(266 total occurrences across 63 files, but most are tests / config
reads — only 4 are in the cleaning / scanning / pruning hot paths). The
bypasses are:

| Site | Call | Why it was tactical | Why it's wrong now |
|---|---|---|---|
| `Services/PathExpander.cs` | `Directory.GetFileSystemEntries` (glob expand) | "I just need one wildcard" | Bypasses cancellation + the Win32Find optimisation path; future glob tweaks have to be hand-applied |
| `Services/CleaningService.cs` (× 2 copies) | `Directory.EnumerateFiles` + `Directory.Delete` (empty-prune loop) | "It's a 15-line helper, why abstract" | Two identical copies drift; per-entry try/catch + reparse-point skip are NOT enforced |
| `Operations/Scanning/DatabasePathResolver.cs` | `File.Exists` (3×) | "It's just a probe" | Same predicate copy-pasted 3 times; future "usable path" semantics (junction? reparse?) get re-decided at each call site |

### The new abstraction: `IEmptyDirectoryPruner`

A single async method, deliberately minimal:

```csharp
public interface IEmptyDirectoryPruner
{
    Task<PruneSummary> PruneAsync(string path, CancellationToken ct);
}
```

#### Why a new interface instead of extending `IBatchRemover`

`IBatchRemover` is per-entry. Each tick of `IProgress<DeleteProgress>`
maps to one `EntryInfo`. A prune of a directory tree is one target
producing many deletes — the unit of work and the unit of progress
don't align. Forcing it into `IBatchRemover` would either (a) flatten
the tree into N synthetic `EntryInfo`s (re-probes disk to classify
file/dir, violating ADR-003 §a), or (b) carry the tree as a single
`EntryInfo` with no progress, breaking the existing progress contract.

A separate interface keeps the two concerns clean:
- `IBatchRemover` — *what* to delete, per-entry
- `IEmptyDirectoryPruner` — *who* to empty, per-target

A higher-level batch executor can still call them in sequence with one
shared `IProgress<T>` synthesised at that layer.

#### Contract decisions (locked in by this amendment)

| Decision | Choice | Rationale |
|---|---|---|
| Preserve `path` after prune? | **Yes** — all sub-entries removed, target stays as empty dir | Caller intent is "wipe the contents, keep the bucket". Matches `CleaningService.TryPruneEmptyDirs` semantics |
| Error handling | **Accumulate, don't throw** | Same as `IBatchRemover` (ADR-003 §c) — one bad path must not abort a whole batch |
| Progress reporting | **Not in this interface** | Progress is per-target at the batch layer, not per-child here. Keeping the interface `Task<PruneSummary>` only is a feature, not a limitation |
| Cancellation | **Pre-cancel throws, mid-prune returns partial** | Same as `IBatchRemover` for consistency |
| Reparse-point handling | **Skip + record `PruneFailure`** | Mirrors L-4 junction policy in `RobocopyBatchRemover`; do NOT recurse into external targets |
| Traversal order | **Bottom-up** (leaves first, then ascend) | Partial-failure state is "as-empty-as-possible"; a stuck top-level dir doesn't strand children |

### Negative (additions to ADR-003 §Negative)

- One more interface in the operations layer. Mitigated by its narrow
  surface (one method, one record) and the high duplication it
  eliminates (15 lines × 2 copies → 1 call site).
- `PathExpander` migration adds a new `IPathLister` method, slightly
  broadening that interface's surface. Mitigated by it being the same
  shape as the existing two methods (parent, pattern, CT).

### Rollback

If the abstraction turns out to be wrong:
- `IEmptyDirectoryPruner` is purely additive in Core — no caller breaks.
- The two `CleaningService.TryPruneEmptyDirs` copies keep their old
  inline logic in git history; reverting the migration commits restores
  them.
- The `IPathLister.ListEntriesAsync` addition is a new method; the
  old `PathExpander` code path is preserved until migration lands.

### Follow-up audit command

```
grep -rnE '\b(Directory|File)\.(GetFiles|GetDirectories|GetFileSystemEntries|Enumerate\w+|Delete)' --include='*.cs' .
```

After M-7 completes, this should return only:
- `FluentCleaner.Core/Operations/FileSystem/*` (the library)
- Test fixtures (`*Tests.cs` and `IDisposable.Dispose`)
- Config / logging one-shots (explicitly out of scope per M-7 doc)
