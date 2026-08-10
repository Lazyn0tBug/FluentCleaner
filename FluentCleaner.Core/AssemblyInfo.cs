using System.Runtime.CompilerServices;

// Test project sees internal types of Core. Today's only "internal"
// type is FakeAnalysisStore (test fixture living in Core because
// cross-project fixtures need a stable production path; the modifier
// protects production code from accidentally consuming it).
[assembly: InternalsVisibleTo("FluentCleaner.WinForms.Tests")]
[assembly: InternalsVisibleTo("FluentCleaner.Core.Tests")]
// L-5: bench project reaches into Win32Find.EnumerateEntriesZeroAlloc
// (internal) for the perf comparison.
[assembly: InternalsVisibleTo("FluentCleaner.Benchmarks")]

// L-5: required for the [LibraryImport] source generator to handle
// 'fixed byte[]' struct members (the WIN32_FIND_DATAW_RAW name buffer
// in Win32Find.ZeroAlloc.cs) without falling back to the legacy
// runtime marshaller. Net effect: faster P/Invoke stubs and zero
// runtime cache lookups on hot find-file loops.
// Step 1 (DRM probe): temporarily enabled to map every SYSLIB error
// DRM triggers across this assembly. Once the catalog is captured,
// this attribute is reverted to OFF and the migration plan is built
// from the actual failure list (rather than a hypothetical one).
// D-5 final: SetLastError=true dropped from every [LibraryImport]
// to make [assembly: DisableRuntimeMarshalling] compatible. We accept
// the loss of last-error info from those calls -- under DRM the slot
// would stay empty regardless, and the WIN32DELETEPRUNER diagnostic
// gracefully degrades to "Win32 0" for failed deletes/removes.
//
// D-7 (next branch) will reintroduce structured error info via custom
// source-gen marshallers or a different SetLastError interaction
// pattern that is DRM-compatible.
//
// This attribute is ENABLED for real: the full source-gen fast path
// is active. Per-call savings: no managed-side runtime marshal-cache
// lookup, no Span<char> conversion, no struct copy (passed by ref).
//
// Bench expectation (per follow-up plan):
//   - GC savings: same or better than LowAlloc (no [DllImport] runtime
//     allocations at all on the Find path)
//   - Time savings: small but measurable; kernel call still dominates
[assembly: DisableRuntimeMarshalling]  // D-5: live, SetLastError-less
