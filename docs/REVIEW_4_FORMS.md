# Code Review: 4 Forms (TerminalForm, NewCleanerDialog, RuleLabForm, CleanerForm)

> **Scope**: 4 Form files in `FluentCleaner.WinForms/Forms/`, ~1245 lines total
> **Reviewer**: Claude (code-review-expert checklist)
> **Last reviews**: `REVIEW_MIGRATION_BRANCH.md` (P1.1/P1.2 fix commit), `REVIEW_PHASE_6.md`

## Files in scope

| File | Lines | Last reviewed | Notes |
|---|---|---|---|
| `TerminalForm.cs` | 138 | Yes (Phase 4) | Got P2.2 defensive `Invoke` fix in d05b4c8. Not touched since. |
| `NewCleanerDialog.cs` | 277 | Yes (Phase 5) | Rewrote layout in Phase 5 commit. Not touched since. |
| `RuleLabForm.cs` | 245 | Yes (Phase 6) | Got parse-before-async fix in Phase 6 commit. Not touched since. |
| `CleanerForm.cs` | 312 | **NO** (new in Phase 7) | This commit's primary review target. |

The MainForm (Phase 9) review happened implicitly — the SwitchToPage disposal pattern is the main new concern.

## Code Review Summary

**Files reviewed**: 4 Forms + 1 MainForm
**Overall assessment**: **REQUEST CHANGES** — 1 P1 behavior bug in CleanerForm (the only newly-written Form); 2 P2 follow-ups; rest is clean.

---

## Findings

### P0 — Critical
*None.*

### P1 — High

#### 1.1 — `[file:FluentCleaner.WinForms/Forms/CleanerForm.cs:131]` Category expand/collapse click is a no-op
**Issue**:
```csharp
catHeader.Click += (_, _) =>
{
    cat.IsExpanded = !cat.IsExpanded;
    BuildLeftPanel();  // TODO Phase 7: rebuild only the affected rows
};
```
`BuildLeftPanel()` is a method that returns a `new Panel(...)`. The returned Panel is **immediately discarded** (not assigned anywhere, not added to a parent). The visible UI does not change when the user clicks a category header.

The user's perception: "I clicked Google Chrome — nothing happened. The app is broken."

**Fix**: Three viable approaches:
- **A. Hide/show approach**: Show entry rows in a `Panel` per category; toggle that panel's `Visible`. No rebuild needed.
- **B. Manual clear + rebuild**: `leftPanel.Controls.Clear(); BuildLeftPanelChildren(leftPanel);` — the `BuildLeftPanel` method would need to be split into "create panel" and "add children to existing panel" halves.
- **C. Use FlowLayoutPanel + Visible on individual rows**: Add a single entry row per entry but set `Visible = cat.IsExpanded`. Toggle on click.

Option A is the simplest, lowest risk.

```csharp
// On category header click:
cat.IsExpanded = !cat.IsExpanded;
entriesPanel.Visible = cat.IsExpanded;   // single toggle, no rebuild
```

#### 1.2 — `[file:FluentCleaner.WinForms/Forms/MainForm.cs:170-185]` Page disposal drops user state on every switch
**Issue**: `SwitchToPage` calls `Dispose()` on the active Form before creating the new one. This is the "disposable page" pattern. Side effect: any state the user entered on the previous page is gone when they switch away and back.

Concrete state lost:
- `CustomForm` search query (`OnSearch` is never called again)
- `CleanerForm` category expand/collapse state
- `CleanerForm` checkbox selections
- `TerminalForm` command history
- `NewCleanerDialog` is opened as a child of CustomForm so it's not affected

For a POC, this is acceptable. For a real app, users will be frustrated.

**Fix**: Add a state-preservation layer:
- Cache the page instance per slot (e.g., `Dictionary<int, Form>` keyed by page index)
- On `SwitchToPage`, hide the old one (don't dispose), show the cached one for the new index
- Dispose only on `MainForm.FormClosed`

Estimated work: 1-2 hours. Defer OK if we want to ship the POC as-is.

---

### P2 — Medium

#### 2.1 — `[file:FluentCleaner.WinForms/Forms/CleanerForm.cs]` `CleanerForm` lacks `OnSearch` (P1.1 carryover)
**Issue**: `CustomForm.OnSearch` exists (deferred from earlier review). `CleanerForm` and `TerminalForm` don't have it. When MainForm gains a search box in a later phase, only CustomForm would respond.

**Fix**: Add `public void OnSearch(string? text)` to all three, with sensible filter logic for each (CleanerForm: filter entries by name; TerminalForm: filter command history).

#### 2.2 — `[file:FluentCleaner.WinForms/Forms/CustomForm.cs:112]` `OnSearch` still uses `_statusLabel.Tag` as state
**Issue**: P1 from the Phase 6 review (`REVIEW_PHASE_6.md` item 1.1) is still open. The fix was deferred to "phase 9 navigation shell" per `docs/TODO.md` — but Phase 9 is done and the fix wasn't applied.

**Fix**: Replace `_statusLabel.Tag` storage with `private string _searchQuery = "";`. ~5 lines.

---

### P3 — Low

#### 3.1 — `[file:FluentCleaner.WinForms/Forms/CustomForm.cs]` User actions (delete, edit, toggle) not logged
Already in `docs/TODO.md` from earlier review. Still open. Defer to when the corresponding I/O is wired (Phase 7+).

#### 3.2 — `[file:FluentCleaner.WinForms/Forms/MainForm.cs:50-55]` `PageEntries` is a `static readonly` array inline in MainForm
**Issue**: Adding a new page requires editing MainForm.cs (compile-time change). For a system with plugin-style pages, this would be data-driven. For our POC, inline is fine.

**Fix**: Defer until we have a real "add a page without recompiling MainForm" use case.

#### 3.3 — `[file:FluentCleaner.WinForms/Forms/RuleLabForm.cs:104]` `MessageBox.Show` for Open Issues failure
Pre-existing: when `AppLinks.OpenAsync` throws (P1.1 from earlier review catches it), the user sees a generic MessageBox. Acceptable for POC.

#### 3.4 — `[file:FluentCleaner.WinForms/Forms/CleanerForm.cs:131]` TODO comment for `BuildLeftPanel` is misleading
The comment says "rebuild only the affected rows" but the real problem (per P1.1) is that `BuildLeftPanel` is never wired into the visible UI at all. After fixing P1.1 the comment should be removed entirely.

---

## Removal / Iteration Plan

### Safe delete now
- **None** in this batch.

### Defer with plan
- **P1.2 (state preservation)**: needs design discussion — cache-per-slot vs. model-view split. Defer to Phase 10.
- **P2.1 (search wiring)**: depends on search box UI in MainForm, Phase 10+.
- **P2.2 (`_statusLabel.Tag`)**: trivial, address now if committing P1.1.

---

## Security & Reliability Scan

| Area | Result | Notes |
|---|---|---|
| URL injection | ✅ | P1.1 fix in `AppLinks.OpenAsync` from earlier review still in place. |
| Path traversal | ✅ | P1.2 fix in `PathExpander` still in place. |
| `MessageBox.Show` with user data | ✅ | WinForms handles escaping; entry name is benign. |
| Async exception handling | ✅ | `RuleLabForm.DryRun_Click` has catch. `NewCleanerDialog.GenerateBtn_Click` has try/catch. |
| Form disposal | ✅ (intentional) | MainForm's `SwitchToPage` disposes previous Form. Documented trade-off (P1.2). |
| Logging I/O | ✅ | `Serilog.Sinks.Async` runs writes on background thread. |
| DPI scaling | ✅ | `DpiUnaware` (DPI_DECISION.md). |

---

## Code Quality Scan

| Area | Result | Notes |
|---|---|---|
| Layout strategy | ✅ Consistent | All 4 Forms use absolute positioning + `FormBorderStyle.FixedDialog` (CustomForm) or `None` (others, since embedded). |
| Naming | ✅ | Class/const/field naming consistent. |
| Logging | ⚠️ Partial | Forms have `ILogger<>` for startup + a few actions, but most user actions go un-logged. (P3.1) |
| Error handling | ✅ Adequate | Dialogs have try/catch on async, MessageBox on failure. |
| State management | ⚠️ | Page disposal drops state (P1.2). `OnSearch` uses `Tag` hack (P2.2). |
| Async void pattern | ✅ | Carried from WinUI port; acceptable when event source is WinForms. |

---

## Inline Comments

```
::code-comment{file="FluentCleaner.WinForms/Forms/CleanerForm.cs" line="131" severity="P1"}
Category click handler is a no-op. BuildLeftPanel() returns a Panel that's discarded.
Fix: replace with entriesPanel.Visible toggle, or split method into "create" + "fill".
::

::code-comment{file="FluentCleaner.WinForms/Forms/MainForm.cs" line="170-185" severity="P1"}
SwitchToPage disposes the previous Form on every switch. User state (search query,
checkbox selections, expand/collapse) is lost. Cache per slot or defer to Phase 10.
::

::code-comment{file="FluentCleaner.WinForms/Forms/CustomForm.cs" line="112" severity="P2"}
OnSearch still uses _statusLabel.Tag as state. Carryover from Phase 6 review P1.1.
::

::code-comment{file="FluentCleaner.WinForms/Forms/CleanerForm.cs" line="131" severity="P3"}
After fixing P1.1, remove the "rebuild only the affected rows" TODO comment.
::
```

---

## Areas Not Reviewed

- **`LoggingService.cs`**, **`CleaningService.cs`**, **`Winapp2Parser.cs`** etc.: covered in earlier review rounds.
- **`NewCleanerDialog`'s `CustomEntryInfo` record** (deferred as P2.4 from earlier reviews): still lives at namespace top-level in `NewCleanerDialog.cs`. Still deferred to Phase 7+.
- **`MainForm.cs` `BuildSidebar`**: reviewed in Phase 9 commit (d05b4c8 carried the sidebar fix); current state is post-fix.

---

## Next Steps

I found **0 P0, 2 P1, 2 P2, 4 P3** issues.

**How would you like to proceed?**

1. **Fix P1.1 only** — Fix the category click no-op in CleanerForm (the only newly-written Form bug). 5 minutes.
2. **Fix P1 + P2** — Also fix `OnSearch` Tag hack and add `OnSearch` to the other two Forms. ~30 minutes.
3. **Fix everything** — Including the P1.2 state-preservation refactor (biggest, ~2 hours).
4. **No changes** — Defer all to `docs/TODO.md` and continue to the next roadmap phase (SettingsPage or end-to-end smoke test).

I'd recommend **option 1** (P1.1 only): it's a real behavior bug, the fix is straightforward, and the rest can wait for their proper phases.
