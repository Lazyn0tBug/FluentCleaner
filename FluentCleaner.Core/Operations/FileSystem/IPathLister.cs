namespace FluentCleaner.Operations.FileSystem;

// Async directory/file listing. One interface, three operations:
//   - ListDirectoriesAsync: non-recursive child directory enumeration
//   - ListFilesAsync:        non-recursive files matching a single pattern
//   - ListEntriesAsync:      non-recursive BOTH (directories + files) in one pass
//
// All return Task<IReadOnlyList<string>> rather than IAsyncEnumerable because:
//   - netstandard2.0 lacks `IAsyncEnumerable` (would need Microsoft.Bcl.AsyncInterfaces)
//   - callers typically need the full set to filter / aggregate anyway
//   - step 2's IBatchRemover carries the actual streaming IProgress<T> contract
//     where real-time feedback matters
//
// Implementations may parallelise per-call or do extra filtering; the contract
// is "give me the names that satisfy X", nothing else.
public interface IPathLister
{
    Task<IReadOnlyList<string>> ListDirectoriesAsync(string parent, CancellationToken ct);

    // `pattern` is a single glob (e.g. "*.ini", "Winapp2*.ini"). Pattern
    // validation/expansion is implementation's responsibility. Empty or null
    // is treated as "*".
    Task<IReadOnlyList<string>> ListFilesAsync(string parent, string pattern, CancellationToken ct);

    // M-7.2: combined list -- directories AND files matching the glob, in
    // one enumeration pass. Use this for glob expansion where the caller
    // needs both kinds (PathExpander's last-segment match, for example);
    // use the two single-kind methods when you know up-front which one
    // you want (cheaper than the combined call because the BCL can
    // skip the file/dir classifier).
    Task<IReadOnlyList<string>> ListEntriesAsync(string parent, string pattern, CancellationToken ct);
}
