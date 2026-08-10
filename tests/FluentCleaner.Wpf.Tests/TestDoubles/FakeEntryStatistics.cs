using FluentCleaner.Operations.FileSystem;

namespace FluentCleaner.Wpf.Tests.TestDoubles;

// Fake IEntryStatistics — returns a configurable EntryInfo for each path
// query. Tests pre-populate Size via Setup(path, size).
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

    public Task<FolderStats> GetFolderAsync(string path, CancellationToken ct) =>
        throw new NotSupportedException("CleaningService doesn't use GetFolder");

    // GetFolder (sync overload) — also not used by CleaningService.
    public FolderStats GetFolder(string path, CancellationToken ct) =>
        throw new NotSupportedException("CleaningService doesn't use GetFolder");
}
