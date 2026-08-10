using System.Runtime.InteropServices;

namespace FluentCleaner.Operations.FileSystem;

// IEmptyDirectoryPruner implementation using 100% P/Invoke
// (Win32 FindFirstFileExW for enumeration + DeleteFileW /
// RemoveDirectoryW for deletion). Sister implementation to
// EmptyDirectoryPruner (which uses BCL Directory.Enumerate* and
// File/Directory.Delete).
//
// Why a second implementation:
//   - Item 2 of the follow-up: complete the "pure native" story
//     so any future Win32-specific behaviour (transactional file
//     ops via TxF, SetFileShortName tricks, etc.) can land in
//     one place.
//   - Granular error reporting: instead of a generic IOException
//     or UnauthorizedAccessException, the caller gets a Win32
//     error code mapped to a short reason (e.g. "sharing violation",
//     "access denied", "directory not empty").
//   - Slight perf win in the common case: no managed exception
//     construction on success (BCL File.Delete throws inside its
//     own try/catch and re-wraps; P/Invoke just returns false).
//
// Why a separate class instead of replacing EmptyDirectoryPruner:
//   - EmptyDirectoryPruner stays as the BCL fallback for any
//     future host without P/Invoke (e.g. a Linux/Mac port for
//     tests, or the Android sandbox build).
//   - CleaningService's no-arg ctor wires the BCL one for
//     now; switching to this impl is a one-line change.
//
// The contract is IDENTICAL to EmptyDirectoryPruner -- same
// AD-XXX §c semantics (per-entry try/catch, never throw, CT
// honours, no IProgress, reparse-point skip + record). The only
// difference is which kernel-side API the loop calls.
public sealed class Win32DeletePruner : IEmptyDirectoryPruner
{
    public Task<PruneSummary> PruneAsync(string path, CancellationToken ct)
    {
        // Fast-abort: pre-cancelled CT throws before any I/O -- matches
        // IBatchRemover contract.
        ct.ThrowIfCancellationRequested();

        var normalized = PathNormalizer.Normalize(path);
        var failures = new List<PruneFailure>();
        int removedFiles = 0;
        int removedDirs = 0;
        bool cancelled = false;

        try
        {
            // Same validation as EmptyDirectoryPruner:
            //   - empty path -> recorded failure
            //   - not a directory (and not a file either) -> silent zero
            //   - is a file (not a dir) -> recorded failure
            if (string.IsNullOrEmpty(normalized))
            {
                failures.Add(new PruneFailure(normalized, "empty path"));
                return Task.FromResult(MakeSummary(normalized, 0, 0, false, failures));
            }
            if (!Directory.Exists(normalized))
            {
                if (File.Exists(normalized))
                    failures.Add(new PruneFailure(normalized, "path is a file, not a directory"));
                return Task.FromResult(MakeSummary(normalized, 0, 0, false, failures));
            }

            // Bottom-up walk via the same Win32 primitive Item 1's
            // lister uses. The recursive variant walks the full
            // subtree and skips reparse points internally; the
            // returned paths are already depth-first (parent after
            // children in the walk order, which the length-sort
            // below turns into "deepest first" for the delete loop).
            var allEntries = Win32Find.EnumerateEntriesRecursive(normalized, ct);

            // Diagnostic scan: flag each top-level DIRECTORY reparse
            // point (junction) so the operator sees what was preserved
            // and why. File symlinks remain silent -- the per-entry
            // delete loop below removes the link (DeleteFile on a
            // symlink drops the link, not the target) and a
            // "reparse point" line in the diagnostic would be noise.
            //
            // L-5 wrinkle: FoundEntry.IsDirectory excludes junctions
            // from the directory flag ("directory in the current
            // context"), so the old `top.IsReparsePoint && top.IsDirectory`
            // filter no longer discriminates the two cases. To recover
            // the original intent we ask Win32Find.GetAttributes for
            // the raw kernel DIRECTORY bit (one extra syscall per
            // top-level entry -- negligible; top-level count is small).
            foreach (var top in Win32Find.EnumerateEntries(
                normalized, "*", ct))
            {
                // Record each top-level DIRECTORY reparse point
                // (junction) the tool skipped. The IsReparsePointDirectory
                // flag distinguishes junctions from file symlinks
                // without a second syscall -- so this loop has no TOCTOU
                // window: everything we need came back from the same
                // FindFirstFile iteration that produced `top`.
                // File symlinks remain silent (their per-entry delete
                // loop handles them via DeleteFile, which removes the
                // link without touching the target).
                if (top.IsReparsePointDirectory)
                {
                    failures.Add(new PruneFailure(top.Path, "reparse point"));
                }
            }

            // Bottom-up: deepest paths first. The recursive walk
            // already gave us parent-after-children order; sorting
            // by descending length is a redundant safety net for
            // paths of identical depth (sibling subdirs of the
            // same parent) and gives a stable order for diagnostics.
            var ordered = allEntries
                .OrderByDescending(p => p.Length)
                .ThenBy(p => p, StringComparer.Ordinal)
                .ToList();

            foreach (var entry in ordered)
            {
                if (ct.IsCancellationRequested)
                {
                    cancelled = true;
                    break;
                }

                if (File.Exists(entry))
                {
                    if (Win32Find.DeleteFile(entry))
                    {
                        removedFiles++;
                    }
                    else
                    {
                        var err = Marshal.GetLastWin32Error();
                        failures.Add(new PruneFailure(
                            entry, Win32Find.FormatWin32Error(err)));
                    }
                }
                else if (Directory.Exists(entry))
                {
                    if (Win32Find.RemoveDirectory(entry))
                    {
                        removedDirs++;
                    }
                    else
                    {
                        var err = Marshal.GetLastWin32Error();
                        // ERROR_DIR_NOT_EMPTY is special: a sibling
                        // deletion earlier in the walk failed, so
                        // this dir still has children. Surface the
                        // reason so the operator can correlate.
                        failures.Add(new PruneFailure(
                            entry, Win32Find.FormatWin32Error(err)));
                    }
                }
                // else: race -- entry vanished between enumeration
                // and delete. Silent skip, not a failure.
            }

            // Per contract: `path` itself is preserved. See
            // EmptyDirectoryPruner for the full rationale.
        }
        catch (OperationCanceledException)
        {
            cancelled = true;
        }
        catch (Exception ex)
        {
            // Walk-level failure (e.g. AccessViolation on the root).
            failures.Add(new PruneFailure(normalized, ex.GetType().Name));
        }

        return Task.FromResult(
            MakeSummary(normalized, removedDirs, removedFiles, cancelled, failures));
    }

    private static PruneSummary MakeSummary(
        string normalized, int dirs, int files, bool cancelled,
        List<PruneFailure> failures) => new()
    {
        NormalizedPath = normalized,
        RemovedDirectories = dirs,
        RemovedFiles = files,
        Cancelled = cancelled,
        Failures = failures,
    };
}
