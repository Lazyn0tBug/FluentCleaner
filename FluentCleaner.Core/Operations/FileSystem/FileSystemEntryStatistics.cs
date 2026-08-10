namespace FluentCleaner.Operations.FileSystem;

// IEntryStatistics backed by System.IO. Two operations with two distinct
// cost profiles (see IEntryStatistics doc):
//   - GetEntry: one stat; cheap; populates the IsFile/IsDirectory
//               attribute the IAnalysisStore captures at Add time
//               (per ADR §a). No folder recursion; Size is 0 for dirs.
//   - GetFolder: recursive aggregation; linear in file count; honours
//                CT up-front + per file.
//
// All paths returned are passed through PathNormalizer.Normalize so
// consumers (IAnalysisStore, IFolderWhitelist, IDeleteJournal) all see
// the canonical form (Path.GetFullPath + lowercase on Windows).
public sealed class FileSystemEntryStatistics : IEntryStatistics
{
    public EntryInfo GetEntry(string path)
    {
        // Normalize FIRST so the canonical form is what's stored on
        // EntryInfo.Path. Consumers that check `.Path` against an
        // expected literal need to canonicalize their literal too.
        var normalized = PathNormalizer.Normalize(path ?? "");
        if (string.IsNullOrWhiteSpace(normalized))
            return EntryInfo.Missing("");

        if (File.Exists(normalized))
        {
            var fi = new FileInfo(normalized);
            return new EntryInfo(
                normalized,
                Exists: true,
                IsFile: true,
                IsDirectory: false,
                Size: fi.Length,
                LastModifiedUtc: fi.LastWriteTimeUtc);
        }

        if (Directory.Exists(normalized))
        {
            var di = new DirectoryInfo(normalized);
            // Note: Size intentionally 0 for directories here. Use
            // GetFolder for the recursive total — keeps the cheap path cheap.
            return new EntryInfo(
                normalized,
                Exists: true,
                IsFile: false,
                IsDirectory: true,
                Size: 0,
                LastModifiedUtc: di.LastWriteTimeUtc);
        }

        return EntryInfo.Missing(normalized);
    }

    public FolderStats GetFolder(string path, CancellationToken ct)
    {
        // Honour pre-cancelled token before doing any IO. Without this, a
        // folder with 0 files would silently return an empty FolderStats
        // instead of throwing — surprising for callers that rely on
        // cancellation as a fast-abort signal.
        ct.ThrowIfCancellationRequested();

        var normalized = PathNormalizer.Normalize(path ?? "");
        if (string.IsNullOrWhiteSpace(normalized) || !Directory.Exists(normalized))
            return FolderStats.Missing(normalized);

        var di = new DirectoryInfo(normalized);
        long totalBytes = 0;
        int fileCount = 0;

        // EnumerateFiles(AllDirectories) walks recursively. We honour
        // cancellation per file — best-effort granularity; the user may
        // still see up to one extra file deleted on a tight race.
        try
        {
            foreach (var f in di.EnumerateFiles("*", SearchOption.AllDirectories))
            {
                ct.ThrowIfCancellationRequested();
                try { totalBytes += f.Length; fileCount++; }
                catch (UnauthorizedAccessException) { /* skip permission-denied */ }
                catch (IOException)                 { /* skip in-use */ }
            }
        }
        catch (UnauthorizedAccessException) { /* skip subtree we can't enter */ }
        catch (IOException)                 { /* root IO error */ }
        catch (OperationCanceledException)   { throw; /* propagate */ }

        // SubdirectoryCount is direct children only — recursion is implied
        // by the file walk above.
        int subCount = 0;
        try { subCount = di.EnumerateDirectories().Count(); }
        catch (UnauthorizedAccessException) { }
        catch (IOException)                 { }

        return new FolderStats(normalized, Exists: true, TotalBytes: totalBytes, FileCount: fileCount, SubdirectoryCount: subCount);
    }
}
