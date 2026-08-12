using FluentCleaner.Operations.FileSystem;

namespace FluentCleaner.Wpf.Tests.TestDoubles;

// Fake IEntryStatistics — returns a configurable EntryInfo for each path
// query. Tests pre-populate Size via Setup(path, size).
//
// GetFolder aggregates the Setup-ed files that are direct children
// of the queried path: sum of Size + file count. Matches the
// production's semantics (one syscalls-style "recursive" lookup, not
// actually recursive — the test only registers files in the Setup
// dict).
public sealed class FakeEntryStatistics : IEntryStatistics
{
    private readonly Dictionary<string, EntryInfo> _byPath = new(StringComparer.OrdinalIgnoreCase);

    public Dictionary<string, int> SetupCalls { get; } = new(StringComparer.OrdinalIgnoreCase);

    public void Setup(string path, long size, bool isFile = true)
    {
        _byPath[path] = new EntryInfo(path, Exists: true, IsFile: isFile,
            IsDirectory: !isFile, Size: size, LastModifiedUtc: null);
    }

    public EntryInfo GetEntry(string path)
    {
        SetupCalls[path] = SetupCalls.GetValueOrDefault(path) + 1;
        return _byPath.TryGetValue(path, out var info)
            ? info
            : EntryInfo.Missing(path);
    }

    // GetFolder aggregates the Setup-ed files that are direct
    // children of `path`. Tests set up paths like C:\App\a.tmp and
    // query C:\App; this returns FileCount=2, TotalBytes=30 (a.tmp+b.tmp
    // sizes). Root-relative paths and recursive descent are out of
    // scope for the fake — tests register exact paths.
    public Task<FolderStats> GetFolderAsync(string path, CancellationToken ct) =>
        Task.FromResult(GetFolder(path, ct));

    public FolderStats GetFolder(string path, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        // PathNormalizer — match the production's prefix-match.
        var normalized = (path ?? "").TrimEnd('\\');
        if (string.IsNullOrEmpty(normalized))
            return FolderStats.Missing("");

        long totalBytes = 0;
        int fileCount = 0;
        foreach (var (k, info) in _byPath)
        {
            // Direct children of `path` (i.e. the file is exactly at
            // the queried path, not nested deeper). Simplest matching
            // strategy for the current test set.
            if (!info.IsFile) continue;
            if (k.StartsWith(normalized + "\\", StringComparison.OrdinalIgnoreCase) ||
                k.Equals(normalized, StringComparison.OrdinalIgnoreCase))
            {
                totalBytes += info.Size;
                fileCount++;
            }
        }
        return new FolderStats(normalized, Exists: true,
            TotalBytes: totalBytes, FileCount: fileCount,
            SubdirectoryCount: 0);
    }
}
