# Code Review V3 — Pre-Step-4-6 Checkpoint

> **Scope**: `feature/operations-layer` branch — all 15 commits, base → HEAD (`fdef747` → `46069fe`)
> **Files**: 38 changed, +2900 lines
> **Reviewer**: Claude (code-review-expert checklist)
> **Test status**: 200/200 passing on net9.0-windows
> **Purpose**: Pre-Step-4-6 (IDeleteJournal → IInstructionPlanner+IBatchExecutor → end-to-end) checkpoint. Confirm V2 findings resolved, audit new Step 3 work and TFM migration, surface decisions that need to be locked BEFORE the next 3 implementation steps.

---

## Code Review Summary

**Files reviewed**: 38 files, +2900 lines
**Overall assessment**: **APPROVE — ready for Step 4-6 implementation**

Three commits after V2 expanded the layer (Step 3 implementation, persistence move, two TFM bumps). Each grew the surface in a coherent direction; none introduced regressions. The branch is in the cleanest state it's ever been: net9.0-windows, zero polyfills, zero redundant packages, full BCL access. The reviewer's natural posture is "find what's missing before the next 3 steps land", because once Steps 4-6 write code that consumes IAnalysisStore, late renaming becomes costly.

---

## V2 → V3 traceability

| V2 finding | Resolution | Commit |
|---|---|---|
| **2.1** normalize boundary ambiguity | RESOLVED — `IEntryStatistics.GetEntry` now normalizes via `PathNormalizer.Normalize`; `IBatchRemover` also normalizes (defensive, idempotent) | `988f15b` |
| **2.2** PathNormalizer was private static | RESOLVED — promoted to public `Operations.FileSystem.PathNormalizer.Normalize(string)` with 6 tests pinning the contract | `988f15b` |
| **3.1** Sanitize leading-separator doc | NOT YET ADDRESSED — minor cosmetic; not blocking Steps 4-6 | (deferred) |

Both P2 findings are resolved. The lone carry-over (3.1) is doc-only and not blocking — it can ship with Step 5's IBatchExecutor commit if a reviewer prefers to fold it in.

---

## TFM Migration Effects (commit `3508a59`, doc refresh `46069fe`)

| Surface | Before | After |
|---|---|---|
| TargetFramework | `netstandard2.1` | `net9.0-windows` |
| IsExternalInit shim | 11 lines, hand-rolled | deleted (net5+ ships in BCL) |
| `Microsoft.Win32.Registry` package | 5.0.0 polyfill | deleted (BCL on net9.0-windows) |
| `System.Text.Json` package | 8.0.5 | deleted (BCL on net9+) |
| `IndexRange` package | (already gone) | — |
| `String.Replace(string, string, StringComparison)` | available | still available |
| `IAsyncDisposable` | available | available (still sync in this branch; tests use `using`) |
| `IAsyncEnumerable<T>` | available | available (deferred per ADR §B) |
| `String.Split(char[], StringSplitOptions)` new overloads | mixed | full |

**Decision left un-checked by the bump**: `IDeleteJournal.StreamAsync` was `IAsyncEnumerable<DeleteRecord>` in the Step 4 proposal, *because* `IAsyncEnumerable<T>` wasn't in the original TFM. With net9.0-windows, this is in BCL. Recommend **keep it `IAsyncEnumerable<T>`** in Step 4 design — first time the layer actually uses streaming. ADR §B should be updated to reflect "available; reserved for journal streaming (Step 4)".

---

## New findings (post-Step-3 / post-bump)

### P0 - Critical
*None.*

### P1 - High
*None.*

### P2 - Medium

#### 2.1 — `Operations.Analysis.JsonAnalysisStore.NormalizePaths` re-applies `PathNormalizer.Normalize` on every Add call — couple this with an audit
**Issue**: `JsonAnalysisStore.AddAsync` calls `NormalizePaths` (a static helper) that wraps every incoming entry in `e with { Path = PathNormalizer.Normalize(e.Path) }`. With `IEntryStatistics.GetEntry` already normalizing (Step 2.2 review fix), the entries arriving at Add are already canonical. The defensive normalization is idempotent but is a runtime cost per Add.

Today this is fine — analyses are rarely >10k entries — but if profile shows hot path, the double-normalize can be dropped (trust upstream + add an assertion at Add).

**Fix**: Deferred. Cheap defensive. Add a comment noting the call-site origin: "Normalize defensive here because Add might also be wired to non-IEntryStatistics callers in the future."

Severity rationale: not a defect; a future-proofing note.

#### 2.2 — `JsonAnalysisStore` doesn't validate that entries' StableKey matches their Id prefix
**Issue**: `Id = EntryId.Build(StableKey, Ordinal, FileKeyIndex)` per ADR §6. If an upstream caller constructs an `AnalysisEntry` with mismatched `StableKey` and `Id`, the store stores it but the prefix-matchability invariant from §6 is broken — UI lookup `GetByIdAsync("Foo.001.000")` would return the broken entry, but `GetAllAsync` filtering by `StartsWith("Foo.")` would also return it (because `StableKey` is what's stored). Two views, one truth broken.

**Fix**: validate `Id.StartsWith(StableKey + ".")` at Add time, throw `InvalidDataException` on mismatch. ~5 lines + a test.

Severity rationale: a real (if rare) data-quality bug. The whole ID-as-namespace invariant (§6 + §9.c) is now trusted to upstream callers; this check moves it to the storage boundary, the natural place for invariant enforcement.

### P3 - Low

#### 3.1 — `[file:Operations/Scanning/EntryId.cs:Sanitize]` Doesn't trim *leading* separators, only trailing
Carry-over from V2 §3.1. Build() rejects the result via its empty-after-sanitize check, so leading-separator input surfaces as a clear `ArgumentException`. This is correct behavior; just under-documented.

#### 3.2 — `JsonAnalysisStore.AddAsync` rejects *all-or-nothing* — partial Add on duplicate Id leaves existing entries
**Issue**: Validation happens per-entry but Add happens per-entry too. If the batch has 5 entries and the 3rd has a duplicate Id, entries 1+2 are persisted and 3-5 are rejected.

**Fix**: Either document the behavior in XML doc ("Add is incremental; partial state visible to readers until AddAsync throws"), or pre-validate the batch in one pass. The current behavior may be surprising.

**Recommend**: document. Pre-validating is fine but means a duplicate check across the existing dict — adds 50 lines for marginal benefit.

#### 3.3 — Step 3 IPC isn't tested at the contract level via mocks/stubs
All current tests use real `JsonAnalysisStore` writing to `Path.GetTempPath()`-backed files. When Step 5 wants to inject a fake `IAnalysisStore` to test the executor's flows, no test fixture exists yet.

**Fix**: In Step 5, define a `FakeAnalysisStore : IAnalysisStore` test helper. Not blocking now; flagged as a Step 5 prep item.

---

## Verification: Branch hygiene

| Check | Result |
|---|---|
| Build | ✅ green on net9.0-windows |
| Tests | ✅ 200/200 |
| Commit atomic | ✅ each commit touches one logical step; messages name the step and reference ADR §x where relevant |
| Doc updates | ✅ ADR-003 §B updated to reflect net9.0-windows migration |
| Public surface additions | ✅ IAnalysisStore + JsonAnalysisStore in Core/Operations/Analysis/ |
| TFM debt | ✅ zero polyfills, zero redundant packages — `git grep "IsExternalInit"` returns 0 hits |
| Backwards compat | ✅ all Step 3 changes additive |
| Required replacement | ✅ `${AppContext.BaseDirectory}` substituted at Load, never at runtime |

---

## Solid principles spot-check (V3)

| Principle | Status | Note |
|---|---|---|
| **SRP** | ✅ | Each file one reason to change; JsonAnalysisStore clearly separates JSON IO from analysis CRUD |
| **OCP** | ✅ | Adding a new remover/store = new impl, zero edits to existing classes |
| **LSP** | ✅ | Single impl per interface today, all substitutable |
| **ISP** | ✅ | All interfaces 1-5 methods max; AnalysisStore surface is exactly what was promised |
| **DIP** | ✅ | IAnalysisStore accepts no concrete types; consumer code (Step 5) will inject |

---

## Security & reliability spot-check (V3)

| Area | Status | Note |
|---|---|---|
| Path traversal | ✅ | L5 normalization at every boundary |
| ID injection | ✅ | `EntryId.IsWellFormed` validates at Add |
| ID ↔ StableKey mismatch | ⚠️ | See new finding 2.2 — defense at storage boundary |
| ReDoS | ✅ | Regex patterns unchanged since V1 |
| Race conditions | ✅ | Sequential consumers; no shared mutable state beyond JsonRepository's `lock` |
| Resource exhaustion | ✅ | `JsonAnalysisStore` reads/writes in full; bounded by entry count |

---

## Removal / Iteration Plan

### Safe delete now
- *None.*

### Defer with plan

| Item | Plan |
|---|---|
| **2.1** Double-normalize in `AddAsync` | Add an `// Defensive: callers upstream are trusted; idempotent` comment. Profile-driven removal if Add becomes hot. |
| **2.2** Id ↔ StableKey mismatch | Add validation at Add time, two-line test. **Carry into Step 4 prep** so ID invariants stay tight. |
| **3.1** `Sanitize` leading-separator doc | 1-line XML doc, fold into Step 5 commit. |
| **3.2** AddAsync partial-state semantics | Doc the behavior. Pre-validate only if profile shows hot loop. |
| **3.3** Fake analysis store for Step 5 testing | Define alongside Step 5's first commit. |
| `IAnalysisStore.GetPendingAsync` | Step 5. Needs `IDeleteJournal` (Step 4) as a co-impl detail. Not yet implemented. |
| `IAsyncDisposable` switch for `JsonAnalysisStore` | Deferred. Tests use `using var` and don't need it. |
| `IAsyncEnumerable<T>` in journal stream | **Adopt now in Step 4** — first use of net9.0 streaming. ADR §B updated accordingly. |

---

## Inline comments (V3)

```
::code-comment{file="FluentCleaner.Core/Operations/Analysis/JsonAnalysisStore.cs" line="NormalizePaths" severity="P2"}
Re-applies PathNormalizer.Normalize at Add time even though callers
upstream (IEntryStatistics.GetEntry per Step 2.2 review fix) already
produce canonical paths. Defensive, idempotent; cheap. Profile-driven
drop if a hot loop emerges.
::

::code-comment{file="FluentCleaner.Core/Operations/Analysis/JsonAnalysisStore.cs" line="AddAsync" severity="P2"}
Missing invariant check: An Entry's Id must be EntryId.Build(stableKey,
ordinal, fileKeyIndex). A malformed caller can set them out of sync
(e.g., StableKey="Foo" with Id="Bar.001.000") and the §6 prefix-
matchability invariant breaks silently. Add a StartsWith check here
in a small follow-up before Step 4 lands.
::

::code-comment{file="FluentCleaner.Core/Operations/Scanning/EntryId.cs" line="Sanitize" severity="P3"}
Preserves leading separators verbatim so the Build layer can validate
emptiness (catch malformed input early). Build() rejects the result
via its own "empty after sanitize" check.
::
```

---

## Pre-Step-4-6 Decision Checklist (forward-looking)

Before the next 3 commits land, these decisions benefit from explicit locking. Some already have ADRs; some don't.

### Decision #1 — `IDeleteJournal` storage format

| Option | Files | Per-save cost |
|---|---|---|
| (a) Whole-file rewrite (like `JsonAnalysisStore`) | 1 JSON file | O(records on disk) |
| **(b) Line-delimited JSON (append-only)** | 1 JSONL file | **O(1)** |

ADR §3 says "append semantics at the API level". (b) implements append at the *storage* level too — each `AppendAsync` writes exactly one new line. Restart-safe, low IO, scales better as journals grow. (a) works fine for typical sizes but rewrites the whole file on every delete — multiplies IO as the journal grows.

**Recommendation**: **(b) line-delimited**. **Decide before Step 4 lands.**

### Decision #2 — `IDeleteJournal.StreamAsync` async pattern

| Option | Shape |
|---|---|
| (a) `Task<IReadOnlyList<DeleteRecord>>` | Load-all-once; consumer iterates the list |
| **(b) `IAsyncEnumerable<DeleteRecord>`** | True streaming |

ADR §3 says the API supports `IAsyncEnumerable` for live UI updates. With net9.0-windows it's now in BCL. **Adopt (b)** for `StreamAsync`. The list snapshot is still useful — add a separate `GetAllAsync` for that.

**Recommendation**: **(b)** for `StreamAsync`, **`Task<IReadOnlyList<T>>`** for `GetAllAsync`. Narrow surface, idiomatic streaming. **Decide before Step 4 lands.**

### Decision #3 — `DeleteRecord` schema

Already in ADR §4: `EntryId, NormalizedPath, BytesFreed, DeletedAt, Outcome ∈ {Deleted, Failed, SkippedProtected}`.

**Decided.** Just verify the record class matches.

### Decision #4 — `IAnalysisStore.GetPendingAsync`

This method is part of the IAnalysisStore contract per Step 3a (IAnalysisStore.cs XML doc mentions it) but wasn't added in Step 3 because it depends on `IDeleteJournal`. Per ADR §3, the implementation is "entry exists AND not in journal".

**Signature** (proposed): `Task<IReadOnlyList<AnalysisEntry>> GetPendingAsync(CancellationToken ct)`.

Means: an Entry is "pending" iff it isn't in the journal with `Outcome=Deleted`. Failed-deletes count as still-pending (so retry is possible); SkippedProtected (whitelist hits) count as resolved (no retry).

**Decide before Step 5.** Not blocking Step 4.

### Decision #5 — `IDeleteJournal.Clear()` semantics

For dev workflows ("reset my journal for re-test"). Should `Clear()` exist on the interface? It exists on `IRepository<T>` so precedent is yes — but a delete journal could plausibly be append-only by architecture. ADR §3 doesn't speak to this.

**Recommendation**: Add `Clear()` — journal isn't security data, and tests need it. Document as "dev only; not for production reset".

### Decision #6 — Where does `IAnalysisStore` live in the namespace tree?

`FluentCleaner.Core/Operations/Analysis/IAnalysisStore.cs` ✓ (locked in Step 3).

Confirmed — no decision needed.

---

## Areas not covered by this review

| Area | Reason |
|---|---|
| Step 4 (IDeleteJournal) | Not yet implemented; review when Step 4 commit lands |
| Step 5 (IInstructionPlanner + IBatchExecutor) | Not yet implemented |
| Step 6 end-to-end | Depends on Steps 4-5 |
| WinForms-side wiring | Out of branch scope |
| Production-scale benchmarks | Out of scope; profile-driven |

---

## Next Steps

I found **0 P0, 0 P1, 2 P2, 3 P3** in V3. The two P2's are **both small follow-ups**, ~10 lines + 1 test each — easy to fold into the Step 4 commit rather than landing separately.

**Forward-looking decisions** (above): Decisions #1 (line-delimited JSON) and #2 (StreamAsync as `IAsyncEnumerable<T>`) **are blocking** for Step 4 design. Decision #4 (GetPendingAsync signature) is blocking for Step 5. Decisions #3, #5, #6 are not blocking.

**How would you like to proceed?**

1. **Lock Decisions #1, #2, #4, #5 now + fold V3 P2s into Step 4 commit** — One "Step 4 prep + Step 4 implementation" commit (or two). Cleanest forward motion.
2. **Just proceed with Step 4** — pick reasonable defaults (line-delimited JSON, `IAsyncEnumerable<T>` for StreamAsync), implement, surface as "decision made at code time, doc says so in commit message".
3. **Pause** — branch state is the cleanest it's been; resume when fresh.

I'd recommend **option 1** — Decisions #1 and #2 are non-trivial storage-shape choices; locking them in code AND doc means Step 4 has full clarity, and Step 5's executor code lands against a known-stable IDeleteJournal surface. V3's two P2 fixes are both <10 lines and naturally fit Step 4.

What's your call?
