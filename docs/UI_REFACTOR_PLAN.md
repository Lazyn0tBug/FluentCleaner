# UI Refactor Plan — UserControl + TableLayoutPanel (Option D)

> **Branch**: `ui-refactor/usercontrol-based`
> **Status**: in progress (2026-08-03)
> **Goal**: Replace all embedded `Form` page types with `UserControl` + `TableLayoutPanel`, so the layout adapts to window-size changes.

---

## Why this refactor

### The problem (from the smoke test)

Every page in the WinForms project has the same structural flaw:

```csharp
class CleanerForm : Form
{
    const int FormW = 740, FormH = 600;
    public CleanerForm() { ClientSize = new Size(FormW, FormH); ... }
    // ALL child controls use absolute Location + Size
}
```

Three issues fall out of this:
1. **Hardcoded layout math.** Widths, heights, gaps are all derived from `FormW/FormH` constants. Any change requires re-deriving. We just saw a 16px → 6px → 0px overlap bug cycle on `BuildEntryRow` because the name-label width and the size-label x position were independently computed and didn't agree.
2. **No responsive behavior.** The form is embedded in `MainForm.SwitchToPage` with `Dock = DockStyle.Fill`, but when MainForm is resized the embedded form's internal controls do NOT scale. Larger MainForm = empty space; smaller MainForm = clipped content.
3. **Form-as-page is awkward.** Each "page" is a `Form` set to `TopLevel = false` and `FormBorderStyle = None`. WinForms treats embedded Forms as a special case; several properties (e.g., `AcceptButton`, `CancelButton`, `ShowInTaskbar`) don't work the way they do for top-level windows.

### Why Option D (UserControl + TableLayoutPanel)?

| Option | Why rejected |
|---|---|
| A. Lock form size (`FixedDialog`) | Limits user UX; user can't resize MainForm. |
| B. Single `TableLayoutPanel` per page, but keep as `Form` | Still has the embedded-Form overhead. |
| C. `Anchor` + `Dock` per control | More verbose than a single `TableLayoutPanel`; no percent distribution. |
| **D. `UserControl` + `TableLayoutPanel`** | **UserControl** is the natural fit for "a panel of UI that lives inside another form". **TableLayoutPanel** gives percent-based regions without the Dock/Fill 2-level pitfall (single container). |

---

## Scope

Five pages to convert (4 already embedded + 1 dialog):

| Source | Target | Lines (approx) |
|---|---|---|
| `Forms/CleanerForm.cs` | `Controls/CleanerControl.cs` | 312 |
| `Forms/CustomForm.cs` | `Controls/CustomControl.cs` | 273 |
| `Forms/RuleLabForm.cs` | `Controls/RuleLabControl.cs` | 245 |
| `Forms/TerminalForm.cs` | `Controls/TerminalControl.cs` | 138 |
| `Forms/NewCleanerDialog.cs` | `Controls/NewCleanerControl.cs` (UserControl hosted by `NewCleanerDialog` shell) | 277 |
| `Forms/MainForm.cs` | `Forms/MainForm.cs` (only the page-embedding code changes) | 205 |

**Total**: ~1450 lines touched across 6 files. Zero new abstractions (TableLayoutPanel is built into WinForms). The only NEW files are the 5 `Controls/*.cs` UserControls.

---

## Strategy

### Per-page conversion recipe

For each `Forms/XForm.cs` → `Controls/XControl.cs`:

1. **Change base class.** `class XForm : Form` → `class XControl : UserControl`. Drop the `FormBorderStyle` / `ClientSize` / `Text` / `StartPosition` / `TopLevel` properties — UserControl has none of these.
2. **Replace absolute coordinates with a single `TableLayoutPanel` (or nested ones) covering the whole control.** A nested `TableLayoutPanel` is fine as long as no level has BOTH a Dock child AND Percent rows/columns (the 2-level pitfall from Phase 6).
3. **Move `InitializeComponent`-style code into a single constructor** that creates the TableLayoutPanel, adds it to `Controls`, and the sub-panels to the TLP's cells.
4. **If the page had a `BuildXxx` helper** that constructed child controls at fixed Locations, **rewrite it to take a `TableLayoutPanelCell`** (or to add the controls to a sub-panel that's then added to the TLP). The helper no longer needs to know absolute coordinates.
5. **For event handlers** (`Click`, `CheckedChanged`, etc.), **keep them identical** — they're wired the same way; only the control's parent changes.

### Per-page shell update (`MainForm.cs`)

```csharp
// Before:
private static readonly (string Label, Func<Form> Factory)[] PageEntries =
{
    ("Terminal",  () => new TerminalForm()),
    ("Cleaner",   () => new CleanerForm()),
    ("Custom",    () => new CustomForm()),
};

// After:
private static readonly (string Label, Func<UserControl> Factory)[] PageEntries =
{
    ("Terminal",  () => new TerminalControl()),
    ("Cleaner",   () => new CleanerControl()),
    ("Custom",    () => new CustomControl()),
};

// SwitchToPage changes from `Form` to `UserControl` everywhere.
```

The `Dispose()`-on-switch pattern from Phase 9 will also need to change — `UserControl` is `IDisposable` too, so the same `Dispose` call works, but `Hide()` becomes `Visible = false`.

### `NewCleanerDialog` special case

`NewCleanerDialog` is a **modal dialog**, not an embedded page. The pattern is:
- Keep `NewCleanerDialog` as a thin `Form` shell (FormBorderStyle = FixedDialog, OK/Cancel buttons).
- Move ALL its content into a new `NewCleanerControl : UserControl`.
- The dialog's constructor: `var control = new NewCleanerControl();` → set as `DialogHost.Content` (or just `Controls.Add` + `Dock = Fill`) → after `ShowDialog`, read `control.EntryName` / `control.EntryContent` / `control.IsScript`.

This way the same `NewCleanerControl` could also be hosted inside a page (e.g., for in-place editing later) without dragging the dialog chrome along.

---

## Per-page migration order (lowest risk first)

1. **CustomForm** (Phase 6, well-tested, simplest layout: card grid) — start here
2. **NewCleanerDialog** (Phase 5, 6 explicit regions, simple data flow)
3. **TerminalForm** (Phase 4, simplest 3-region layout)
4. **RuleLabForm** (Phase 6, parse-before-async fix lives here)
5. **CleanerForm** (Phase 7, most complex: 2-pane with 4 right-panel regions; smoke test revealed the entry-row overlap bug, which will be easier to avoid with TLP)
6. **MainForm** update last (depends on all 4 page conversions)

Each step is one commit. After every commit:
- `dotnet build` → 0 errors
- `dotnet test` → 43/43 pass
- `dotnet run` → visual smoke test

---

## Common TLP patterns

### Two equal-width columns with a fixed splitter

```csharp
var tlp = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2 };
tlp.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50f));
tlp.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50f));
tlp.Controls.Add(leftPanel, 0, 0);
tlp.Controls.Add(rightPanel, 1, 0);
```

### Header / scroll-content / footer

```csharp
var tlp = new TableLayoutPanel { Dock = DockStyle.Fill, RowCount = 3 };
tlp.RowStyles.Add(new RowStyle(SizeType.Absolute, 40f));   // header
tlp.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));   // body (fills)
tlp.RowStyles.Add(new RowStyle(SizeType.AutoSize));        // footer
tlp.Controls.Add(header, 0, 0);
tlp.Controls.Add(body,   0, 1);
tlp.Controls.Add(footer, 0, 2);
```

### Card grid that wraps

`TableLayoutPanel` doesn't wrap rows; for `n` cards in a 3-column grid, you set `RowCount = ceil(n/3)` and `ColumnCount = 3` and add each card to `(col, row)`. This is the same pattern WinUI's `ItemsWrapGrid` uses, just less flexible.

For the Custom page, this is the right pattern. For dynamic lists, we'd add/remove rows on `ApplyFilter`.

---

## Risk register

| Risk | Mitigation |
|---|---|
| Nested `TableLayoutPanel` re-introduces the Phase 6 percent-clipping bug | **One nesting level per page.** If a region needs sub-regions, use a sub-`Panel` (with `Dock = Fill`), not a nested TLP. |
| UserControl has no `AcceptButton` / `CancelButton` | Not needed — those are Form-only. UserControl event handlers are wired the same way. |
| Smoke test regression (entry-row overlap) | Recompute layout with TLP — the percent-based math eliminates the manual pixel-alignment that produced the bug. |
| `MainForm` page embedding breaks | `Form` and `UserControl` both implement `Control`; `Dock = Fill` and the dispose pattern work the same. The type annotation is the only change. |
| Tests fail because the page type changed | The 43 tests are for `PathResolver`, `Winapp2Parser`, `PathExpander`, `AppSettings` — none reference Forms. Test suite is form-agnostic. |

---

## Out of scope (deferred)

- **`OnSearch` plumbing** (TODO P2.1/P2.2): deferred to Phase 10 polish.
- **State preservation on page switch** (TODO P1.2): deferred — needs design discussion about cache-per-slot vs. model-view split.
- **DPI handling** (DpiUnaware from Phase 6): unchanged. The TLP switch doesn't interact with DPI.

---

## Verification

```bash
# Per step:
dotnet build FluentCleaner.WinForms/FluentCleaner.WinForms.csproj -c Debug  # 0 errors
dotnet test tests/FluentCleaner.WinForms.Tests/ -c Debug                      # 43/43

# Final (after all 6 commits):
# - Manual smoke test: MainForm resizes cleanly, all 3 pages adapt
# - All entry-row overlaps resolved (no more hardcoded math)
# - Custom page card grid wraps correctly when MainForm is resized
```

---

## Branch state

- **Branched from**: `migration/net9-winforms-base-classic` @ `d9f799b`
- **Working branch**: `ui-refactor/usercontrol-based`
- **Will merge back** to: `migration/net9-winforms-base-classic` once all 6 commits land + manual smoke test passes
