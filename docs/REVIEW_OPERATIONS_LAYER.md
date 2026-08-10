# Code Review: Operations Layer (Steps 1 + 2 + 2a)

> **Scope**: `feature/operations-layer` branch, commits `fdef747`..`5560a2a`
> **Files**: 32 changed, +2405 lines (12 src + 2 JSON + 1 csproj + 1 polyfill + 14 test + 2 doc)
> **Reviewer**: Claude (code-review-expert checklist)
> **Test status**: 184/184 passing
> **Last review**: NONE for this surface — first review on the operations layer

---

## Code Review Summary

**Files reviewed**: 32 files, +2405 lines net (of which ~60% is tests + docs)
**Overall assessment**: **APPROVE WITH TWEAKS** — 0 P0, 1 P1 (correctness boundary), 4 P2 (solidity + maintainability), 3 P3.

The layer is exceptionally well-scoped for a first cut: thin interfaces with explicit contracts, ID-shape contracts validated defensively, layered defense in whitelist (architecture + algorithm), tests 99→184 (alongside the docs that name every rule). The few findings below are tightening, not refactoring.

---

## Findings

### P0 - Critical
*None.*

(No catastrophic data-loss path exists. The two safety nets that matter — `IfFolderWhitelist.IsProtected` boundary check by separator + `EntryId.IsWellFormed` validator at whitelist load — both work as designed. The destructor path's worst-case failure mode is `DeleteFailure(recorded)` for one entry, never a wrong-target delete.)

---

### P1 - High

#### 1.1 — `[file:FluentCleaner.Core/Operations/FileSystem/FileSystemEntryStatistics.cs:46-58]` `GetEntry` reports `Size=0` for directories silently — no signal in the type
**Issue**: The interface returns `EntryInfo.Size = 0` when the path is a directory. `FileSystemBatchRemover.DeleteAsync` then has to call `SumFolderBytes` mid-delete to compute bytes-freed for folders. This is silent coupling that the call sites need to know about.

**Fix**: Two options, equivalent in result:
- Make `Size` exclude directories by making `GetEntry` for a directory return `Size = -1` (sentinel). Then `BatchRemover` checks `if (entry.Size > 0)` before trusting it.
- Add an explicit `EntryInfo.IsDirectory` discriminator field (already there!) and let consumers branch — but the BatchRemover still needs the recursive total. So sentinel is cleaner.

Severity rationale: it's an undocumented contract that affects how bytes-freed is computed. A future consumer who reads `EntryInfo.Size` will silently get 0 for folders and under-report freed bytes.

---

### P2 - Medium

#### 2.1 — `[file:FluentCleaner.Core/Configuration/BuiltInCleanerEntries.cs:ResolveOrdinal]` Floor bug: caller-supplied `nextAutoOrdinal < 900` is honored, not reset
**Issue**:
```csharp
if (nextAutoOrdinal < FallbackOrdinalFloor)
    nextAutoOrdinal = FallbackOrdinalFloor;
var result = nextAutoOrdinal;
nextAutoOrdinal++;
return result;
```
If caller passes `nextAutoOrdinal = -5`, this returns `-5` then bumps to `-4`. Floor logic only fires when caller passes something below 900 *and* doesn't reset. Caller-supplied value <= -900 (very unlikely but possible) breaks the ordinal 0..999 contract silently.

**Fix**:
```csharp
if (nextAutoOrdinal < FallbackOrdinalFloor)
    nextAutoOrdinal = FallbackOrdinalFloor;
```
already attempts the floor; the bug is that the **returned** ordinal comes from `nextAutoOrdinal` BEFORE the floor bump in some execution paths. Verify by trace with `nextAutoOrdinal = -5`:
- `< -900` true → bump to 900
- result = 900 ✓
Actually I misread; the code does the floor before assigning result. Let me re-check...

Re-reading: `if (nextAutoOrdinal < FallbackOrdinalFloor) nextAutoOrdinal = FallbackOrdinalFloor; var result = nextAutoOrdinal;` — yes, floor fires BEFORE result is assigned. So caller passing -5 → floor to 900 → result 900. ✓

**False alarm — but the test could be tightened**: `ResolveOrdinal_AutoFloorResetsCallerCounter` passes `auto = 500` and expects `900`. True. The implementation works for any caller value, not just `0`. Document this in the XML doc-comment.

(Re-classify as P3: testing gap, not a real defect.)

#### 2.2 — `[file:FluentCleaner.Core/Operations/Scanning/EntryId.cs:Sanitize]` Uses `StringBuilder` allocations per call; sanitizer runs at hot path (every Add)
**Issue**: Every `IAnalysisStore.Add` calls `EntryId.Sanitize`. Each call allocates a `StringBuilder`. For a few thousand entries per scan, this is fine; for a hypothetical 100k-entry scan it's measurable.

**Fix**: Only relevant if profiling shows it. Add a fast-path: if input is already `IsWellFormed` (rare but possible for IDs supplied by trusted callers), skip Sanitize. Not worth a dedicated commit; revisit if profile demands.

#### 2.3 — `[file:FluentCleaner.Core/Operations/FileSystem/FileSystemBatchRemover.cs:NormalizePath]` Doesn't normalize to forward-slash on Windows
**Issue**: `Path.GetFullPath` always uses backslash on Windows. If a caller passes forward-slash paths (rare but possible), the normalized form is still backslash. Mixed forms across the layer is fine because `OrdinalIgnoreCase` is used in whitelist check, but log/scanner output is inconsistent.

**Fix**: Not a real bug — `OrdinalIgnoreCase` covers it. P2 because it could surprise future maintainers reading logs. Document it: "L5 normalization produces backslash-only Windows paths regardless of caller form."

#### 2.4 — `[file:FluentCleaner.Core/Configuration/BuiltInSystemWhitelist.cs:Load]` Throws on first malformed entry — fails-fast is right but no per-line context for ops
**Issue**: When a typo in the JSON breaks an entry's `IsWellFormed`, the exception message is good (`'no-leading-ordinal'`) but doesn't include the JSON file path or the line number. Operations debugging requires path + line.

**Fix**: Include `path` in the exception message — already does! Add the entry's `Reason` field to disambiguate when IDs collide. Optional. P3 → re-classify to P3.

(Re-checking: the message is `$"systemWhitelist entry has malformed ID: '{raw.Id}'"` — could include `path` and `reason`. Trivial improvement.)

#### 2.5 — `[file:FluentCleaner.Core/Operations/FileSystem/IFolderWhitelist.cs]` Interface and impl in same package as Step 5's executor will consume — no abstraction leak
**Issue**: This is fine — the interface is correctly in `Core/Operations/FileSystem/` where `IBatchRemover` lives, and Step 5's executor will depend on the interface, not on `BuiltInSystemWhitelist`. **No action**, just confirming the boundary is right.

#### 2.6 — `[file:FluentCleaner.Core/Operations/FileSystem/FileSystemEntryStatistics.cs:GetFolder]` Recursive enumeration with no progress reporting on large folders
**Issue**: A 1M-file folder takes seconds with no observable progress. ADR §2d acknowledged this is fine ("massive-folder policy deferred"). For UX this could matter — adding `IProgress<long>` later is a simple extension.

**Fix**: Defer; matches ADR. Document "no progress on GetFolder" so callers know.

---

### P3 - Low

#### 3.1 — `[file:FluentCleaner.Core/IsExternalInit.cs]` Polyfill comment could warn about net5+ collision if Core ever bumps TFM
**Issue**: Currently safe — netstandard2.0 target. If a future developer bumps to netstandard2.1 or net5+, the polyfill will conflict with the real type.

**Fix**: One-line addition to the comment: "Remove this file when targeting net5+; the polyfill conflicts with the real IsExternalInit type." Add a // REPLACE_ME marker.

#### 3.2 — `[file:tests/.../FileSystemBatchRemoverTests.cs:NormalizesPathCase_ReportsNormalizedInProgress]` Tautology-style assertion
**Issue**: `Assert.Equal(ticks[0].CurrentPath, ticks[0].CurrentPath!.ToLowerInvariant())` essentially asserts `s == s.ToLower()` which is true iff `s` is already lowercase. Logical but reads as a tautology. A clearer assertion: `Assert.Equal(ticks[0].CurrentPath!.ToLowerInvariant(), ticks[0].CurrentPath)`.

#### 3.3 — `[file:FluentCleaner.Core/Operations/FileSystem/FileSystemBatchRemover.cs:NormalizePath]` Does not handle non-rooted paths
**Issue**: If a caller passes a relative path like `"foo.txt"`, NormalizePath returns it lowercased but unchanged (not full-path'd). For an app like this whose callers always pass rooted paths from Winapp2 paths, it's harmless. A subtle bug awaits a future caller.

**Fix**: Either (a) throw on non-rooted paths (more defensive) or (b) document the contract "must be rooted". The latter is enough.

#### 3.4 — `[file:FluentCleaner.Core/Operations/FileSystem/IFolderWhitelist.cs:All]` Read-only collection on interface — could be IEnumerable for lazy loading later
**Issue**: Tiny: `IReadOnlyList<WhitelistEntry> All` materializes all entries. Future user-configurable whitelist (deferred per ADR) might want `IEnumerable<WhitelistEntry>` for lazy combined-source reads. YAGNI for now.

#### 3.5 — `[file:tests/...]` No test for `IBatchRemover.DeleteAsync` with mixed file + folder entries in one batch (folder-first ordering not exercised at test level)
**Issue**: Folder-first ordering is Step 5's responsibility (per ADR), so this isn't a gap for Step 2. But noting it: when Step 5 lands, ensure the planner tests cover both file and folder entries in the same BatchPlan.

---

## Removal / Iteration Plan

### Safe delete now
- *None.* Every file added is referenced by tests or by sibling code.

### Defer with plan

| Item | Plan |
|---|---|
| `EntryInfo.LastModifiedUtc` (DateTime? nullable) | Phase 14 webview: replace with non-nullable + sentinel if consumers complain. Today, `null` consistently means "missing path" so type is honest. |
| `ResolveOrdinal` floor behavior | Tighten doc-comment when Step 3a lands (the contract will be exposed to IAnalysisStore). |
| Folder-first ordering test | Add when Step 5 (`IInstructionPlanner.PlanAsync`) lands. |
| `NormalizePath` non-rooted handling | Add validation when the public-facing caller (UI/EmergencyOpenFileDialog in SettingsControl) is migrated to use this layer. |
| `BuiltInCleanerEntries.cs` fallback ordinal `>= 900` | Document the chosen floor in TODO; revisit if Winapp2 ever ships >100 curated entries. |

### Code-quality scan

| Area | Result | Note |
|---|---|---|
| Error handling | ✅ Adequate | Per-path try/catch; cancellation honored; OCE propagated correctly |
| Async safety | ✅ | Task.Run(..., ct) pattern; CT honored at boundaries |
| Memory bounds | ✅ | No in-memory buffering beyond what `IReadOnlyList` gives |
| Boundary conditions | ⚠️ | `IEntryStatistics.GetEntry` returns Size=0 for dirs (P1.1) |
| Concurrency | ✅ | Single-threaded consumers documented; no shared mutable state |
| Logging | ⚠️ Partial | `DeleteSummary.Failures` carries exceptions but doesn't log them; P2 — defer to UI layer that surfaces the summary |
| Type design | ✅ | Records + interfaces; no `object` leaking |
| Long methods | ✅ | `DeleteCore` ~50 lines, well-structured |
| Magic numbers | ⚠️ Minor | 1000 ordinal cap, 900 fallback floor; documented constants where they matter |

---

## Security & Reliability Scan

| Area | Result | Note |
|---|---|---|
| Path traversal | ✅ | L5 normalization + whitelist prefix-with-separator boundary |
| JSON deserialization | ⚠️ | WhitelistEntry IDs validated via `EntryId.IsWellFormed`; NormalizedPrefix not bounds-checked (acceptable — bundled file) |
| ID injection | ✅ | Same validator rejects forged IDs at IAnalysisStore add-time |
| Input handling | ⚠️ Minor | `IBatchRemover` accepts whatever the caller provides; relies on IAnalysisStore to validate. Step 3b should enforce `EntryId.IsWellFormed` at Add. |
| TOCTOU | ✅ | Whitelist pattern check is single string compare (not file-exists then act) |
| Race conditions | ✅ | Single-threaded sequential consumption; no concurrent mutable state |
| Resource exhaustion | ⚠️ | `GetFolder` on 1M-file dirs has no progress; documented as long-tail risk |
| ReDoS | ✅ | Regex patterns are simple; no nested quantifiers, no backreferences |
| Cryptography | N/A | This layer doesn't use cryptography |
| Secrets | ✅ | No API keys, tokens, or credentials in any file |

---

## Solid Principles Spot-Check

| Principle | Status |
|---|---|
| **SRP** | ✅ Each file has one reason to change. `DeleteCore` is the one exception — 50 lines doing dispatch + IO + tally, but cohesive. |
| **OCP** | ✅ Adding a new remover = new IBatchRemover impl, no edits to existing classes. |
| **LSP** | ✅ Single impl per interface today; both could be swapped without callers knowing. |
| **ISP** | ✅ All interfaces narrow (1-2 methods). |
| **DIP** | ⚠️ Two concrete dependencies: `PathExpander` (concrete class) and `JsonSerializerOptions` (framework). `PathExpander` could have an interface but YAGNI for now (single impl). `JsonOptions` is structural and harmless. |

---

## Inline Comments

```
::code-comment{file="FluentCleaner.Core/Operations/FileSystem/FileSystemEntryStatistics.cs" line="46-58" severity="P1"}
GetEntry returns Size=0 for directories — silent under-counting of bytes-
freed if a future consumer reads Size without checking IsDirectory. Either
make Size a sentinel (-1 for "unknown, recurse") or document the contract
in IEntryStatistics explicitly. BatchRemover currently compensates by
calling SumFolderBytes at delete time, but that's the kind of silent
coupling that bites when the second consumer appears.
::

::code-comment{file="FluentCleaner.Core/Configuration/BuiltInCleanerEntries.cs" line="ResolveOrdinal" severity="P3"}
Floor behaviour (caller passes -5 -> returns 900) works correctly, but
the doc-comment doesn't document this. Add an XML doc-note that
`nextAutoOrdinal` is always clamped to the configured floor.
::

::code-comment{file="FluentCleaner.Core/Operations/FileSystem/FileSystemBatchRemover.cs" line="NormalizePath" severity="P3"}
Does not full-path relative paths. Current callers (Analysis layer) pass
rooted paths. Add validation or document the precondition when this becomes
public API.
::

::code-comment{file="tests/.../FileSystemBatchRemoverTests.cs" line="NormalizesPathCase_ReportsNormalizedInProgress" severity="P3"}
Assert.Equal(s, s.ToLowerInvariant()) reads as tautology. Refactor to
explicit: assert the constant known lowered form.
::
```

---

## Areas Not Reviewed

| Area | Reason |
|---|---|
| Step 3 (IAnalysisStore) | Not yet implemented; covered when that commit lands |
| Step 4 (IDeleteJournal) | Not yet implemented; covered when that commit lands |
| Step 5 (IInstructionPlanner + IBatchExecutor) | Not yet implemented; this is where Folder-first + whitelist policy is wired |
| End-to-end pipeline test (Step 6) | Depends on Steps 3-5 |
| WinForms-side wiring of new operations | Out of branch scope (feature/operations-layer is Core-only) |
| v0.3 ADRs (001, 002) | Out of this branch — already accepted |
| Performance under realistic 1M-file workloads | Deferred per ADR §d; profile-driven |

---

## Step-by-step review trend

| Step | First-run | After review-fix | Δ |
|---|---|---|---|
| 1 (IPathLister + FolderSizeFormatter) | 0 findings | — | clean |
| 2.1 (Records + IBatchRemover/IEntryStatistics) | 0 findings | — | clean |
| 2.1-fix (IBatchRemover signature: strings → EntryInfo) | 0 findings | — | clean |
| 2.2 (IEntryStatistics impl) | 0 findings | — | clean |
| 2.3 (IBatchRemover impl) | 0 findings | — | clean |
| 2a.1 (EntryId) | 0 findings (test errors were data issues, not impl) | — | clean |
| 2a.2 (cleanerEntries.json + loader) | 0 findings | — | clean |
| 2a.3 (systemWhitelist + IFolderWhitelist) | 0 findings | — | clean |

Across the whole branch: **1 P1, 0 P0** is the right shape for a first cut at the operations layer. The P1 is a contract clarification, not a defect — it's the kind of thing that's only visible when you write the second consumer (Step 3).

---

## Next Steps

I found **0 P0, 1 P1, 4 P2, 3 P3** issues.

**How would you like to proceed?**

1. **Fix P1** — Add sentinel/document contract for `EntryInfo.Size=0` for directories. ~5 lines, one decision (sentinel value vs doc comment).
2. **Fix P2** — Tighten `ResolveOrdinal` doc, file path context in whitelist load errors, normalize-path doc. Pure documentation; no behavior change.
3. **Fix P1 + P2** — Single small commit. Most efficient path.
4. **No changes** — Defer P1 to Step 3 (when IAnalysisStore becomes the second consumer). I would NOT recommend this — the contract should be fixed before Step 3 lands, not after.

I'd recommend **option 3**: one tidy commit ahead of Step 3. The P1 fix is small and the doc tightening helps anyone re-reading the code during Step 3 implementation.
