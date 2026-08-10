# ADR-001: WPF over Classic WinForms for the WPF branch

> **Status**: Accepted (2026-08-10)
> **Deciders**: Project author
> **Branch**: `feature/wpf-ui`
> **Related**: [`WPF_MIGRATION_PLAN.md`](../.claude/WPF_MIGRATION_PLAN.md), [`EVAL_WINUI_VS_WINFORMS.md`](EVAL_WINUI_VS_WINFORMS.md), [`COMPARE_MODERN_VS_CLASSIC_MIGRATION.md`](COMPARE_MODERN_VS_CLASSIC_MIGRATION.md)

## Context

The repository ships two editions:

| Edition | Framework | Source |
|---|---|---|
| Modern (WinUI 3) | .NET 10 + Windows App SDK | open |
| Classic (WinForms) | .NET Framework 4.8 | **closed** |

Modern is the open, actively-developed UI. Classic is a frozen closed-source WinForms variant maintained privately as a "creative lab" (see [`WHY_CLASSIC_IS_CLOSED_SOURCE.md`](../FluentCleaner.Classic/WHY_CLASSIC_IS_CLOSED_SOURCE.md)).

This branch starts from the Modern codebase and targets a **third UI variant**: WPF on .NET 9 with MahApps.Metro theming.

## Decision

Use **WPF + MahApps.Metro** instead of:

- staying on **WinUI 3** (the current Modern build),
- porting the closed-source Classic WinForms UI, or
- building on top of .NET MAUI / Avalonia.

## Rationale

### Why not WinUI 3?

WinUI 3 is the current Modern edition and works. The decision to add a WPF variant came from a request to explore an alternative framework, not from dissatisfaction with WinUI 3. The WPF branch lives in parallel — Modern remains the primary release.

### Why not port Classic WinForms?

Classic is closed-source. We can't reuse its UI; we'd be writing WinForms code from scratch, which loses every benefit the closed edition was built for (creative experimentation, identity protection).

### Why WPF specifically?

| Property | WPF (this branch) | WinForms (Classic) | WinUI 3 (Modern) |
|---|---|---|---|
| TFM | `net9.0-windows` | `net48` (Classic) / `net9.0-windows` (would-be port) | `net10.0-windows10.0.19041.0` |
| Layout | `Grid`, `DockPanel`, `WrapPanel` (responsive, declarative) | Absolute `Location` + `TableLayoutPanel` | `Grid`, `StackPanel` |
| Styling | `DynamicResource` + MahApps themes, Fluent-ish | WinForms default chrome | `ThemeResource` + Windows App SDK |
| MVVM fit | Native (`Binding`, `INotifyPropertyChanged`, `DataContext`) | Code-only (no `Binding`) | Native (x:Bind) |
| Backdrop | Plain (Mica/Acrylic unavailable) | Plain | Mica/Acrylic |
| Self-contained | Yes (~140 MB) | Framework-dependent (~3 MB) | Yes (~140 MB) |
| Maturity | Mature, .NET 9 stable | Frozen on .NET Framework | Newer, App SDK 2.0 |
| Distribution | x86 + x64 | x86 + x64 + any CPU | x64 + ARM64 |

WPF + MahApps.Metro lands between the two existing editions: more declarative than Classic's absolute positioning, more portable than Modern's Windows App SDK dependency, and a cleaner MVVM story than WinForms.

### Why .NET 9 (not .NET 10)?

The original Modern target is `net10.0-windows` (.NET 10 preview). The .NET 10 SDK isn't installed in the build environment used for this branch; .NET 9 SDK 9.0.315 is. Code is forward-compatible to `net10.0-windows` (no .NET 10-only APIs used); bumping the TFM is a one-line change once .NET 10 SDK is available locally.

### Why x86 + x64 (not x64 + ARM64)?

Per user spec for this branch. Modern's ARM64 support is dropped here in favor of broader x86 compatibility.

## Consequences

Positive:
- New MVVM-friendly edition alongside Modern and Classic
- Declarative layout (no absolute-position bugs like the WinForms `UI_REFACTOR_PLAN.md` describes)
- Theming via MahApps.Metro — closest visual approximation to Fluent without WinUI 3
- 14-language `.resw` files preserved verbatim via custom `LocExtension`

Negative:
- No Mica/Acrylic backdrop (acceptable per design discussion)
- `ToggleSwitch`, `InfoBar`, `AutoSuggestBox`, `NavigationView` have no native WPF equivalents — replaced with `CheckBox`/`Border`/`TextBox+Popup`/`ListBox` (see `WPF_MVVM_GUIDELINES.md` for the full mapping table)
- CommunityToolkit.Mvvm downgraded from 8.4.2 → 8.3.2 to avoid a partial-property source-generator bug on .NET 9 SDK 9.0.315 (see [`REVIEW_SERVICES_VIEWMODELS.md`](REVIEW_SERVICES_VIEWMODELS.md) § P1.1 for the same class of issue)

## Alternatives considered

- **Avalonia**: cross-platform, but adds a new runtime that the rest of the repo doesn't share
- **.NET MAUI**: same concern + Mobile-first, not appropriate for a Windows desktop cleaner
- **WinForms net9**: would need to invent every view (closed-source original), and the WinForms UI refactor plan is already documented as necessary
