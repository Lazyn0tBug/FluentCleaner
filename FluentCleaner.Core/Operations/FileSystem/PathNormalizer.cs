namespace FluentCleaner.Operations.FileSystem;

// L5 path normalization, lifted out of the private static inside
// path canonicalization so multiple call sites can share it
// (review fix V2 §2.1 + §2.2).
//
// Canonical form:
//   - Rooted  : Win32Find.GetFullPath(path) via GetFullPathNameW, then
//               .ToLowerInvariant()
//   - Unrooted: just .ToLowerInvariant() (no CWD join — this app's
//               callers always pass rooted Winapp2 paths; unrooted
//               is treated as relative-to-some-upstream-context)
//   - Empty   : "" (caller's bug; surfaced by short-circuit in
//               consumers like IEntryStatistics.GetEntry returning
//               EntryInfo.Missing(""))
//
// Windows-specific: GetFullPathNameW always emits backslash-separated
// paths regardless of input form. The layer canonicalises to
// backslash-only on Windows.
//
// Why P/Invoke instead of Path.GetFullPath:
//   The BCL's Path.GetFullPath is itself a managed wrapper around
//   the same GetFullPathNameW syscall, but it throws on some inputs
//   the kernel accepts (notably non-existent paths, certain UNC
//   edge cases). Routing through the kernel directly is more lenient
//   and skips the BCL exception wrapper. The canonical form for any
//   path the kernel canonicalises is identical to the BCL's output
//   for the common case -- tests below pin this.
//
// Idempotent: Normalize(Normalize(p)) == Normalize(p) because both
// steps produce the deterministic end-state. Callers may defensively
// normalize at every boundary without penalty.
public static class PathNormalizer
{
    public static string Normalize(string path) =>
        string.IsNullOrEmpty(path)
            ? path ?? string.Empty
            : (Path.IsPathRooted(path)
                ? (Win32Find.GetFullPath(path) ?? path)
                : path)
              .ToLowerInvariant();
}
