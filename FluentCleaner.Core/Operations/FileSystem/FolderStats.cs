namespace FluentCleaner.Operations.FileSystem;

// Recursive folder aggregation. `FileCount` is recursive;
// `SubdirectoryCount` is direct children only (avoids accidentally
// double-counting via nested subtrees).
public sealed record FolderStats(
    string Path,
    bool Exists,
    long TotalBytes,
    int FileCount,
    int SubdirectoryCount)
{
    public static FolderStats Missing(string path) =>
        new(path, Exists: false, TotalBytes: 0, FileCount: 0, SubdirectoryCount: 0);
}
