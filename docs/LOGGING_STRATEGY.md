# Logging Strategy — FluentCleaner.WinForms

> **Status**: Phase 7 shipped (Serilog 4.x + Sinks.File + Sinks.Async + Extensions.Logging).
> **Last verified**: 2026-08-03 — `fluentcleaner-20260803.log` contains the expected boot + analyze lines.

## Why logging

Without logs, every "it didn't work for me" bug report becomes a guessing game. A system utility that touches the filesystem and the registry absolutely needs persistent diagnostic output that users can attach to GitHub issues.

## Stack

| Package | Version | Role |
|---|---|---|
| `Serilog` | 4.0.2 | Core logger + structured message templates |
| `Serilog.Sinks.File` | 6.0.0 | Daily rolling file writer |
| `Serilog.Sinks.Async` | 2.0.0 | Background-thread wrapper so disk I/O never blocks the UI thread |
| `Serilog.Extensions.Logging` | 8.0.0 | `Microsoft.Extensions.Logging.ILogger<T>` bridge — lets services use the standard interface instead of depending on Serilog types |

Total added: 4 packages, ~3 MB.

## Configuration

Set up in `Services/LoggingService.cs`; called once at the top of `Program.Main` before `Application.Run`. The static `For<T>()` helper lets any service do:

```csharp
private readonly ILogger<CleaningService> _log = LoggingService.For<CleaningService>();
```

No DI container, no constructor rewiring — matches the POC's "minimal new concepts" rule.

### File layout

```
<AppDir>/log/fluentcleaner-YYYYMMDD.log
```

Where `<AppDir>` is `AppContext.BaseDirectory` (next to `FCleaner.exe`). Rationale: users want logs collocated with the app so they can hand the whole folder to a developer without digging through `%AppData%`.

### Retention

14 days of daily files. Configurable via the `RetainDays` constant in `LoggingService`.

### Levels

- **Information** — floor for user-facing app messages (boot, scan start/finish, file counts)
- **Warning** — `Microsoft.*` namespace override (filters framework noise)
- **Debug / Trace** — disabled by default; re-enable in `LoggingService.Init` if a user reports a hard-to-diagnose issue

### Async I/O

`WriteTo.Async` wraps the file sink in a background queue. UI-thread calls (`_log.LogInformation(...)`) return immediately; the worker thread flushes in batches. At most a few hundred ms of logs are lost on a hard crash — acceptable for a cleaner tool.

## Conventions for adding logs

- **Source context**: Always use `ILogger<T>` where T is the class. This gives the file a `Namespace.ClassName` prefix that's easy to grep.
- **Structured over concatenated**: `_log.LogInformation("Cleaned {Count} items in {Duration}ms", count, ms)` instead of `$"Cleaned {count}..."`. Makes filtering by property possible later.
- **Where to log**:
  - **Service entry/exit**: `Analyze start`, `Analyze done` with key counts
  - **Recoverable errors**: caught + logged at Warning, not silently swallowed
  - **User-visible events**: `User opened Custom cleaner dialog`, `Selected N entries for /AUTO`
  - **NOT every file scanned**: would flood the log; only log summaries

## Known gaps / TODO

- [ ] **"Open log folder" button in Settings** — `LoggingService.LogDirectory` already exposes the path; just needs a button + `Process.Start("explorer.exe", LogDirectory)` (Phase 8 or later).
- [ ] **More `_log.LogXxx` calls in `SilentRunner`, `AppxService`, `PathExpander`** — only `CleaningService` is wired today. Add per service as the corresponding page is migrated.
- [ ] **Log level toggle in Settings** — useful for "send me debug logs" troubleshooting flows.
- [ ] **Crash dump / Watson-style unhandled-exception handler** — `AppDomain.CurrentDomain.UnhandledException` should `Log.Fatal(ex, ...)` and flush before the process tears down. Currently relies on `LoggingService.Shutdown` in `finally`, which only covers normal exits.

## File format reference

```
2026-08-03 17:27:19.014 [INF] FluentCleaner.Boot: Logging initialized. Directory: E:\code\cs\FluentCleaner\FluentCleaner.WinForms\bin\Debug\net9.0-windows\log
2026-08-03 17:27:32.558 [INF] FluentCleaner.WinForms.Services.CleaningService: Analyze start: Microsoft Edge Autofill Data & Search Engine Preferences (3 file keys, 0 reg keys)
2026-08-03 17:27:32.648 [INF] FluentCleaner.WinForms.Services.CleaningService: Analyze done: Microsoft Edge Autofill Data & Search Engine Preferences -> 11 files, 0 reg keys (528375)
```

`{Timestamp:yyyy-MM-dd HH:mm:ss.fff} [{Level:u3}] {SourceContext}: {Message:lj}{NewLine}{Exception}`

## Verification

```bash
# After running the app + doing a Dry Run
ls -la <AppDir>/log/
# expect: fluentcleaner-YYYYMMDD.log (one per day)

tail -f <AppDir>/log/fluentcleaner-*.log
# expect: boot line + analyze start/done pairs in real time
```
