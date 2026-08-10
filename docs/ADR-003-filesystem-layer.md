# ADR-003: Cherry-pick FileSystem layer from feature/winforms-cleaner-scan-on-startup

> **Status**: Accepted (2026-08-10)
> **Deciders**: Project author
> **Branch**: `feature/wpf-ui`
> **Companion**: [`MIGRATION_PLAN_PROGRESSIVE.md`](MIGRATION_PLAN_PROGRESSIVE.md) — Round 1

## Context

The WinForms branch has a fully refactored `FluentCleaner.Core` organized into four Operations sublayers (`Analysis`, `Bootstrapping`, `FileSystem`, `Scanning`), plus `Configuration` (built-in cleaner entries) and `Models/Abstractions` (repository pattern). The branch ships 60+ tests against this refactored Core.

The WPF branch needs the same domain logic to drive its pages. We have two paths:

1. **Big-bang cherry-pick** — copy the entire refactored Core in one go
2. **Progressive cherry-pick** — pick leaf-most layer first, validate, then ascend

We chose progressive. The first leaf is **FileSystem** because:
- Zero domain coupling (no references to `CleanerEntry` / `ScanResult` / `RegistryItemToDelete`)
- Sets the pattern: interface + implementation + zero-alloc P/Invoke + tests
- Future layers (Analysis, Scanning) all depend on FileSystem
- Failure is cheap — one revertable commit if the design doesn't fit

## Decision

Cherry-pick from `feature/winforms-cleaner-scan-on-startup`:
- **24 implementation files** under `FluentCleaner.Core/Operations/FileSystem/`
- **`FluentCleaner.Core/AssemblyInfo.cs`** (carries `[assembly: DisableRuntimeMarshalling]` and `InternalsVisibleTo`)
- **20 test files** under `tests/FluentCleaner.Core.Tests/Core/Operations/FileSystem/`
- **`FluentCleaner.Benchmarks/`** project + `Program.cs`

To make these compile, change:
- `FluentCleaner.Core/FluentCleaner.Core.csproj` — bump `TargetFramework` from `netstandard2.0` to `net9.0-windows`, add `<AllowUnsafeBlocks>true</AllowUnsafeBlocks>`, drop the now-redundant `System.Text.Json` / `IndexRange` / `Microsoft.Win32.Registry` polyfills (all in net9 BCL)

## Rationale

### Why net9.0-windows (and not net10.0-windows)?

Both branches target `net9.0-windows` locally. The Core's `[LibraryImport]` P/Invoke attribute and `StringMarshalling` enum only exist in `.NET 7+`; netstandard2.0 can't see them. The WinForms branch made this same TFM change and documented the rationale in their Core csproj.

### Why drop the polyfills?

`netstandard2.0` was the legacy target kept for compatibility with the (closed-source) `net48 Classic`. That compatibility is no longer relevant — the Modern WinUI project has been removed from this branch's `.slnx`, and `FluentCleaner.Wpf` already targets `net9.0-windows`. The polyfills are dead weight.

### Why disable runtime marshalling (`[assembly: DisableRuntimeMarshalling]`)?

The FileSystem layer uses `fixed byte[]` buffers in `Win32Find.ZeroAlloc.cs` to avoid managed-side allocations on every `FindNextFileW` call. The runtime marshaller can't handle `fixed byte[]`; disabling it lets the source-gen P/Invoke use the fast path. The WinForms branch documented the trade-off (`SetLastError` is lost on those calls; the pruner gracefully degrades to "Win32 0" for failed deletes).

### Why delete 2 cross-layer tests instead of fixing them?

`PInvokeEndToEndPipelineTests.cs` and `Win32FindPathListerTests.cs` reference `CleaningService` — which lives in Core/Services, not in FileSystem. End-to-end tests belong to Round 3 (Analysis), where the CleaningService refactor lands. Keeping them now would force premature Service-layer cherry-pick.

### Why create a new `FluentCleaner.Core.Tests/` instead of reusing `FluentCleaner.WinForms.Tests/`?

The WinForms.Tests csproj references `FluentCleaner.WinForms` (UI), which we don't have. A new project that references only `FluentCleaner.Core` lets us actually run the tests on this branch. The two projects can coexist; the WinForms.Tests files stay tracked but won't build until the WinForms UI lands (out of scope here).

## Consequences

Positive:
- 153 tests passing — covers Win32Find P/Invoke wrappers, empty-directory pruning, file-system entry statistics, path normalization, deletion summaries, robocopy batching
- Interface-first design pattern established (`IPathLister` / `IEmptyDirectoryPruner` / `IBatchRemover` / etc.) — direct fit for ADR-002's "Service 接口 + DIP"
- Zero-allocation Find loop benchmarked in `FluentCleaner.Benchmarks`
- Test infrastructure (xUnit + Microsoft.NET.Test.Sdk 17.11.1) in place for future rounds

Negative:
- Core TFM changed (`netstandard2.0` → `net9.0-windows`) — any future consumer targeting netstandard2.0 would break. Today only `FluentCleaner.Wpf` consumes Core, and it's also net9.0-windows, so no impact.
- `[assembly: DisableRuntimeMarshalling]` means `SetLastError` info is lost on `[LibraryImport]` calls. The pruner degrades gracefully but error messages are coarser.
- WinForms.Tests project files exist in the tree but won't compile (reference missing UI project). Tracked for future cleanup.

## Migration status (after this commit)

| Layer | Status |
|---|---|
| **FileSystem** (Round 1) | ✅ Cherry-picked, 153 tests passing |
| Data layer (Models/Abstractions + Configuration) | 🟡 Round 2 |
| Analysis (Round 3) | 🟡 Will refactor CleaningService to use IPathLister etc. |
| Scanning (Round 4) | 🟡 Winapp2Analyzer vs current Winapp2Parser decision |
| Bootstrapping (Round 5) | 🟡 Decision: introduce Microsoft.Extensions.DependencyInjection? |
| WPF tests (Round 6) | 🟡 VMs + ViewModels |

## Out of scope

- **Refactoring CleaningService to use the new interfaces** — deferred to Round 3 to keep this commit small and reversible
- **Removing the dead `FluentCleaner.WinForms.Tests/` directory** — the WinForms branch's tests are tracked; cleaning them up is a separate PR
- **CleaningService.cs improvements from the WinForms branch** (ILogger integration, etc.) — Tier B in the migration plan, deferred to Round 3
