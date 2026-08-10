using FluentCleaner.Operations.FileSystem;

namespace FluentCleaner.Wpf.Tests.TestDoubles;

// Fake IPathLister for CleaningService.Analyze tests. CleaningService
// gates directory enumeration on Directory.Exists(root), so this fake
// also creates real directories on disk when Setup* is called — without
// that, the gate skips the whole tree. All created paths are cleaned
// up in Dispose.
public sealed class FakePathLister : IPathLister, IDisposable
{
    // parent -> list of subdirectory names
    private readonly Dictionary<string, List<string>> _dirs = new(StringComparer.OrdinalIgnoreCase);
    // (parent, pattern) -> list of file names
    private readonly Dictionary<(string, string), List<string>> _files = new();

    public List<string> ListDirectoriesCalls { get; } = new();
    public List<(string Parent, string Pattern)> ListFilesCalls { get; } = new();
    public List<string> CreatedPaths { get; } = new();

    public void SetupDirectory(string parent, params string[] children)
    {
        _dirs[parent] = children.ToList();
        EnsurePhysical(parent);
        foreach (var child in children)
        {
            var full = Path.Combine(parent, child);
            EnsurePhysical(full);
        }
    }

    public void SetupFiles(string parent, string pattern, params string[] files)
    {
        // Return full paths (joined with parent). Production behavior
        // returns names, but CleaningService's stats lookup uses whatever
        // path ListFilesAsync yields — and tests need to assert full
        // paths for the GetEntry calls to hit FakeEntryStatistics's
        // Setup-registered entries.
        var joined = files.Select(f => Path.Combine(parent, f)).ToList();
        _files[(parent, pattern)] = joined;
        if (Path.IsPathRooted(parent))
            // Recurse-from-basename lookup (parent = basename only).
            // CleaningService's recurse step passes the directory
            // basename as parent, so we register the file with its
            // joined full path so the stats lookup works.
            _files[(Path.GetFileName(parent), pattern)] = joined;
        EnsurePhysical(parent);
        foreach (var f in files)
        {
            var full = Path.Combine(parent, f);
            EnsurePhysical(Path.GetDirectoryName(full)!);
        }
    }

    public Task<IReadOnlyList<string>> ListDirectoriesAsync(string parent, CancellationToken ct)
    {
        ListDirectoriesCalls.Add(parent);
        return Task.FromResult<IReadOnlyList<string>>(
            _dirs.TryGetValue(parent, out var list) ? list : Array.Empty<string>());
    }

    public Task<IReadOnlyList<string>> ListFilesAsync(string parent, string pattern, CancellationToken ct)
    {
        ListFilesCalls.Add((parent, pattern));
        return Task.FromResult<IReadOnlyList<string>>(
            _files.TryGetValue((parent, pattern), out var list) ? list : Array.Empty<string>());
    }

    public Task<IReadOnlyList<string>> ListEntriesAsync(string parent, string pattern, CancellationToken ct)
    {
        var dirs  = _dirs.TryGetValue(parent, out var d) ? d : new List<string>();
        var files = _files.TryGetValue((parent, pattern), out var f) ? f : new List<string>();
        return Task.FromResult<IReadOnlyList<string>>(dirs.Concat(files).ToList());
    }

    private void EnsurePhysical(string path)
    {
        try
        {
            Directory.CreateDirectory(path);
            CreatedPaths.Add(path);
        }
        catch { /* best-effort */ }
    }

    public void Dispose()
    {
        // Best-effort cleanup: delete leaves bottom-up.
        foreach (var p in CreatedPaths.AsEnumerable().Reverse())
            try { if (Directory.Exists(p)) Directory.Delete(p, recursive: true); } catch { }
    }
}
