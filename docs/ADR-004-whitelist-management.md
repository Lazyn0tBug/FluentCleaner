# ADR-004: Whitelist Management (UI + Multi-source Import + Edit)

> **Status**: PROPOSED — pending discussion, then implement on a new branch
> **Date**: 2026-08-06
> **Supersedes**: static `systemWhitelist.json` (built-in, no user override path)

---

## Context

Today the protected-path list is a single shipped JSON file
(`Configuration/BuiltInData/systemWhitelist.json`) loaded once at
startup by `BuiltInSystemWhitelist.Load`. Seven hardcoded entries
(`c:\`, `c:\windows`, `c:\program files`, etc.) cover the
"obvious" drives; everything else is unprotected by default. Three
real-world frictions:

1. **Cross-machine drift.** A user's PATH often includes
   `C:\Program Files\Python311\Scripts`, `C:\msys64\mingw64\bin`, etc.
   These are user-installed tools; the cleanup tool should not touch
   them even if a mis-targeted `CleanerEntry.FileKey` points there.
   Today there's no way to add them without editing the shipped file.
2. **User-installed / domain-specific.** A developer with a custom
   `D:\repos` workdir, a tester with a sandbox at `E:\lab`, etc.,
   has no UI hook to add it. The only current path is editing the
   shipped JSON, which is wiped on the next `CopyToOutputDirectory`.
3. **Winapp2-derived entries.** Winapp2 already has an `ExcludeKey=N=path`
   directive per `[Section]`. The parser (`Winapp2Parser`) reads it
   for cleaning-rule purposes only; the whitelist layer doesn't see
   it. The user's winapp2 source-of-truth has the right "do not
   touch" list embedded in it; we should ingest that.

The hardcoded list is also incomplete: a future
`c:\Program Files\dotnet` install on a developer machine would not
be on the list, even though the user's intent is "this is a
per-machine install, don't clean it".

This ADR proposes a multi-source whitelist composition with a UI
editing surface.

---

## Goals

1. **Layered sources** of whitelist entries: shipped baseline + user
   overrides + Winapp2-derived + PATH-derived. Each source tagged
   so the UI can show "where did this entry come from".
2. **UI editing**: enable/disable per entry, add/remove user
   entries, import from winapp2 .ini or from a free-form JSON file,
   reset to shipped defaults.
3. **Persisted across runs**: user changes survive a reinstall;
   shipped baseline is read-only.
4. **No regressions**: existing tests, parity, and observability all
   keep passing; shipped entries continue to be the default
   protection.

## Non-goals

- Winapp2/3 entry **authoring** (creating cleaning rules). The
  parser exists; we just need to also pull `ExcludeKey` into the
  whitelist layer.
- Network-distributed whitelists.
- Per-user ACLs (everyone's whitelist is shared for now; this is a
  single-user tool).

---

## Existing state

| File | Role |
|---|---|
| `FluentCleaner.Core/Configuration/BuiltInData/systemWhitelist.json` | 7 hardcoded entries, shipped, read-only |
| `FluentCleaner.Core/Configuration/BuiltInSystemWhitelist.cs` | `Load(path, env)` reads the JSON, substitutes `${AppContext.BaseDirectory}`, validates IDs |
| `FluentCleaner.Core/Operations/FileSystem/IFolderWhitelist.cs` | `All : IReadOnlyList<WhitelistEntry>` + `IsProtected(string)` |
| `FluentCleaner.Core/Operations/FileSystem/WhitelistEntry.cs` | `record WhitelistEntry(string Id, string NormalizedPrefix, string Reason)` |
| `FluentCleaner.Core/Services/Winapp2Parser.cs` | INI parser for `CleanerEntry`; **does not** extract `ExcludeKey` into the whitelist |
| `FluentCleaner.WinForms/Operations/OperationsHost.cs` | Wires `BuiltInSystemWhitelist` + JSON store + executor + planner |
| `FluentCleaner.WinForms/Controls/SettingsControl.cs` | UI shell; no whitelist tab today |
| `docs/Winapp2-Format_*.md` (4 docs) | Winapp2/3 format reference; not used by parser today |
| `Winapp2.ini` / `Winappx.ini` | sample data; not auto-loaded by tests today |

---

## Use cases (priority order)

### UC-1 — Manual add/remove a path (most common)

The user clicks a "Whitelist" tab in `SettingsControl`, types
`D:\repos`, hits "Add", sees the new row in the list. They later
click "Remove" on the row, it goes away. Both actions persist to
`%APPDATA%\FluentCleaner\whitelist.user.json` (Windows-specific)
or `~/.config/fluentcleaner/whitelist.user.json` (Linux/macOS — the
project's `PathExpander` may already abstract this).

### UC-2 — Enable/disable without delete

The user has an entry that's been useful but is causing a problem
right now. They uncheck the row's checkbox. The entry stays in the
list (no delete-then-re-add churn) but `IsProtected` returns false
until re-checked. Persists across restarts.

### UC-3 — Import from a Winapp2 .ini file

The user has their own `custom.ini` with `ExcludeKey` entries they
trust. They click "Import", pick the file, see a preview dialog
("This will add 14 entries. Conflicting entries: 2 [highlighted]"),
confirm. Entries get added with `origin="winapp2:<filename>"`.

### UC-4 — Import free-form JSON

For power users. A JSON file with the same schema as the shipped
`systemWhitelist.json` (or a v2 schema with `enabled`). Same
"preview + confirm" flow as UC-3.

### UC-5 — Auto-add PATH-derived entries

The user clicks "Add my PATH directories". Reads
`Environment.GetEnvironmentVariable("PATH")`, splits on `;`,
filters out `%TEMP%`/`%TMP%`, presents the list for confirmation
(same preview flow as UC-3), adds with `origin="path-env"`.

### UC-6 — Reset to defaults

"Restore shipped" button clears the user override file. Shipped
baseline stays; PATH-derived stays if any were added in UC-5.

### UC-7 — Inspect why a path is protected

The user sees a path that's "skipped for safety" in a delete log.
They click on it (or right-click). The UI shows "Protected by
`WindowsDrive.002.000` (OS runtime)" or "Protected by your
override: 'D:\repos' (added 2026-08-06)".

---

## Data model

### `WhitelistEntry` (existing)

```csharp
public sealed record WhitelistEntry(
    string Id,                 // WindowsDrive.NNN.NNN or similar
    string NormalizedPrefix,   // post-L5 lowercase
    string Reason);
```

We extend with:

```csharp
public sealed record WhitelistEntry(
    string Id,
    string NormalizedPrefix,
    string Reason,
    WhitelistSource Source,      // NEW: origin tag
    bool Enabled);               // NEW: soft-delete

public abstract record WhitelistSource(string DisplayName);
public sealed record ShippedWhitelist()                : WhitelistSource("Shipped");
public sealed record UserWhitelist(string? FilePath)    : WhitelistSource("User");
public sealed record Winapp2Imported(string IniPath)    : WhitelistSource($"Winapp2: {Path.GetFileName(IniPath)}");
public sealed record PathEnvWhitelist()                : WhitelistSource("PATH env var");
```

The Source is **immutable per entry** (one entry has exactly one
origin) but a single `IFolderWhitelist.All` may carry entries with
mixed sources. The UI iterates `All` and groups by `Source` for
display; the runtime `IsProtected` walks `All` linearly (no change
to the hot path).

### `Enabled` — soft-delete

Replaces "remove and re-add" with a checkbox. `IsProtected` skips
disabled entries. JSON serializes `Enabled: true` by default
(omitted = `true` on read for backward compat with v1 files).

### ID shape

Today's `IsWellFormed` requires `XXX.NNN.NNN` (three all-digit
segments). The shipped entries follow this convention; the imported
ones can mint IDs the same way (e.g., `USER.<NNN>.000`,
`WINAPP2.<NNN>.000`, `PATH.<NNN>.000`).

### ID is hidden from the UI

`WhitelistEntry.Id` is an **internal stable identifier** — used in
journal logs, conflict reports, and persistence (v1→v2 migration
keeps IDs stable so user overrides survive a reinstall). It is
**not** exposed as a column in the tab. The view-model
(`WhitelistEntryViewModel`) carries `Path` / `Source` / `Reason` /
`Enabled` as observable properties and uses `Id` only as the
underlying key in the `ObservableCollection<T>`.

If the user needs the ID (e.g., when grepping a delete log that
shows `SkippedProtected[USER.005.000]`), they can hover over the
row to see a tooltip with the ID, or right-click → "Copy ID".

The user **does not need to know IDs exist**. This is a soft
contract for the UI: even if a future feature needs IDs (e.g., a
debug-mode column), the default view must not show them.

### `PathValidity` — UI-side validation

The whitelist editor pre-validates each path before adding it. A
path is one of:

```csharp
public enum PathValidity
{
    Valid,           // normalised, exists, accessible
    NotExists,       // normalised but no file or directory at the path
    Inaccessible,    // exists but access denied / sharing violation
    NotAbsolute,     // relative path; not usable for prefix matching
    Malformed,       // null / empty / invalid characters
}
```

Detection is synchronous and cheap:
- `Path.IsPathRooted(raw)` → `NotAbsolute`
- `PathNormalizer.Normalize(raw)` → `Malformed` on empty result
- `File.Exists` OR `Directory.Exists` → `Valid` if either true
- Both false → `NotExists`
- `try { using var s = File.OpenRead(...); }` → if throws
  `UnauthorizedAccessException` or `IOException` → `Inaccessible`
- Parent dir exists but path itself doesn't → `NotExists` (and the
  user can still add it as a "future path" entry)

The UI uses the verdict for visual feedback only — does **not** block
adding. A user may legitimately add a path that doesn't exist yet
(anticipating a future install). The verdict is shown as a small
icon + tooltip on the row. Adding a `Malformed` or `NotAbsolute`
path shows a confirmation dialog ("this path will never match — are
you sure?").

### `WhitelistConflict` — whitelist vs winapp2

The whitelist and the winapp2 cleaning rules describe overlapping
preferences for the same filesystem. Three conflict kinds can be
detected at any time:

```csharp
public enum WhitelistConflictKind
{
    OverlapsWithFileKey,         // whitelist path sits under a winapp2
                                //   FileKey that the cleaning rule wants
                                //   to clean. "Whitelist says protect, but
                                //   rule says clean" — the rule wins in the
                                //   current code path, so this entry is
                                //   effectively dead.
    ExcludeKeyOutsideFileKey,    // imported ExcludeKey is not under any
                                //   FileKey of the same winapp2 section.
                                //   The entry is protecting something the
                                //   rule never cleans — a no-op.
    DuplicatePath,              // two entries with the same
                                //   NormalizedPrefix. The one with the
                                //   higher priority wins; the other is dead.
}

public sealed record WhitelistConflict(
    WhitelistEntry Entry,
    WhitelistConflictKind Kind,
    string Detail);              // human-readable explanation
```

Detection runs in three places:
1. **At import time** (Winapp2 / JSON / PATH): the preview dialog
   shows conflicts before the user confirms.
2. **On every whitelist change** (add / remove / toggle): a
   background recompute updates the conflict icons in the tab.
3. **At runtime** (optional): `IBatchExecutor` logs conflicts in the
   journal as a one-shot info per entry so operators can spot dead
   whitelist entries.

`WhitelistConflictDetector` (Core, new type) exposes
`Detect(IReadOnlyList<WhitelistEntry> all, Winapp2Document winapp2)`
and returns `IReadOnlyList<WhitelistConflict>`. The UI shows them
inline (small icon + tooltip) without blocking the user.

### Winapp2 section context

`WhitelistConflictDetector` needs the winapp2 section structure.
Today the file is parsed by `Winapp2Parser` and the result is
`List<CleanerEntry>`. The detector works over a small
`Winapp2Section` projection:

```csharp
public sealed record Winapp2Section(
    string Name,                       // e.g. "Edge.Cache"
    IReadOnlyList<string> FileKeys,    // normalised file-key paths
    IReadOnlyList<string> ExcludeKeys); // normalised exclude-key paths
```

Extracting this from `CleanerEntry` is one pass over the parsed
document. The detector is a pure function on
`(IReadOnlyList<WhitelistEntry>, IReadOnlyList<Winapp2Section>)`,
no I/O.

---

## Persistence

### Shipped baseline

No change. `systemWhitelist.json` stays as-is. **Version 1** schema
(no `Enabled` field) is read with `Enabled=true` default for
backward compat.

### User overrides

**Path**: `%APPDATA%\FluentCleaner\whitelist.user.json` (Windows).
This is the standard per-user app-data location for WinForms apps;
the existing `JsonAnalysisStore` already uses `%APPDATA%` so the
precedent is set.

**Format** (v2):

```json
{
  "$schema": "fcs/system-whitelist/v2",
  "version": 2,
  "entries": [
    {
      "id": "USER.001.000",
      "normalizedPrefix": "d:\\repos",
      "reason": "my dev workdir",
      "source": "User",
      "enabled": true
    }
  ]
}
```

- `version: 2` is required. The reader rejects `version: 1` (no
  `source` / `enabled` fields), forcing v1 → v2 migration via
  "Import" flow (one-time).
- Missing `source` defaults to `"User"`. Missing `enabled` defaults
  to `true`. Backward-compat reads of v1 entries are still valid.

### `WhitelistStore`

```csharp
public interface IWhitelistStore
{
    IReadOnlyList<WhitelistEntry> LoadUserOverrides();
    void SaveUserOverrides(IReadOnlyList<WhitelistEntry> entries);
    string UserOverrideFilePath { get; }
}

public sealed class JsonWhitelistStore : IWhitelistStore
{
    // ... reads/writes the v2 JSON
}
```

`OperationsHost` constructs `JsonWhitelistStore` (or takes one via
DI in tests) and feeds user entries to the
`CompositeWhitelistBuilder`.

### Composite construction

```csharp
public sealed class CompositeWhitelist : IFolderWhitelist
{
    public IReadOnlyList<WhitelistEntry> All { get; }
    public IReadOnlyList<WhitelistEntry> Shipped { get; }
    public IReadOnlyList<WhitelistEntry> UserOverrides { get; }
    public IReadOnlyList<WhitelistEntry> Imported { get; }   // winapp2 / path-env / freeform
    public IReadOnlyList<WhitelistEntry> EnabledEntries { get; }   // All where Enabled=true

    public bool IsProtected(string normalizedPath)
        => EnabledEntries.Any(e => /* prefix match */);
}
```

`OperationsHost` builds the composite:
1. `BuiltInSystemWhitelist.Load(shippedPath, env)` — shipped
2. `JsonWhitelistStore.LoadUserOverrides()` — user file (or empty)
3. `Winapp2Importer.Parse(importedIni)` — last-imported ini
4. `PathEnvAugmentor.FromPathEnvironment()` — current PATH entries
5. `CompositeWhitelist(shipped, user, imported, pathEnv)`

OperationsHost refreshes the composite on demand (UI button or
auto on every restart).

---

## Winapp2/3 support

### Parser extension

`Winapp2Parser` today parses `CleanerEntry` only. We extend it (or
wrap it) to also yield `WhitelistEntry` from each section's
`ExcludeKey` directives:

```
[Edge.Cache]
FileKey1=c:\users\*\AppData\Local\Microsoft\Edge\User Data\Default\Cache
ExcludeKey1=c:\users\*\AppData\Local\Microsoft\Edge\User Data\Default\Cache\safe-dir
```

The `safe-dir` here means "do not clean this subdirectory of the
cache". The parser would mint `WhitelistEntry` with
`Id = "WINAPP2.Edge.Cache.001.000"`, `NormalizedPrefix =
"<cache path>\\safe-dir"` (after the path-expander resolution),
`Reason = "ExcludeKey1 from Edge.Cache in custom.ini"`,
`Source = Winapp2Imported("custom.ini")`.

### Reuse vs new

Two options:

- **A — extend `Winapp2Parser`**: add a `ParseAndYieldWhitelist(string)` method. Pros: single pass. Cons: parser gets bigger; returns mixed type.
- **B — write a `Winapp2WhitelistParser` that calls the existing parser internally and walks the same lines for `ExcludeKey`**: more code, but single responsibility.

I lean A — a single pass is more efficient and the consumer
controls whether they want entries, cleaning rules, or both.

### Winapp2 path resolution

`ExcludeKey` paths may include `*` (wildcards) and `%WinDir%`
(env vars). The existing `PathExpander` should resolve these —
we already do it for `FileKey` values; whitelist gets the same
treatment.

### Source ID for imported entries

Imported winapp2 entries get IDs like `WINAPP2.<safe-id>.000`.
The `safe-id` derives from the section name + ordinal (e.g.,
`EDGE.CACHE.001`). `IsWellFormed` may need a small relaxation
(allow mixed alphanumeric in the leading segment); or we hash the
section name into a 6-digit numeric tag.

---

## "Custom" import

Two sub-cases:

1. **Free-form JSON**: same schema as `systemWhitelist.json` v2.
   Importer validates schema, previews against current entries,
   flags conflicts (same `normalizedPrefix` or same `id`).
2. **Plain text file**: one path per line. The user pastes a list
   of paths or imports a `.txt`. The importer treats each line as
   `{path, reason="user-added <date>"}` with auto-minted id.

The custom-import flow goes through the same preview + confirm
step as Winapp2 import.

---

## API surface

### Core (FluentCleaner.Core)

```csharp
// New: parser extension (or new type alongside).
public sealed class Winapp2Parser
{
    public List<CleanerEntry> Parse(string content) { ... }     // existing
    public (List<CleanerEntry> entries, List<WhitelistEntry> whitelist)
        ParseBoth(string content) { ... }                        // NEW
}

// New: composite layer.
public sealed class CompositeWhitelist : IFolderWhitelist { ... }

// New: per-user store.
public interface IWhitelistStore { ... }
public sealed class JsonWhitelistStore : IWhitelistStore { ... }

// New: PATH-derived augmentation.
public static class PathEnvAugmentor
{
    public static IReadOnlyList<WhitelistEntry> FromPathEnvironment(
        string? operationIdPrefix = null, ...);
}
```

### WinForms (FluentCleaner.WinForms)

```csharp
// New: control + view-model.
public partial class WhitelistControl : UserControl { ... }   // tab content
public sealed class WhitelistViewModel
{
    public ObservableCollection<WhitelistEntryViewModel> Entries { get; }
    public ICommand AddPath { get; }
    public ICommand RemoveEntry { get; }
    public ICommand ToggleEnabled { get; }
    public ICommand ImportWinapp2 { get; }
    public ICommand ImportJson { get; }
    public ICommand AddPathEnv { get; }
    public ICommand ResetToDefaults { get; }
}
```

`SettingsControl` adds a `Whitelist` tab that hosts the
`WhitelistControl`. The view-model talks to `OperationsHost` for
load/save (no direct file IO in the view-model).

---

## File format (v2)

```json
{
  "$schema": "fcs/system-whitelist/v2",
  "version": 2,
  "entries": [
    {
      "id": "USER.001.000",
      "normalizedPrefix": "d:\\repos",
      "reason": "my dev workdir",
      "source": "User",
      "enabled": true
    },
    {
      "id": "PATH.001.000",
      "normalizedPrefix": "c:\\program files\\nodejs",
      "reason": "PATH env var",
      "source": "PathEnv",
      "enabled": true
    }
  ]
}
```

The shipped baseline file is **not** updated; it stays at v1 and
the reader treats v1 entries as `Enabled=true` and `Source=Shipped`.

---

## UI design

### Tab placement

A new tab in `SettingsControl`, between "Database" and "About".
Tab label: "Whitelist" (English) / "白名单" (zh-CN).

### Tab layout

```
+------------------------------------------------------------------+
| Whitelist                                            [Reset to]  |
+------------------------------------------------------------------+
|  Source  |  Path                          | Reason      | [x]    |
|  Shipped |  c:\                            | drive root  | [x]    |
|  Shipped |  c:\windows                     | OS runtime  | [x]    |
|  Shipped |  c:\program files               | ...         | [x]    |
|  User    |  d:\repos                       | my dev ...  | [x]    |
|  PathEnv |  c:\program files\nodejs        | PATH env    | [x]    |
|  ...                                                             |
+------------------------------------------------------------------+
|  Path: [________________________]  Reason: [_______________] [Add]|
|                                                                  |
|  [Import from winapp2 .ini]  [Import from JSON]  [Add PATH]      |
+------------------------------------------------------------------+
```

- ListView / DataGridView with sortable columns.
- "Add" row at the bottom: textbox + button.
- Three import buttons + an "Add PATH env entries" button (UC-5).
- "Reset to defaults" wipes the user override file (UC-6).
- Each row has a checkbox (the `[x]` column) for enable/disable.

### Click-through on protected path

A right-click on a delete-failure log entry that says "skipped
for safety" shows a small dialog:
"This path is protected by:
  - `WindowsDrive.002.000` (OS runtime) [shipped]
  - `USER.005.000` (my dev workdir) [you]"

Helpful for the user to debug "why didn't this get cleaned?".

---

## Data flow

```
                +----------------+
                |  shipped.json  |  (built-in, read-only)
                +--------+-------+
                         |
                         v
              +----------+----------+
              |  BuiltInSystem      |   (Load + IdValidate)
              |  Whitelist          |
              +----------+----------+
                         |
   +---------------------+---------------------+
   |                     |                     |
   v                     v                     v
+---------+   +-------------------+   +-----------------+
| user    |   | winapp2 import    |   | PATH env        |
| file    |   | (on demand)        |   | (on startup + on |
| v2 json |   |                   |   |  UC-5 button)    |
+----+----+   +---------+---------+   +--------+--------+
     |                  |                     |
     +------- + --------+---------------------+
             |
             v
   +------------------+
   |  Composite        |
   |  Whitelist        |  -- IFolderWhitelist (existing interface)
   +--------+---------+
            |
            v
   +------------------+
   |  BatchExecutor   |  -- calls IsProtected
   +------------------+
```

The view-model is the only piece that imports; the runtime
construction (e.g., `OperationsHost.CreateDefault`) loads shipped +
user only. PATH-env and winapp2-import are added on demand via
the UI (or at startup if the user has set "auto-add PATH" as a
setting).

---

## Test strategy

### Unit

- `WhitelistEntrySourceTests` — round-trip serialization of each
  `WhitelistSource` subtype
- `CompositeWhitelistTests`:
  - `IsProtected_Respects_Enabled` — disabled entry returns false
  - `IsProtected_Finds_FirstMatch` — multiple matching entries,
    first wins
  - `Composite_Order_ShippedFirst_UserSecond_ImportedThird` — `All`
    is in source-priority order
- `JsonWhitelistStoreTests`:
  - `SaveRoundTrip` — write then read, equal content
  - `LoadV1File_DefaultsEnabledAndShippedSource`
  - `LoadV2File_PreservesSourceAndEnabled`
  - `RejectsUnknownSchema` — file with `version: 3` raises
  - `RejectsMalformedEntry` — bad `id` raises (no write corruption)
- `Winapp2ParserTests`:
  - extend existing tests to cover `ParseBoth` and the ExcludeKey
    → WhitelistEntry conversion
- `PathEnvAugmentorTests`:
  - `ExcludesTempAndTmp`
  - `SkipsRelativeAndEmptyEntries`
  - `DeduplicatesAndSorts`
  - `ReturnsEmptyWhenPathIsUnset`
- `EntryIdTests` (existing) — extend for `WINAPP2.NNN.NNN` and
  `USER.NNN.NNN` / `PATH.NNN.NNN` formats. Also covers the relaxed
  `IsWellFormed` shape from D16: alphanumeric leading segment is
  accepted.
- `PathValidityTests` (new):
  - `Valid_ExistingFile` → `Valid`
  - `Valid_ExistingDirectory` → `Valid`
  - `NotExists_AnticipatedPath` → `NotExists` (user can still add)
  - `Inaccessible_PermissionDenied` → `Inaccessible` (skip on
    platforms that don't surface `UnauthorizedAccessException`)
  - `NotAbsolute_RelativePath` → `NotAbsolute`
  - `Malformed_EmptyString` → `Malformed`
  - `Malformed_InvalidChars` → `Malformed` (e.g. control chars)
- `WhitelistConflictDetectorTests` (new):
  - `OverlapsWithFileKey` — entry is under a `FileKey` of any section
  - `ExcludeKeyOutsideFileKey` — imported `ExcludeKey` not under any
    same-section `FileKey`
  - `DuplicatePath` — two entries with the same `normalizedPrefix`
    after normalization
  - `EmptyInputs_ReturnEmpty` — sanity for null / empty inputs
  - `Priorities_ShippedBeatsUserBeatsImported` — when multiple
    entries match, the higher-priority source wins; the lower-
    priority one is reported as `DuplicatePath`
- `Winapp2ImporterTests` (new) — thin wrapper around
  `Winapp2Parser.ParseBoth` that yields `WhitelistEntry` from
  `ExcludeKey` directives; covers section-name + ordinal ID minting.

### Integration

- `WhitelistEditorE2ETests` (new):
  - User adds a path → journal log shows it protected
  - User imports `Winapp2.ini` → whitelist has the section's
    `ExcludeKey` entries
  - User toggles enable → log shows the entry no longer protected
  - "Reset to defaults" → user overrides cleared
- `OperationsHostTests` (existing) — extend to confirm shipped
  baseline + user overrides both work together

### UI

- `WhitelistControlTests` (new) — view-model logic with a stub
  store; covers the seven use cases' command paths

---

## Migration story

1. **Existing shipped entries** — stay as v1, default `Enabled=true`,
   `Source=Shipped`. **No change to runtime behaviour for users who
   don't touch the new tab.**
2. **Existing tests** — `OperationsHostTests` and
   `BuiltInSystemWhitelistTests` pass unchanged. The new
   `WhitelistSource` and `Enabled` fields on `WhitelistEntry` are
   additive; the existing JSON shape still parses (with defaults).
3. **User upgrades** — first run after the new version: their user
   override file is created on first edit. If they never edit, the
   shipped baseline is the only whitelist.

---

## Open decisions (need user input before implementation)

### D1 — Where do user overrides live?

`%APPDATA%\FluentCleaner\whitelist.user.json` (Windows) +
`~/.config/fluentcleaner/whitelist.user.json` (Linux) +
`~/Library/Application Support/FluentCleaner/whitelist.user.json` (macOS).

- **Option A**: hand-rolled path per OS, in `WhitelistStore` constructor.
- **Option B**: use `Environment.SpecialFolder.LocalApplicationData` everywhere (Windows gives `%LOCALAPPDATA%`; the project's `PathExpander` could map the other two).
- **Option C**: project-wide setting under `Settings` (the existing
  `AppSettings` has a "Database path" — could add a "Whitelist
  override path" with a default).

I lean A. `WhitelistStore` is small and self-contained; pulling it
into the central `AppSettings` widens the surface.

### D2 — Winapp2 `ExcludeKey` IDs

- **A — strict 3-digit shape**: every entry is
  `WINAPP2.NNN.NNN`. Loses information about which section it came
  from in the ID itself.
- **B — relaxed shape**: e.g., `WINAPP2.<SectionHash8>.NNN`. Needs
  `IsWellFormed` to allow alphanumeric in the leading segment.

I lean B. The `Id` is for log messages; richer IDs help debugging.

### D3 — Enable/disable UI

- **A — checkbox per row**.
- **B — toggle button per row** ("Disable" / "Enable").
- **C — context menu** (right-click → "Disable entry").

A is most discoverable.

### D4 — Winapp2 / path-env on startup

- **A — on startup, always include**: `OperationsHost.CreateDefault`
  always loads path-env. Pro: zero config. Con: every restart
  re-derives the list.
- **B — on demand**: only added when the user clicks the button.
- **C — once, with checkbox for "always auto-add"**: a setting.

I lean A. Path-env derivation is cheap (one env read + filter); the
list is the same on every restart; the user can disable specific
entries via the existing checkbox.

### D5 — UI surface

- **A — new tab in `SettingsControl`**.
- **B — new modal window** opened from a button.

A — non-blocking, easier navigation. SettingsControl already has
tabs; adding a fourth is trivial.

### D6 — Reset semantics

- **A — wipe user overrides only**: keep shipped + any imported
  winapp2/path-env, clear user file. If user re-imports winapp2,
  that survives.
- **B — full factory reset**: clear user file, drop winapp2 import,
  drop path-env. Restores the exact "first install" state.

A is more useful. B is destructive and rarely needed.

### D7 — v1→v2 migration trigger

- **A — automatic on first edit**: when the user opens the new tab
  for the first time, the v1 file is silently migrated to v2 shape.
- **B — explicit "Import your v1" button**: user clicks to upgrade.
- **C — read v1 forever**: keep v1 as the user file format; only
  v2 for new entries.

A is most user-friendly. B is verbose. C is conservative but
fragments the codebase.

I lean A. v1 has no `enabled` / `source` fields; the migration is
"add `enabled: true, source: User` to every entry", which is
lossless and one-shot.

### D8 — Performance budget

`IsProtected` is called once per file in the delete walk. With ~30
PATH + ~10 user + ~50 winapp2 + 7 shipped = ~100 entries, and
`EnumerateEntries` walking 1M files, we get 100M `StartsWith`
comparisons. The current `All` list is 7 entries; we go from 7M
comparisons to 100M. At ~5 ns per comparison, that's 500 ms — a
real but tolerable regression.

- **A — keep linear scan**, document the perf budget.
- **B — short-circuit by length-descending**: entries are sorted by
  `normalizedPrefix.Length` descending so the longest (most
  specific) prefix is matched first. Each `StartsWith` then fails
  earlier for non-matches. Doesn't change worst case but improves
  average.

I lean A for v1; B as a follow-up if profiling shows it matters.

### D9 — "Custom" file format

- **A — JSON only** (matching the shipped schema). Import is
  straightforward.
- **B — text + JSON** (one path per line or JSON). More user-friendly.
- **C — JSON + winapp2** (skip the text one).

I lean C. JSON matches the existing schema; winapp2 is the format
the user mentioned. Plain-text is "if we have time" but the
two-pane import flow already covers it (paste text → temp JSON →
import).

### D10 — Cross-cutting concern: `EntryId.IsWellFormed` is currently
strict (digits only). The new `WhitelistEntry.Id` formats
(`USER.NNN.NNN`, `WINAPP2.NNN.NNN`, `PATH.NNN.NNN`) all fit the
existing format (3 dot-separated all-digit). **No `IsWellFormed`
change needed if D2 picks A.** If D2 picks B, IsWellFormed needs
relaxation.

### D11 — `PathValidity` detection timing

The validity check (`Valid` / `NotExists` / `Inaccessible` /
`NotAbsolute` / `Malformed`) is synchronous. For "Does path exist?",
that's a single syscall (`File.Exists` / `Directory.Exists`). For
"Inaccessible?", we open the path with `File.OpenRead` to trigger
the actual `UnauthorizedAccessException`. That syscall is real and
will block briefly on a slow filesystem.

- **Option A** — check on every cell paint (live). UI updates as the
  filesystem changes. Cost: one syscall per row per second on a
  busy tab. Probably fine — we expect at most a few hundred rows.
- **Option B** — check on demand (button or "Refresh status" menu).
  Path: user clicks the row to check. Cost: zero unless asked.
- **Option C** — check at write time only (when adding entry). After
  that, status is "Unknown" (cached). Path: cheap; the cached value
  may go stale.

I lean A. The check is cheap (existence-only on most rows; deep
open only on demand), the tab has bounded row count, and live
feedback is what users expect.

### D12 — `WhitelistConflict` UX

- **Option A** — show conflicts as icons on the conflicting rows
  (red !, yellow ~) + tooltip with the detail string. No bulk
  resolution UI; the user edits the underlying entry to resolve.
- **Option B** — show a "Conflicts (3)" button on the toolbar that
  opens a list of all conflicts and lets the user disable / delete /
  edit the offender. Heavier UI; clearer workflow for power users.
- **Option C** — show conflicts inline in the row, plus a "Resolve
  all" wizard that walks the user through each one.

I lean A. Conflicts are usually small in number; inline icons +
tooltips give a clear signal without a separate modal.

### D13 — Conflict detection re-runs

- **Option A** — recompute on every whitelist change (add / remove
  / toggle / enable). Adds latency proportional to O(entries ×
  sections). For ~100 entries × ~10 sections = 1000 prefix checks;
  microseconds. Fine.
- **Option B** — recompute only on a "Refresh" button. Faster tab,
  stale data otherwise.

I lean A. Re-runs are cheap; live feedback is better.

### D14 — ID hidden but still reachable

- **Option A** — completely invisible. The user never sees the ID
  string. If they need to grep a log, they can find the entry by
  path; the log format can be tweaked to show path-first.
- **Option B** — visible on hover / via right-click "Copy ID" menu.
  Useful for power users but not in the default column view.
- **Option C** — show ID in the JSON file (persisted) but never in
  the UI. Tied to A but explicitly called out.

I lean C (path + JSON file show ID, UI hides it). The user explicitly
said "用户没必要关心 ID 的存在" (the user doesn't need to know IDs
exist) — C respects that as the default, with the file format
preserving IDs for diff-ability and log correlation.

### D15 — When winapp2 file is missing on disk

The shipped winapp2 .ini (`Winapp2.ini`) may not exist (e.g., a
user's repo checkout doesn't include the binary data files). The
importer's preview step checks for file existence and disables the
"Import" button with a tooltip explaining why. The detection uses
the same `File.Exists` from the existing `PathExpander` for
consistency.

### D16 — ID shape: relax `IsWellFormed` for the leading segment

The current `IsWellFormed` requires `XXX.NNN.NNN` (3 dot-separated
all-digit). The user's instruction "ID 在 UI 中是隐藏的" doesn't
speak to the on-disk format, but for imported entries (D2 option B:
section hash) the leading segment needs to be alphanumeric, not all
digit.

- **Option A** — relax to `<alnum>.<digit>.<digit>`. The first
  segment is now `[A-Za-z0-9_-]+`, the second and third remain
  `\d+`. Existing v1 IDs (all-digit everywhere) still pass.
- **Option B** — keep strict; imported entries with hash-based first
  segments use a 6-digit numeric hash instead of a 6-char hash.
  Less informative but the validator stays untouched.

I lean A. The validator is internal; relaxing it costs nothing
externally and gives richer IDs. Tests in `EntryIdTests` will
extend to cover both shapes.

---

## Implementation plan (new branch)

```
migration/whitelist-management          (off d0c2331 or later)
  |
  +- W1  Core: extend WhitelistEntry + WhitelistSource + IsWellFormed
  +- W2  Core: CompositeWhitelist + IWhitelistStore + JsonWhitelistStore
  +- W3  Core: Winapp2Parser.ParseBoth + ExcludeKey -> WhitelistEntry
  +- W4  Core: PathEnvAugmentor.FromPathEnvironment
  +- W5  Core: OperationsHost.CreateDefault -> CompositeWhitelist
  +- W6  Tests: CompositeWhitelist, JsonWhitelistStore (round-trip
  |         + v1 -> v2 migration), PathEnvAugmentor, Winapp2 ExcludeKey
  +- W7  WinForms: WhitelistControl + view-model + ICommands
  +- W8  WinForms: SettingsControl tab + import dialogs
  +- W9  Tests: view-model commands + e2e through OperationsHost
  +- W10 Docs: CHANGELOG + this ADR's "Status: ACCEPTED" stamp
```

W1–W6 are Core work (no UI). They can be reviewed and merged
without the WinForms pieces. W7–W9 are the UI half.

---

## Non-goal revisited (read again)

- "Network-distributed whitelists" — out. Single-machine.
- "Multi-user ACLs" — out. Single user per install.
- "Winapp2 rule authoring" — out. This ADR only pulls `ExcludeKey`
  from a parsed file. Writing new cleaning rules is a different
  feature.

If any of these are needed, they're a separate ADR.

---

## Test surface summary

| File | Type | What it covers |
|---|---|---|
| `WhitelistEntryTests` | unit | round-trip v2 JSON |
| `CompositeWhitelistTests` | unit | priority order, source tagging, enable/disable |
| `JsonWhitelistStoreTests` | unit | save/load, v1 migration, malformed rejection |
| `Winapp2ParserTests` (extend) | unit | `ParseBoth` extracts `ExcludeKey` correctly |
| `PathEnvAugmentorTests` | unit | exclude TEMP/TMP, dedupe, skip relative |
| `OperationsHostTests` (extend) | integration | shipped + user overrides composition |
| `WhitelistControlTests` | UI | view-model commands |
| `WhitelistEditorE2ETests` | e2e | add / remove / import / toggle / reset flows |
