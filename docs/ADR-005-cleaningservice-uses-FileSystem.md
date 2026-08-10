# ADR-005: CleaningService composed from Round 1 FileSystem abstractions

> **Status**: Accepted (2026-08-11)
> **Deciders**: Project author
> **Branch**: `feature/wpf-ui`
> **Companion**: [`MIGRATION_PLAN_PROGRESSIVE.md`](MIGRATION_PLAN_PROGRESSIVE.md) — Round 3
> **Depends on**: Round 1 (FileSystem interfaces)

## Context

Round 1 cherry-picked four FileSystem abstractions into Core:
- `IPathLister` / `IEntryStatistics` / `IEmptyDirectoryPruner` / `IBatchRemover`

But nobody was *using* them. The WPF CleaningService still had
inline `File.Delete` loops and inline empty-directory pruning — exactly
what `IBatchRemover` and `IEmptyDirectoryPruner` exist to encapsulate.

The WinForms branch's CleaningService was a **smaller** version of
ours (no registry handling, no REMOVESELF pruning, no protected
paths). Cherry-picking it would have been a regression, so we picked
the *interface* approach instead: inject the production implementations
that WinForms ships alongside (RobocopyBatchRemover, Win32DeletePruner,
FileSystemEntryStatistics).

## Decision

Replace inline OS calls in `CleaningService.Clean` with composition
over Round 1 interfaces:

| Inline (before) | Interface call (after) | Production impl |
|---|---|---|
| `foreach (var file in FilesToDelete) File.Delete(file)` | `_batchRemover.DeleteAsync(entries, opts, null, token)` | `RobocopyBatchRemover` |
| `TryPruneEmptyDirs(path)` | `await _emptyDirPruner.PruneAsync(path, token)` | `Win32DeletePruner` |
| `new FileInfo(file).Length` (size lookup) | `_stats.GetEntry(file).Size` | `FileSystemEntryStatistics` |

`CleaningService` gains a 3-arg constructor overload for the new
dependencies; the parameterless ctor wires up the production
implementations so existing call sites keep working unchanged.

`Analyze` is **not** refactored in this round. Its inline
`Directory.EnumerateFiles` calls would need to call `IPathLister`
(async APIs), which forces Analyze to become async. That's a bigger
ripple than this round warrants; defer to Round 3.2-followup or
Round 4 (when the Scanning layer lands).

The inline registry deletion stays inline — registry operations
are not part of FileSystem; they belong to a future Round 4
(`Operations/Scanning`).

## Rationale

### Why inject interfaces instead of extending CleaningService?

`CleaningService` becomes:
- **Unit-testable**: pass fake `IBatchRemover` / `IEmptyDirectoryPruner` to
  verify the orchestration logic without touching disk or registry.
- **Swappable**: a future "fast delete via Win32 DeleteFileW" or
  "delete via shell recycle bin" is a new implementation of
  `IBatchRemover` — CleaningService doesn't change.
- **Consistent with Round 1 design intent**: the FileSystem layer
  was prepared *for this refactor*; Round 1 was the foundation,
  Round 3 is the first consumer.

### Why RobocopyBatchRemover + Win32DeletePruner specifically?

They're the production implementations WinForms ships. We use
them here for consistency. Future rounds can swap them if perf
profiling shows a different implementation wins.

### Why not also refactor Analyze to async?

`IPathLister.ListFilesAsync` is async. Making `Analyze` async
requires:
- Changing `AnalyzeAsync` from `Task.Run` wrapper to direct async
- Changing all callers (`CleanerPageViewModel.AnalyzeAsync`)
- Changing `_cts.Token` semantics (async-aware cancel)
- Updating tests

That's 2-3 PRs of work. The current round is the smallest
"first consumer" commit; a follow-up can do the async shift.

## Verification

- `dotnet build FluentCleaner.Wpf` → 0 errors
- `dotnet test` → 189 Core + 17 WPF, all passing
- The inline `TryPruneEmptyDirs` body (~20 lines) is **gone** from
  CleaningService; the separator-count sort rationale comment is
  preserved as a `// (moved to Win32DeletePruner)` breadcrumb

## Consequences

Positive:
- CleaningService is now composition-rooted (DIP per ADR-002)
- Round 1's FileSystem layer has a real consumer (Round 1 was
  "infrastructure for later use" — Round 3 is that later use)
- Future PRs can unit-test CleaningService without disk IO

Negative:
- `RobocopyBatchRemover` shells out to `robocopy.exe` — the existing
  tests on `FileSystemEntryStatistics` cover the abstraction, but
  CleaningService itself can't be unit-tested without an integration
  test runner that has robocopy on PATH. Defer unit tests for
  CleaningService to Round 5 (DI) when we can inject fakes cleanly.
- `CleaningService.CleanAsync` is now genuinely async; the old
  `Task.Run` wrapper is gone. Callers (CleanerPageViewModel) already
  `await` it, so no behavior change.

## Migration status (after this commit)

| Layer | Status |
|---|---|
| FileSystem (Round 1) | ✅ Used here in CleaningService |
| **Data layer (Round 2)** | ✅ JsonSettingsStore used in SettingsPage |
| **CleaningService refactor (Round 3)** | ✅ (this commit) |
| Analysis (Round 3 follow-up) | 🟡 Analyze still inline; async refactor deferred |
| Scanning (Round 4) | 🟡 — registry walk + DatabasePathResolver + BuiltInSystemWhitelist |
| Bootstrapping + DI (Round 5) | 🟡 — enables full unit testing of CleaningService |
| WPF tests (Round 6) | ✅ already covers VM layer |

## Out of scope

- ❌ Analyze refactor (async IPathLister) — Round 3.2-followup
- ❌ CleanerService unit tests — Round 5 (needs DI)
- ❌ Operations/Analysis cherry-pick — separate round (large surface area)
