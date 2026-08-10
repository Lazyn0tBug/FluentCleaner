# WPF MVVM Guidelines — practical rules for `feature/wpf-ui`

> **Companion to**: [`ADR-002-mvvm-strictness.md`](ADR-002-mvvm-strictness.md)
> **Status**: Living document — update when a new pattern emerges

This file is the **how**, the ADR is the **why**. If a rule here contradicts the ADR, the ADR wins; this file gets updated.

---

## 1. Naming

| Element | Convention | Example |
|---|---|---|
| View (UserControl / Window / Page) | `XxxPage`, `XxxDialog`, `XxxWindow` (no `Control` suffix — WPF doesn't have `Control` as a base concept like WinForms `UserControl`) | `SettingsPage.xaml`, `RuleLabWindow.xaml` |
| ViewModel | `XxxPageViewModel` for pages, `XxxViewModel` for dialogs/windows, bare noun for items in collections | `SettingsPageViewModel`, `CustomEntryVm` (the `Vm` suffix is pre-existing in this codebase, kept for consistency) |
| Service | Noun describing the capability. No `Manager` / `Helper` suffix. | `CleaningService`, `ResourceService`, `TaskSchedulerService` |
| Service interface (when introduced) | `I` + Service name | `IDialogService`, `IFilePickerService` |

## 2. XAML control mapping (WinUI → WPF)

Established during the Phase 0 / Phase 4 migration. Update this table when a new mapping is needed.

| WinUI 3 | WPF (this branch) | Notes |
|---|---|---|
| `NavigationView` | `ListBox` + `ContentControl` (in `MainWindow`) | `HamburgerMenu` from MahApps is an alternative; we use a `ListBox` because the page list is fixed and known |
| `InfoBar` | `Border` with severity-colored background + Icon + Content + Action button | No native equivalent; we ship our own pattern in `Resources/` once we migrate the donation/update banners |
| `AutoSuggestBox` | `TextBox` + `Popup` + `ListBox` | See `TerminalPage.xaml` for the canonical layout |
| `ToggleSwitch` | `CheckBox` | Visual difference accepted; toggle-slider aesthetic requires a custom `ToggleSwitch` control or MahApps paid controls |
| `DropDownButton` | `Button` + `ContextMenu` / `MenuItem` | WinUI's `Button.Flyout` is replaced by `ContextMenu.IsOpen = true` after attaching the menu |
| `HyperlinkButton` | `Button` with `MahApps.Styles.Button.Flat` | `NavigateUri` becomes a `Click` handler that calls `AppLinks.OpenAsync` |
| `FontIcon` | `TextBlock` with `FontFamily="Segoe MDL2 Assets"` and the codepoint as `Text` | WinUI codepoints are identical to MahApps / system Segoe MDL2 Assets |
| `ProgressRing` | MahApps `ProgressRing` (same assembly, same API) | Drop-in replacement |
| `ContentDialog` | `Window.ShowDialog()` returning `bool?` | `true` = Primary, `false`/`null` = close. Caller reads properties after Show |
| `MenuFlyout` | `ContextMenu` (popup) or `MenuItem` list inside a Flyout | MahApps.Metro's `Flyout` control hosts the menu |
| `MicaBackdrop` / `DesktopAcrylicBackdrop` | dropped — plain `Background = {DynamicResource ...}` | Per design decision (see `ADR-001`) |
| `ThemeResource` | `DynamicResource` | Same semantics — re-evaluates when the dictionary changes |
| `Style AccentButton` | `Style MahApps.Styles.Button.Square.Accent` | MahApps provides the Fluent-ish accent |
| `x:Bind` | `Binding` | WPF uses interpreted binding; expect runtime errors (not compile-time) when a path is wrong |
| `x:Uid` | `{loc:Loc Key.Property}` (custom `MarkupExtension`) | See `MarkupExtensions/LocExtension.cs` |

## 3. CommunityToolkit.Mvvm usage

- **Version pinned to 8.3.2** — 8.4+ uses `partial property` syntax whose source generator is broken on .NET 9 SDK 9.0.315 (the one installed locally). See `REVIEW_SERVICES_VIEWMODELS.md` § P1.1 for the same class of bug.
- **All `[ObservableProperty]` fields use the field-based syntax**, not partial properties:
  ```csharp
  // good — works on 8.3.2 and 8.4+
  [ObservableProperty]
  private bool _isEnabled;

  // bad — only works on 8.4+ with a working source generator
  [ObservableProperty]
  public partial bool IsExpanded { get; set; } = false;
  ```
- **Property-change partials stay on the field**:
  ```csharp
  partial void OnIsEnabledChanged(bool value) { ... }
  ```
- **Use `[NotifyCanExecuteChangedFor(nameof(SomeCommand))]`** for command-gating properties. Avoid rolling your own `SubscribeTo(_isEnabled, ...)` plumbing.
- **Use `[NotifyPropertyChangedFor(nameof(SomeOtherProp))]`** for derived properties. Keep the manual `OnPropertyChanged` calls only for performance-critical paths.

## 4. View / code-behind rules

### Allowed in code-behind

```csharp
public partial class SomePage : UserControl
{
    public SomeViewModel ViewModel { get; } = new();

    public SomePage()
    {
        InitializeComponent();
        DataContext = ViewModel;
    }

    // View plumbing — view-only interaction (focus, key handling, drag/drop)
    private void Input_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter) /* submit */ ;
    }

    // Dispatcher marshalling — when a service callback needs UI thread access
    private void SomeServiceCallback(string line) =>
        Dispatcher.Invoke(() => lblStatus.Text = line);
}
```

### Not allowed in code-behind (move to VM or Service)

```csharp
// ❌ File I/O
var content = File.ReadAllText(path);

// ❌ Process spawning
Process.Start(new ProcessStartInfo("powershell.exe", ...));

// ❌ Dialog construction (use IDialogService when introduced)
new OpenFileDialog { ... }.ShowDialog();

// ❌ ResourceService for business strings (the View only does UI labels)
ResourceService.Get("St_CustomDeleteConfirm");  // ← belongs in VM
```

### Why these rules?

See [`ADR-002-mvvm-strictness.md`](ADR-002-mvvm-strictness.md). Short version: a one-liner in code-behind becomes a 200-line refactor when the next contributor can't reach the filesystem from a unit test.

## 5. Commands vs click handlers

Use a `[RelayCommand]` when the action:

- has business logic
- needs to be unit-testable
- needs `CanExecute` gating

Use a code-behind `Click` handler only when the action is **view-only** (close a flyout, focus another control, dismiss an InfoBar).

Example — command pattern:

```csharp
// VM
[RelayCommand(CanExecute = nameof(CanDelete))]
private void DeleteEntry(CustomEntryVm vm) { ... }

private bool CanDelete(CustomEntryVm vm) => !vm.IsScript;
```

```xml
<!-- XAML -->
<Button Command="{Binding DeleteEntryCommand}" CommandParameter="{Binding}" />
```

## 6. Localization

- **XAML strings**: `{loc:Loc Key.Property}` — see `MarkupExtensions/LocExtension.cs`.
- **Code strings** (status messages, dialog content, log lines): `ResourceService.Get(key)` or `ResourceService.Fmt(key, args)`.
- **WinUI `[using:Microsoft.UI.Xaml.Controls]ToolTipService.ToolTip` keys**: not portable to WPF. Add a plain `Key.ToolTip` entry to `.resw` if you need one; the WPF `ToolTip="{loc:Loc ...}"` binding works.
- **Add a new key**: drop a new line into `Strings/en-US/Resources.resw`, then `git add` the same key in every other language file (translators fill it later). The WPF branch **never** auto-generates resw entries — every key is explicit.

## 7. Static singletons — acceptable today, flagged for follow-up

`AppSettings.Instance`, `ResourceService.Get(...)`, and the various `*Service` static methods are currently static singletons. This is acceptable for the WPF branch but flagged for follow-up:

| Singleton | Replace with | When |
|---|---|---|
| `AppSettings.Instance` | `IAppSettings` interface + DI | P2 — when `Microsoft.Extensions.DependencyInjection` lands |
| `ResourceService.Get(...)` | `IStringProvider` interface | P2 — same |
| `CleaningService` constructor | (no change) | `CleaningService` is already an instance class; the VM just needs to construct or DI-resolve one |

Until then: VMs and Services may call singletons directly. Views must not.

## 8. Silent exception handling — P2 follow-up

`catch { }` blocks (currently in `CleaningService`, `AppSettings`, `SilentRunner`, `Winapp2Parser`) are flagged in [`REVIEW_SERVICES_VIEWMODELS.md`](REVIEW_SERVICES_VIEWMODELS.md) § P2.1. The plan is to wire `ILogger<T>` + Serilog (already done in the WinForms branch) and replace silent catches with `_log.LogWarning(ex, "...")`. Until then: **no new silent catches**. If a service swallows an exception, leave a comment explaining the intent (see `CleaningService.cs:182` for the canonical example).

## 9. Self-contained deployment

The WPF project ships self-contained (x86 + x64). When adding a NuGet dependency:

- Check that the package supports `net9.0-windows` (or `netstandard2.0` consumed via `<ProjectReference>`)
- Prefer smaller packages; check `dotnet list package --include-transitive` for hidden bloat
- Verify that source generators (CT.Mvvm, etc.) load correctly on the local SDK — see `REVIEW_SERVICES_VIEWMODELS.md` for the partial-property incident

## 10. Testing strategy (P3)

The WPF branch has no test project yet. Recommended split:

| Test type | What it covers | Tools |
|---|---|---|
| Unit | `ResourceService` (resw parsing), `CustomEntriesService` (file IO), all VMs (with stub Services) | xUnit + FluentAssertions |
| Integration | `CleaningService.AnalyzeAsync` + `Winapp2Parser.Parse` round-trip on real Winapp2.ini | xUnit |
| UI smoke | Manual only, recorded in commit messages | n/a |

The WinForms branch has 43 tests in `tests/FluentCleaner.WinForms.Tests`. Those tests target the shared `FluentCleaner.Core` so they should already pass against our WPF branch without code changes.
