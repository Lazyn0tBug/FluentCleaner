# ADR-002: MVVM strictness — three layers, code-behind is for view plumbing only

> **Status**: Accepted (2026-08-10)
> **Deciders**: Project author
> **Branch**: `feature/wpf-ui`
> **Companion**: [`WPF_MVVM_GUIDELINES.md`](WPF_MVVM_GUIDELINES.md) — practical rules
> **Related**: [`REVIEW_SERVICES_VIEWMODELS.md`](REVIEW_SERVICES_VIEWMODELS.md), [`UI_REFACTOR_PLAN.md`](UI_REFACTOR_PLAN.md)

## Context

WPF's `Binding` + `INotifyPropertyChanged` make MVVM native to the framework, but the choice of **how strict** the layering is still up to the team. The current `feature/wpf-ui` branch is the strictest it has ever been — `[ObservableProperty]` source generation, no business logic in `App.xaml.cs`, code-behind reduced to plumbing — but several files still have business logic that should move.

## Decision

Three layers, **strict**:

```
┌─────────────────────────────────────────────────────────┐
│  View  (XAML + code-behind)                             │
│  - XAML: bindings, styles, layout                       │
│  - code-behind: ONLY InitializeComponent + view-only    │
│    plumbing (drag/drop handlers, focus mgmt, animation  │
│    glue). No file I/O. No process spawning. No business │
│    state mutation.                                     │
└─────────────────────────────────────────────────────────┘
                       │  Binding / Command
                       ▼
┌─────────────────────────────────────────────────────────┐
│  ViewModel  (CommunityToolkit.Mvvm)                      │
│  - [ObservableProperty] for all bindable state          │
│  - [RelayCommand] for user actions                      │
│  - Holds no UI types (no Window, no Brush, no Color)    │
│  - Orchestrates Services; never touches filesystem      │
│    or shell directly                                    │
└─────────────────────────────────────────────────────────┘
                       │  service interface
                       ▼
┌─────────────────────────────────────────────────────────┐
│  Service  (plain C# class or static)                    │
│  - File I/O, registry, processes, HTTP, Winapp2 parsing │
│  - No UI dependencies (no MessageBox, no Window)        │
│  - Throws exceptions; never logs+swallows (caller logs)  │
│  - Unit-testable in isolation                           │
└─────────────────────────────────────────────────────────┘
```

Code-behind may contain:
- `InitializeComponent`
- Drag/drop, focus, or keyboard glue (e.g., `Input_KeyDown` parsing Enter vs Escape)
- `Dispatcher.Invoke(...)` to marshal service callbacks back to the UI thread

Code-behind **must not** contain:
- File / registry / process / HTTP calls (delegate to Service)
- Direct construction of dialogs (delegate to `IDialogService`)
- Direct construction of `OpenFileDialog` / `SaveFileDialog` (delegate to `IFilePickerService`)
- `ResourceService.Get(...)` for business strings (those go in the VM via `GetLocalized(key)`)

## Rationale

### Why strict now and not later?

The WinForms UI refactor documented in [`UI_REFACTOR_PLAN.md`](UI_REFACTOR_PLAN.md) shows what "fix it later" costs: 1450 lines of layout math, three rounds of overlap-bug chasing, and a separate refactor branch. Loose MVVM invites the same kind of debt — every `Click` handler that touches the filesystem is one future bug away from being untestable.

The WPF branch hasn't migrated `CleanerPage` yet (largest page, ~462 lines XAML + 299 lines code-behind). Locking in the layer rules before that migration prevents another loose-MVVM debt from accruing.

### Why three layers, not four?

WPF projects often add a "Model" layer (domain entities) on top of Service. This codebase already has it — `FluentCleaner.Core/Models` (CleanerEntry, ScanResult, RegistryItemToDelete, etc.) is the model. Service operates on Models. VMs hold Services and surface Models as bindable properties. Adding a fourth layer would be ceremony, not architecture.

### Why no DI in this commit?

`Microsoft.Extensions.DependencyInjection` is on the P1 roadmap (see [`WPF_MIGRATION_PLAN.md`](../.claude/WPF_MIGRATION_PLAN.md) §5), but introducing it changes more than MVVM strictness:

- Every `ResourceService.Get(...)` call from a VM becomes `IStringProvider.Get(...)`
- Services that today use `AppSettings.Instance` need an interface seam
- The `ServiceCollection` needs a composition root

That's three PRs of work. The current commit only enforces **layer boundaries**, not **injection mechanism**. A VM may still construct its own Services today; the rule is that the View **never** sees a Service directly. Adding DI later won't conflict with that rule.

### What about static singletons?

`AppSettings.Instance`, `ResourceService.Get(...)`, etc. are static singletons. The WinForms review flagged `AppSettings.Instance` as hard to test (see [`REVIEW_SERVICES_VIEWMODELS.md`](REVIEW_SERVICES_VIEWMODELS.md) § P3.3). We accept that for now: extracting a singleton into an interface is a P2 follow-up; the layer rule stays enforceable with the singleton still in place.

## Consequences

Positive:
- Unit-testable VMs (no UI dependencies)
- Service code-reuse: every page that needs to read/write a file uses the same `IFilePickerService`
- Easier future swap of services (e.g., replace `CleaningService` with a streaming implementation)
- Clear answer to "where does this code go?" for new contributors

Negative:
- More files per feature (interface + implementation + VM + View)
- "Simple" features feel over-engineered
- The View's code-behind is restricted even when a one-liner would suffice

## Migration status

Already-correct on this branch:
- `SettingsPage`, `CustomPage`, `TerminalPage`, `NewCleanerDialog`, `RuleLabWindow` — ViewModels use `[ObservableProperty]`/`[RelayCommand]`, XAML uses `Binding`

To fix in subsequent PRs:
- `CustomPage.xaml.cs` — move file IO, PowerShell process, file rename logic into a `CustomEntriesService` (today's code reaches into `Directory`/`File`/`Process` from the code-behind)
- `SettingsPage.xaml.cs` — move `OpenFileDialog` / `SaveFileDialog` calls behind `IFilePickerService`, move Scheduler date parsing into `SchedulerViewModel`
- `App.xaml.cs` — move `ThemeManager.ChangeTheme` invocation into an `IThemeService` so VMs can react to theme changes via events

Out of scope for this ADR:
- DI container wiring
- Unit test scaffolding
- Singleton extraction (covered separately when DI lands)
