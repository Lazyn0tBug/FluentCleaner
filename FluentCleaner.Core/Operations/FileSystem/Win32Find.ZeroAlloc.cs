using System.Runtime.InteropServices;

namespace FluentCleaner.Operations.FileSystem;

// Streaming variant of <see cref="EnumerateEntries"/> -- same source-gen
// out WIN32_FIND_DATAW path, but the caller receives a visitor
// callback per match instead of a materialised List<FoundEntry>.
// One allocation per entry (the joined Path string); the kernel
// struct lives on FindFirstFileExW's stack frame.

public static partial class Win32Find
{
    /// <summary>
    /// Per-entry callback walk over a single directory. Same kernel
    /// P/Invoke plumbing as <see cref="EnumerateEntries"/>; the
    /// visitor shape lets callers stream results without an
    /// intermediate <see cref="System.Collections.Generic.List{T}"/>.
    /// </summary>
    internal static void EnumerateEntriesZeroAlloc(
        string parent,
        string pattern,
        CancellationToken ct,
        Action<FoundEntry> visitor)
    {
        if (string.IsNullOrWhiteSpace(parent) || visitor is null) return;

        var glob = string.IsNullOrWhiteSpace(pattern) ? "*" : pattern;
        var search = parent.TrimEnd('\\', '/') + "\\" + glob;

        IntPtr hFind = FindFirstFileExW(
            search,
            FINDEX_INFO_LEVELS.FindExInfoBasic,
            out var data,
            FINDEX_SEARCH_OPS.FindExSearchNameMatch,
            IntPtr.Zero,
            0);

        if (hFind.ToInt64() == -1 || hFind.ToInt64() == INVALID_HANDLE_VALUE)
            return;

        try
        {
            do
            {
                ct.ThrowIfCancellationRequested();

                string? name = ReadEntryName(ref data);
                if (name is null) continue;

                uint attr = data.dwFileAttributes;
                bool isReparse = (attr & FILE_ATTRIBUTE_REPARSE_POINT) != 0;
                bool isRawDir  = (attr & FILE_ATTRIBUTE_DIRECTORY)    != 0;
                bool isDir       = isRawDir && !isReparse;  // L-5 domain semantic
                bool isReparseDir = isRawDir &&  isReparse;  // junction vs file-symlink

                string full = parent.TrimEnd('\\', '/') + "\\" + name;
                visitor(new FoundEntry(full, isDir, isReparse, isReparseDir));
            }
            while (FindNextFileW(hFind, out data));
        }
        finally
        {
            FindClose(hFind);
        }
    }
}
