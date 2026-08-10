# Code Review: Phase 6 work (CustomForm + DpiUnaware)

> **Scope**: `git diff d05b4c8..HEAD` — 8 files, +818 / -10
> **Reviewer**: Claude (code-review-expert checklist)
> **Last review**: `d05b4c8` (review fixes P1.1/P1.2/P2.1/P2.2/P2.3)

---

## Code Review Summary

**Files reviewed**: 8 (CustomForm.cs, RuleLabForm.cs, Program.cs, CleaningService.cs, LoggingService.cs, csproj, DPI_DECISION.md, LOGGING_STRATEGY.md)
**Overall assessment**: **APPROVE WITH MINOR FIXES** — no P0 blockers; 1 P1 worth fixing before Phase 9; 3 P2 follow-up items.

---

## Findings

### P0 — Critical
*None.*

### P1 — High

#### 1.1 — `[file:FluentCleaner.WinForms/Forms/CustomForm.cs:112,120]` `OnSearch` uses `_statusLabel.Tag` as hidden state
**Issue**: Search query is stored on the `Label.Tag` property:
```csharp
public void OnSearch(string? text) { _statusLabel.Tag = text; ApplyFilter(); }
...
var query = ((_statusLabel.Tag as string) ?? "").Trim();
```
This is a hack that abuses a UI control's `Tag` property as data storage. If anything else writes to `_statusLabel.Tag` (e.g., a future ToolTip, third-party control, or designer change), the search state silently corrupts. There's no type safety either — `Tag` is `object?`, so a wrong cast becomes an empty string with no error.

**Fix**: Use a dedicated private field.
```csharp
private string _searchQuery = "";
public void OnSearch(string? text) { _searchQuery = text ?? ""; ApplyFilter(); }
...
var query = _searchQuery.Trim();
```

#### 1.2 — `[file:FluentCleaner.WinForms/Program.cs:9-18]` `IniTemplate` const is dead code
**Issue**: The `IniTemplate` const is a leftover from the RuleLabForm smoke test in Phase 5/6. CustomForm (the current Program.Main target) doesn't use it. It's 10 lines of zero-referenced code in the production entry point.

**Fix**: Delete the const entirely. (RuleLabForm had its own embedded template when it was the startup form; now that the program is `new CustomForm()`, no template is needed.)

---

### P2 — Medium

#### 2.1 — `[file:FluentCleaner.WinForms/Forms/CustomForm.cs]` `BuildCard` is 100+ lines
**Issue**: `BuildCard` constructs the card panel AND wires all child event handlers (Edit / Test in Rule Lab / Delete menu, Run button click, Checkbox toggled) in one method. Three responsibilities mixed: layout, event wiring, behavior dispatch.

**Fix (optional, defer OK)**: Split into private helpers:
```csharp
private Panel BuildCard(CustomEntryInfo entry) { ... assembles children ... }
private ContextMenuStrip BuildCardMenu(CustomEntryInfo entry) { ... }
private void WireMenuHandlers(ToolStripItemCollection items, CustomEntryInfo entry) { ... }
```
For the POC, the monolithic version is readable enough. Split only if Phase 9 adds more menu items (e.g., Duplicate, Export, Share).

#### 2.2 — `[file:FluentCleaner.WinForms/Forms/CustomForm.cs]` Search filter ignores FilePath / IsScript
**Issue**: `ApplyFilter` only matches `Name` and (optionally) `Description`. When real data flows in (Phase 6+ follow-up), users won't be able to search for entries by their file path or by "type:script".

**Fix (defer until file I/O is wired)**: Add `FilePath` and `IsScript` (or a friendly "ini"/"ps1" tag) to the search match.

#### 2.3 — `[file:FluentCleaner.WinForms/Forms/CustomForm.cs]` `Delete` click handler is fire-and-forget
**Issue**: `menu.Items.Add("Delete", null, (_, _) => { _allEntries.Remove(entry); ApplyFilter(); });` does no error handling. `_allEntries.Remove` is in-memory so it can't fail today, but if Phase 7+ ever moves the source of truth to disk, the catch needs to live somewhere.

**Fix (defer)**: Wrap in try/catch with `_log.LogError(ex, "Failed to delete {Name}", entry.Name)` and `MessageBox.Show` on failure. Will be required when real file deletion is wired.

---

### P3 — Low

#### 3.1 — `[file:FluentCleaner.WinForms/Forms/CustomForm.cs]` `_log` only logs at startup
The `ILogger<CustomForm> _log` field is used only in the startup log line. Phase 7 TODO was to add logging to "more services" — `CustomForm`'s user actions (delete, edit, toggle, new) should each emit an event. Low impact for POC.

#### 3.2 — `[file:FluentCleaner.WinForms/Forms/RuleLabForm.cs]` `DryRun_Click` is `async void`
Carried over from the WinUI version. WinForms `async void` is acceptable when the surrounding event-source is WinForms itself (it catches the exception in the SynchronizationContext). No real fix needed; just be aware exceptions thrown post-await will surface as `Application.ThreadException` if unhandled.

#### 3.3 — `[file:FluentCleaner.WinForms/Services/LoggingService.cs]` Static factory is not thread-safe
`Init()` can be called from multiple threads and clobber `_factory`. The current call site is single-threaded (Program.Main), so it's safe today. If logging is ever initialized from background code, add a `lock`.

---

## Removal / Iteration Plan

### Safe delete now
- **`Program.cs` `IniTemplate` const** (P1.2): zero references after the RuleLabForm smoke test. **Action: delete before Phase 9.**

### Defer with plan
- **`CustomEntryInfo` co-location in `NewCleanerDialog.cs`** (deferred from earlier review P2.4): move to `Models/CustomEntryInfo.cs` in Phase 7 (CleanerPage) when `CustomPage` gets the real I/O treatment.
- **Logging gaps** (Phase 7 TODO `2.3` and `3.1`): addressed as each new service / form is migrated.

### No removal candidates in this batch
- `CustomForm` and `RuleLabForm` are live dependencies. No dead code inside them beyond the `IniTemplate` issue above.

---

## Security & Reliability Scan

| Area | Result | Notes |
|---|---|---|
| **Path traversal** | ✅ | P1.2 fix from previous review (single-pass regex) still in place. |
| **URL injection** | ✅ | P1.1 fix (URL scheme allowlist in `AppLinks.OpenAsync`) still in place. |
| **`shutdown.exe /s /t 0`** | ⚠️ Pre-existing | Gated by user-supplied `/SHUTDOWN` flag. |
| **MessageBox with user data** | ✅ | `MessageBox.Show(this, $"Edit: {entry.Name}", "Edit")` is benign — WinForms handles escaping; no injection vector. |
| **Async exception handling** | ✅ | `RuleLabForm.DryRun_Click` has catch + summary update. `GenerateBtn_Click` in `NewCleanerDialog` has try/catch with MessageBox. |
| **Logging I/O thread safety** | ✅ | `Serilog.Sinks.Async` runs all writes on a background thread; main thread never blocks. |
| **DpiUnaware implications** | ✅ Documented | `docs/DPI_DECISION.md` captures the trade-off and migration path. |

---

## Code Quality Scan

| Area | Result | Notes |
|---|---|---|
| **Layout strategy** | ✅ (after DpiUnaware) | `CustomForm` uses absolute positioning + `FormBorderStyle.FixedDialog`. Consistent with the DpiUnaware choice. |
| **Error handling** | ✅ Adequate for POC | `RuleLabForm.DryRun_Click` catches `OperationCanceledException` + general `Exception`. `CustomForm` has no I/O yet so no error paths to handle. |
| **Boundary / null** | ✅ | `_statusLabel.Tag as string ?? ""` is the only null-fallible spot. (See P1.1 above for a cleaner fix.) |
| **Performance** | ✅ N/A for POC | `RebuildCards` clears and re-adds all cards on every change; fine for 3 sample entries, would need `SuspendLayout` for 100+. |
| **Naming** | ✅ | `cardH`, `NewBtnW` etc. are clear. `CamelCase` consts vs `PascalCase` consts mixed — WinForms style is PascalCase for consts, but the lowercase here matches the per-card constants in the class body. |

---

## Inline Comments

```
::code-comment{file="FluentCleaner.WinForms/Forms/CustomForm.cs" line="112" severity="P1"}
OnSearch uses _statusLabel.Tag as hidden state. Use a dedicated _searchQuery field.
::

::code-comment{file="FluentCleaner.WinForms/Program.cs" line="9" severity="P1"}
IniTemplate const is dead code from the RuleLabForm smoke test era. Delete.
::

::code-comment{file="FluentCleaner.WinForms/Forms/CustomForm.cs" line="180" severity="P2"}
BuildCard is 100+ lines mixing layout, event wiring, and behavior. Split if Phase 9 adds more menu items.
::

::code-comment{file="FluentCleaner.WinForms/Forms/CustomForm.cs" line="120" severity="P2"}
Search filter ignores FilePath / IsScript. Add when real data flows in (Phase 7+).
::
```

---

## Areas Not Reviewed

- **`docs/REVIEW_MIGRATION_BRANCH.md`** (earlier review) and **`docs/LOGGING_STRATEGY.md`**: planning documents, not code.
- **WinUI 3 reference project at `FluentCleaner/`** (the project being migrated away from): not in scope of this review; out of the migration branch.
- **The 13 verbatim-copied Services + 8 ViewModels files**: reviewed once at Phase 3, not re-reviewed. Per Phase 3 plan, they'll get a deep audit when their consumer pages (CleanerPage, SettingsPage) are migrated.

---

## Next Steps

I found **0 P0, 2 P1, 3 P2, 3 P3** issues.

**How would you like to proceed?**

1. **Fix P1 + P2** (recommended) — Address `OnSearch` Tag hack (1.1), delete `IniTemplate` (1.2), and defer P2 items to follow-up TODOs. ~15 minutes.
2. **Fix P1 only** — Address the two P1 issues. ~10 minutes.
3. **No changes** — Defer everything; proceed directly to Phase 9 (MainWindow navigation shell). Review items become follow-up TODOs.
4. **Specific items** — Tell me which to fix.

I'd recommend **option 3** (no changes, continue to C) because the P1s are 5-line fixes that don't block Phase 9's work, and the P2s are explicitly deferred to later phases. If you agree, I can log them as TODOs in `docs/TODO.md` and continue to Phase 9 navigation shell.
