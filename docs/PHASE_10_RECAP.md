# Phase 10 Recap — UserControl + TableLayoutPanel UI Refactor

> **Branch**: `ui-refactor/usercontrol-based` (merged 2026-08-04)
> **Target**: `migration/net9-winforms-base-classic` @ `945db81`
> **Goal**: Replace absolute-positioned Form pages with responsive UserControls.

---

## Why we did this

Phase 6/9 established the **single-source-of-truth math** pattern for layout:
- Each form had explicit `ClientSize` constants
- Children positioned with `Location = new Point(x, y)`
- `FormBorderStyle = FixedDialog` to lock the size

This worked at fixed sizes (940×520 for CustomForm, 740×600 for CleanerForm). But the moment the user resized MainForm, the embedded forms stayed at their fixed sizes — content was clipped or empty space appeared. The whole WinForms project was non-responsive.

User asked: "can this hardcoded calculation adapt to window size changes?" — this Phase is the answer: **switch to UserControl + TableLayoutPanel**, where the TLP gives percent-based regions that naturally follow parent size.

## Execution

### Plan
Written upfront in `docs/UI_REFACTOR_PLAN.md`. The plan documented 6 commits:
1. CustomForm → CustomControl
2. NewCleanerDialog → NewCleanerControl + dialog shell
3. TerminalForm → TerminalControl
4. RuleLabForm → RuleLabControl
5. CleanerForm → CleanerControl
6. MainForm tighten to `Func<UserControl>`

We executed in a different order based on smoke-test feedback:
1. CustomForm → CustomControl (as planned)
2. CleanerForm → CleanerControl (jumped ahead of RuleLab because smoke test exposed 3+ bugs here)
3. NewCleanerDialog → NewCleanerControl + dialog shell
4. TerminalForm → TerminalControl
5. RuleLabForm → RuleLabControl
6. MainForm tighten

### Final commit log (11 commits + 1 merge)

```
945db81 merge: Phase 10 UI refactor (UserControl + TableLayoutPanel)
a8c498a fix(controls): add CustomControl.cs (missed in earlier Phase 10 commit)
afafece fix(winforms): open-log footer + Terminal input row 40px
7d13ddd fix(winforms): add logHint BEFORE logLink to fix z-order
3d11927 fix(winforms): pin sidebar footer to bottom edge (Anchor)
f3654e9 refactor(winforms): tighten MainForm to Func<UserControl>
741bfae refactor(winforms): RuleLabForm -> RuleLabControl
a8a640d refactor(winforms): TerminalForm -> TerminalControl
f624b95 refactor(winforms): NewCleanerDialog -> NewCleanerControl + shell
90b858a refactor(winforms): CleanerForm -> CleanerControl
b981964 docs(refactor): plan + track Option D UI refactor (UserControl + TLP)
```

Diff stats: +1649 / -278 lines. Five new UserControls. One thin dialog shell (NewCleanerDialog). MainForm simplified (Form-embedded dance deleted).

## WinForms lessons learned

This Phase produced 5 bug fixes during the refactor. Each taught a specific WinForms lesson that's now documented in commit messages:

### Lesson 1: AutoSize=true + Dock=Fill conflict
**Symptom**: Category list clipped, no scrollbar.
**Cause**: `FlowLayoutPanel.AutoSize=true` made the panel size to its content (3 categories tall), OVERFLOWING the Fill area without a scrollbar. AutoScroll only kicks in when AutoSize=false.
**Fix**: `AutoSize = false, AutoScroll = true`.
**Commit**: 90b858a (CleanerControl).

### Lesson 2: nested AutoSize blocks measure to 0
**Symptom**: First attempt at CleanerControl — categories completely invisible.
**Cause**: `Panel.AutoSize=true` containing `FlowLayoutPanel.AutoSize=true` measuring chain collapsed. WinForms AutoSize measurement chain is unreliable beyond one level.
**Fix**: Use FlowLayoutPanel as the SINGLE measurement chain.
**Commit**: 90b858a (comment in CleanerControl).

### Lesson 3: header overlaps row top
**Symptom**: "Entries are swallowed upward" — top half of each entry row hidden behind the header.
**Cause**: `BuildEntryRow` placed rows at `y = 4` while header was at `y = 0` with rendered height ~22px. Rows were *inside* the header's Y range.
**Fix**: Rows start at `y = 30` (HEADER_BOTTOM=30 + 2px gap), giving the Segoe UI 10pt Bold label's actual rendered height enough room.
**Commit**: 90b858a (CleanerControl).

### Lesson 4: multiple Anchor=Bottom children overlap
**Symptom**: "Open log folder" link invisible at bottom of sidebar.
**Cause**: Two `Anchor = Bottom | Left` children (logLink h=20, logHint h=30) had overlapping Y ranges — logHint's larger size covered logLink's position.
**Fix**: Wrap both in a `Dock = Bottom` footer Panel (Height=56) with internal `Dock = Top` stacking. The Panel reserves the bottom strip; the children stack within it without overlap.
**Commit**: afafece.

### Lesson 5: Z-order = add order
**Symptom**: After Anchor fix, logLink still missing.
**Cause**: WinForms Z-order: the LAST-added control is drawn on top. Even with Anchor, logHint (added after logLink) covered logLink.
**Fix**: Reorder — add logHint FIRST (background), then logLink (foreground).
**Commit**: 7d13ddd.

### Lesson 6: nested TLP percent-row negotiation
**Symptom**: "Layout misaligned" in CleanerControl right panel.
**Cause**: 4-row TLP inside the right panel + nested TLP inside the header for the divider. The percent-row negotiation broke alignment at varying widths.
**Fix**: Replace with **Dock chain** (`Dock = Fill / Top / Bottom` chain). One absolute Panel with Dock children. No TLP percent negotiation.
**Commit**: 90b858a (CleanerControl, right panel section).

### Lesson 7: Form-embedded dance is only for Forms
**Symptom**: "Cannot add a top-level control to a control" when adding a Form page to MainForm.
**Cause**: `Form` is a top-level control (has its own message pump and native window handle). WinForms throws when you try `Controls.Add(form)`.
**Fix**: For embedded Forms, set `TopLevel = false` and call `Show()` first to create the child window handle. **UserControls don't need this** — they're always child-friendly.
**Commit**: 90b858a (comment); eventually removed entirely in f3654e9.

## Final state

### File layout
```
FluentCleaner.WinForms/
├── Forms/
│   ├── MainForm.cs          (shrunken: Form-embedded dance deleted)
│   └── NewCleanerDialog.cs  (thin Form shell hosting NewCleanerControl)
├── Controls/                (5 new UserControls, all TLP-based)
│   ├── CleanerControl.cs
│   ├── CustomControl.cs
│   ├── NewCleanerControl.cs
│   ├── RuleLabControl.cs
│   └── TerminalControl.cs
└── Services/
    └── (PathResolver, etc., unchanged)
```

### Layout patterns established

| Pattern | Used by | Why |
|---|---|---|
| Outer TLP (1 row, 3 cols) | CleanerControl | Left 300px / divider 1px / right Percent 100. Single nesting level. |
| Single TLP (N rows) | CleanerControl right panel, TerminalControl, NewCleanerControl, RuleLabControl | All regions in one TLP. One nesting level. |
| Dock chain (Fill + Top + Bottom) | CleanerControl right panel after nested TLP bug | No percent negotiation, just fixed strips. |
| Absolute positioning | MainForm sidebar (Phase 6/9 pattern preserved) | Sidebar is a fixed-width navigation pane, doesn't need to be responsive. |
| Anchor = Bottom \| Left | Old MainForm sidebar footer (before footer-Panel refactor) | Replaced with Dock=Bottom Panel due to overlap bug. |
| Dock = Bottom (footer Panel) | MainForm sidebar (final) | The "right" pattern for footers. |

## Verification

| Check | Result |
|---|---|
| Merge strategy | ort (no conflicts) |
| 43/43 tests pass | ✅ |
| Build clean | ✅ |
| Smoke test (run + close) | ✅ |
| Feature branch deleted | ✅ |

## What's next

Phase 10 is the end of the major UI work. Remaining from the original `docs/UI_REFACTOR_PLAN.md` out-of-scope list:

- **TODO P2.1**: CleanerControl and TerminalControl need `OnSearch` for the future search box in MainForm
- **TODO P1.2**: Page disposal drops state on every page switch. Cache per slot.
- **Phase 8 (SettingsPage)**: 791 lines, biggest page, not yet ported
- **Phase 10 polish (DPI)**: Switch back to PerMonitorV2 via `DpiHelper.S(c, n)` when ship-quality rendering matters
- **Phase 11**: Default WinForms project startup
- **Phase 13**: Publish + deploy

## Closing thought

The WinForms project now has a clear pattern for new pages:
1. Create `Controls/XControl.cs` as a `UserControl`
2. Use a single TLP for layout (or Dock chain for simpler cases)
3. Add a sidebar button in MainForm.PageEntries
4. `FormBorderStyle = None` is not needed (UserControl is always child-friendly)

The "absolute position Form" pattern is retired. It served Phase 6/9 well, but the 5 bug fixes during Phase 10 cost more time than doing it right from the start.

**Lesson for the next person touching this code**: read the commit messages before changing any layout. They record every bug found and why the fix works.
