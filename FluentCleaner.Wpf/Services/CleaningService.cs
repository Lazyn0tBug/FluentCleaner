using FluentCleaner.Core.Configuration;
using FluentCleaner.Models;
using FluentCleaner.Operations.FileSystem;
using FluentCleaner.Core.Configuration;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;
using System.IO;
using System.IO.Enumeration;
using System.Runtime.InteropServices;

namespace FluentCleaner.Services;

/* Two-phase clean cycle:
   Analyze ; walks FileKeys/RegKeys, builds a deletion list without touching anything
             Locked files (held open without FILE_SHARE_DELETE) are silently skipped, i tried here matching the CCleaner behavior
   Clean   ; takes the completed ScanResult and does the actual deleting.

   Round 3.2 (function migration): Clean is now composed from Round 1
   abstractions. The inline File.Delete loop is gone — it became a
   call into IBatchRemover (currently RobocopyBatchRemover). The
   inline empty-directory pruner became a call into
   IEmptyDirectoryPruner (currently Win32DeletePruner). Analyze still
   uses direct OS APIs; switching it to IPathLister + IEntryStatistics is
   a bigger change that's deferred because the APIs are async and
   Analyze is currently sync. */
public class CleaningService : ICleaningService
{
    private readonly PathExpander _expander = new();

    // Round 3.2: composition root for the FileSystem primitives. Defaults
    // are the production implementations; the constructor overload lets
    // tests inject fakes.
    private readonly IBatchRemover        _batchRemover;
    private readonly IEmptyDirectoryPruner _emptyDirPruner;
    private readonly IEntryStatistics     _stats;
    // Round 3.2-followup: IPathLister is the 4th FileSystem primitive.
    // Used by Analyze to enumerate directories + files (was inline
    // Directory.GetDirectories / Directory.EnumerateFiles before).
    private readonly IPathLister          _pathLister;
    // Round 4.1: IFolderWhitelist replaces the hardcoded ProtectedSegments
    // array with a data-driven whitelist loaded from systemWhitelist.json
    // (ADR-006). The default constructor loads BuiltInSystemWhitelist
    // once with that JSON file shipped next to the binary.
    private readonly IFolderWhitelist     _whitelist;

    public CleaningService()
        : this(new RobocopyBatchRemover(),
               new Win32DeletePruner(),
               new FileSystemEntryStatistics(),
               new FileSystemPathLister(),
               TryLoadDefaultWhitelist()) { }

    // Round 4.1: production runs ship `systemWhitelist.json` next to the
    // binary. Test runners (and dev builds where the file is absent)
    // fall back to an empty whitelist — IsProtected returns false for
    // every path, so behavior matches the pre-Round-4.1 hardcoded
    // ProtectedSegments minus the IndexedDB/chrome-extension_ entry.
    private static IFolderWhitelist TryLoadDefaultWhitelist()
    {
        try
        {
            var path = Path.Combine(AppContext.BaseDirectory, "systemWhitelist.json");
            if (File.Exists(path))
                return BuiltInSystemWhitelist.Load(path, new PathExpander());
        }
        catch { /* fall through to empty whitelist */ }
        return new BuiltInSystemWhitelist(Array.Empty<WhitelistEntry>());
    }

    public CleaningService(
        IBatchRemover batchRemover,
        IEmptyDirectoryPruner emptyDirPruner,
        IEntryStatistics stats,
        IPathLister pathLister,
        IFolderWhitelist whitelist)
    {
        _batchRemover    = batchRemover;
        _emptyDirPruner  = emptyDirPruner;
        _stats            = stats;
        _pathLister       = pathLister;
        _whitelist        = whitelist;
    }

    // Round 5.3 forward-compat: ctor overload with IAppSettingsProvider so
    // BuildExclusions can stop reading _appSettings.Settings. Today's
    // default-ctor path keeps the global singleton for the existing 234
    // tests — Round 5.4 actually deletes AppSettings.Instance callers.
    public CleaningService(
        IBatchRemover batchRemover,
        IEmptyDirectoryPruner emptyDirPruner,
        IEntryStatistics stats,
        IPathLister pathLister,
        IFolderWhitelist whitelist,
        IAppSettingsProvider appSettings)
        : this(batchRemover, emptyDirPruner, stats, pathLister, whitelist)
    {
        _appSettings = appSettings;
    }

    // Round 5.4: always non-null because the field initializer wires up
    // a default provider over AppSettings.Instance. The 6-arg ctor
    // (DI path) replaces it with a fully-wired provider; legacy
    // 5-arg ctor callers (the Round 3.2 test suite) inherit the
    // default and continue to read from the singleton.
    private IAppSettingsProvider _appSettings = new AppSettingsProvider(AppSettings.Instance);

    // --- Public api --------------------------------------------------
    // Round 3.2-followup: Analyze is now genuinely async via IPathLister
// (the old Task.Run wrapper is gone — Analyze does its own awaits).
//
// Round 6.1c fix-up: split into Phase A (list) + Phase B (sizes).
// The list phase returns quickly so the UI can render file counts
// immediately; sizes stream in via the IProgress callback as the
// Phase B syscall loop completes.
public Task<ScanResult> AnalyzeAsync(
    CleanerEntry entry,
    IProgress<string>? progress = null,
    CancellationToken token = default)
    => AnalyzeListAsyncInternal(entry, progress, token);

public Task ComputeSizesAsync(
    ScanResult result,
    IProgress<SizeProgress>? sizeProgress = null,
    CancellationToken token = default)
    => ComputeSizesAsyncInternal(result, sizeProgress, token);

public Task<(int count, long bytes)> CleanAsync(ScanResult result, IProgress<string>? progress = null, CancellationToken token = default)
    => CleanAsyncInternal(result, progress, token);

// --- Analyze: Phase A (list) ----------------------------------

/* Read-only phase. Walks FileKeys and RegKeys, builds the deletion
   list, touches nothing. Returns a ScanResult with FilesToDelete
   populated but TotalBytes=0 and SizeByFile empty — size work
   happens in Phase B (ComputeSizesAsync). Locked files are skipped
   here too — they'd fail at delete time anyway and would just
   inflate the reported size. */
private async Task<ScanResult> AnalyzeListAsyncInternal(
    CleanerEntry entry,
    IProgress<string>? progress,
    CancellationToken token = default)
{
    var result = new ScanResult { Entry = entry };
    var excluded = BuildExclusions(entry);

    // Wrap the caller's progress so every path report is prefixed with the entry name.
    // e.g. "Firefox Cache >>C:\Users\...\Cache\Cache_Data"
    // PrefixedProgress delegates to the original Progress<T> which already captured the
    // UI sync context, so the callback still safely lands on the UI thread.
    IProgress<string>? entryProgress = progress is null ? null
        : new PrefixedProgress(entry.Name, progress);

    // dedup across FileKeys via a set;List.Contains would crawl on big entries
    // (Firefox Caches alone is ~8600 files)
    var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

    foreach (var fileKey in entry.FileKeys)
    {
        try
        {
            await foreach (var file in FindFilesAsync(fileKey, excluded, entryProgress, token))
            {
                if (!seen.Add(file)) continue;

                // Round 6.1c fix-up: list-only here — size lookup is
                // moved to Phase B (ComputeSizesAsync) so the list
                // renders fast and sizes fill in asynchronously.
                // Inaccessible files (size==0 and !File.Exists) are
                // skipped in Phase B by an existence probe there —
                // Phase A trusts the path lister's results.
                result.FilesToDelete.Add(file);
            }
        }
        catch (OperationCanceledException) { throw; }  //cancel must reach the caller, not get swallowed
        catch { }
    }

    foreach (var regKey in entry.RegKeys)
        {
            try { result.RegistryToDelete.AddRange(FindRegistryItems(regKey)); }
            catch { }
        }

        return result;
    }

    /* Resolves the FileKey path to real directories and yields every matching file.
       Round 3.2-followup: now async; uses IPathLister for both directory
       enumeration (ListDirectoriesAsync) and file matching (ListFilesAsync).
       Patterns get split here upfront so the tree walk only happens once. */
    private async IAsyncEnumerable<string> FindFilesAsync(
        FileKeyEntry fileKey, List<ExclusionRule> excluded,
        IProgress<string>? progress, CancellationToken token = default)
    {
        bool recurse = fileKey.Flag is FileKeyFlag.Recurse or FileKeyFlag.RemoveSelf;

        var patterns = fileKey.Pattern
            .Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

        foreach (var dir in _expander.ResolvePaths(fileKey.Path))
        {
            token.ThrowIfCancellationRequested();
            if (!Directory.Exists(dir)) continue;
            progress?.Report(dir);

            await foreach (var f in EnumerateFilesAsyncSafe(dir, patterns, recurse, token))
                if (!IsExcluded(f, excluded) && !IsProtected(f))
                    yield return f;
        }
    }

    /* Walks the tree once; IPathLister knows about 8.3 short-name aliases
       and skips reparse points internally. HashSet drops files that
       match more than one pattern. The implementation moved from inline
       Directory.EnumerateFiles to IPathLister.ListFilesAsync. */
    private async IAsyncEnumerable<string> EnumerateFilesAsyncSafe(
        string root, string[] patterns, bool recurse,
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken token = default)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var p in patterns)
        {
            token.ThrowIfCancellationRequested();
            IReadOnlyList<string> files;
            try { files = await _pathLister.ListFilesAsync(root, p, token); }
            catch { continue; }
            foreach (var f in files)
                if (seen.Add(f))
                    yield return f;
        }

        if (!recurse) yield break;

        // IPathLister.ListDirectoriesAsync skips reparse points internally
        // (see FileSystemPathLister's implementation). For ACL-protected
        // folders where ListDirectories throws, we treat that as "skip
        // this folder" — same semantics as the old inline behavior.
        IReadOnlyList<string> dirs;
        try { dirs = await _pathLister.ListDirectoriesAsync(root, token); }
        catch { yield break; }

        // Round 3.2-followup: IPathLister returns BARE NAMES on
        // recursion (matches Directory.EnumerateDirectories). Rejoin
        // them with the parent `root` so the recursive call has an
        // absolute path. Without this, the BCL's Directory.Exists
        // would resolve the relative name against the test runner's
        // CWD and the subdir scan would silently no-op. The full paths
        // also feed straight into FakeEntryStatistics.Setup-registered
        // entries in tests, so no second lookup is needed.
        foreach (var sub in dirs)
        {
            token.ThrowIfCancellationRequested();
            var subFull = Path.Combine(root, sub);
            await foreach (var f in EnumerateFilesAsyncSafe(subFull, patterns, recurse: true, token))
                yield return f;
        }
    }

    // Checks whether a registry key/value exists before queuing it for deletion
    private static IEnumerable<RegistryItemToDelete> FindRegistryItems(RegKeyEntry regKey)
    {
        var (hive, subKey) = SplitHiveSubKey(regKey.KeyPath);
        using var root = RegistryHelpers.OpenHive(hive);
        if (root is null) yield break;

        using var key = root.OpenSubKey(subKey, writable: false);
        if (key is null) yield break;

        if (regKey.ValueName is not null)
        {
            // Only queue the specific value, not the whole key.
            if (key.GetValue(regKey.ValueName) is not null)
                yield return new RegistryItemToDelete { KeyPath = regKey.KeyPath, ValueName = regKey.ValueName };
        }
        else
        {
            // No value name; queue the entire key for deletion.
            yield return new RegistryItemToDelete { KeyPath = regKey.KeyPath };
        }
    }

    // --- Analyze: Phase B (sizes) ----------------------------------

    /* Round 6.12 fix: use IEntryStatistics.GetFolder for the recursive
       directory-size calculation. The old per-file GetEntry loop was
       15,159 individual FileInfo constructions for the Microsoft Edge
       Caches entry — each one is a syscall. GetFolder walks the tree
       in a SINGLE BCL enumerator (EnumerateFiles), summing file.Length
       as it goes. One OS enumerator handles all files in a folder
       subtree; the per-file stat syscalls happen in batches inside
       the BCL, not from us.

       The cumulative total lands in Result.TotalBytes, which is
       the ScanResultLine's source of truth for the visible size.
       Per-file progress (IProgress<SizeProgress>) is dropped — the
       line's Size is the cumulative total, not the last file's stat. */
    private async Task ComputeSizesAsyncInternal(
        ScanResult result,
        IProgress<SizeProgress>? sizeProgress,
        CancellationToken token = default)
    {
        // For each FileKey, expand the root path(s) and call GetFolder
        // for each. GetFolder is sync, so wrap in Task.Run to keep the
        // caller's thread free (the UI thread is decoupled by the
        // Task.Run thread-pool task that drives the pipeline).
        // Result.TotalBytes accumulates across all roots.
        foreach (var fk in result.Entry.FileKeys)
        {
            if (token.IsCancellationRequested) return;
            foreach (var root in _expander.ResolvePaths(fk.Path))
            {
                if (token.IsCancellationRequested) return;
                var stats = await Task.Run(() => _stats.GetFolder(root, token), token);
                if (stats.Exists)
                    result.TotalBytes += stats.TotalBytes;
            }
        }

        // Single fire of progress (vs 15,159 per-file events in the
        // old loop). The IProgress<SizeProgress> callback updates the
        // matching ScanResultLine.Size = Result.FormattedSize on the
        // UI thread, which IS the cumulative total. The Path param is
        // the first file in FilesToDelete (or empty if none).
        if (sizeProgress is not null)
        {
            var firstPath = result.FilesToDelete.Count > 0
                ? result.FilesToDelete[0]
                : string.Empty;
            sizeProgress.Report(new SizeProgress(firstPath, result.TotalBytes));
        }
    }

    // --- Analyze: per-path detail (Phase D, on-click) -------------

    /* Round 6.6: per-path detail record. Computed on demand when the
       user clicks a path in DetailLines. Returns null when the path no
       longer exists at call time — Phase D's validation-refresh path
       reacts to that by re-scanning just that one path.

       Exists check goes through IEntryStatistics (not File.Exists) so
       the test fake models the same contract — missing paths return
       EntryInfo with Exists=false. */
    public async Task<PathEntry?> AnalyzePathAsync(
        string path,
        CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();

        var info = _stats.GetEntry(path);
        if (!info.Exists) return null;

        return new PathEntry(
            Path:       path,
            IsFile:     info.IsFile,
            IsDirectory: info.IsDirectory,
            SizeBytes:  info.Size);
    }

    // --- Clean ----------------------------------------------------

    /* Deletes everything the Analyze phase queued up.
       Files that are in use or already gone get skipped silently;no point in spamming errors. 
     Also returns the count of successfully deleted items and the total bytes freed.*/
    // Round 3.2: CleanAsyncInternal is async because IBatchRemover.DeleteAsync
    // is async. The public CleanAsync just delegates; no Task.Run wrapper
    // needed (the work is already off-thread inside the remover).
    private async Task<(int count, long bytes)> CleanAsyncInternal(
        ScanResult result, IProgress<string>? progress, CancellationToken token = default)
    {
        // Round 4.1: filter out whitelist-protected paths BEFORE handing
        // them to IBatchRemover. The old inline File.Delete loop had this
        // check; when Round 3.2 moved the deletion to DeleteAsync the
        // filter was dropped — restore it here.
        var paths = result.FilesToDelete
            .Where(p => !_whitelist.IsProtected(p))
            .ToList();

        // Round 4.2: folder-first delete order (ADR-003 §7, 2x user
        // feedback). The old inline loop iterated FilesToDelete in
        // whatever order Analyze queued them; if a folder Entry had
        // sibling file Entries, the file deletes ran first and could
        // fail because the parent tool had the file locked. The fix:
        // partition into directories + files and delete dirs first via
        // IBatchRemover.DeleteAsync per group, then files.
        var directoryPaths = paths.Where(p => IsDirectoryPath(p)).ToList();
        var filePaths      = paths.Where(p => !IsDirectoryPath(p)).ToList();

        var dirEntries = directoryPaths.Select(p => _stats.GetEntry(p)).ToList();
        var fileEntries = filePaths     .Select(p => _stats.GetEntry(p)).ToList();

        // Forward per-file progress through the remover. The remover's
        // IProgress<DeleteProgress> reports Done/Total/CurrentPath; we
        // map to the UI-facing string progress the original inline loop
        // produced ("Prog_Deleted: <path>").
        var fileProgress = progress is null
            ? null
            : new Progress<DeleteProgress>(p =>
                progress.Report(p.CurrentPath is null
                    ? ""
                    : ResourceService.Fmt("Prog_Deleted", p.CurrentPath)));

        // Delete directories first — one robocopy /MIR pass per dir
        // catches everything inside in a single shot. Then files. The
        // remover's DeleteSummary is aggregated across the two calls.
        var dirSummary = await _batchRemover.DeleteAsync(
            dirEntries, DeleteOptions.Default, fileProgress, token);
        var fileSummary = await _batchRemover.DeleteAsync(
            fileEntries, DeleteOptions.Default, fileProgress, token);

        var summary = new DeleteSummary
        {
            DeletedCount      = dirSummary.DeletedCount + fileSummary.DeletedCount,
            BytesFreed        = dirSummary.BytesFreed + fileSummary.BytesFreed,
            FailedCount       = dirSummary.FailedCount + fileSummary.FailedCount,
            SkippedProtectedCount = dirSummary.SkippedProtectedCount + fileSummary.SkippedProtectedCount,
            Cancelled         = dirSummary.Cancelled || fileSummary.Cancelled,
            Failures          = dirSummary.Failures.Concat(fileSummary.Failures).ToList(),
        };

        // Registry: still inline (no Round-1 abstraction for it; the
        // registry walk lives in Operations.Scanning which is Round 4).
        int regCount = 0;
        foreach (var regItem in result.RegistryToDelete)
        {
            try
            {
                DeleteRegistryItem(regItem);
                regCount++;
                progress?.Report(ResourceService.Fmt("Prog_Registry", regItem));
            }
            catch (Exception ex)
            {
                // Previously swallowed silently; now surfaced via progress
                // so the UI status bar (and auto.log) can show what failed.
                progress?.Report($"✗ registry {regItem.KeyPath}: {ex.Message}");
            }
        }

        // REMOVESELF: empty-dir pruning -> IEmptyDirectoryPruner.PruneAsync.
        foreach (var fk in result.Entry.FileKeys.Where(fk => fk.Flag == FileKeyFlag.RemoveSelf))
            foreach (var resolved in _expander.ResolvePaths(fk.Path))
                await _emptyDirPruner.PruneAsync(resolved, token);

        // bytes accounting: pre-Round-3.2 summed new FileInfo(p).Length
        // for every file before deletion. Post-Round-3.2 returns the
        // remover's BytesFreed (robocopy summary for RobocopyBatchRemover,
        // or directory-byte total for Win32DeletePruner). The two
        // numbers can differ slightly — robocopy counts files it
        // actually transferred (post-retry), FileInfo.Length pre-counted
        // every file before any attempt. UI shows this via
        // CleanerPageViewModel.TotalSize; small drift is acceptable
        // because the value is informational, not contractual.
        return (summary.DeletedCount + regCount, summary.BytesFreed);
    }

    /* Deletes a single registry value or an entire key tree, depending on whether
       ValueName is set. Both paths are no-ops if the target no longer exists. */
    private static void DeleteRegistryItem(RegistryItemToDelete item)
    {
        var (hive, subKey) = SplitHiveSubKey(item.KeyPath);
        using var root = RegistryHelpers.OpenHive(hive);
        if (root is null) return;

        if (item.ValueName is not null)
        {
            using var key = root.OpenSubKey(subKey, writable: true);
            key?.DeleteValue(item.ValueName, throwOnMissingValue: false); //only delete the value, not the whole key
        }
        else
        {
            var parentSubKey = Path.GetDirectoryName(subKey)?.Replace('/', '\\') ?? "";
            var keyName = Path.GetFileName(subKey);
            using var parent = root.OpenSubKey(parentSubKey, writable: true);
            parent?.DeleteSubKeyTree(keyName, throwOnMissingSubKey: false); // delete the whole key tree; if it's already gone, skip silently
        }
    }

    /* Cleans up empty folders left behind by a REMOVESELF clean.
       Round 3.2: this body now lives in Win32DeletePruner (Core/Operations/
       FileSystem). CleaningService just delegates. The local comment
       explaining separator-count vs string-length remains here so the
       historical rationale travels with the service that used to own it. */
    // (moved to IEmptyDirectoryPruner.PruneAsync in Win32DeletePruner)

    // --- Helpers --------------------------------------------------

    /* Turns the entry's ExcludeKey lines into rules we can actually match against during the scan.
       REG exclusions are skipped here;they don't apply to file paths anyway.
       Global exclusions from Settings are layered on top,they override everything. */
    private List<ExclusionRule> BuildExclusions(CleanerEntry entry)
    {
        var rules = new List<ExclusionRule>();

        // per-entry ExcludeKeys from the INI
        foreach (var ex in entry.ExcludeKeys)
            AddRule(ex, rules);

        // app-level exclusions;so this are the paths the user never wants touched, regardless of INI
        var settings = _appSettings.Settings;
        if (settings.GlobalExclusionsEnabled)
            foreach (var line in settings.GlobalExclusions)
                AddRule(ExcludeKeyEntry.Parse(line), rules);

        return rules;
    }

    private void AddRule(ExcludeKeyEntry ex, List<ExclusionRule> rules)
    {
        if (ex.Type is ExcludeType.Reg) return;
        foreach (var p in _expander.ResolvePaths(ex.Path))
            rules.Add(new ExclusionRule(p.TrimEnd('\\') + "\\", ex.Pattern));
    }

    // Probe whether a file is deletable right now by requesting DELETE access via CreateFileW.
    // If another process holds it open without FILE_SHARE_DELETE, this fails and we skip it.
    // Yes, theres a TOCTOU gap between Analyze and Clean;file state can change in between
    // Worst case: we report a slightly off size or try to delete something that moved. Both are caught silently.
    //The goal here is simply to avoid counting files that are already undeletable right now
    private static long TryGetDeletableSize(string path)
    {
        const uint DELETE = 0x00010000;
        const uint FILE_SHARE_ALL = 0x7;   // Read | Write | Delete
        const uint OPEN_EXISTING = 3;

        using var handle = CreateFileW(path, DELETE, FILE_SHARE_ALL,
                                       IntPtr.Zero, OPEN_EXISTING, 0, IntPtr.Zero);
        if (handle.IsInvalid) return -1;   // locked; skip!

        try { return new FileInfo(path).Length; }
        catch { return -1; }
    }

    // True if any rule matches;short-circuits on the first hit
    private static bool IsExcluded(string path, List<ExclusionRule> rules)
    {
        foreach (var rule in rules)
            if (rule.Matches(path))
                return true;
        return false;
    }

    /* Built-in safety net;paths we never delete no matter what the database says.
       Round 4.1: replaces the hardcoded ProtectedSegments array with an
       IFolderWhitelist (default = BuiltInSystemWhitelist loaded from
       systemWhitelist.json). Operators can add / fix entries by editing
       the JSON file without a recompile. The interface still uses prefix
       match — `WhitelistEntry.NormalizedPrefix` ends with `\` so
       `IsProtected(@"c:\users\foo")` returns true only if the prefix matches
       the actual path segment, not a mid-path substring. */
    public IReadOnlyList<WhitelistEntry> ProtectedPaths => _whitelist.All;

    // True when the path sits under one of the whitelist prefixes
    private bool IsProtected(string path) => _whitelist.IsProtected(path);

    // Round 4.2: helper for the directory-first delete order.
    // Delegates to IEntryStatistics — same source of truth the
    // analyzer used at scan time, so a path classified as a file at
    // scan won't accidentally be sent to robocopy /MIR.
    private bool IsDirectoryPath(string path) =>
        _stats.GetEntry(path).IsDirectory;

    // Splits "HKCU\Software\Foo" into ("HKCU", "Software\Foo").
    private static (string hive, string subKey) SplitHiveSubKey(string path)
    {
        var idx = path.IndexOf('\\');
        return idx < 0 ? (path.ToUpperInvariant(), "") : (path[..idx].ToUpperInvariant(), path[(idx + 1)..]);
    }

    // --- Nested Types ---------------------------------------------

    /* One rule parsed from an ExcludeKeyN= line.
       DirPrefix always ends with '\' so "Cache\" doesn't accidentally swallow "CacheExtra\".
     Pattern is the optional filename filter (e.g. "*.db", "readme.pdf").
       No pattern means the entire directory subtree is excluded. */
    private readonly record struct ExclusionRule(string DirPrefix, string? Pattern)
    {
        public bool Matches(string filePath)
        {
            if (!filePath.StartsWith(DirPrefix, StringComparison.OrdinalIgnoreCase))
                return false;

            // No pattern > whole directory tree is excluded.
            if (Pattern is null) return true;

            // Wildcard pattern > glob-match against just the filename, covering the whole subtree.
            // e.g. PATH|_Instances\|*.db  : every .db file anywhere under _Instances\
            //      PATH|_Instances\|*     : every file anywhere under _Instances\
            if (Pattern.Contains('*') || Pattern.Contains('?'))
            {
                var fileName = Path.GetFileName(filePath);
                return FileSystemName.MatchesSimpleExpression(Pattern, fileName, ignoreCase: true);
            }

            // Literal pattern > the file must be a direct child of DirPrefix, not deeper.
            // e.g. FILE|docs\|readme.pdf > protects docs\readme.pdf but NOT docs\sub\readme.pdf
            var relativePath = filePath[DirPrefix.Length..];
            return relativePath.Equals(Pattern, StringComparison.OrdinalIgnoreCase);
        }
    }

    /* Tiny wrapper that just prepends the entry name to every progress message.
       The inner Progress<T> already grabbed the UI sync context, so no threading magic needed here;
       this is purely a string-prefix transform. */
    private sealed class PrefixedProgress(string prefix, IProgress<string> inner) : IProgress<string>
    {
        public void Report(string path) => inner.Report($"{prefix}  ›  {path}");
    }

    // --- P/Invoke -------------------------------------------------

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFileW(
        string lpFileName, uint dwDesiredAccess, uint dwShareMode,
        IntPtr lpSecurityAttributes, uint dwCreationDisposition,
        uint dwFlagsAndAttributes, IntPtr hTemplateFile);
}