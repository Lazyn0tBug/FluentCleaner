using System.Diagnostics;

namespace FluentCleaner.Operations.FileSystem;

// L-4.3: IBatchRemover backed by robocopy + Win32 FindFirstFileEx.
//
// Design (per user's 5 requirements):
//   1. Empty the contents, don't remove the folder. robocopy empty src dst
//      /MIR deletes the directory CONTENTS but leaves the dst shell in
//      place -- which matches the Phase 8 contract for system / app
//      directories where we have no authority to remove the folder
//      itself.
//   2. Per-entry. The interface's IReadOnlyList<EntryInfo> loop is one
//      robocopy invocation per entry. (No bulk robocopy -- that would
//      fail req #3 progress shape.)
//   3. Progress per entry. DeleteProgress ticks AFTER each entry's
//      robocopy exits (success or fatal), not before. Cancellation
//      breaks the loop with Cancelled=true.
//   4. Sizes via Win32Find. Win32Find.GetFileBytes for file entries,
//      Win32Find.SumDirectoryBytes for directories. Reparse points
//      are skipped during the recursive sum (matches robocopy /XJ).
//   5. Async. Each robocopy call is await process.WaitForExitAsync();
//      we never block the threadpool sync-over-async style the previous
//      IBatchRemover used for Directory.Delete.
//
// Safety flags (per user's pitfall analysis, locked version):
//   /MIR      mirror semantics, the whole point. Default /COPY:DAT
//             already excludes ACL (S) / Owner (O) / Audit (U) flags --
//             so the user's recommended `/COPY:N` is NOT a valid robocopy
//             flag (N isn't a defined copy-letter; using /COPY:N aborts
//             with "无效参数 #4: /COPY:N"). Default flags avoid the ACL
//             pitfall (#3) without an explicit /COPY.
//   /J        unbuffered I/O; faster for big folders, also lifts some
//             long-path limits
//   /XJ       skip reparse points on the SOURCE side; by itself this
//             is NOT enough -- robocopy /MIR still ENUMERATES the
//             destination tree through junctions when looking for
//             "extra" files to delete, and deletes their contents. We
//             ALSO pre-scan the target for reparse points and pass
//             each as /XD exclusion (see DeleteDirectoryAsync).
//   /XD       explicit directory excludes (built dynamically per
//             target, one entry per directory junction found via
//             Win32Find.EnumerateJunctions). File symlinks need no
//             exclusion -- robocopy only deletes the symlink itself,
//             not its target.
//   /NFL /NDL /NJH /NJS /NP /NS /NC  silent stdout (per user's safe-
//             complete recommendation). Trade-off: we lose per-file
//             failure attribution; whole-dir failures come from bit 3
//             of exit code. A future enhancement can swap this for
//             /V + stdout parsing to get per-file granularity.
//
// File entries go through Win32Find.DeleteFile (P/Invoke wrapper
// around DeleteFileW) -- same kernel syscall the BCL's File.Delete
// uses, but without the .NET exception wrapper in the common-case
// path. The per-entry try/catch below still captures the failure
// either way, so callers see the same DeleteSummary. Robocopy has
// no per-file "empty me" mode, so file deletes stay on the direct
// path; only directory emptying uses robocopy /MIR.
public sealed class RobocopyBatchRemover : IBatchRemover
{
    public async Task<DeleteSummary> DeleteAsync(
        IReadOnlyList<EntryInfo> entries,
        DeleteOptions options,
        IProgress<DeleteProgress>? progress,
        CancellationToken ct)
    {
        var failures = new List<DeleteFailure>();
        int total = entries.Count;
        int deletedCount = 0;
        long bytesFreed = 0;
        bool cancelled = false;

        for (int i = 0; i < entries.Count; i++)
        {
            // Fast-abort: pre-cancelled CT throws before any I/O.
            if (ct.IsCancellationRequested)
            {
                cancelled = true;
                break;
            }

            var entry = entries[i];
            var normalized = PathNormalizer.Normalize(entry.Path);

            // Silent skip for entries that didn't exist at Analysis time.
            // We never probe the disk to determine type, only to know if
            // it's gone: matches the long-standing IBatchRemover convention
            // contract verbatim.
            if (!entry.Exists)
            {
                progress?.Report(new DeleteProgress(i + 1, total, normalized, bytesFreed));
                continue;
            }

            long freedHere = 0;
            try
            {
                if (entry.IsFile)
                {
                    // File entries: Win32 FindFirstFileEx gives us the byte
                    // count; entry.Size (captured at Analysis) is the
                    // trusted cached value so we use that when present.
                    freedHere = entry.Size > 0
                        ? entry.Size
                        : Win32Find.GetFileBytes(normalized);

                    if (!options.DryRun)
                        Win32Find.DeleteFile(normalized);

                    bytesFreed += freedHere;
                }
                else if (entry.IsDirectory)
                {
                    // Pre-scan size BEFORE issuing robocopy. The recursive
                    // sum lets DeleteSummary.BytesFreed reflect what we
                    // expect to delete. If robocopy fails, we still have
                    // a number to log.
                    freedHere = Win32Find.SumDirectoryBytes(normalized, ct);

                    var rcResult = await DeleteDirectoryAsync(
                        normalized, options, ct).ConfigureAwait(false);

                    if (rcResult.IsFatal)
                    {
                        // Per-directory failure: bit 3 of exit code was
                        // set. We don't have per-file granularity in v1
                        // (silent flags), but the exit code itself is
                        // enough for diagnostics.
                        failures.Add(new DeleteFailure(
                            normalized,
                            $"robocopy exit={rcResult.ExitCode} (errors seen)",
                            new InvalidOperationException(
                                $"robocopy /MIR returned 0x{rcResult.ExitCode:X} -- " +
                                "bit 3 set implies one or more files were locked " +
                                "or permission-denied during the mirror.")));
                        // Don't tick BytesFreed for the failed entry --
                        // it didn't actually delete.
                    }
                    else
                    {
                        bytesFreed += freedHere;
                    }
                }
                deletedCount++;
            }
            catch (OperationCanceledException)
            {
                cancelled = true;
                break;
            }
            catch (Exception ex)
            {
                // One bad path never aborts the batch.
                failures.Add(new DeleteFailure(normalized, ex.GetType().Name, ex));
            }

            // Tick AFTER: covers success AND recorded failure.
            progress?.Report(new DeleteProgress(i + 1, total, normalized, bytesFreed));
        }

        return new DeleteSummary
        {
            DeletedCount = deletedCount,
            BytesFreed = bytesFreed,
            FailedCount = failures.Count,
            Cancelled = cancelled,
            Failures = failures,
            // SkippedProtected reserved for the executor (Step 5). Same
            // shape across all IBatchRemover implementations -- callers
            // don't care which impl produced the summary.
            SkippedProtected = Array.Empty<SkippedProtectedRecord>(),
        };
    }

    // --- Internal: one robocopy invocation for a directory ----------

    private static async Task<RobocopyResult> DeleteDirectoryAsync(
        string target, DeleteOptions options, CancellationToken ct)
    {
        if (options.DryRun)
        {
            // Hypothetical path: don't actually shell out to robocopy.
            // Reporting a "successful" empty robocopy result gives the
            // summary shape we want without mutating the disk.
            return RobocopyResult.FromExitCode(0);
        }

        // Per-call empty source directory. Cleaned up in finally.
        var emptySrc = Path.Combine(Path.GetTempPath(), "FCEmpty-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(emptySrc);
        try
        {
            var robocopyPath = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.System),
                "robocopy.exe");

            // Pre-scan for DIRECTORY junctions so we can exclude them
            // via /XD. This is the missing piece: robocopy /XJ alone
            // does NOT prevent /MIR from enumerating through destination
            // directory junctions during the delete phase. File
            // symlinks are safe with /XJ alone (robocopy only deletes
            // the symlink itself, not its target), so we filter to
            // directory junctions only -- a narrower, more honest API.
            var junctions = Win32Find.EnumerateJunctions(target, ct);
            var xdArgs = new System.Text.StringBuilder();
            foreach (var j in junctions)
            {
                // /XD accepts space-separated relative paths inside
                // quotes. Relative form -- robocopy resolves against
                // the destination dir.
                xdArgs.Append(" /XD \"").Append(j).Append('"');
            }

            var psi = new ProcessStartInfo
            {
                FileName = robocopyPath,
                Arguments = $"\"{emptySrc}\" \"{target}\" /MIR /J /XJ{xdArgs} /NFL /NDL /NJH /NJS /NP /NS /NC",
                UseShellExecute = false,
                CreateNoWindow  = true,
                RedirectStandardOutput = false,
                RedirectStandardError  = false,
            };

            using var proc = Process.Start(psi)
                ?? throw new InvalidOperationException("robocopy failed to start (Process.Start returned null)");
            await proc.WaitForExitAsync(ct).ConfigureAwait(false);
            return RobocopyResult.FromExitCode(proc.ExitCode);
        }
        finally
        {
            // Best-effort cleanup of the temp empty dir. May fail if
            // we've been cancelled mid-IO, but no harm done -- the temp
            // dir is in %TEMP% and gets swept on its own.
            try { Directory.Delete(emptySrc, recursive: false); } catch { /* ignore */ }
        }
    }
}
