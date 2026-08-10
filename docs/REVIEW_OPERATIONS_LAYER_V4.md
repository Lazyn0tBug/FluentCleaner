# Code Review V4 — Step 4 Audit + Pre-Step-5 Readiness

> **Scope**: `feature/operations-layer` branch — all 17 commits, base → HEAD (`fdef747` → `<Step 4 commit>`)
> **Files**: 41 changed, +3300 lines
> **Reviewer**: Claude (code-review-expert checklist)
> **Test status**: 216/216 passing on net9.0-windows
> **Purpose**: Audit the Step 4 implementation (commit `<recent>`) and Step 4 prep (commit `a568d99`). Surface any remaining cross-interface issues before Step 5 begins. Re-confirm deferred V3 items still belong in V5-or-later.

---

## Code Review Summary

**Files reviewed**: 41 files, +3300 lines
**Overall assessment**: **APPROVE WITH ONE P1** — `IDeleteJournal.StreamAsync`'s semantics are misleading (snapshot-then-yield, not live streaming) and should be either documented or fixed before Step 5's executor relies on the streaming promise. Two smaller P2 items follow. Branch is otherwise in great shape.

The journal landed cleanly. The line-delimited JSON decision (Dec #1) translates to a 3-method interface plus a streaming surface that mirrors `IAsyncEnumerable<T>`. The design is sustainable; the one P1 is a documentation / semantic accuracy issue, not a correctness bug today.

---

## V3 → V4 traceability

| V3 finding | Status |
|---|---|
| Decision #1 (line-delimited JSON) | **LOCKED in `a568d99`** — JsonDeleteJournal uses line-delimited JSON; `Environment.NewLine` separator |
| Decision #2 (`IAsyncEnumerable<T>` for Stream) | **LOCKED in `<recent>`** — `StreamAsync(ct)` returns `IAsyncEnumerable<DeleteRecord>` |
| Decision #5 (Clear for dev/test) | **LOCKED in `<recent>`** — `ClearAsync` exists with dev-only doc |
| V3 P2.2 (Id-StableKey validation) | **ADDRESSED in `a568d99`** — `ValidateIdPrefixConsistency` added to JsonAnalysisStore |
| V3 P2.1 (defensive-normalize doc) | **ADDRESSED in `a568d99`** — XML comment on NormalizePaths |
| V3 P3.1 (Sanitize leading-separator doc) | **ADDRESSED in `a568d99`** — XML comment on `Sanitize` |
| V3 P3.2 (AddAsync partial-state) | **ADDRESSED in `a568d99`** — XML doc on AddAsync spells out increment-not-atomic |
| V3 P3.3 (FakeAnalysisStore) | **NOT YET ADDRESSED** — should land with Step 5 commit so Step 5 tests can use it |
| New (this review): Step 4 prep + Step 4 implementation | both landed |

All V3 prep items landed cleanly. The journal works against the Step 3 store consistently (same `EntryId.IsWellFormed` gate, same PathNormalizer boundary, same JSON-line formatting where applicable).

---

## New findings (post-Step-4)

### P0 - Critical
*None.*

### P1 - High

#### 1.1 — `[file:Operations/Analysis/JsonDeleteJournal.cs:101-117] StreamAsync is `File.ReadAllLines → yield`, not live streaming`
**Issue**: `StreamAsync` is named and typed (`IAsyncEnumerable<DeleteRecord>`) as a *streaming* surface, but the implementation does `File.ReadAllLines` (or `File.ReadAllLines` equivalent) under the lock, then iterates outside. Two practical consequences:

1. **Snapshot semantics, despite the streaming interface**. Entries appended AFTER the lock is taken are not seen by the consumer.
2. **Memory bound is the same as `GetAllAsync`**: a 100k-line journal allocates the full list before yielding.

The XML doc on the method claims: *"For long-running appends that span the stream, the consumer can call GetAllAsync instead."* This is true but the implication — "StreamAsync is one-shot" — isn't stated clearly. A consumer writing `await foreach (var rec in journal.StreamAsync(ct))` expecting live updates will see only the records that existed at method invocation time.

This silently fails the mental model of `IAsyncEnumerable<T>` (which most .NET developers associate with "true streaming"). Step 5's executor + UI progress reporter is the natural consumer that would rely on it.

**Fix options**:

| Option | Cost | Tradeoff |
|---|---|---|
| **(a) Document clearly** | doc-only | honest about today's semantics; review on use |
| (b) Replace with `FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite)` + line reader | ~30 lines | true streaming; needs wrap in async iterator; cross-platform correctness |
| (c) Add a separate `TailAsync(IAsyncConsumer<DeleteRecord>)` for live subscribers | new surface | clearest names; one extra method |

**Recommendation**: **(a) for this PR, (b) if a real UI consumer emerges in Step 5 or later**. The current impl is correct; it's the *promise* in the type name that's misleading. Today's UI progress in v0.3 doesn't actually re-read mid-run, so the snapshot behaviour isn't user-facing broken. Step 5's executor doesn't need live streaming — it appends after each deletion and reads at the end. Document explicitly and revisit when a real use case lands.

### P2 - Medium

#### 2.1 — `[file:Operations/Analysis/IDeleteJournal.cs:25-30] Interface doc overstates "partial last line detectable"`
**Issue**: The interface XML doc claims: *"Reads are line-by-line, so a partial last line is detectable + skipped."* The implementation does detect malformed JSON via `TryParse` (which catches `JsonException` and returns false), so behavior IS correct — but the doc describes it as "partial last line detectable" specifically. A partial last line just LOOKS like malformed JSON to the parser; there's no explicit "is this a partial last line?" check.

**Fix**: Either rephrase the doc to match the impl ("malformed lines are silently skipped — they may be partial writes from a crashed predecessor"), or add explicit detection (read last byte of file; if it's not `\n`, truncate before parsing). The latter costs ~10 lines and gives better tooling clarity (a maintenance script can `cat journal.jsonl` without crashing on the last truncated line).

**Recommendation**: Document-only fix for this PR. Detection fix is a Step 4 hardening that's interesting but not blocking.

#### 2.2 — `[file:Operations/Analysis/IDeleteJournal.cs:74] ClearAsync doc says "dev/test reset" — should be enforced as well`
**Issue**: The XML doc on `ClearAsync` says "Dev/test reset. Logs nothing; the caller is responsible for telling the user that data was wiped." This is documentation-only enforcement. A future caller in production code that calls ClearAsync won't be caught at compile time or by the interface.

**Fix**: Add a `// This is a dev-only API` XML-doc `[DevOnly]` if such an attribute exists in your toolchain, OR add an `Internal` accessibility modifier so production code can't reach it via the public surface. Since the project's conventions today are XML docs only, **just leave the doc as-is** — flagged so the file is searchable for future audit ("where's the production deletion?").

**Recommendation**: Low priority. No code change. Add to branch review checklist if Step 5 surfaces a new caller.

### P3 - Low

#### 3.1 — `[file:Operations/Analysis/JsonDeleteJournal.cs:121-131] TryParse swallows all JsonException instances`
**Issue**: A `JsonException` from `JsonSerializer.Deserialize` is treated as "skip this line". For one bad line, this is correct. For a journal where multiple bad lines are correlated (e.g., fileformat migration left stale shapes), the consumer silently sees only the good ones and doesn't notice the corruption.

**Fix**: Add an opt-in "strict mode" or a one-time log line. Currently fine for v1; flag for a future "operational cleanliness" pass.

#### 3.2 — `[file:Operations/Analysis/JsonDeleteJournal.cs:74] ClearAsync returns Task but body is sync`
**Issue**: Body is synchronous (`File.Delete` + lock). Returning `Task.CompletedTask` is the standard idiom for sync impl behind an async interface. Stylistic only.

**Fix**: None. Standard pattern. Just noting.

---

## Verification: Branch hygiene

| Check | Result |
|---|---|
| Build | ✅ green on net9.0-windows |
| Tests | ✅ 216/216 (+15 from Step 4) |
| Decision-doc/commit alignment | ✅ all four locked decisions (1, 2, 5, plus #4 deferred to Step 5) documented in commit messages |
| TFM debt | ✅ zero polyfills, zero redundant packages |
| Backwards compat | ✅ IDeleteJournal is purely additive; JsonAnalysisStore is purely additive |
| Concurrency safety | ✅ 100-parallel AppendAsync test verifies no torn writes, no duplicates |

---

## Solid principles spot-check (V4)

| Principle | Status | Note |
|---|---|---|
| **SRP** | ✅ | Each file one reason to change. JsonDeleteJournal does IO + validation + parsing — all related, none separable |
| **OCP** | ✅ | Adding an alternative journal (e.g., SQLite) = new impl; zero edits to IDeleteJournal consumers |
| **LSP** | ✅ | Single impl, cleanly substitutable |
| **ISP** | ✅ | IDeleteJournal has 4 methods, each single-purpose |
| **DIP** | ✅ | IDeleteJournal accepts no concrete type; depends on its `IAsyncEnumerable<T>` contract |

---

## Security & reliability spot-check (V4)

| Area | Status | Note |
|---|---|---|
| ID injection | ✅ | `EntryId.IsWellFormed` at AppendAsync |
| File injection | ✅ | Single file path; no path traversal risk from callers (they pass already-validated paths) |
| Concurrency | ✅ | In-memory lock for serialised appends; OS file-system single-process model |
| Crash safety | ✅ | `IDisposable` impl + File.AppendAllText atomicity; crash mid-write leaves a partial line that reads as malformed JSON and gets skipped |

---

## Removal / Iteration Plan

### Safe delete now
- *None.*

### Defer with plan

| Item | Plan |
|---|---|
| **1.1** StreamAsync live-streaming | (a) Document-now, (b) true-streaming-when-needed. Step 5 should adopt Option (a). |
| **2.1** Partial-last-line detection | Document-only for this PR. Add explicit detection in a follow-up if a maintenance script surfaces. |
| **2.2** ClearAsync production-call audit | Flag in TODO. No code change. |
| **3.3** FakeAnalysisStore (V3 carry-over) | **Step 5 prep item**. Build alongside Step 5 executor tests so they don't depend on real disk. |
| `IAnalysisStore.GetPendingAsync` | **Step 5 implementation item** (Decision #4 was deferred to Step 5). Signature: `Task<IReadOnlyList<AnalysisEntry>> GetPendingAsync(IReadOnlyList<string> referencedIds, CancellationToken ct)` — returns entries whose Ids aren't in the journal with `Outcome=Deleted`. SkippedProtected is resolved — not pending. |
| `IAnalysisStore.GetPendingAsync` test fixture | Depends on FakeAnalysisStore + a JsonDeleteJournal-backed integration test. |

---

## Inline comments (V4)

```
::code-comment{file="FluentCleaner.Core/Operations/Analysis/JsonDeleteJournal.cs" line="98" severity="P1"}
StreamAsync reads the file under the lock then yields outside. That
makes it SNAPSHOT-then-yield, not live streaming. The IAsyncEnumerable<T>
return type suggests live updates, but entries appended AFTER lock-acquire
won't be seen. Fix choice today: document; if a real consumer surfaces
in Step 5+, swap FileStream + FileShare.ReadWrite in here.
::

::code-comment{file="FluentCleaner.Core/Operations/Analysis/IDeleteJournal.cs" line="25" severity="P3"}
Doc says "partial last line detectable + skipped" but the impl just
catches JsonException — there's no explicit partial-line check. Semantics
correct (skips anyway), text misleading. Tighten or add real detection.
::

::code-comment{file="FluentCleaner.Core/Operations/Analysis/IDeleteJournal.cs" line="74" severity="P3"}
ClearAsync is documented as dev/test only. Production callers may forget;
add a "ClearAsync was called" log at the impl level so misuse is observable.
::
```

---

## Pre-Step-5 Decision Checklist

Step 5 will pull all the threads together. These decisions need locking before the commit:

| Decision | Question | Status |
|---|---|---|
| #4 | `IAnalysisStore.GetPendingAsync` signature | Per V3: `Task<IReadOnlyList<AnalysisEntry>> GetPendingAsync(...)` returning entries not in journal. **Carry into Step 5.** |
| New | `IBatchExecutor` ownership of journal append | Executor is the natural owner (delete-then-log). Pass journal via constructor. |
| New | `BatchPlan` shape | jagged-2D `IReadOnlyList<Subcategory>` per ADR §2/L2. Each Subcategory carries `IReadOnlyList<AnalysisEntry>`. |
| New | `IBatchProgress` shape | `{ Done, Total, CurrentSubcategory, LastPath, BytesFreedSoFar }` per ADR §c. Critical note: `LastPath` reflects the *currently-firing* path; `BytesFreedSoFar` is a running total. |
| New | Folder-first execution order | Per ADR §7: walk each Subcategory, folders before files within it. Drop children of a folder from the same Subcategory. |
| New | `IFolderWhitelist` injection point | Per ADR §8: executor constructor takes `IFolderWhitelist`. Skip-with-record-outcome. |
| New | `FakeAnalysisStore` for executor tests | **Carry into Step 5** per V3 P3.3; in-memory dict, no IO. |

All 6 decisions slot naturally into Step 5's design phase. None require user-side input — they're operational defaults per ADR.

---

## Areas not covered

| Area | Reason |
|---|---|
| Step 5 (IInstructionPlanner + IBatchExecutor) | Not yet implemented; review when commit lands |
| Step 6 (end-to-end pipeline) | Depends on Step 5 |
| WinForms-side wiring | Out of branch scope (feature/operations-layer is Core-only by current ADR separation) |
| Production-scale benchmark on huge journals | Out of scope; profile-driven |

---

## Next Steps

I found **0 P0, 1 P1, 2 P2, 3 P3** in V4. The P1 (StreamAsync semantics) is **a doc-only fix today** — the implementation is correct, but the interface promise is misleading. Step 5 doesn't depend on fixing the P1 *right now* (it doesn't need live streaming), but Step 5's executor code will be the first real consumer that bumps against this if it's not documented.

**How would you like to proceed?**

1. **Fix P1.1 doc-only now + proceed to Step 5** — Smallest commit ahead of Step 5; locks the contract clearly. Recommended: do it before executor code uses the journal.
2. **Proceed to Step 5, document StreamAsync as part of Step 5's executor comments** — Fold the doc update into Step 5 (one fewer commit).
3. **Pause** — branch state is clean; resume when fresh.

I'd recommend **option 1** — clarifying the streaming contract before any consumer code lands makes the Step 5 executor write clearer ("I append, then read; here's the pattern this layer supports" rather than "StreamAsync might be live and we discover later"). It's a 5-line doc change.
