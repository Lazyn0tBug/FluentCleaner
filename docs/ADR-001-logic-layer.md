# ADR-001: Introduce Logic layer for business logic separation

- **Status**: Accepted (2026-08-04)
- **Branch**: `architecture/logic-layer` (cut from v0.2)
- **Deciders**: Lazyn0tBug

## Context

The WinForms project has accumulated 13 services and 8 viewmodels in `FluentCleaner.WinForms.{Services,ViewModels,Forms,Controls}`. The data types — `CleanerEntry`, `ScanResultLineData`, `CleanerEntryRow`, `CleanerCategory`, `CustomEntryInfo` — are defined as mutable classes inside Forms or Controls. Concrete symptoms:

- **Testability is bounded.** Only 4 of 13 services have unit tests (`Winapp2Parser`, `PathExpander`, `AppSettings`, `PathResolver`). `CleaningService`, `CustomEntryService`, `DetectionService` cannot be tested in isolation because their domain types are coupled to Form/Controls.
- **WebView2 migration path is unclear.** The current dependency graph (Forms → Services, Services → Models) makes it hard to swap WinForms for a Blazor/WebView2 host without rewriting the service layer.
- **Domain types are mutable.** `CleanerEntry.IsSelected` is a public setter; `CleanerCategory.Entries` is `List<>` not `IReadOnlyList<>`. Cross-layer mutation is the only way data moves between Layers today.
- **Reusable business logic.** The Cleaner logic (scan files, registry, dedupe, post-clean hooks) is the only durable part of the codebase. The UI is replaceable.

## Decision

Adopt a 4-layer architecture. Introduce a new class library `FluentCleaner.Logic` (net9.0) as the **business logic** layer. WinForms becomes a **thin UI client** that depends only on `Logic`. Persistence is deferred behind an `IRepository<T>` interface; the in-memory implementation comes first.

```
┌──────────────────────────────────────────┐
│  UI Layer (WinForms / Blazor / WebView2) │   ← ViewModel + DataBinding only
└──────────────────┬───────────────────────┘
                   │ references
                   ▼
┌──────────────────────────────────────────┐
│  Logic Layer (FluentCleaner.Logic.dll)    │   ← business rules + use cases
│  - CleaningService, DetectionService,    │   - holds no data of its own
│  - CustomEntryService, etc.               │   - uses IRepository<T>
└──────────────────┬───────────────────────┘
                   │ references
                   ▼
┌──────────────────────────────────────────┐
│  Domain (POCO records in Logic)           │   ← records, immutable
│  - CleanerEntry, ScanResult, Category,   │   - IReadOnlyList<T> for collections
│  - CustomEntryInfo, RegistryToDelete     │   - no behaviour, only data
└──────────────────┬───────────────────────┘
                   │ referenced by
                   ▼
┌──────────────────────────────────────────┐
│  DataAccess (IRepository<T>)              │   ← persistence abstraction
│  - InMemoryRepository (now)              │   - future: SQLite / JSON
│  - SqliteRepository (later)               │   - hidden behind interface
└──────────────────────────────────────────┘
```

**Step 1 (this commit range)**: ADR + Domain types POCO refactor + WinForms 0-line change. Step 2 (next): `IRepository<T>` + `InMemoryRepository`. Step 3: 30+ service-level tests. Step 4 (deferred): persistence choice. Step 5 (deferred): webview host.

## Consequences

**Positive**

- **Testability**: domain types become `record`s and `IReadOnlyList<>`-backed; services can be tested without UI mocks.
- **WebView2 migration path is clear**: `FluentCleaner.Logic` becomes the shared library between the WinForms client and any future Blazor/WebView2 host.
- **Persistence is one PR away**: `IRepository<T>` will let us swap in SQLite or JSON without changing Logic.
- **Domain types become the contract**: every layer above Logic sees the same immutable record types; the WinForms view-models wrap, not duplicate, them.

**Negative**

- **One-time refactor cost.** Form/Controls consumers update their `using` statements; no logic changes. Estimated 1-2 hours of busywork.
- **Decision is hard to revert.** Once services live in `FluentCleaner.Logic`, moving them back is a multi-day effort. The git revert path works (services still exist in the old location) but a real revert would require reinstating the original namespaces.
- **The "what is a domain type" question.** Some types are clearly data (e.g. `CleanerEntry`, `CustomEntryInfo`); some are pure plumbing (e.g. `ScanResultLineData`); some are still ambiguous (e.g. the various VM wrappers). This ADR commits to "convert the obvious ones; leave the rest".
- **Two naming conventions will co-exist** during the transition: existing namespaces stay for backwards compatibility; new code lives in the Logic namespace. This is a transient state.

## Alternatives

**Status quo.** Keep services in `FluentCleaner.WinForms.Services`. Cost: zero. Trade-off: tests stay at 30% coverage, webview path stays blocked.

**Process-service from day one.** Stand up `FluentCleaner.Backend.exe` (ASP.NET Core Worker Service) and have WinForms call it over HTTP. Cost: 1-2 days. Trade-off: IPC overhead on every Scan/Clean (a system-wide file walk would be ~1-5ms per call), deployment complexity, premature. Defers reusability until webview is actually built.

**Pure-library, no test refactor.** Just move services to a library; don't change types or tests. Cost: half a day. Trade-off: still bounded by the same data-shape problems. This is the first half of this ADR; the rest of the ADR addresses the testability and reusability that pure-library alone doesn't.

## Rollback

`git revert` of the commits that introduced the Logic layer. The original services still exist in `git log` history; restoring them is mechanical. WinForms `using` statements revert to the old namespaces via the same revert. Persistence is not introduced until Step 2, so there is no data layer to roll back. Estimated rollback time: < 30 minutes.

## Open questions

- **`FluentCleaner.Logic` or `FluentCleaner.Application` or `FluentCleaner.Domain`?** Recommendation: `FluentCleaner.Logic` (the user proposed this name; "Application" is more DDD-flavoured, "Domain" is ambiguous with the data layer). Defer to Step 1b.
- **DI container or service locator?** WinForms does not ship a DI container. Options: `Microsoft.Extensions.DependencyInjection` (familiar, ~10 packages), or hand-rolled service locator (zero dependencies). Defer to Step 2 — current Step 1 only needs the namespace move.
- **Where do the ViewModels live?** `CleanerCategoryViewModel`, `CleanerEntryViewModel` etc. are UI-specific (they wrap domain types and add INotifyPropertyChanged). They stay in `FluentCleaner.WinForms.ViewModels`. The Logic layer returns POCOs; WinForms viewmodels adapt them. This is the cleanest separation; the alternative (push VM concerns into Logic) makes Logic depend on `CommunityToolkit.Mvvm.ComponentModel`, which is UI-flavored.
- **Does FluentCleaner.Core get renamed to FluentCleaner.Logic?** Yes — Core is currently netstandard2.0, Logic will be net9.0-windows. The rename + TFM bump is part of Step 1b.

## References

- `docs/TODO.md` — Phase 11+ plan with Step 1-5 breakdown
- `docs/UI_REFACTOR_PLAN.md` — Phase 10 plan that established the UserControl + TableLayoutPanel pattern
- `docs/PHASE_10_RECAP.md` — recap of Phase 10 lessons learned
- `architecture/logic-layer` branch — the working branch
- `v0.2` tag — last stable checkpoint
