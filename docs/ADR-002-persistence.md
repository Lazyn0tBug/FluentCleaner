# ADR-002: Persistence backend for IRepository<T>

- **Status**: Accepted (2026-08-04)
- **Branch**: `architecture/logic-layer`
- **Deciders**: Lazyn0tBug

## Context

Phase 11.2 introduced `IRepository<T>` and `InMemoryRepository<T>` as the abstraction for storage. The in-memory implementation covers dev/test needs but does not survive an app restart. Now we need a concrete persistent backend. The Logic layer is the consumer; the choice of backend sits behind `IRepository<T>` so the swap is isolated.

Future data that needs persistence:
- Custom cleaner entries (today read from disk on every scan, could be cached)
- App settings (already a JSON file, currently in `LogDirectory`)
- Scan history (future feature — every Analyze run gets archived)
- Schedule preferences (future)

## Decision

**JSON file per `T`, one per repository instance.** Encoded with `System.Text.Json` (no extra dependency; the project already uses it transitively via `FluentCleaner.Core`).

Each `JsonRepository<T>` wraps a `string filePath` and writes the entire collection as a JSON array on every `Add` / `Remove` / `Clear`. Read happens once per `GetAll()` (with a dirty flag).

This is the simplest backend that:
- Survives app restarts (file on disk)
- Works for any `T` that is serializable (records, plain data classes)
- Reuses the same `IRepository<T>` interface
- Doesn't pull in a new NuGet package

## Alternatives

**SQLite via `Microsoft.Data.Sqlite`**: full SQL, but every schema change requires migration. Most of our data is `List<T>` with small rows — overkill. **Defer until we have a clear "many rows / many tables / query them" workload.** Then `IRepository<T>` adapter sits on top of ADO.NET.

**LiteDB (.NET-embedded NoSQL)**: schemaless, simple API, smaller than SQLite. **Defer** — adds a NuGet dependency for marginal benefit over JSON for the POC. Re-evaluate when scan history grows large.

**DuckDB / EF Core**: heavy dependency chain. **Reject** — too much for the POC.

**JSON (chosen)**: zero new dependencies, human-readable on disk, fits the POC data shape (custom entries, settings, small lists). The downside is whole-file rewrite on every `Add` / `Remove` — fine for the POC because custom entry sets are small (≤ few dozen items). The downside grows when scan history takes off; switch to LiteDB or SQLite at that point.

## Consequences

**Positive**

- Persistence works for any `T` that is JSON-serializable (records, plain data classes).
- No new NuGet dependency — `System.Text.Json` already in the dependency closure.
- `IRepository<T>` interface stays the contract; the in-memory and persistent implementations are interchangeable from the consumer's perspective.
- Future backend swap (SQLite, LiteDB) is one new class; no consumer changes.

**Negative**

- Whole-file rewrite on every `Add` / `Remove` / `Clear` is O(n) in the worst case. For our data (custom entries, settings) this is fine; scan history would need an append-only log instead.
- Concurrent writes are not handled. Today's UI is single-threaded; the next consumer (SQLite backing) will be the first place we need a lock.
- `T` must be serializable. Domain types that hold refs to live services (e.g., a `LogCleanerEntry` that retains a `Microsoft.Extensions.Logging.ILogger`) won't round-trip. The newtonsoft-json path will drop the logger silently. We mark this as a constraint: records only, not service handles.

## Step 1 (this commit) — concrete plan

- One class: `JsonRepository<T>` in `Abstractions/`
- Constructor: `new JsonRepository<T>(string filePath)`
- `GetAll` reads the file (or returns empty if missing)
- `Add` / `Remove` / `Clear` mutate the in-memory list and re-serialize
- 5 tests covering: empty file, round-trip, dedup-by-`GetAll`, missing file is OK, write failure surfaces

## Step 2+ (deferred)

- Wire `CustomEntryService` to a `JsonRepository<CleanerEntry>` file (replaces filesystem scan with a cached snapshot)
- Wire `AppSettings` to a `JsonRepository<AppSettings>` (replaces the bespoke save/load)
- Phase 13 (publish/deploy) consideration: do we need an actual database, or does the JSON-on-disk scale to install?

## Rollback

`git revert` — the JSON repo is one new class; consumers don't depend on it until we wire it up in Step 2. Until then, everyone uses `InMemoryRepository<T>` and the JSON file is dormant.

## Open questions

- Long file paths: where does the JSON file live? `LogDirectory` (per Phase 15) for app-wide settings; per-domain subdir for domain data (e.g. `~/.fluentcleaner/history/2026-08-04.json`).
- Atomic writes: do we need temp-file + rename for crash safety? The POC doesn't need this; SQLite would. Add a `TODO` comment.
- Schema versioning: does the file carry a schema version? Easiest: a top-level `{ "version": 1, "items": [...] }` wrapper. Defer to first schema change.

## References

- ADR-001 — Logic layer separation
- `Models/Abstractions/IRepository.cs` — the contract
- `Models/Abstractions/InMemoryRepository.cs` — the test-time implementation
- `Services/CustomEntryService.cs` — first consumer (Phase 11.2c); likely first JSR consumer (Phase 12 step 2)
