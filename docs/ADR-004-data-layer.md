# ADR-004: Data layer cherry-pick (Models/Abstractions + Configuration)

> **Status**: Accepted (2026-08-10)
> **Deciders**: Project author
> **Branch**: `feature/wpf-ui`
> **Companion**: [`MIGRATION_PLAN_PROGRESSIVE.md`](MIGRATION_PLAN_PROGRESSIVE.md) — Round 2
> **Depends on**: Round 1 (FileSystem layer — `Operations.FileSystem`)

## Context

WinForms branch's `FluentCleaner.Core` has been fully refactored into
layered abstractions. Round 1 brought the FileSystem leaf layer; this
round cherry-picks the **data layer** that sits above it.

We currently have:
- `Models/{CleanerEntry, ExcludeKeyEntry, FileKeyEntry, RegKeyEntry,
           ScanResult, ScanResultLine}` (Round 1)
- `Models/LastScanEntry.cs` (NEW — cherry-picked this round)

What's new this round:
- `Models/Abstractions/` — Repository pattern (`IRepository`,
  `InMemoryRepository`, `JsonRepository`, `JsonSettingsStore`)
- `Configuration/` — Built-in cleaner entries + system whitelist
  (JSON-backed; ships next to the binary)

## Decision

Cherry-pick from `feature/winforms-cleaner-scan-on-startup`:

| File | Lines | Notes |
|---|---|---|
| `Models/Abstractions/IRepository.cs` | ~20 | Generic CRUD contract |
| `Models/Abstractions/InMemoryRepository.cs` | ~70 | Test / in-process impl |
| `Models/Abstractions/JsonRepository.cs` | ~80 | File-backed generic repo |
| `Models/Abstractions/JsonSettingsStore.cs` | ~120 | Settings-shaped repo |
| `Models/LastScanEntry.cs` | ~30 | `Date`, `BytesFreed`, `ItemsRemoved` |
| `Configuration/BuiltInCleanerEntries.cs` | ~50 | `Load()` over embedded JSON |
| `Configuration/BuiltInData/cleanerEntries.json` | data | ~500 entries |
| `Configuration/BuiltInData/systemWhitelist.json` | data | OS files to skip |

Plus tests for everything above that builds.

### Skipped (deferred)

| File | Reason |
|---|---|
| `Configuration/BuiltInSystemWhitelist.cs` | Depends on `Operations.Scanning` (Round 4 — `KnownFolder`/`FolderStats` etc.). The corresponding `BuiltInSystemWhitelistTests.cs` is also deferred. When Round 4 lands, this round's diff can be re-applied verbatim. |
| `Configuration/BuiltInSystemWhitelistTests.cs` | Same — references the deferred whitelist class. |
| `Models/ScanResultLine.cs` | Already present in our Core from Round 1 (`ScanResult.cs`); no change needed. |

## Rationale

### Why Models/Abstractions now?

`JsonSettingsStore` is the foundational piece that lets us **swap
`AppSettings.Instance` for an `IAppSettings` interface** in Round 5+
without a giant PR. Today every VM still calls
`AppSettings.Instance.Load()` / `.Save()` — that's the singleton
flagged in `REVIEW_SERVICES_VIEWMODELS.md` § P3.3 ("Hard to test;
not thread-safe; acceptable for POC").

With `JsonSettingsStore` already in Core, the next step is:
```csharp
public interface IAppSettings : INotifyPropertyChanged
{
    string? Theme { get; set; }
    HashSet<string> SelectedEntries { get; }
    // ... (subset of AppSettings surface)
}
public sealed class JsonAppSettings : IAppSettings { /* delegates to JsonSettingsStore */ }
```
Then VMs depend on `IAppSettings`, tests pass `FakeAppSettings`. That's
P2 follow-up; this ADR just lands the infrastructure.

### Why Configuration now?

`BuiltInCleanerEntries.Load()` reads the bundled JSON and returns a
list of `CleanerEntry`. The data layer was previously missing this
canonical "what entries ship with the app" list — every code path
that wanted built-in entries had to invent its own. With it in Core,
future modules can consume it directly (e.g., CleanerPage's "Reset
to defaults" command can show the shipped set, Round 4's
`Winapp2Analyzer` can use it as the default source, etc.).

### Why skip BuiltInSystemWhitelist?

It needs `Operations.Scanning` (Round 4). Picking it now forces Round 4
to land first, which is the opposite of "progressive". The whitelist
is small (1 .cs + 1 .json) and the diff applies cleanly later.

## Migration status (after this commit)

| Layer | Status |
|---|---|
| FileSystem (Round 1) | ✅ |
| **Data layer (Round 2)** | ✅ (this commit) |
| Analysis (Round 3) | 🟡 — CleaningService still uses raw `Directory.EnumerateFiles` |
| Scanning (Round 4) | 🟡 — needed to land `BuiltInSystemWhitelist` |
| Bootstrapping (Round 5) | � |
| WPF tests (Round 6) | 🟡 |

## Verification

- `dotnet build FluentCleaner.Wpf.csproj` → 0 warnings, 0 errors
- `dotnet test tests/FluentCleaner.Core.Tests/` → **189 / 189 passing**
  (153 baseline + 36 data-layer tests)
- Visual behavior: unchanged (this is pure infrastructure — no UI)

## Out of scope

- ❌ Replacing `AppSettings.Instance` with `IAppSettings` interface — P2
- ❌ BuiltInSystemWhitelist (deferred to Round 4)
- � BuiltInCleanerEntries consumption by any page — Round 4 picks this up
