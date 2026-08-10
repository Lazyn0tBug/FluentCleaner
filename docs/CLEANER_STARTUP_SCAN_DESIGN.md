# Cleaner startup scan design

Status: draft
Branch: `feature/winforms-cleaner-scan-on-startup`
Base: `migration/net9-winforms-base-classic`

## Problem

`CleanerControl` (in `FluentCleaner.WinForms/Controls/CleanerControl.cs`)
reads from `IAnalysisStore.GetAllAsync()`. On a fresh checkout
`operations-store.json` is missing or empty, so the left panel renders
the empty state and the user sees a "half-loaded" Cleaner page. The
data source we already ship (`Winapp2.ini`) is on disk next to the
binary, but no code path turns it into `AnalysisEntry` records.

## Goal

`MainForm` opens to a Cleaner page that already shows real categories
on the first run, while staying a no-op on subsequent runs (so the
journal stays valid).

## Non-goals

- A "rescan" UI affordance (deferred; the existing **Analyze** button
  already exists and works once data is present).
- ID-collision policy between rescans and the journal. Out of scope
  until a real conflict is observed.
- Replacing the BCL file probe with Win32Find for analysis — current
  `IEntryStatistics.GetEntry` is enough for the on-startup path.
- Changing `Winapp2.ini` parser semantics.

## Decision summary

| Question | Decision |
| --- | --- |
| When to scan | Only when `operations-store.json` is missing or empty. |
| Run order | `MainForm.Shown` async: `Task.Yield` → `await EnsureScannedAsync` → `SwitchToPage(1)` with auto-`RefreshCategoriesAsync`. |
| Id policy | Derive `StableKey` from a sanitised `Section`; `Ordinal` defaults to `1`; `FileKeyIndex` is per-entry ordinal. Empty-policy kept as "Winapp2.<Section>". Journal conflict handling: deferred. |
| Winapp2 path | Default `AppContext.BaseDirectory/Winapp2.ini`; override via `AppSettings.CustomWinapp2Path` when non-empty. |
| Errors | Logged via `LoggingService` and surfaced as a non-fatal `CleanerControl` status message; the window still opens. |
| Telemetry | `Winapp2Instrumentation.Source` span `analyzer.scan` wrapping `Winapp2Analyzer.Analyze`. |

## Components

### 1. `Winapp2Analyzer` (new, Core)

`FluentCleaner.Core/Operations/Scanning/Winapp2Analyzer.cs`

```csharp
public sealed class Winapp2Analyzer
{
    public Winapp2Analyzer(IEntryStatistics stats, IFolderWhitelist whitelist);

    public Task<IReadOnlyList<AnalysisEntry>> AnalyzeAsync(
        IReadOnlyList<CleanerEntry> rules,
        CancellationToken ct);
}
```

- For each `CleanerEntry`:
  - `Subcategory = entry.Section` (verbatim; empty string allowed).
  - `StableKey = SanitiseStableKey(entry.Section)`.
  - `Ordinal = entry.LangSecRef > 0 ? entry.LangSecRef : 1`.
  - For each `FileKey` (zero-padded NNN = index, padded 3 digits):
    - `FileKeyIndex = i` (zero-based, distinct from NNN).
    - Probe `IEntryStatistics.GetEntry(expandedPath)`. Skip if
      `!info.Exists` and log at debug level.
    - Skip if `IFolderWhitelist.IsProtected(expandedPath)`.
    - Emit `AnalysisEntry(EntryId.Create(stableKey, ordinal, fileKeyIndex), ...)`.

- `SanitiseStableKey` rule: keep `[A-Za-z0-9_-]`, replace runs of
  others with `.`, collapse repeated dots, trim edges. Empty result
  falls back to `"Winapp2"`. Upper-case first letter for readability.

- Wraps the body in `Winapp2Instrumentation.Source.StartActivity("analyzer.scan")`.

- The class is stateless beyond its constructor dependencies; safe to
  share across the host.

### 2. `OperationsHost.EnsureScannedAsync` (new method)

`FluentCleaner.WinForms/Operations/OperationsHost.cs`

```csharp
public async Task EnsureScannedAsync(
    Winapp2Parser parser,
    CancellationToken ct)
{
    if (File.Exists(_analysisStorePath) && new FileInfo(_analysisStorePath).Length > 0)
        return; // already populated; do not touch.

    var winapp2Path = ResolveWinapp2Path();
    if (!File.Exists(winapp2Path))
    {
        _log.Warning("Winapp2.ini not found at {Path}; cleaner will be empty", winapp2Path);
        return;
    }

    var rules = await Task.Run(() => parser.Parse(File.ReadAllText(winapp2Path)), ct);
    var analyzer = new Winapp2Analyzer(_entryStats, Whitelist);
    var entries  = await analyzer.AnalyzeAsync(rules, ct);
    await AnalysisStore.ReplaceAllAsync(entries, ct);
    _log.Information("Cleaner startup scan wrote {Count} entries to {Path}", entries.Count, _analysisStorePath);
}

private string ResolveWinapp2Path()
{
    var custom = AppSettings.Instance.CustomWinapp2Path;
    return string.IsNullOrWhiteSpace(custom)
        ? Path.Combine(AppContext.BaseDirectory, "Winapp2.ini")
        : custom;
}
```

- `OperationsHost` ctor needs two new dependencies:
  - `IEntryStatistics _entryStats` — default `new FileSystemEntryStatistics()`.
  - `string _analysisStorePath` — captured from the `baseDir` arg so tests
    can override it (the current `Path.Combine(baseDir, "operations-store.json")`).

- The `AppContext.BaseDirectory` reading moves from inside `CreateDefault` to
  the new helper; the file path is now stored as a private field so
  `EnsureScannedAsync` can decide without re-deriving it.

### 3. `MainForm.Shown` ordering

`FluentCleaner.WinForms/Forms/MainForm.cs`

```csharp
Shown += async (_, _) =>
{
    try
    {
        split.Panel1MinSize = 180;
        split.Panel2MinSize = 500;
        split.SplitterDistance = 200;
    }
    catch { /* size constraints — leave at defaults */ }

    await Task.Yield();                       // let the window paint first
    await _host.EnsureScannedAsync(new Core.Services.Winapp2Parser(), CancellationToken.None);
    SwitchToPage(1);                          // Cleaner; the page factory now self-refreshes
};
```

`SwitchToPage` becomes responsible for triggering
`RefreshCategoriesAsync` once on Cleaner page activation:

```csharp
private void SwitchToPage(int index)
{
    ...
    var page = factory();
    if (page is CleanerControl cleaner)
        _ = cleaner.RefreshCategoriesAsync(CancellationToken.None);
    _contentPanel.Controls.Add(page);
    ...
}
```

Fire-and-forget is acceptable because the previous `Analyze` button
already uses the same pattern; status text reflects the result.

### 4. `AppSettings.CustomWinapp2Path` (already exists)

Confirmed: `SettingsControl.cs:547` reads it into
`AppSettings.Instance.CustomWinapp2Path`. The path resolver
(`DatabasePathResolver`) already factors this for other settings;
the new code reuses `AppSettings.Instance` directly to keep the
change small.

## Error handling

| Failure | Behaviour |
| --- | --- |
| `Winapp2.ini` missing | `EnsureScannedAsync` logs warning, returns. Cleaner still opens, showing empty state. |
| `Winapp2.ini` malformed | `Winapp2Parser` throws → caught in `MainForm.Shown`, logged, window still opens. |
| `IAnalysisStore.ReplaceAllAsync` throws (e.g. disk full) | Logged at error level. `MainForm` continues; the next manual `Analyze` click will surface the same error. |
| Id-collision vs journal | **Deferred.** A future change may add `ReconcileWithJournalAsync`; not required for the current milestone. |

## Testing

1. `Winapp2AnalyzerTests` (Core, xUnit):
   - Empty `Section` falls back to `Winapp2`.
   - Sanitised `StableKey` strips punctuation and collapses runs.
   - Ordinal comes from `LangSecRef`; default `1`.
   - Each `FileKey` produces one `AnalysisEntry`; `FileKeyIndex` zero-based.
   - Non-existent paths are dropped, logged at debug.
   - Whitelisted paths are dropped.
2. `OperationsHostTests` (Core, xUnit):
   - `EnsureScannedAsync` is no-op when `operations-store.json` exists and is non-empty.
   - `EnsureScannedAsync` populates the store when the file is missing.
   - `EnsureScannedAsync` uses the custom `AppSettings.CustomWinapp2Path` when set.
3. Manual GUI smoke: build, run `FCleaner.exe`, confirm
   `operations-store.json` appears in the output directory and
   CleanerControl lists categories on first open.

## Rollout

1. Land `Winapp2Analyzer` + tests.
2. Land `OperationsHost.EnsureScannedAsync` + tests.
3. Land `MainForm.Shown` async update.
4. Build & smoke-test the GUI.
5. Update `CHANGELOG.md` (Unreleased / Added).

## Open questions

- Do we want the analyzer to also probe `DetectFiles` to determine
  whether the entry "applies" on this machine? Today `Winapp2Parser`
  parses them but the analyzer ignores them; default behaviour is
  "always include, let the executor decide". Defer.
- Should the on-startup path honour `AppSettings.EnableWinapp2`? The
  toggle is read by `SettingsControl` but not yet wired to the
  analysis pipeline. Defer.
