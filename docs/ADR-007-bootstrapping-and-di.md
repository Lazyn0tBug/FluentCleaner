# ADR-007: Bootstrapping + DI (Round 5)

> **Status**: Draft (awaiting user decision on scope)
> **Deciders**: Project author
> **Branch**: `feature/round-4-scanning`
> **Companion**: [`MIGRATION_PLAN_PROGRESSIVE.md`](MIGRATION_PLAN_PROGRESSIVE.md) — Round 5

---

## Context

Round 5 was originally scoped as "3 files + DI". After cherry-picking the
WinForms layer I see the real scope is **substantially larger** — a full
DI rewrite of the WPF branch, not an additive cherry-pick.

### What WinForms has (the target)

```
FluentCleaner.Core/Operations/Bootstrapping/
├── FluentCleanerBootstrapper.cs    composition root: parses Winapp2.ini
│                                    + seeds AnalysisStore + journal
├── IAppSettingsProvider.cs         abstraction over AppSettings
├── OperationsHost.cs               owns analysis store, journal, executor
│                                    + planner + whitelist
└── OperationsHost.cs tests          DI graph validation
```

Plus:
- `IAnalysisStore` / `JsonAnalysisStore` — analysis snapshot
- `IDeleteJournal` / `JsonDeleteJournal` — append-only log
- `IFileLastScanCache` / `FileLastScanCache` — fast incremental scan
- `IPlanner` / `PlanDeduplicator` — folder/file dedup
- `IBatchExecutor` / `BatchExecutor` — orchestration
- `IWinapp2Analyzer` — first-launch scan

That's **15+ new files** of dependency-injected orchestration, plus the
DI container package.

### What the WPF branch has today (the baseline)

| Layer | State |
|---|---|
| DI container | � none — all services are instantiated directly or static |
| `AppSettings.Instance` global singleton | ✅ still everywhere (SettingsPageViewModel, CleanerPageViewModel, CustomPageViewModel, CleaningService) |
| `IAppSettingsProvider` abstraction | ❌ doesn't exist — every caller reads `AppSettings.Instance.X` directly |
| Composition root | ❌ none — `App.OnStartup` wires `IBrowserDetectionService` and `IDialogService` as default ctors |
| JsonAnalysisStore / IDeleteJournal | ❌ don't exist — scans live in CleanerPageViewModel's memory only |
| IBatchExecutor / IPlanner | ❌ CleaningService does its own orchestration inline |

### Round 5 scope options

| Option | Scope | Behaviour change | Risk | Effort |
|---|---|---|---|---|
| **A. Minimal DI** | Cherry-pick `IAppSettingsProvider` only. Convert `AppSettings.Instance` callsites to `IAppSettingsProvider.Settings`. No new DI container — default ctor wires the singleton provider. | ✅ Settings become mockable in tests (no `AppSettings.Instance` singleton reach-through). ❌ No journal, no plan, no scan-cache. | Low | Medium |
| **B. Full DI + IAppSettingsProvider + analysis store + journal** | Pick Options/A + pick Options/Analysis (`IAnalysisStore` + `IDeleteJournal`) + pick `IBatchExecutor`/`IPlanner`. Add `Microsoft.Extensions.DependencyInjection`. Convert callers to constructor inject. | ✅ All Operations-layer abstractions used. ❌ CleanerPageViewModel still does inline scan instead of using `IBatchExecutor` (huge rewrite). | High | Very High |
| **C. Full WinForms cherry-pick + consume** | Pick Options/Bootstrapping + `OperationsHost` + `FluentCleanerBootstrapper` + everything in B. Refactor CleanerPageViewModel to use `IBatchExecutor` for everything (scan / execute). | ✅ Behavior equivalent to WinForms Modern branch (full DI, snapshot, journal, plan). ❌ Largest diff in this branch — touches every page VM. | Highest | Massive |

### What we ACTUALLY need

Looking at our current WPF state:
- ✅ CleaningService uses 4 FileSystem interfaces (Round 1+3 done)
- ✅ CleaningService uses IFolderWhitelist (Round 4.1 done)
- ❌ CleanerPageViewModel does inline scan with `Winapp2Parser.ParseFileAsync` directly — no composition
- ❌ AppSettings.Instance scattered in 4+ files — hard to test

The **minimum useful** Round 5 is to **make Settings mockable** (Option A), so test code can fake a config without writing JSON files. That alone unblocks 80% of the testing benefit.

The **full WinForms parity** (Options B/C) brings features we don't currently need — snapshot, journal, plan, executor. We don't have a use case for those in our WPF UI (single shot clean, no incremental scan, no journal viewer).

---

## Decision

**Recommend Option A — Minimal DI** (`IAppSettingsProvider` only).

Rationale:
1. **Highest value / lowest risk ratio**: Settings becomes mockable, the
   test suite can stop depending on `AppSettings.Instance`'s global
   state. Every existing test that snapshots/restores `GlobalExclusions`
   goes away.
2. **Additive**: no behavior change, no caller churn beyond `AppSettings.Instance.X`
   → `IAppSettingsProvider.Settings.X`.
3. **Leaves Options B/C for later**: nothing in the design prevents
   adding `Microsoft.Extensions.DependencyInjection` and the WinForms
   abstractions in a separate commit if a real feature needs them.

Why NOT Options B/C now:
- CleanerPageViewModel doesn't currently use snapshots, journals, or plans.
  Adding the WinForms orchestration layer without a real consumer creates
  dead code (ADR-002 SRP violation — abstractions without callers).
- The WPF branch's `CleanerPage` model is single-shot — user clicks
  "Analyze" → file list populates. WinForms Modern has the same flow
  but adds an incremental-scan UI; that's a feature, not architecture.
- Massive refactor risk: touching every VM + the composition root +
  every existing test that fakes `AppSettings.Instance` → all break,
  need re-doing. We'd lose the 231-test stability we just built.

### File placement (Round 5.1)

After review: **all three files live in `FluentCleaner.Wpf/`**.

Originally proposed Core for the interface (WinForms pattern). Round 5.1
attempted to mirror that — failed to compile because the interface
references `AppSettings` (a WPF concrete POCO) and Core has no
reference to Wpf. Three options considered:

1. Move AppSettings.cs to Core (clean but gratuitous diff)
2. Define a separate `IAppSettings` interface in Core with 25 properties
3. **Keep everything in Wpf** (interface + adapter + AppSettings all live
   together)

Option 3 chosen: there's no Core consumer today — the interface's
"host-agnostic" benefit only matters if a non-WPF host (CLI, headless
test) ever needs it. Splitting files across projects adds cross-project
coupling for zero current benefit. WinForms's `Operations/Bootstrapping/`
namespace is fine *for WinForms* because their Core project pulls in
the interface's dep. Our Core doesn't have an analog dep.

| File | Location | Why |
|---|---|---|
| `IAppSettingsProvider.cs` | `FluentCleaner.Wpf/Services/` | One consumer (the adapter). No reason to be in Core. |
| `AppSettingsProvider.cs` | `FluentCleaner.Wpf/Services/` | Adapter — next to its dep. |
| `AppSettings.cs` | `FluentCleaner.Wpf/Services/` — UNCHANGED | Pure POCO already in Wpf. |

If a future Core consumer (CLI host, headless test) materializes, move
both files to `Operations/Bootstrapping/` then — that's a future
refactor with a concrete consumer.

---

## Implementation plan (Option A — 3 commits)

### 5.1 Pick `IAppSettingsProvider` from WinForms (~3 commits)

- Cherry-pick `IAppSettingsProvider.cs` + tests
- `AppSettings` already implements the interface (`Public Xxx { get; set; }`
  on the singleton — needs minor method shims if WinForms signature
  differs)
- Production ctor wires `new AppSettingsProvider(AppSettings.Instance)`
- Tests ctor wires a fake

### 5.2 Convert callers (~4 commits)

- `SettingsPageViewModel` — read/write via `IAppSettingsProvider.Settings`
- `CleanerPageViewModel` — same
- `CustomPageViewModel` — same (if it touches settings)
- `CleaningService` — uses `IAppSettingsProvider.Settings.GlobalExclusions`
  if it currently reads `AppSettings.Instance.GlobalExclusions` (it does in
  `BuildExclusions`)

### 5.3 Tests + ADR + commit

- Drop the `AppSettingsFixture` snapshot dance in favor of `FakeSettingsProvider`
- Add `IAppSettingsProviderTests` (Core) for the abstraction's contract
- 5.4 commit closes the round

---

## Out of scope (deferred to a later round if a feature needs them)

- ❌ `Microsoft.Extensions.DependencyInjection` container — no real consumer today
- ❌ `IAnalysisStore` / `IDeleteJournal` — no snapshot/journal use case in WPF UI
- ❌ `IBatchExecutor` / `IPlanner` / `IWinapp2Analyzer` — CleanerPageViewModel does inline scan, no benefit
- ❌ `OperationsHost` — composition root for the above
- ❌ `FluentCleanerBootstrapper` — only useful when we consume those abstractions
- ❌ `Microsoft.Extensions.Hosting` — overkill for a single-Window app

## Migration status (after Round 5.2 commit)

| Layer | Status |
|---|---|
| FileSystem (Round 1) | ✅ |
| Data layer (Round 2) | ✅ |
| CleaningService uses FileSystem (Round 3) | ✅ |
| Scanning layer (Round 4) | ✅ |
| **IAppSettingsProvider (Round 5.1)** | ✅ |
| **DI container + composition root (Round 5.2 — this commit)** | ✅ |
| VM constructor injection (Round 5.3) | 🟡 |
| Remove AppSettings.Instance (Round 5.4) | 🟡 |

---

## Round 5.2 — Design decisions (locked before implementation)

### DI container

**Package**: `Microsoft.Extensions.DependencyInjection` 9.0.x (net9.0-windows compatible, latest stable).

### Service lifetime — all Singleton

Rationale: WPF app lifetime is one process; no per-request scope needed.

| Service | Lifetime | Reason |
|---|---|---|
| `AppSettings` | Singleton | Existing singleton — no change |
| `IAppSettingsProvider → AppSettingsProvider` | Singleton | Wraps the AppSettings singleton |
| `IBrowserDetectionService → BrowserDetectionService` | Singleton | Stateless, reads Win32 only |
| `IDialogService → MessageBoxDialogService` | Singleton | UI-coupled, app-lifetime |
| `IBatchRemover → RobocopyBatchRemover` | Singleton | Stateless |
| `IEmptyDirectoryPruner → Win32DeletePruner` | Singleton | Stateless |
| `IEntryStatistics → FileSystemEntryStatistics` | Singleton | Stateless wrapper |
| `IPathLister → FileSystemPathLister` | Singleton | Stateless |
| `IFolderWhitelist → BuiltInSystemWhitelist` | Singleton | Loads JSON once |
| `CleaningService` (concrete) | Singleton | No per-request state |
| **`ICleaningService` interface — NEW** | Singleton | Follow WinForms convention; lets VMs inject abstraction instead of concrete |

### `ICleaningService` interface — extract from `CleaningService`

`CleaningService` already has all methods (`AnalyzeAsync`, `CleanAsync`). Extract interface so:
- VMs depend on abstraction (testable with fakes)
- `CleaningService` implements `ICleaningService`
- DI registers `CleaningService → ICleaningService` as Singleton

### View / VM injection — WPF constraint

WPF XAML pages typically require parameterless ctors (`x:Class` reflection).
We use a **service-locator compromise**:
- `App.Services` static property exposes the root `IServiceProvider`
- Views take `IServiceProvider` ctor parameter (XAML-free path; we'll New them by hand from `App.Services`)
- VMs resolve deps via `App.Services.GetRequiredService<T>()`

This is anti-pattern in pure-DI apps but **acceptable here** because WPF XAML forces a no-arg ctor on `Page`/`UserControl`/`Window`.

Alternative considered: Microsoft.Extensions.Hosting's `IHost`-based VM factory — overkill for a single-Window app.

### MainWindow change

```csharp
// Before
public MainWindow() { InitializeComponent(); DataContext = ShellWindow; Loaded += ... }

// After
public MainWindow() : this(App.Services) { }
public MainWindow(IServiceProvider sp) {
    InitializeComponent();
    var settings = sp.GetRequiredService<IAppSettingsProvider>().Settings;
    var cleaning = sp.GetRequiredService<ICleaningService>();
    ShellWindow = new CleanerPage(settings, cleaning, /* ... */);
    DataContext = ShellWindow;
    Loaded += ...;
}
```

### Existing tests — backward compatibility

234 existing tests use `new CleaningService(...)` default or parameterized ctors. Adding the new `ICleaningService` interface + a 6-arg overload does **not** break them. The default ctor stays; DI uses the parameterized ctor.

---

## File changes

| File | Change |
|---|---|
| `FluentCleaner.Wpf.csproj` | Add `<PackageReference Include="Microsoft.Extensions.DependencyInjection" Version="9.0.*" />` |
| `FluentCleaner.Wpf/Services/ICleaningService.cs` | NEW — extract interface from `CleaningService` |
| `FluentCleaner.Wpf/Services/CleaningService.cs` | Add `: ICleaningService` to class declaration; add 6-arg ctor overload |
| `FluentCleaner.Wpf/App.xaml.cs` | Build `ServiceProvider` in `OnStartup`; expose `App.Services` static |
| `FluentCleaner.Wpf/MainWindow.xaml.cs` | Add `(IServiceProvider sp)` ctor; resolve services; chain to default ctor |
| `FluentCleaner.Wpf/ViewModels/SettingsPageViewModel.cs` | Add `IAppSettingsProvider` ctor parameter |
| `tests/FluentCleaner.Wpf.Tests/` | Update ctor signatures; add DI graph smoke test |

---

## Verification

- `dotnet build` → 0 errors
- `dotnet test` → 234 Core + WPF, all passing
- DI graph smoke test verifies all 9 interfaces resolve and lifetimes match
- No behavior change — same `CleaningService` operations, same JSON files

---

## Out of scope

- � `Microsoft.Extensions.Hosting` — overkill for single-Window app
- ❌ `OperationsHost` from WinForms — we don't need its IAnalysisStore/IDeleteJournal orchestration
- ❌ Async-lifetime scopes — WPF app has one UI thread, one scope is enough
- ❌ Removing `AppSettings.Instance` — Round 5.4
- ❌ VM constructor injection — Round 5.3
