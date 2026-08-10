namespace FluentCleaner.Operations.FileSystem;

// One file or directory metadata snapshot. Immutable record so it's
// safe to share between the IEntryStatistics caller and the consumer
// (e.g., IAnalysisStore stores these as Entry attributes).
//
// CONTRACT on `Size`:
//   - File path (Exists=true, IsFile=true):  bytes of the file
//   - Directory path (Exists=true, IsDirectory=true): 0  (intentional;
//     not "free space" — it's "not measured here")
//   - Missing path (Exists=false): 0
//
// Consumers that need the recursive byte total for a folder MUST call
// IEntryStatistics.GetFolder instead of trusting Size. IBatchRemover
// does this internally before issuing Directory.Delete. The convention
// is documented on IEntryStatistics.GetEntry as well.
public sealed record EntryInfo(
    string Path,
    bool Exists,
    bool IsFile,
    bool IsDirectory,
    long Size,
    DateTime? LastModifiedUtc)
{
    // Used by Step 3's IAnalysisStore at Add time to capture IsFile
    // once per Entry, then never re-probed. Per ADR-003 §a.
    public static EntryInfo Missing(string path) =>
        new(path, Exists: false, IsFile: false, IsDirectory: false, Size: 0, LastModifiedUtc: null);
}
