namespace FluentCleaner.Operations.FileSystem;

// Default IPathLister backed by System.IO. Directory.Enumerate* is lazy
// and blocking, so the public methods wrap it in Task.Run to keep them
// non-blocking from the caller's thread (UI thread in particular).
//
// Behaviour notes:
//   - non-existent `parent` returns empty list (not an exception);
//     callers frequently probe optional paths
//   - exception surfaced only on IO permission / IO errors that the caller
//     can react to (caller-side try/catch in IBatchExecutor decides policy)
//   - REPARSE POINTS (junctions, symlinks) are EXCLUDED from the
//     directories + entries lists. The P/Invoke sister does the
//     same via Win32Find.EnumerateEntries. Without this filter, the
//     BCL would happily return a junction as a child directory and
//     a downstream PathExpander-style caller would recurse into the
//     junction's external target -- which it has no business doing.
//     The BCL's File.GetAttributes(path) & ReparsePoint is the
//     filter. File symlinks (returned as files) are kept -- the
//     delete / inspection layer decides what to do with them.
public sealed class FileSystemPathLister : IPathLister
{
    public Task<IReadOnlyList<string>> ListDirectoriesAsync(string parent, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(parent))
            return Task.FromResult<IReadOnlyList<string>>(Array.Empty<string>());
        return Task.Run<IReadOnlyList<string>>(() =>
        {
            ct.ThrowIfCancellationRequested();
            if (!Directory.Exists(parent)) return Array.Empty<string>();
            return Directory.EnumerateDirectories(parent)
                .Where(d => (File.GetAttributes(d) & FileAttributes.ReparsePoint) == 0)
                .ToList();
        }, ct);
    }

    public Task<IReadOnlyList<string>> ListFilesAsync(string parent, string pattern, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(parent))
            return Task.FromResult<IReadOnlyList<string>>(Array.Empty<string>());
        var glob = string.IsNullOrWhiteSpace(pattern) ? "*" : pattern;
        return Task.Run<IReadOnlyList<string>>(() =>
        {
            ct.ThrowIfCancellationRequested();
            return Directory.Exists(parent)
                ? Directory.EnumerateFiles(parent, glob).ToList()
                : (IReadOnlyList<string>)Array.Empty<string>();
        }, ct);
    }

    // M-7.2: combined list. EnumerateFileSystemEntries returns
    // directories AND files matching the glob in one pass. The caller
    // (PathExpander) then filters by .Length or further recursion. This
    // exists separately from ListFilesAsync because the BCL's
    // EnumerateFiles (single-kind) is cheaper than EnumerateFileSystemEntries
    // (classifies each entry). Hot paths that know they only want one
    // kind should keep using the single-kind methods.
    public Task<IReadOnlyList<string>> ListEntriesAsync(string parent, string pattern, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(parent))
            return Task.FromResult<IReadOnlyList<string>>(Array.Empty<string>());
        var glob = string.IsNullOrWhiteSpace(pattern) ? "*" : pattern;
        return Task.Run<IReadOnlyList<string>>(() =>
        {
            ct.ThrowIfCancellationRequested();
            if (!Directory.Exists(parent)) return Array.Empty<string>();
            // Exclude directory-junctions (same policy as
            // ListDirectoriesAsync). File symlinks are returned
            // as files.
            return Directory.EnumerateFileSystemEntries(parent, glob)
                .Where(p => !(Directory.Exists(p) &&
                             (File.GetAttributes(p) & FileAttributes.ReparsePoint) != 0))
                .ToList();
        }, ct);
    }
}
