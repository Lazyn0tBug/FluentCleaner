namespace FluentCleaner.Operations.FileSystem;

// IPathLister backed by Win32 FindFirstFileExW / FindNextFileW (via
// Win32Find.EnumerateEntries). Same async surface as
// FileSystemPathLister; callers can swap one for the other without
// changing their code.
//
// Why a separate class instead of replacing FileSystemPathLister's
// implementation: the BCL version is a useful fallback for cases
// where the P/Invoke path is undesirable (e.g. an Android sandbox
// build with no kernel32). Both implementations live side-by-side
// and the DI / ctor chains decide which one is wired in.
//
// Differences from FileSystemPathLister:
//   - Glob match is done by the OS (FindFirstFileExW's own
//     wildcard handling). The BCL version's pattern logic is
//     re-implemented here as "ask the kernel".
//   - Reparse points are RETURNED in the entries list, not followed
//     or skipped. Win32FindPathLister treats them as "not a regular
//     directory" (filtered out from ListDirectoriesAsync), matching
//     the safety policy of RobocopyBatchRemover (junctions must
//     never be recursed into).
//   - One syscall per FindNextFile iteration; cancellation is
//     checked between items (no Task.Run hop -- the kernel
//     enumeration is fast enough to do on the caller's thread).
public sealed class Win32FindPathLister : IPathLister
{
    public Task<IReadOnlyList<string>> ListDirectoriesAsync(string parent, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(parent))
            return Task.FromResult<IReadOnlyList<string>>(Array.Empty<string>());
        return Task.Run<IReadOnlyList<string>>(() =>
        {
            ct.ThrowIfCancellationRequested();
            if (!Directory.Exists(parent)) return Array.Empty<string>();
            // Skip both regular reparse points (junctions) and any
            // reparse-point directory: the IPathLister contract says
            // "child directories", and a junction is NOT a real
            // child of the parent -- it's a pointer to a different
            // subtree. Returning it would mislead the caller into
            // recursing into unrelated data.
            return Win32Find.EnumerateEntries(parent, "*", ct)
                .Where(e => e.IsDirectory && !e.IsReparsePoint)
                .Select(e => e.Path)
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
            if (!Directory.Exists(parent)) return Array.Empty<string>();
            // File symlinks are returned as files (they ARE files in
            // the IPathLister sense). The deletion / inspection layer
            // decides whether to follow them; the lister's job is just
            // to enumerate what the OS shows in the parent dir.
            //
            // L-5 (see FoundEntry doc): under the new IsDirectory
            // domain semantic, junctions also report IsDirectory=false
            // (junctions are excluded from the directory bit because
            // their data is foreign). So `!IsDirectory` alone would
            // admit junctions here -- which would let downstream
            // consumers try to delete them as files. The dedicated
            // IsReparsePointDirectory flag discriminates.
            return Win32Find.EnumerateEntries(parent, glob, ct)
                .Where(e => !e.IsDirectory && !e.IsReparsePointDirectory)
                .Select(e => e.Path)
                .ToList();
        }, ct);
    }

    public Task<IReadOnlyList<string>> ListEntriesAsync(string parent, string pattern, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(parent))
            return Task.FromResult<IReadOnlyList<string>>(Array.Empty<string>());
        var glob = string.IsNullOrWhiteSpace(pattern) ? "*" : pattern;
        return Task.Run<IReadOnlyList<string>>(() =>
        {
            ct.ThrowIfCancellationRequested();
            if (!Directory.Exists(parent)) return Array.Empty<string>();
            // Combined: every child EXCEPT junctions. File symlinks
            // remain included (they are file-shaped from the kernel's
            // viewpoint and the cleaning tool handles them at delete
            // time via the per-entry delete loop). With the dedicated
            // IsReparsePointDirectory flag this filter is now exact:
            // it captures "junction" precisely instead of relying on
            // IsDirectory && IsReparsePoint (which under L-5's new
            // semantic is always false for both junctions and real
            // directories, hence ambiguous).
            return Win32Find.EnumerateEntries(parent, glob, ct)
                .Where(e => !e.IsReparsePointDirectory)
                .Select(e => e.Path)
                .ToList();
        }, ct);
    }
}
