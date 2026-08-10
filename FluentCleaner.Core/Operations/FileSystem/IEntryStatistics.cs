namespace FluentCleaner.Operations.FileSystem;

// Per-entry + per-folder metadata. Step 3 (IAnalysisStore) calls
// GetEntry at write time to capture IsFile/IsDirectory/Size as Entry
// attributes — once captured, the IBatchRemover never re-probes disk
// just to know whether a path is a file (ADR-003 §a).
//
// CONTRACT:
//   - GetEntry is CHEAP (one FileInfo or DirectoryInfo lookup). It does
//     NOT recurse into folders. For directories, the returned Size is
//     always 0 — see EntryInfo.Size docs.
//   - GetFolder is the recursive variant. It IS expensive on large
//     directories; honour the CancellationToken. Does not report
//     progress (no IProgress overload in v1; deferred per ADR-003 §d).
public interface IEntryStatistics
{
    // Returns EntryInfo for `path`. The Size field is 0 when the path is
    // a directory (regardless of recursive contents) or when the path
    // does not exist. Callers that need the recursive byte total MUST
    // call GetFolder instead — see the contract on EntryInfo.Size.
    EntryInfo GetEntry(string path);

    // Recursive aggregation. Cancellation requested between items aborts
    // and returns partial counts (Documented: don't trust `TotalBytes`
    // when ct throws, but the FileCount is still useful for UI).
    // No progress reporting in v1 — wrap with Task.Run if you need a
    // long-running aggregate with progress.
    FolderStats GetFolder(string path, CancellationToken ct);
}
