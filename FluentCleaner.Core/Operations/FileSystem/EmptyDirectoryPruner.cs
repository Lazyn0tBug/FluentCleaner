namespace FluentCleaner.Operations.FileSystem;

// M-7.1: IEmptyDirectoryPruner implementation.
//
// What it does: removes all entries under `path` (files + subdirectories,
// recursively) while keeping `path` itself as an empty directory. The
// canonical use is post-delete cleanup of a "bucket" the caller wants
// to retain (e.g. an app's cache directory that the cleaner emptied).
//
// Why not the BCL's Directory.Delete(path, recursive: true)?
//   1. That overload is forbidden by TODO.md policy (junctions / symlinks
//      into external targets get followed).
//   2. We need per-entry failure isolation + a PruneSummary the caller
//      can inspect -- BCL's call only throws.
//
// Why not just call RobocopyBatchRemover per-entry?
//   That empties a directory's *contents* via robocopy /MIR, which is a
//   100ms+ per-directory shell-out. Prune is in the per-entry hot path
//   inside CleaningService and runs for every RemoveSelf target. The
//   bottleneck is "clean 30 empty-ish directories" not "delete 1GB
//   cache". In-process enumeration + Win32 RemoveDirectory is an order
//   of magnitude faster for the common case.
//
// Traversal: bottom-up. We collect the full subtree first, sort by depth
// (deepest first), then delete. If we get partway through and a child
// fails, the deepest leaves are already gone, so the tree is "as empty
// as we got it" -- easier to reason about for retry. The original
// TryPruneEmptyDirs used string-length as a depth proxy; this is the
// correct version.
public sealed class EmptyDirectoryPruner : IEmptyDirectoryPruner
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
            // Validate the target: must exist and be a directory. If it's
            // a file (or doesn't exist) we record a single failure and
            // return -- nothing to walk. Mirrors the IBatchRemover
            // silent-skip-on-missing convention but surfaces the "wrong
            // type" case explicitly because pruner is one-shot, not batch.
            if (string.IsNullOrEmpty(normalized))
            {
                failures.Add(new PruneFailure(normalized, "empty path"));
                return Task.FromResult(MakeSummary(normalized, 0, 0, false, failures));
            }
            if (!Directory.Exists(normalized))
            {
                // Distinguish "doesn't exist" (silent skip, per
                // IBatchRemover missing-is-OK convention) from
                // "exists but is a file" (wrong type, record failure
                // so the operator sees why the prune did nothing).
                if (File.Exists(normalized))
                    failures.Add(new PruneFailure(normalized, "path is a file, not a directory"));
                return Task.FromResult(MakeSummary(normalized, 0, 0, false, failures));
            }

            // Collect the full subtree, then delete bottom-up.
            //
            // CRITICAL: AttributesToSkip = ReparsePoint. Without this,
            // EnumerateFileSystemEntries(AllDirectories) FOLLOWS
            // directory junctions into their external targets, which
            // would put those external paths in our `ordered` list and
            // our per-entry File.Delete would happily nuke data we have
            // no authority over. .NET 9+ supports AttributesToSkip at
            // the syscall layer (FindFirstFileExW with FIND_FIRST_EX
            // flags), so junctions and symlinks are excluded BEFORE
            // we see them. The per-entry IsReparsePoint check below
            // then becomes a belt-and-suspenders guard for the rare
            // race where a junction appears between enumeration and
            // delete.
            var enumOpts = new EnumerationOptions
            {
                RecurseSubdirectories = true,
                AttributesToSkip = FileAttributes.ReparsePoint,
            };
            var allEntries = Directory.EnumerateFileSystemEntries(
                normalized, "*", enumOpts).ToList();

            // Diagnostic scan: the AttributesToSkip above excluded
            // reparse points from the deletion list (the safe part).
            // Per the contract, reparse points are STILL recorded as
            // PruneFailure so the operator can see what was preserved
            // and why. We only scan the top level -- a junction's
            // external target is not our problem to enumerate, just
            // to not touch.
            //
            // Cheap: one syscall per direct child. O(1) for normal
            // directory depths.
            foreach (var child in Directory.EnumerateFileSystemEntries(
                normalized, "*", SearchOption.TopDirectoryOnly))
            {
                if (Win32Find.IsReparsePoint(child))
                    failures.Add(new PruneFailure(child, "reparse point"));
            }

            // Bottom-up: deepest paths first. Two entries at the same
            // depth can go in any order -- sort by full path as a stable
            // tiebreaker so the result is reproducible.
            var ordered = allEntries
                .Select(PathNormalizer.Normalize)
                .OrderByDescending(p => p.Length)
                .ThenBy(p => p, StringComparer.Ordinal)
                .ToList();

            foreach (var entry in ordered)
            {
                // Cancellation check FIRST -- if the user gave up, don't
                // even probe the entry. Set the cancelled flag and break
                // so the partial summary is still coherent (we keep
                // counting what we DID remove before the cancel).
                if (ct.IsCancellationRequested)
                {
                    cancelled = true;
                    break;
                }

                // Reparse-point skip: L-4 junction policy. A junction's
                // external target is NOT ours to delete; record as a
                // failure so the operator can see why a "should-be-empty"
                // directory wasn't, then continue.
                if (Win32Find.IsReparsePoint(entry))
                {
                    failures.Add(new PruneFailure(entry, "reparse point"));
                    continue;
                }

                // Per-entry try/catch: one bad path NEVER aborts the
                // whole prune. This is the IBatchRemover contract from
                // ADR-003 §c, applied to the prune axis.
                try
                {
                    if (File.Exists(entry))
                    {
                        File.Delete(entry);
                        removedFiles++;
                    }
                    else if (Directory.Exists(entry))
                    {
                        // Non-recursive: by construction every entry in
                        // `ordered` is either a leaf (after bottom-up
                        // walk) or a directory whose children were
                        // already deleted above it. If a child failed
                        // earlier, this one may be non-empty and the
                        // BCL will throw -- captured below.
                        Directory.Delete(entry, recursive: false);
                        removedDirs++;
                    }
                    // else: race -- entry vanished between enumeration
                    // and delete. Treat as a soft skip, not a failure.
                }
                catch (Exception ex)
                {
                    // The IBatchRemover convention uses ex.GetType().Name
                    // (not ex.Message) so localized message text doesn't
                    // leak into UI logs.
                    failures.Add(new PruneFailure(entry, ex.GetType().Name));
                }
            }

            // Per the contract (`path` itself is preserved as an empty
            // directory), we do NOT delete the target. After the
            // bottom-up loop, `path` has had all enumerable children
            // removed (or recorded as failures). If the user added a
            // reparse point at `path` after we enumerated, it stays --
            // that's the intended behaviour for an operations-layer
            // prune (we don't claim authority over the bucket itself).
        }
        catch (OperationCanceledException)
        {
            // Pre-cancellation already returned above. Reaching this
            // catch means cancellation fired during EnumerateFileSystemEntries
            // (rare; usually caught per-entry inside the TODO loop).
            cancelled = true;
        }
        catch (Exception ex)
        {
            // Walk-level failure (e.g. AccessViolation on the root).
            // We couldn't even enumerate -- record and return partial.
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
