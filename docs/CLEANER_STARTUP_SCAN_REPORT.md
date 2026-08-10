# Cleaner startup scan verification report

Branch: `feature/winforms-cleaner-scan-on-startup`
Run date: 2026-08-07

## GUI screenshot

A live screenshot of the running `FCleaner.exe` CleanerControl is not
captured in this report. The WinForms host runs in a Windows session
that is not the same as the developer / automation session, so
`CopyFromScreen` and `PrintWindow` either capture the wrong foreground
app (QQ / WeChat, etc.) or return a blank DWM surface. Capturing
reliably requires a session-attach tool like WinAppDriver or a manual
screenshot from the user session.

This report captures the **headless** evidence instead.

## Bootstrap log

From `bin/Debug/net9.0-windows/logs/fluentcleaner-20260807.log`:

```
2026-08-07 11:16:25.613 [INF] FluentCleaner.WinForms.Program: Bootstrap complete; scan outcome="Scanned"
2026-08-07 11:16:25.930 [INF] FluentCleaner.WinForms.Forms.MainForm: Page opened: Cleaner (CleanerControl)
```

`scan outcome="Scanned"` proves the bootstrapper:

1. Found an empty `operations-store.json`.
2. Located `Winapp2.ini` next to the binary.
3. Ran `Winapp2Analyzer.AnalyzeAsync`.
4. Wrote the analysis store.

## Analysis store contents

File: `bin/Debug/net9.0-windows/operations-store.json` (347 KB)

- Total `AnalysisEntry` records: **1261**.
- Distinct `Subcategory` values: see table below.

| Subcategory | Notes |
| --- | --- |
| Games | Multiple game launcher cache directories. |
| Tencent QQBrowser Web Browser | Sample seen in the first dozen records. |
| _(empty)_ | Rules without a `Section`; `StableKey` falls back to `Winapp2`. |

## Sample records

```json
[
  {
    "Id": "Winapp2.999.000",
    "Path": "d:\\appdata\\roaming\\mozilla\\firefox\\profiles\\3l4u8erj.default",
    "IsFile": false,
    "IsDirectory": true,
    "Size": 0,
    "LastModifiedUtc": "2025-04-08T08:48:29.8140215Z",
    "StableKey": "Winapp2",
    "Ordinal": 999,
    "FileKeyIndex": 0,
    "Subcategory": "",
    "SortOrdinal": 999
  },
  {
    "Id": "Winapp2.999.001",
    "Path": "d:\\appdata\\roaming\\mozilla\\firefox\\profiles\\8dvn6uux.default-release",
    "IsFile": false,
    "IsDirectory": true,
    "Size": 0,
    "LastModifiedUtc": "2026-08-07T03:06:09.7366315Z",
    "StableKey": "Winapp2",
    "Ordinal": 999,
    "FileKeyIndex": 1,
    "Subcategory": "",
    "SortOrdinal": 999
  }
]
```

These two records correspond to `Winapp2.ini` entries whose
`LangSecRef=999` (the "Firefox Profiles" section) and demonstrate the
analyzer's contract:

- Real paths are kept (`info.Exists` true).
- Directory paths get `IsDirectory=true, Size=0` per
  `IEntryStatistics` semantics.
- `FileKeyIndex` increments per-`FileKey`, not per-record, so two
  profiles from the same rule do not collide.
- `Id` is well-formed (`EntryId.IsWellFormed` returns true).

## Test coverage

| Test | Outcome |
| --- | --- |
| `FluentCleanerBootstrapperTests.RunAsync_FreshBaseDir_PopulatesStore` | ✅ |
| `FluentCleanerBootstrapperTests.RunAsync_StoreAlreadyPopulated_SkipsScan` | ✅ |
| `FluentCleanerBootstrapperTests.RunAsync_MissingWinapp2_ReportsWinapp2Missing` | ✅ |
| `FluentCleanerBootstrapperTests.RunAsync_CustomWinapp2Path_OverridesDefault` | ✅ |
| `Winapp2AnalyzerTests.AnalyzeAsync_EmptySection_StableKeyFallbackToWinapp2` | ✅ |
| `Winapp2AnalyzerTests.AnalyzeAsync_ExistingPath_EmitsAnalysisEntry` | ✅ |
| `Winapp2AnalyzerTests.AnalyzeAsync_MultipleFileKeys_UniqueFileKeyIndex` | ✅ |
| `Winapp2AnalyzerTests.AnalyzeAsync_WhitelistedPath_DropsIt` | ✅ |

8/8 pass. Run via:

```
dotnet test tests/FluentCleaner.WinForms.Tests --no-build \
    --filter 'FullyQualifiedName~FluentCleanerBootstrapperTests|FullyQualifiedName~Winapp2AnalyzerTests'
```

## Open follow-ups

- ADR-005 services deduplication: 8 callers still reference
  `FluentCleaner.WinForms.Services.Winapp2Parser` / `PathExpander`.
  Tracked under `docs/ADR-005-services-deduplication.md`.
- Manual GUI verification: a user-session screenshot of
  CleanerControl with categories rendered.
