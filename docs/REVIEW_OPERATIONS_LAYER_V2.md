# Code Review V2 — Operations Layer (branch audit, post-fix)

> **Scope**: `feature/operations-layer` branch — all 10 commits, base → HEAD (`fdef747` → `2e2df36`)
> **Files**: 32 changed, +2451 lines
> **Reviewer**: Claude (code-review-expert checklist, follow-up to `REVIEW_OPERATIONS_LAYER.md`)
> **Test status**: 184/184 passing across the entire branch
> **Purpose**: Audit / merge-readiness review (not a discovery review — see V1 for the discovery phase). Every V1 finding is verified resolved; new findings are residual items only.

---

## Code Review Summary

**Files reviewed**: 32 files, +2451 lines (10 commits)
**Overall assessment**: **APPROVE — clean merge candidate**

The branch is in good shape to merge into `migration/net9-winforms-base-classic`. All V1 findings were addressed in `2e2df36`; this V2 review surfaces one remaining P2 and one P3 that did not appear in V1 because they sit at the boundary between two interfaces — they would not show up until Step 3 or Step 5 lands.

---

## V1 → V2 traceability

| V1 finding | Resolved in | Verification |
|---|---|---|
| **P1.1** Size=0 silent contract | `2e2df36` | `EntryInfo.Size` doc + `IEntryStatistics.GetEntry` doc state the convention explicitly. ✓ |
| P2.1 ResolveOrdinal floor behaviour | `2e2df36` | XML doc on `ResolveOrdinal` describes the clamp contract. ✓ |
| P2.3 NormalizePath backslash-only | `2e2df36` | `NormalizePath` comment added. ✓ |
| P2.4 Whitelist malformed-ID context | `2e2df36` | Exception message now includes `path` + `reason`. ✓ |
| P2.6 GetFolder no-progress warning | `2e2df36` | `GetFolder` XML doc warns callers. ✓ |
| P2.2 StringBuilder allocation | (deferred, ADR §d acceptance) | Not addressed in V1 fix; profile-driven. Status: deferred. |
| P2.5 Boundary check (no-op) | n/a | V1 was a confirmation, not a defect. |
| P3.1–P3.5 | (deferred) | Cosmetic; not blocking. |

`2e2df36` is exactly the kind of commit we wanted at this stage: 5 files, +46/-7, zero behavior change, each fix is a future-consumer-facing clarification. The branch is now **better documented than implemented** in the proportion, which is the correct ratio at this phase.

---

## New findings (post-fix V2)

### P0 - Critical
*None.*

### P1 - High
*None.*

### P2 - Medium

#### 2.1 — `[file:Operations/FileSystem/IEntryStatistics.cs:20 + FileSystemBatchRemover.cs:NormalizePath]` Normalize-boundary ambiguity between two interfaces in the same layer
**Issue**: `IEntryStatistics.GetEntry(path)` does NOT normalize the path (caller passes whatever form); `IBatchRemover.DeleteCore` does normalize internally. So the layer has *two* path-shaped conventions:
- **IEntryStatistics view**: paths are whatever the caller chose
- **IBatchRemover view**: paths are `Path.GetFullPath + lowercase` after normalization

The Step 3 `IAnalysisStore` will be the first cross-interface consumer. It will need to:
- Accept `IReadOnlyList<EntryInfo>` and persist their `.Path`
- Compare paths to whitelist-prefixes (`IsProtected` checks its prefix normalised, so input should be normalised too)
- Build `Entry.Id` strings (not path-dependent, but `Path.GetFullPath` for delete round-trip matters)

Without a single rule, Step 3's author has to guess which interface requires normalization.

**Fix**: Two options:
- (a) Document "every cross-interface path is normalized by the layer; `IEntryStatistics.GetEntry` returns the path the caller passed (NOT normalized); callers that pass paths across interfaces must normalize first" — and add a one-line static helper.
- (b) Make normalization happen at `IEntryStatistics.GetEntry` too (defensive — idempotent on already-normalized paths).

**Recommendation**: (b) is simpler at the call site and idempotent. The cost is one `Path.GetFullPath + ToLowerInvariant` per `GetEntry` call — measured in microseconds, totally fine for the IAnalysisStore.Add path. Add the normalization inside `FileSystemEntryStatistics.GetEntry` so consumers get a canonical form out of IEntryStatistics.

Either way, pick one and write the rule in this ADR's implementation. Defer to Step 3 if profile shows normalization cost.

#### 2.2 — `[file:Operations/FileSystem/FileSystemBatchRemover.cs:118]` `NormalizePath` is `private static` — force-duplication risk for Step 5
**Issue**: The L5-normalization helper lives as a private static inside `FileSystemBatchRemover`. Step 5's `IBatchExecutor` will need to:
- Normalize paths before checking `IsProtected` (whitelist compares normalized prefix)
- Normalize paths before appending to `IDeleteJournal.AppendAsync` (delete IDs should be canonicalized)
- Possibly normalize paths when building `DeleteSummary.SkippedProtected.NormalizedPath`

If `NormalizePath` stays private, three new duplicate implementations of identical 4-line logic will appear.

**Fix**: Promote to public static utility. New file `Operations/FileSystem/PathNormalizer.cs`:
```csharp
public static class PathNormalizer
{
    public static string Normalize(string path) =>
        (Path.IsPathRooted(path) ? Path.GetFullPath(path) : path)
        .ToLowerInvariant();
}
```
Same logic, now importable. `FileSystemBatchRemover` calls it. Step 5's executor calls it. One implementation, one set of tests (3 lines: rooted / not-rooted / idempotent).

### P3 - Low

#### 3.1 — `[file:Operations/Scanning/EntryId.cs:Sanitize]` Doesn't trim *leading* separators, only trailing
**Issue**: `Sanitize(" foo")` produces `".foo"` (leading dot from the space). `Build` then throws "Empty after sanitize". This is by-design: leading separators are signals of malformed input. But the failure surface is `Build`'s empty-check, not Sanitize.

**Fix**: Either trim leading too (silent, possibly hides user error), or document in Sanitize's XML doc that it preserves leading separators as-is (forcing Build to be the validator). Document is the right call.

---

## Verification: Branch hygiene

| Check | Result |
|---|---|
| Build | ✅ green (only pre-existing warnings in unrelated files) |
| Tests | ✅ 184/184 |
| Commits atomic | ✅ each commit is a focused step (Step 1, Step 2.x, Step 2a.x, review-fix); messages describe their boundaries |
| Commit messages | ✅ reference ADR sections where relevant; reviewers can correlate |
| Doc updates | ✅ ADR-003 + TODO.md updated at design time; both live alongside the branch |
| Public surface additions | ✅ Core only; no WinForms call-site yet (intentional per ADR) |
| Backwards compat | ✅ all additions are net-new; existing `IRepository<T>` and `JsonRepository<T>` untouched |
| Data file content | ✅ small, hand-curable JSON; both files CopyToOutputDirectory=PreserveNewest |
| Required replacement of placeholder | ✅ `${AppContext.BaseDirectory}` substituted at Load, never at runtime |
| Test fixtures | ✅ use tempdir + IDisposable pattern; no global state |

---

## Solid principles spot-check (V2)

| Principle | Status | Note |
|---|---|---|
| **SRP** | ✅ | Each file has one reason to change; max 50 lines in `DeleteCore`. |
| **OCP** | ✅ | Adding a remover = new IBatchRemover impl, zero edits to existing code. Adding a whitelist source = new IFolderWhitelist impl. |
| **LSP** | ✅ | Single impl per interface today, cleanly substitutable. |
| **ISP** | ✅ | All interfaces 1-2 methods max. No fat interfaces. |
| **DIP** | ⚠️ | `BuiltInSystemWhitelist.Load` takes concrete `PathExpander` (not IPathExpander). YAGNI for now (single impl); flagged in V1 and reconsider when 2nd host lands (Phase 14 webview). |

---

## Security & reliability spot-check (V2)

| Area | Status | Note |
|---|---|---|
| Path traversal | ✅ | L5 normalization + whitelist prefix-with-separator boundary |
| Path boundary check | ✅ | Whitelist `IsProtected` requires separator after prefix |
| Injection (JSON) | ✅ | `JsonOptions` allows comments for hand-edits; no other inputs |
| ID injection | ✅ | `EntryId.IsWellFormed` rejects malformed at every `Add`-time |
| TOCTOU | ✅ | Whitelist is pure string compare, no file-exists-then-act |
| Race conditions | ✅ | Sequential consumers, no shared mutable state |
| ReDoS | ✅ | Two regex patterns: `^[A-Za-z0-9_-]+...` and `ReplacementLineEndings` — both safe |
| Resource exhaustion | ⚠️ | `GetFolder` on huge dirs: linear in file count, no progress (ADR §d) |
| Cryptography | N/A | No crypto in this layer |
| Secrets | ✅ | No credentials, tokens, or PII |
| Dependency integrity | ✅ | No new external deps added in this branch |

---

## Removal / Iteration Plan

### Safe delete now
- *None.* Every file added has at least one test exercising it.

### Defer with plan

| Item | Plan |
|---|---|
| **2.1 normalize boundary** | Pick option (a) doc or (b) normalize-in-GetEntry when Step 3 lands. The branch as-is has the seeds (PathNormalizer, NormalizePath) — Step 3 just decides which path to commit on. |
| **2.2 PathNormalizer public utility** | Same as 2.1: extract when Step 5 needs the third normalize-call-site. |
| **3.1 Sanitize leading separator** | Doc when a Sanitize-only consumer appears. |
| **`IPathExpander`** for `BuiltInSystemWhitelist.Load` | When a 2nd host appears (Phase 14 webview). Until then, concrete `PathExpander` is fine. |
| **StringBuilder allocation in `EntryId.Sanitize`** | Profile-driven; revisit if IAnalysisStore.Add shows up in a hot loop with >100k entries. |
| **Mass-folder `robocopy` fallback** | Already deferred per ADR §d. Profile first, then add as `IBatchRemover` decorator. |
| **User-configurable whitelist** | ADR §Consequences: deferred. Future phase adds UI. |

---

## Inline comments (V2 only)

```
::code-comment{file="FluentCleaner.Core/Operations/FileSystem/IEntryStatistics.cs" line="20" severity="P2"}
GetEntry does NOT normalize the returned path. Cross-interface callers
(IAnalysisStore, IFolderWhitelist) need to normalize themselves via the
soon-extracted PathNormalizer. Today there is no PathNormalizer — the
normalization logic is private inside FileSystemBatchRemover.NormalizePath.
Pick a normalization boundary at Step 3 boundary-time.
::

::code-comment{file="FluentCleaner.Core/Operations/FileSystem/FileSystemBatchRemover.cs" line="118" severity="P3"}
Promote to public static class Operations.FileSystem.PathNormalizer
when Step 5 (or its first non-remover consumer) needs path normalization
for whitelist prefix comparison or journal append.
::

::code-comment{file="FluentCleaner.Core/Operations/Scanning/EntryId.cs" line="Sanitize" severity="P3"}
Sanitize preserves leading separators verbatim. Build() rejects the
result via its Empty-after-sanitize check, so leading-separator input
surfaces as a clear ArgumentException — not a silently-misformed ID.
Document this in the XML doc to make the contract obvious.
::
```

---

## Areas not covered by this review

| Area | Reason |
|---|---|
| Step 3 (IAnalysisStore) | Not yet implemented; will be reviewed when that commit lands |
| Step 4 (IDeleteJournal) | Not yet implemented; will be reviewed when that commit lands |
| Step 5 (IInstructionPlanner + IBatchExecutor) | Not yet implemented; **this is where 2.1 + 2.2 from V2 should be resolved** |
| Step 6 end-to-end pipeline | Depends on Steps 3-5 |
| WinForms-side wiring | Out of branch scope (feature/operations-layer is Core-only) |
| SQLite migration (Phase 12) | Deferred per ADR |
| Production-scale benchmark | Out of scope; profile-driven |

---

## Next Steps

I found **0 P0, 0 P1, 1 P2, 1 P3** in V2 (post-fix audit).

V2's findings are **forward-looking** — they sit at cross-interface boundaries that Step 3 and Step 5 will activate. They don't block merging into `migration/net9-winforms-base-classic`.

**How would you like to proceed?**

1. **Fix P2.1 + P2.2 now** — Promote `NormalizePath` to public `PathNormalizer`, normalize at `GetEntry`. Small commit (~10 lines + 3 tests). Settles the boundary before Step 3 starts.
2. **Fix only P3.1** — Add the 1-line XML doc on Sanitize. Trivial; doesn't address the bigger architectural question.
3. **No changes** — Branch is mergeable as-is. V2 items become Step 3 / Step 5 sub-tasks. Recommend ONLY if you want to start Step 3 NOW without the new path integration ceremony.
4. **Merge into main immediately** — Branch has 184 tests passing, ADR-grounded, code-review-audited twice. The forward-looking items belong on the next branch.

I'd recommend **option 1** — promote the normalize helper, settle the boundary, then merge. Step 3 inherits a clean public surface to depend on.

What's your call?
