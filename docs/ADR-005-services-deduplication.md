# ADR-005: deduplicate Services in WinForms vs Core

Status: proposed
Branch: `feature/winforms-cleaner-scan-on-startup`
Date: 2026-08-07

## Context

Phase 3 commit `c47af98` copied Classic's `Services/` directory into
`FluentCleaner.WinForms/Services/` as the foundation for the
page-by-page migration. Two classes in that copy have a more capable
implementation in `FluentCleaner.Core`:

| WinForms copy | Core version | Difference |
| --- | --- | --- |
| `FluentCleaner.WinForms.Services.Winapp2Parser` | `FluentCleaner.Services.Winapp2Parser` | Behaviourally identical. No commits touch the WinForms copy after Phase 3. |
| `FluentCleaner.WinForms.Services.PathExpander` | `FluentCleaner.Services.PathExpander` | Core version routes through Win32Find / SHGetKnownFolderPath P/Invoke; WinForms copy still uses BCL `Environment.GetFolderPath` for some vars but delegates expansion to `PathResolver.ExpandPath` (which has its own deduplication plan). |

Consequences of leaving the duplication in place:

- Compile-time name collisions force callers to use fully-qualified
  type names (already happening in `OperationsHost.cs:62,92`).
- Behavioural drift: Core evolves, WinForms copy does not. After two
  months a `Winapp2Parser` "fix" applies to only half the consumers.
- The LibraryImport branch silently avoids the problem by always
  going through `OperationsHost`; base classic cannot.
- The 8g.5 startup-scan path we are landing this week collides
  immediately: the `Winapp2Analyzer` takes the Core parser, so
  `OperationsHost.EnsureScannedAsync` had to fully-qualify the type.

## Decision

**Delete** `FluentCleaner.WinForms/Services/Winapp2Parser.cs` and
`FluentCleaner.WinForms/Services/PathExpander.cs` and update every
caller in the WinForms project to import the Core version.

- `using FluentCleaner.Services;` is sufficient; no per-callsite
  qualification needed.
- `PathExpander` callers will be routed through
  `FluentCleaner.Services.PathExpander` directly. The `PathResolver`
  helper continues to provide `ExpandPath` (Core delegates to it via
  the same `BuildVarMap`).
- The `Winapp2Parser` and `PathExpander` test fixtures in
  `tests/FluentCleaner.WinForms.Tests/Services/` are unaffected
  because they import the Core types already (the test project
  references Core).

## Impact (callers to update)

From `grep -nE 'Winapp2Parser|PathExpander' FluentCleaner.WinForms/**/*.cs`:

| File | Symbol | Risk |
| --- | --- | --- |
| `Forms/RuleLabForm.cs:169` | `new Winapp2Parser()` | Identical constructor; safe. |
| `Controls/RuleLabControl.cs:173` | `new Winapp2Parser()` | Identical; safe. |
| `Services/CleaningService.cs:31` | `new PathExpander()` | Constructor signature compatible; safe. |
| `Services/DetectionService.cs:15` | `new PathExpander()` | Same; safe. |
| `Services/CustomEntryService.cs:24` | `new Winapp2Parser()` | Identical; safe. |
| `Services/SilentRunner.cs:24` | `new Winapp2Parser()` | Identical; safe. |
| `ViewModels/CleanerPageViewModel.cs:14` | `new Winapp2Parser()` | Identical; safe. |
| `ViewModels/CliCleanerModule.cs:11` | `new Winapp2Parser()` | Identical; safe. |
| `Operations/OperationsHost.cs:62,92` | `FluentCleaner.Services.PathExpander` / `Winapp2Parser` | Already fully qualified; remove the qualifiers. |

The only **behavioural** risk is in `PathExpander`: the WinForms copy
returns paths via `PathResolver.ExpandPath`, while the Core copy uses
its own `BuildVarMap` + `Environment.ExpandEnvironmentVariables`.
Spot-check: both expose `ExpandVariables(string)` and
`ResolvePaths(string)` with the same signatures; tests in
`tests/FluentCleaner.WinForms.Tests/Services/Winapp2ParserTests.cs`
exercise the Core copy and already pass.

## Plan

1. Add `using FluentCleaner.Services;` to the eight caller files.
2. Remove `FluentCleaner.WinForms.Services.Winapp2Parser` /
   `PathExpander` references by deleting the lines that resolve them
   to the WinForms namespace (none of the callers have an explicit
   `using FluentCleaner.WinForms.Services;` for these types).
3. Delete `FluentCleaner.WinForms/Services/Winapp2Parser.cs` and
   `FluentCleaner.WinForms/Services/PathExpander.cs`.
4. In `OperationsHost.cs`, drop the fully-qualified prefixes on lines
   62 and 92.
5. Build + run unit tests; smoke-test the GUI.

Estimated change size: 1 commit, ~10 lines of diff in addition to
the two file deletions.

## Effect on 8g.5 startup-scan work

This ADR can land **before** the `MainForm.Shown` async change with
no functional impact. Recommended order:

1. **Land ADR-005** (this ADR) as a standalone commit.
2. Land `Winapp2Analyzer` (already done) + `OperationsHost.EnsureScannedAsync`
   (already done) without the fully-qualified prefixes — they become
   unnecessary after step 1.
3. Land `MainForm.Shown` async update.
4. Land tests + GUI smoke.

If we keep the current order (analyzer + host already in tree with
fully-qualified references), the cleanup in step 2 is mechanical.

## Open questions

- Should we keep the `PathResolver.ExpandPath` shim, or move its
  logic into the Core `PathExpander`? Out of scope for this ADR;
  defer to ADR-006 if anyone revisits.
- Tests in `tests/FluentCleaner.WinForms.Tests/Services/PathResolverTests.cs`
  (if it exists) need re-running after the change.
