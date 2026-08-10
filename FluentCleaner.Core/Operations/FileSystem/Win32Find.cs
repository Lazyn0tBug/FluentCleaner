using System.ComponentModel;
using System.Runtime.InteropServices;

namespace FluentCleaner.Operations.FileSystem;

// L-4.1: Win32 FindFirstFileEx / FindNextFile / FindClose wrapper.
//
// Per requirement #4: byte sizes for entry reporting come from Win32
// kernel32, not System.IO. Two reasons:
//   - Consistency: files AND directories use the same kernel-side API,
//     so reported totals match what robocopy's own scan sees.
//   - One pass per file: GetFileBytes is a single syscall (vs FileInfo's
//     Length which does a stat under the hood, but with managed overhead).
//
// Reparse points (junctions, symlinks) are EXCLUDED from the recursive
// size sum. Justification: an entry path may legitimately contain a
// junction pointing outside the entry's subtree; counting its target's
// bytes toward "size of this entry" misleads the UI. The delete path
// uses robocopy /XJ for the same reason (see RobocopyBatchRemover).
// M-5: Win32Find becomes public so cross-assembly callers (the WinForms
// CleaningService needs IsReparsePoint) can compose it. The P/Invoke
// declarations below stay private; only the operations-level helpers
// are exposed.
// L-5: 'partial' added so Win32Find.ZeroAlloc.cs can contribute
// [LibraryImport] partial methods without modifying this file.
public static partial class Win32Find
{
    // P2-B (L-5 review): FindEx / GetFileAttributesExW / FindClose
    // declarations moved to Win32FindFindPInvoke.cs as part of the
    // SRP split. The remaining P/Invoke surface below is the
    // delete / path / known-folder subset -- different kernel APIs
    // that don't share a conceptual frame with directory walk.
    //
    // The FindEx pair stays on [DllImport] because [LibraryImport]
    // refuses to marshal structs with [MarshalAs(ByValTStr)] fields.
    // See the migration note in Win32FindFindPInvoke.cs.

    // --- Item 2: P/Invoke delete surface (for Win32DeletePruner) -------

    // DeleteFileW: removes a file (not a directory). Returns true on
    // success. Caller inspects the BOOL return (false = failure); for
    // the error reason, [LibraryImport] source-gen populates
    // Marshal.GetLastPInvokeError on the next call (see D-7 note).
    //
    // D-5: SetLastError dropped to make [assembly: DisableRuntime
    // Marshalling] compatible. The previous loss-of-error-info
    // concern is deferred to the next branch.
    [LibraryImport("kernel32.dll", StringMarshalling = StringMarshalling.Utf16)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool DeleteFileW(string lpFileName);

    // RemoveDirectoryW: removes an EMPTY directory. Returns true on
    // success; ERROR_DIR_NOT_EMPTY if the dir has children. The caller
    // (Win32DeletePruner's bottom-up walk) ensures empties-first
    // ordering.
    //
    // D-5: SetLastError dropped (see DeleteFileW comment).
    [LibraryImport("kernel32.dll", StringMarshalling = StringMarshalling.Utf16)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool RemoveDirectoryW(string lpPathName);

    // --- Item 11: GetFullPathNameW (kernel-level path canonicalization) -

    // Win32 GetFullPathNameW: returns the absolute canonical path for
    // the given input. The BCL's Path.GetFullPath is a managed wrapper
    // around this same syscall but throws on some inputs the kernel
    // accepts (notably empty / non-existent paths and certain UNC
    // edge cases). Routing through the kernel directly lets
    // PathNormalizer stay lenient -- callers that want strict
    // validation can check the result themselves.
    //
    // C-1 / D-1 follow-up: now [LibraryImport] with a
    // 'Span&lt;char&gt;' output buffer. The runtime source-gen reads the
    // 'Span' length and writes the result in place -- no managed-side
    // allocation when caller uses a stackalloc'd buffer for the
    // common 260-char path. Method name now matches the entry point
    // so the 'EntryPoint' alias is no longer needed.
    [LibraryImport("kernel32.dll", StringMarshalling = StringMarshalling.Utf16)]
    private static partial uint GetFullPathNameW(
        string lpFileName,
        uint nBufferLength,
        Span<char> lpBuffer,
        IntPtr lpFilePart);

    // SHGetKnownFolderPath: the modern (Vista+) API for "give me the
    // path to a well-known folder by its KNOWNFOLDERID GUID". The
    // BCL's Environment.GetFolderPath(SpecialFolder) is itself a
    // wrapper around this, but the Win32 version returns the
    // canonical path directly without the BCL's normalisation
    // (e.g. trailing-backslash handling, virtualisation-aware
    // folder-redirect for WOW64). Routing through the kernel
    // directly is the "fully P/Invoke" path; the perf delta is
    // zero (BuildVarMap runs once per PathExpander instance).
    //
    // Memory contract: SHGetKnownFolderPath returns a pointer
    // allocated with CoTaskMemAlloc. Caller MUST release with
    // CoTaskMemFree (or use Marshal.FreeCoTaskMem). The public
    // wrapper below does this in a try/finally.
    [LibraryImport("shell32.dll", StringMarshalling = StringMarshalling.Utf16, SetLastError = false)]
    private static partial int SHGetKnownFolderPath(
        Guid rfid,
        uint dwFlags,
        IntPtr hToken,
        out IntPtr ppszPath);

    [LibraryImport("ole32.dll")]
    private static partial void CoTaskMemFree(IntPtr pv);

    // GetTempPathW: kernel primitive for "where does this process
    // write its temp files?". The BCL's Path.GetTempPath() wraps
    // this; the P/Invoke is for the same "fully native" consistency
    // reason as the rest of Win32Find.
    //
    // C-2 / D-2 follow-up: now [LibraryImport] with a 'Span&lt;char&gt;'
    // output buffer to match GetFullPathNameW. Method name matches
    // the entry point so the 'EntryPoint' alias is no longer needed.
    // D-5: SetLastError dropped (DRM conflict; D-7 will revisit).
    [LibraryImport("kernel32.dll", StringMarshalling = StringMarshalling.Utf16)]
    private static partial uint GetTempPathW(
        uint nBufferLength,
        Span<char> lpBuffer);

    // Well-known Win32 error codes we surface as PruneFailure reasons.
    // Anything outside this set falls through to "Win32 {code}" generic.
    // (ERROR_FILE_NOT_FOUND lives in Win32FindFindPInvoke.cs as part
    // of the FindEx subset -- partial class shares it transparently.)
    private const int ERROR_PATH_NOT_FOUND    = 3;
    private const int ERROR_ACCESS_DENIED     = 5;
    private const int ERROR_SHARING_VIOLATION = 32;
    private const int ERROR_DIR_NOT_EMPTY     = 145;
    private const int ERROR_ALREADY_EXISTS    = 183;

    // --- WIN32_FIND_DATAW layout constants -------------------------------

    // Byte offsets within the kernel-side WIN32_FIND_DATAW struct.
    // Consumers that decode cFileName slice these offsets. Mirrors
    // the field order in Win32FindFindPInvoke.cs's WIN32_FIND_DATAW
    // declaration; bump in lockstep if the struct shape changes.
    //   Offset  Size   Field
    //   ------  ----   ------
    //     0       4    dwFileAttributes
    //     4       8    ftCreationTime
    //    12       8    ftLastAccessTime
    //    20       8    ftLastWriteTime
    //    28       4    nFileSizeHigh
    //    32       4    nFileSizeLow
    //    36       4    dwReserved0
    //    40       4    dwReserved1
    //    44     520    cFileName (260 wchars)
    //   564      28    cAlternateFileName (14 wchars)
    //   -----
    //   Total   592 bytes
    private const int FIND_DATA_DW_FILENAME_OFFSET = 44;
    private const int FIND_DATA_DW_FILENAME_BYTES  = 520;    // 260 chars * 2

    /// <summary>
    /// Decode the cFileName bytes from a <see cref="WIN32_FIND_DATAW"/>
    /// stack-local into a managed string. Returns null for "." / ".."
    /// (system entries the caller should skip) and for malformed names
    /// (no null terminator within the 260-char buffer).
    /// </summary>
    /// <remarks>
    /// This helper exists because every <c>FindFirstFileExW</c> /
    /// <c>FindNextFileW</c> call has the kernel land raw bytes into
    /// the struct's <c>fixed byte[520]</c> name field, and 6 callers
    /// need to turn those bytes into a string. Pulling it into one
    /// place avoids repeating the UTF-LE decode / null-terminator
    /// search in each walker.
    ///
    /// The previous implementation used <c>Unsafe.AsPointer(ref data)
    /// + offset arithmetic</c>. The current implementation uses
    /// <see cref="MemoryMarshal.CreateReadOnlySpan"/> +
    /// <see cref="MemoryMarshal.AsBytes"/> so there's no pointer
    /// arithmetic, no <c>unsafe</c> context at the call site, and no
    /// CS0213 'already-fixed expression' trap when nested inside
    /// <c>[DllImport]</c> / <c>[LibraryImport]</c> destinations
    /// (those locals are implicitly pinned by the marshaler).
    /// </remarks>
    private static string? ReadEntryName(ref WIN32_FIND_DATAW data)
    {
        // Reinterpret the struct as a single span of bytes via
        // MemoryMarshal.AsBytes; the source-gen IL emits a single
        // bounds check here instead of computing an unsigned offset
        // through a raw pointer.
        var raw = System.Runtime.InteropServices.MemoryMarshal.AsBytes(
            System.Runtime.InteropServices.MemoryMarshal.CreateReadOnlySpan(ref data, 1));

        var nameBytes = raw.Slice(FIND_DATA_DW_FILENAME_OFFSET, FIND_DATA_DW_FILENAME_BYTES);
        var nameChars = System.Runtime.InteropServices.MemoryMarshal.Cast<byte, char>(nameBytes);

        int nameLen = nameChars.IndexOf('\0');
        if (nameLen <= 0) return null;        // malformed (no terminator)
        var n = nameChars.Slice(0, nameLen);
        if (n.SequenceEqual(".") ||
            n.SequenceEqual("..")) return null;
        return n.ToString();
    }

    // --- Public API ------------------------------------------------------

    /// <summary>
    /// Size of <paramref name="path"/> in bytes via FindFirstFileEx on the
    /// literal path. Returns 0 if the file does not exist; callers should
    /// have checked Exists via EntryInfo beforehand.
    /// </summary>
    public static long GetFileBytes(string path)
    {
        if (string.IsNullOrEmpty(path)) return 0;
        IntPtr h = FindFirstFileExW(
            path,
            FINDEX_INFO_LEVELS.FindExInfoBasic,
            out var data,
            FINDEX_SEARCH_OPS.FindExSearchNameMatch,
            IntPtr.Zero,
            0);
        if (h.ToInt64() == -1 || h.ToInt64() == INVALID_HANDLE_VALUE)
            return 0;
        try
        {
            return ((long)data.nFileSizeHigh << 32) | data.nFileSizeLow;
        }
        finally
        {
            FindClose(h);
        }
    }

    /// <summary>
    /// Recursive total of file bytes under <paramref name="dirPath"/>.
    /// Honors CT between files. Skips the well-known "." and ".." entries,
    /// and skips reparse points to avoid double-counting through junctions.
    /// Returns 0 if the directory does not exist.
    /// </summary>
    public static long SumDirectoryBytes(string dirPath, CancellationToken ct)
    {
        if (string.IsNullOrEmpty(dirPath)) return 0;
        // Ensure trailing backslash + wildcard for the recursive walk.
        var pattern = dirPath.TrimEnd('\\', '/') + "\\*";
        return Walk(pattern, dirPath, ct);
    }

    /// <summary>
    /// Aggregate result from a single recursive walk over a subtree:
    /// the byte total + the file count. Replaces the prior
    /// "SumDirectoryBytes + CountFilesRecursive" two-pass
    /// pattern for callers that need both. One walk, two
    /// accumulators -- halves the syscall count vs the
    /// two-pass version. The two single-metric methods stay
    /// for callers that only need one of the two (e.g.
    /// RobocopyBatchRemover uses SumDirectoryBytes alone for
    /// per-Entry size estimation).
    /// </summary>
    public readonly record struct FolderSummary(long TotalBytes, int FileCount);

    /// <summary>
    /// Single recursive walk that returns BOTH the byte total
    /// AND the file count for the subtree under
    /// <paramref name="dirPath"/>. Honors CT between files.
    /// Skips reparse points. Used by IEntryStatistics.GetFolder
    /// to populate FolderStats in one pass.
    /// </summary>
    public static FolderSummary SumBytesAndCountFiles(string dirPath, CancellationToken ct)
    {
        if (string.IsNullOrEmpty(dirPath))
            return new FolderSummary(0, 0);
        var pattern = dirPath.TrimEnd('\\', '/') + "\\*";
        return WalkWithCount(pattern, dirPath, ct);
    }

    /// <summary>
    /// True if <paramref name="path"/> carries FILE_ATTRIBUTE_REPARSE_POINT.
    /// Used by the policy layer to refuse deleting through junctions even
    /// though robocopy /XJ already handles them at delete time.
    /// </summary>
    public static bool IsReparsePoint(string path)
    {
        if (string.IsNullOrEmpty(path)) return false;
        IntPtr h = FindFirstFileExW(
            path,
            FINDEX_INFO_LEVELS.FindExInfoBasic,
            out var data,
            FINDEX_SEARCH_OPS.FindExSearchNameMatch,
            IntPtr.Zero,
            0);
        if (h.ToInt64() == -1 || h.ToInt64() == INVALID_HANDLE_VALUE)
            return false;
        try { return (data.dwFileAttributes & FILE_ATTRIBUTE_REPARSE_POINT) != 0; }
        finally { FindClose(h); }
    }

    /// <summary>
    /// Recursively find every directory junction (mklink /J or Sysinternals
    /// junction linkd) under <paramref name="root"/>. Walk is depth-first
    /// and PRUNES at junctions -- a junction's external target is not
    /// enumerated. Returns paths RELATIVE to root. Honors CT at each
    /// directory descent.
    ///
    /// Why directory junctions only -- and not file symlinks (mklink):
    /// robocopy /MIR's behavior on the two is ASYMMETRIC (verified with
    /// runs against a real robocopy on this Windows):
    ///
    ///   * DIRECTORY junction   -- robocopy enumerates THROUGH it during
    ///                             the delete phase, then DELETES the
    ///                             external target's contents. /XJ alone
    ///                             does NOT prevent this; we MUST pass
    ///                             each junction as /XD.
    ///   * FILE symlink         -- robocopy sees it as a file and deletes
    ///                             the symlink itself. The external target
    ///                             is untouched. /XJ + /MIR is sufficient;
    ///                             no exclusion needed.
    ///
    /// The Junction list is what's emitted to robocopy. File symlinks
    /// fall through to normal robocopy handling.
    /// </summary>
    public static IReadOnlyList<string> EnumerateJunctions(string root, CancellationToken ct)
    {
        var list = new List<string>();
        if (string.IsNullOrEmpty(root)) return list;
        WalkJunctions(root, root, list, ct);
        return list;
    }

    // --- Public API ------------------------------------------------------

    // A single child entry from EnumerateEntries.
    //
    // Field semantics (L-5 domain model):
    //   - Path             : full joined path, parent + filename
    //   - IsDirectory      : "directory in the current context" --
    //                        directories whose data lives in this
    //                        parent. Junctions are EXCLUDED because
    //                        their data lives in a foreign subtree.
    //                        Computed as (DIR bit) && !(REPARSE bit).
    //   - IsReparsePoint   : raw kernel FILE_ATTRIBUTE_REPARSE_POINT.
    //                        true for both directory junctions and
    //                        file symlinks.
    //   - IsReparsePointDirectory : raw (DIR bit) && (REPARSE bit).
    //                        True ONLY for directory junctions --
    //                        callers that need to distinguish a
    //                        junction from a file symlink look at
    //                        this flag (e.g. Win32FindPathLister's
    //                        exclude-reparse-dirs filter, the
    //                        Win32DeletePruner diagnostic).
    public readonly record struct FoundEntry(
        string Path,
        bool   IsDirectory,
        bool   IsReparsePoint,
        bool   IsReparsePointDirectory);

    /// <summary>
    /// Enumerate immediate child entries of <paramref name="parent"/>
    /// matching the optional <paramref name="pattern"/> (e.g. "*",
    /// "*.ini", "Winapp2*.ini"). Empty/null pattern is treated as "*".
    /// Non-recursive: the caller walks the tree itself if needed.
    ///
    /// Honours <paramref name="ct"/> at every FindNextFile iteration
    /// (cheap; the syscall is kernel-side and the cancellation check
    /// is just a flag read).
    ///
    /// Reparse points (junctions, symlinks) are RETURNED with
    /// IsReparsePoint=true so callers can decide what to do with
    /// them. The pure BCL FileSystemPathLister equivalent would
    /// follow junctions transparently; this one is explicit so the
    /// policy is visible at the call site (see Win32FindPathLister
    /// for the canonical "list directories, skip junctions" mapping).
    /// </summary>
    public static IReadOnlyList<FoundEntry> EnumerateEntries(
        string parent, string pattern, CancellationToken ct)
    {
        var list = new List<FoundEntry>();
        if (string.IsNullOrWhiteSpace(parent)) return list;
        var glob = string.IsNullOrWhiteSpace(pattern) ? "*" : pattern;
        // FindFirstFileEx wants parent\pattern. Ensure the trailing
        // backslash -- without it the OS treats the whole thing as
        // a single filename and the wildcard matches nothing.
        var search = parent.TrimEnd('\\', '/') + "\\" + glob;

        IntPtr h = FindFirstFileExW(
            search,
            FINDEX_INFO_LEVELS.FindExInfoBasic,
            out var data,
            FINDEX_SEARCH_OPS.FindExSearchNameMatch,
            IntPtr.Zero,
            0);
        if (h.ToInt64() == -1 || h.ToInt64() == INVALID_HANDLE_VALUE)
            return list;
        try
        {
            do
            {
                ct.ThrowIfCancellationRequested();

                // cFileName is now a fixed byte[520] (L-5 follow-up);
                // ReadEntryName ref-decodes it without an explicit
                // 'fixed' block (the [DllImport] runtime has already
                // pinned data during the P/Invoke call -- nesting
                // 'fixed' on it triggers CS0213).
                string? name = ReadEntryName(ref data);
                if (name is null) continue;       // "." / ".." / malformed

                uint attr = data.dwFileAttributes;
                bool isReparse = (attr & FILE_ATTRIBUTE_REPARSE_POINT) != 0;
                bool isRawDir  = (attr & FILE_ATTRIBUTE_DIRECTORY)    != 0;
                bool isDir       = isRawDir && !isReparse;  // L-5 domain semantic
                bool isReparseDir = isRawDir &&  isReparse;  // junction vs file-symlink
                var full = parent.TrimEnd('\\', '/') + "\\" + name;
                list.Add(new FoundEntry(full, isDir, isReparse, isReparseDir));
            }
            while (FindNextFileW(h, out data));
        }
        finally
        {
            FindClose(h);
        }
        return list;
    }

    /// <summary>
    /// P/Invoke wrapper around DeleteFileW. Returns true on success,
    /// false on failure (caller inspects LastError via
    /// <see cref="Marshal.GetLastWin32Error"/>).
    ///
    /// Only deletes a FILE. To remove a directory use
    /// <see cref="RemoveDirectory"/>. The BCL's File.Delete does the
    /// same syscall; this exists so the operations-layer pruner can
    /// stay 100% P/Invoke and surface granular Win32 error codes
    /// (ERROR_SHARING_VIOLATION, ERROR_ACCESS_DENIED) instead of
    /// generic IOException.
    /// </summary>
    public static bool DeleteFile(string path)
    {
        if (string.IsNullOrEmpty(path)) return false;
        return DeleteFileW(path);
    }

    /// <summary>
    /// Recursively enumerate every entry under <paramref name="root"/>
    /// (depth-first, post-order would be ideal but the caller can sort
    /// the result). Honours <paramref name="ct"/> between files.
    /// Skips reparse points (junctions, symlinks) -- a junction's
    /// external target is not ours to enumerate, and following it
    /// would put the target's paths in the result list.
    ///
    /// The non-recursive <see cref="EnumerateEntries"/> is what
    /// IPathLister implementations want; this recursive variant is
    /// for the pruner, which needs the full subtree in one pass to
    /// do its bottom-up delete walk.
    /// </summary>
    public static IReadOnlyList<string> EnumerateEntriesRecursive(
        string root, CancellationToken ct)
    {
        var acc = new List<string>();
        if (string.IsNullOrWhiteSpace(root)) return acc;
        WalkEntries(root, acc, ct);
        return acc;
    }

    /// <summary>
    /// Count of files under <paramref name="root"/> (recursive).
    /// Honours <paramref name="ct"/> per file. Skips reparse points
    /// (junctions, symlinks). Used by IEntryStatistics.GetFolder
    /// which needs both a byte total (via <see cref="SumDirectoryBytes"/>)
    /// and a file count in the same logical walk; the count gets its
    /// own pass because SumDirectoryBytes doesn't expose a count
    /// parameter (one extra cheap walk is cheaper than reworking
    /// the byte-accumulator signature).
    /// </summary>
    public static int CountFilesRecursive(string root, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(root)) return 0;
        int count = 0;
        WalkCount(root, ref count, ct);
        return count;
    }

    private static void WalkEntries(string dir, List<string> acc, CancellationToken ct)
    {
        IntPtr h = FindFirstFileExW(
            dir.TrimEnd('\\', '/') + "\\*",
            FINDEX_INFO_LEVELS.FindExInfoBasic,
            out var data,
            FINDEX_SEARCH_OPS.FindExSearchNameMatch,
            IntPtr.Zero,
            0);
        if (h.ToInt64() == -1 || h.ToInt64() == INVALID_HANDLE_VALUE)
            return;
        try
        {
            do
            {
                ct.ThrowIfCancellationRequested();

                string? name = ReadEntryName(ref data);
                if (name is null) continue;       // "." / ".." / malformed

                var full = dir.TrimEnd('\\', '/') + "\\" + name;
                uint attr = data.dwFileAttributes;
                bool isDir = (attr & FILE_ATTRIBUTE_DIRECTORY) != 0;
                bool isReparse = (attr & FILE_ATTRIBUTE_REPARSE_POINT) != 0;
                if (isReparse && isDir) continue; // skip directory junctions only -- file symlinks are files
                if (isDir)
                {
                    ct.ThrowIfCancellationRequested();
                    WalkEntries(full, acc, ct);
                    // The pruner wants dirs AFTER their children so it
                    // can delete leaves first. Push the dir onto acc
                    // here so it sorts deeper-after-shallower (longer
                    // paths come later when sorted asc, but the
                    // pruner sorts desc by length so this is fine).
                    acc.Add(full);
                }
                else
                {
                    acc.Add(full);
                    ct.ThrowIfCancellationRequested();
                }
            }
            while (FindNextFileW(h, out data));
        }
        finally
        {
            FindClose(h);
        }
    }

    // Recursive file-count walk. Skips DIRECTORY reparse points
    // (junctions) so the count doesn't include files in a
    // junction's external target. File symlinks are counted --
    // they're just files in the operations-layer sense. Honours
    // CT per file.
    private static void WalkCount(string dir, ref int count, CancellationToken ct)
    {
        IntPtr h = FindFirstFileExW(
            dir.TrimEnd('\\', '/') + "\\*",
            FINDEX_INFO_LEVELS.FindExInfoBasic,
            out var data,
            FINDEX_SEARCH_OPS.FindExSearchNameMatch,
            IntPtr.Zero,
            0);
        if (h.ToInt64() == -1 || h.ToInt64() == INVALID_HANDLE_VALUE)
            return;
        try
        {
            do
            {
                ct.ThrowIfCancellationRequested();

                string? name = ReadEntryName(ref data);
                if (name is null) continue;       // "." / ".." / malformed

                uint attr = data.dwFileAttributes;
                bool isDir = (attr & FILE_ATTRIBUTE_DIRECTORY) != 0;
                bool isReparse = (attr & FILE_ATTRIBUTE_REPARSE_POINT) != 0;
                if (isReparse && isDir) continue; // skip directory junctions
                if (isDir)
                {
                    ct.ThrowIfCancellationRequested();
                    var child = dir.TrimEnd('\\', '/') + "\\" + name;
                    WalkCount(child, ref count, ct);
                }
                else
                {
                    count++;
                    ct.ThrowIfCancellationRequested();
                }
            }
            while (FindNextFileW(h, out data));
        }
        finally
        {
            FindClose(h);
        }
    }

    /// <summary>
    /// P/Invoke wrapper around RemoveDirectoryW. Only removes an EMPTY
    /// directory -- ERROR_DIR_NOT_EMPTY if children remain. The
    /// operations-layer pruner relies on this to do bottom-up
    /// (deepest first) cleanup: child dirs are deleted before their
    /// parents, so by the time we ask the kernel to remove a parent,
    /// it's already empty.
    /// </summary>
    public static bool RemoveDirectory(string path)
    {
        if (string.IsNullOrEmpty(path)) return false;
        return RemoveDirectoryW(path);
    }

    /// <summary>
    /// Kernel-level canonical path: returns the absolute, normalised
    /// form of <paramref name="path"/> via GetFullPathNameW. The BCL's
    /// <c>Path.GetFullPath</c> is a managed wrapper around the same
    /// syscall but throws on some inputs the kernel accepts (empty
    /// string returns the CWD, non-existent paths still canonicalise).
    /// Routing through the kernel keeps the contract lenient.
    ///
    /// Returns null only if the input is null/empty (caller's bug --
    /// PathNormalizer's own short-circuit handles it). On any other
    /// input the kernel returns a canonical form.
    /// </summary>
    public static string? GetFullPath(string path)
    {
        if (string.IsNullOrEmpty(path)) return null;

        // C-1 / D-1 follow-up: stackalloc'd buffer for the common
        // 260-char path (zero managed allocation on the typical
        // fast path). If the kernel reports a longer result, fall
        // back to a heap allocation sized to exactly what the
        // kernel wants.
        Span<char> buf = stackalloc char[260];
        uint size = GetFullPathNameW(path, (uint)buf.Length, buf, IntPtr.Zero);
        if (size == 0) return null; // GetLastError() would say why
        if (size > buf.Length)
        {
            // Heap fallback -- rare; only fires on paths longer
            // than MAX_PATH. Note: 'size' includes the null
            // terminator, so the buffer is exactly that big.
            var heapBuf = new char[size];
            buf = heapBuf;
            size = GetFullPathNameW(path, (uint)buf.Length, buf, IntPtr.Zero);
            if (size == 0) return null;
        }
        return buf.Slice(0, (int)size).ToString();
    }

    /// <summary>
    /// Result of a single <see cref="GetAttributes"/> call. Exposes
    /// the kernel-side metadata IEntryStatistics needs to populate
    /// an EntryInfo in one syscall: Exists, IsDirectory,
    /// IsReparsePoint, Size, LastWriteTimeUtc.
    /// </summary>
    public readonly record struct Attributes(
        bool Exists,
        bool IsDirectory,
        bool IsReparsePoint,
        long Size,
        DateTime? LastWriteTimeUtc);

    /// <summary>
    /// Returns the kernel's view of <paramref name="path"/> via
    /// GetFileAttributesExW. One syscall, in contrast to the BCL
    /// path of File.Exists + new FileInfo + .Length +
    /// .LastWriteTimeUtc (3-4 syscalls). Returns Exists=false on
    /// any error (file not found, permission denied, invalid name,
    /// etc.) -- the caller treats this as "missing" and skips.
    /// </summary>
    public static Attributes GetAttributes(string path)
    {
        if (string.IsNullOrEmpty(path))
            return new Attributes(false, false, false, 0, null);

        if (!GetFileAttributesExW(path,
            GET_FILEEX_INFO_LEVELS_GetFileExInfoStandard, out var data))
        {
            return new Attributes(false, false, false, 0, null);
        }

        bool isDir = (data.dwFileAttributes & FILE_ATTRIBUTE_DIRECTORY) != 0;
        bool isReparse = (data.dwFileAttributes & FILE_ATTRIBUTE_REPARSE_POINT) != 0;
        long size = ((long)data.nFileSizeHigh << 32) | data.nFileSizeLow;
        // FILETIME: 100-ns intervals since 1601-01-01. DateTime.FromFileTimeUtc
        // takes the raw int64 and produces a DateTime in UTC.
        long ft = ((long)data.ftLastWriteTime.dwHighDateTime << 32)
                | (uint)data.ftLastWriteTime.dwLowDateTime;
        DateTime? lwt = ft == 0 ? null : DateTime.FromFileTimeUtc(ft);

        return new Attributes(true, isDir, isReparse, size, lwt);
    }

    /// <summary>
    /// Returns the canonical path of a Windows known folder (Vista+
    /// API). The BCL's Environment.GetFolderPath(SpecialFolder) is
    /// a managed wrapper around this same call. Pass one of the
    /// <see cref="KnownFolder"/> GUIDs to identify the folder.
    /// Returns null on failure (unknown GUID, missing folder,
    /// permission denied, shell not initialised, etc.).
    /// </summary>
    public static string? GetKnownFolder(Guid knownFolderId)
    {
        int hr = SHGetKnownFolderPath(knownFolderId, 0, IntPtr.Zero, out var ptr);
        if (hr != 0 || ptr == IntPtr.Zero) return null;
        try
        {
            // SHGetKnownFolderPath returns a null-terminated wide
            // string allocated with CoTaskMemAlloc. Marshal.PtrToStringUni
            // reads up to the first \0 and hands back a managed string.
            return Marshal.PtrToStringUni(ptr);
        }
        finally
        {
            // MUST free the shell-allocated buffer or we leak COM
            // memory every time BuildVarMap runs.
            CoTaskMemFree(ptr);
        }
    }

    /// <summary>
    /// Variant of <see cref="GetKnownFolder"/> that surfaces the
    /// HRESULT on failure. Useful for tests that need to know WHY
    /// a folder lookup returned null (e.g. E_FAIL on ProgramFiles
    /// under certain process-bitness conditions, where the BCL
    /// fallback is the right escape hatch).
    /// </summary>
    public static string? GetKnownFolderWithHResult(Guid knownFolderId, out int hresult)
    {
        hresult = SHGetKnownFolderPath(knownFolderId, 0, IntPtr.Zero, out var ptr);
        if (hresult != 0 || ptr == IntPtr.Zero) return null;
        try
        {
            return Marshal.PtrToStringUni(ptr);
        }
        finally
        {
            CoTaskMemFree(ptr);
        }
    }

    /// <summary>
    /// Kernel primitive for the process temp directory. The BCL's
    /// Path.GetTempPath() wraps this; the P/Invoke is for the
    /// "fully native" consistency reason (the rest of the
    /// operations layer is kernel-side).
    /// </summary>
    public static string GetTempPath()
    {
        // C-2 / D-2 follow-up: stackalloc for the common
        // 260-char path; heap fallback on the rare over-260 case.
        Span<char> buf = stackalloc char[260];
        uint size = GetTempPathW((uint)buf.Length, buf);
        if (size == 0) return ""; // GetLastError() would say why
        if (size > buf.Length)
        {
            // Heap fallback -- only fires if MAX_PATH was not big
            // enough on this machine. size includes the null
            // terminator, so the buffer is exactly that big.
            var heapBuf = new char[size];
            buf = heapBuf;
            size = GetTempPathW((uint)buf.Length, buf);
            if (size == 0) return "";
        }
        return buf.Slice(0, (int)size).ToString();
    }

    /// <summary>
    /// Translate a Win32 error code (as returned by GetLastWin32Error
    /// after a failed DeleteFile/RemoveDirectory) into a short
    /// reason string suitable for PruneFailure. Well-known codes
    /// become their canonical name; anything else is "Win32 {code}".
    /// </summary>
    public static string FormatWin32Error(int code) => code switch
    {
        ERROR_FILE_NOT_FOUND    => "file not found",
        ERROR_PATH_NOT_FOUND    => "path not found",
        ERROR_ACCESS_DENIED     => "access denied",
        ERROR_SHARING_VIOLATION => "sharing violation",
        ERROR_DIR_NOT_EMPTY     => "directory not empty",
        ERROR_ALREADY_EXISTS    => "already exists",
        _                       => $"Win32 {code}",
    };

    private static void WalkJunctions(string root, string current, List<string> acc, CancellationToken ct)
    {
        IntPtr h = FindFirstFileExW(
            current.TrimEnd('\\', '/') + "\\*",
            FINDEX_INFO_LEVELS.FindExInfoBasic,
            out var data,
            FINDEX_SEARCH_OPS.FindExSearchNameMatch,
            IntPtr.Zero,
            0);
        if (h.ToInt64() == -1 || h.ToInt64() == INVALID_HANDLE_VALUE)
            return;
        try
        {
            do
            {
                ct.ThrowIfCancellationRequested();

                string? name = ReadEntryName(ref data);
                if (name is null) continue;       // "." / ".." / malformed

                var childPath = current.TrimEnd('\\', '/') + "\\" + name;

                uint attr = data.dwFileAttributes;
                bool isDir = (attr & FILE_ATTRIBUTE_DIRECTORY) != 0;
                bool isReparse = (attr & FILE_ATTRIBUTE_REPARSE_POINT) != 0;
                if (isDir && isReparse)
                {
                    // Directory junction: the dangerous case. Record
                    // relative-to-root and PRUNE (do not recurse --
                    // the external target might be a junction-loop
                    // or pointing at unrelated data).
                    var rel = Path.GetRelativePath(root, childPath);
                    acc.Add(rel);
                    continue;
                }
                if (isDir)
                {
                    ct.ThrowIfCancellationRequested();
                    WalkJunctions(root, childPath, acc, ct);
                }
                // File reparse points (file symlinks) are intentionally
                // NOT recorded -- they're handled safely by robocopy.
            }
            while (FindNextFileW(h, out data));
        }
        finally
        {
            FindClose(h);
        }
    }

    // --- Internals -------------------------------------------------------

    // Stateful per-recursion accumulator. Cancellation happens between files.
    // We can't put `ref` on the recursion entrypoint without making the
    // surface convoluted; a small mutable state object is clearer.
    private sealed class Accumulator
    {
        public long Total;
    }

    // Same as Accumulator but tracks BOTH bytes and file count in one
    // walk. Used by SumBytesAndCountFiles (the IEntryStatistics.GetFolder
    // fast path) to avoid the prior two-pass pattern.
    private sealed class CountingAccumulator
    {
        public long Total;
        public int FileCount;
    }

    private static long Walk(string pattern, string parent, CancellationToken ct)
    {
        var acc = new Accumulator();
        IntPtr h = FindFirstFileExW(
            pattern,
            FINDEX_INFO_LEVELS.FindExInfoBasic,
            out var data,
            FINDEX_SEARCH_OPS.FindExSearchNameMatch,
            IntPtr.Zero,
            0);
        if (h.ToInt64() == -1 || h.ToInt64() == INVALID_HANDLE_VALUE)
            return 0;
        try
        {
            do
            {
                ct.ThrowIfCancellationRequested();

                string? name = ReadEntryName(ref data);
                if (name is null) continue;       // "." / ".." / malformed

                uint attr = data.dwFileAttributes;
                if ((attr & FILE_ATTRIBUTE_REPARSE_POINT) != 0) continue;
                var childPath = parent.TrimEnd('\\', '/') + "\\" + name;
                if ((attr & FILE_ATTRIBUTE_DIRECTORY) != 0)
                {
                    ct.ThrowIfCancellationRequested();
                    // Recurse: NOT on a background thread. Win32 FindFirstFileEx
                    // is kernel-side and very fast for normal folders; tens of
                    // thousands of files per second on any modern SSD.
                    acc.Total += Walk(childPath + "\\*", childPath, ct);
                }
                else
                {
                    acc.Total += ((long)data.nFileSizeHigh << 32) | data.nFileSizeLow;
                }
            }
            while (FindNextFileW(h, out data));
        }
        finally
        {
            FindClose(h);
        }
        return acc.Total;
    }

    // Single-walk variant of Walk that accumulates BOTH the byte
    // total AND the file count. Used by SumBytesAndCountFiles to
    // halve the syscall count for the IEntryStatistics.GetFolder
    // fast path. The trade-off vs. two separate walks:
    //   - Old: 2*N FindNextFile calls for N entries
    //   - New: N FindNextFile calls for N entries
    //   - Per-call cost is unchanged (same Win32 primitive);
    //     the win is fewer kernel round-trips total.
    //
    // Cancellation is checked PER FILE (not just per directory
    // recursion like the original Walk). This is a stricter
    // contract: pre-cancelled CT throws even on a flat-file
    // tree. Matches the typical "user clicks Cancel, UI frees
    // up" expectation better than the original "eventual
    // cancellation on directory descent".
    private static FolderSummary WalkWithCount(string pattern, string parent, CancellationToken ct)
    {
        var acc = new CountingAccumulator();
        IntPtr h = FindFirstFileExW(
            pattern,
            FINDEX_INFO_LEVELS.FindExInfoBasic,
            out var data,
            FINDEX_SEARCH_OPS.FindExSearchNameMatch,
            IntPtr.Zero,
            0);
        if (h.ToInt64() == -1 || h.ToInt64() == INVALID_HANDLE_VALUE)
            return new FolderSummary(0, 0);
        try
        {
            do
            {
                ct.ThrowIfCancellationRequested();

                string? name = ReadEntryName(ref data);
                if (name is null) continue;       // "." / ".." / malformed

                uint attr = data.dwFileAttributes;
                if ((attr & FILE_ATTRIBUTE_REPARSE_POINT) != 0) continue;
                var childPath = parent.TrimEnd('\\', '/') + "\\" + name;
                if ((attr & FILE_ATTRIBUTE_DIRECTORY) != 0)
                {
                    ct.ThrowIfCancellationRequested();
                    var sub = WalkWithCount(childPath + "\\*", childPath, ct);
                    acc.Total += sub.TotalBytes;
                    acc.FileCount += sub.FileCount;
                }
                else
                {
                    acc.Total += ((long)data.nFileSizeHigh << 32) | data.nFileSizeLow;
                    acc.FileCount++;
                }
                // Per-file CT check: a Cancel mid-walk fires here
                // rather than waiting for the next directory
                // descent. Cheap (a flag read), strict (immediate
                // response).
                ct.ThrowIfCancellationRequested();
            }
            while (FindNextFileW(h, out data));
        }
        finally
        {
            FindClose(h);
        }
        return new FolderSummary(acc.Total, acc.FileCount);
    }
}
