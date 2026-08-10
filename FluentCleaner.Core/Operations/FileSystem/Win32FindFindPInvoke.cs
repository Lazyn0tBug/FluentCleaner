using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace FluentCleaner.Operations.FileSystem;

// P2-B (L-5 review): SRP split. This partial owns the "find first file /
// find next file / find close / get attributes" P/Invoke surface and its
// support types -- everything that the FindExInfoBasic kernel query
// needs to enumerate a directory's children.
//
// The remaining P/Invoke surface (delete ops, GetFullPathNameW,
// SHGetKnownFolderPath, GetTempPathW, CoTaskMemFree) stays in
// Win32Find.cs because those are differently categorised kernel
// primitives, not part of the directory-walk machinery. Splitting out
// only the FindEx subset keeps the cohesion high (one purpose: open a
// find handle and walk it) without over-spitting (delete / path APIs
// are unrelated and sit elsewhere).
//
// All declarations here are private to the Win32Find partial. The
// public API surfaces live in Win32Find.cs (and Win32Find.ZeroAlloc.cs
// for the LowAlloc byte-buffer variant).

public static partial class Win32Find
{
    // --- Kernel ABI constants -----------------------------------------

    private const uint INVALID_HANDLE_VALUE       = 0xFFFFFFFFu;
    private const uint FILE_ATTRIBUTE_DIRECTORY   = 0x10;
    private const uint FILE_ATTRIBUTE_REPARSE_POINT = 0x400;

    // FindExInfoBasic is the only INFDEX_INFO_LEVELS we use; the kernel
    // reports only the bare minimum (file attributes + name + size)
    // for non-ResultReason FILE_ATTRIBUTE_REPARSE_POINT entries, which
    // is exactly what we need to construct FoundEntry.
    private enum FINDEX_INFO_LEVELS { FindExInfoBasic = 1 }
    private enum FINDEX_SEARCH_OPS { FindExSearchNameMatch = 0 }

    // --- WIN32_FIND_DATAW kernel layout --------------------------------

    // The [DllImport]/[LibraryImport] entry points below use this
    // struct as an 'out' parameter. Win32Find.ZeroAlloc.cs carries a
    // sibling set of declarations (FindFirstFileExLow /
    // FindNextFileLow) that take a [Out] byte[] instead, which lets
    // the LowAlloc visitor decode the same bytes without paying for a
    // per-call string marshal.
    //
    // L-5 follow-up: cFileName / cAlternateFileName are now 'fixed
    // byte[]' (raw UTF-16 LE bytes) instead of [MarshalAs(ByValTStr)]
    // string. The fixed-byte layout is what the
    // [LibraryImport] source-generator requires -- strings-as-buffer
    // is rejected at compile time. Trade-off: every consumer must
    // decode the UTF-16 bytes manually via MemoryMarshal.Cast<byte,
    // char> + IndexOf('\0') inside an 'unsafe' context. The legacy
    // [DllImport] runtime marshaler still handles this struct
    // correctly (the runtime pinning + layout match the kernel ABI);
    // we keep the runtime-safe declaration form until the next step
    // (LibraryImport + DisableRuntimeMarshalling).
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    // Kernel-side layout mirrored by struct fields below. Declared
    // `unsafe` because the source-gen source-generator requires
    // `fixed byte[]` for the name fields; the `unsafe` boundary is
    // private to the Win32Find partial and does NOT leak to public
    // callers. Public entry points (EnumerateEntries etc.) stay
    // safe -- the byte-level decoding lives inside ReadEntryName on
    // the same partial.
    private unsafe struct WIN32_FIND_DATAW
    {
        public uint dwFileAttributes;
        public System.Runtime.InteropServices.ComTypes.FILETIME ftCreationTime;
        public System.Runtime.InteropServices.ComTypes.FILETIME ftLastAccessTime;
        public System.Runtime.InteropServices.ComTypes.FILETIME ftLastWriteTime;
        public uint nFileSizeHigh;
        public uint nFileSizeLow;
        public uint dwReserved0;
        public uint dwReserved1;
        // 260 wchar primary name (520 bytes, UTF-16 LE on x64 Windows)
        public fixed byte cFileName[520];
        // 14 wchar 8.3 short name (28 bytes)
        public fixed byte cAlternateFileName[28];
    }

    // Companion struct for GetFileAttributesExW. Modelled alongside
    // WIN32_FIND_DATAW because both originate from the same kernel
    // query family.
    [StructLayout(LayoutKind.Sequential)]
    private struct WIN32_FILE_ATTRIBUTE_DATA
    {
        public uint dwFileAttributes;
        public System.Runtime.InteropServices.ComTypes.FILETIME ftCreationTime;
        public System.Runtime.InteropServices.ComTypes.FILETIME ftLastAccessTime;
        public System.Runtime.InteropServices.ComTypes.FILETIME ftLastWriteTime;
        public uint nFileSizeHigh;
        public uint nFileSizeLow;
    }

    // Single value the kernel recognises. Win32 returns 0 = standard
    // query; 1 = minimal attributes only; we want 0.
    private const uint GET_FILEEX_INFO_LEVELS_GetFileExInfoStandard = 0;

    // --- Find handle ops (struct-parameter flavours) -------------------

    // D-4 follow-up: now [LibraryImport] + out WIN32_FIND_DATAW.
    // Source-gen requires [assembly: DisableRuntimeMarshalling] to
    // accept 'fixed byte[]' members inside the struct; DRM is enabled
    // at the very end of Task D, immediately after all remaining
    // SetLastError=true sites have migrated.
    [LibraryImport("kernel32.dll", StringMarshalling = StringMarshalling.Utf16)]
    private static partial IntPtr FindFirstFileExW(
        string lpFileName,
        FINDEX_INFO_LEVELS fInfoLevelId,
        out WIN32_FIND_DATAW lpFindFileData,
        FINDEX_SEARCH_OPS fSearchOp,
        IntPtr lpSearchFilter,
        uint dwAdditionalFlags);

    [LibraryImport("kernel32.dll", StringMarshalling = StringMarshalling.Utf16, SetLastError = false)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool FindNextFileW(
        IntPtr hFindFile,
        out WIN32_FIND_DATAW lpFindFileData);

    // Source-gen path is fine for FindClose (no struct param). BOOL
    // (Win32 4-byte) requires the explicit MarshalAs hint under
    // LibraryImport even when DisableRuntimeMarshalling is on.
    [LibraryImport("kernel32.dll", SetLastError = false)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool FindClose(IntPtr hFindFile);

    // --- Find handle ops (byte-buffer flavours) ------------------------

    // (The byte-buffer variants of FindEx -- the
    // FindFirstFileExLow / FindNextFileLow / FindCloseLow trio that
    // backed L-5's [Out] byte[] + ArrayPool walker -- were retired
    // in D-5. The EnumerateEntriesZeroAlloc visitor now uses the
    // same out WIN32_FIND_DATAW path as EnumerateEntries. The
    // low-level entry points were private to this partial; the only
    // user was Win32Find.ZeroAlloc.cs. No comments retained: git
    // log + CHANGELOG.md capture the L-5 -> D-5 evolution.)

    // --- GetFileAttributesExW -------------------------------------------

    // Returns Exists / IsDirectory / IsReparsePoint / Size /
    // LastWriteTime in a SINGLE syscall (vs the 3-4 the BCL FileInfo
    // ctor takes).
    //
    // D-3 follow-up: now [LibraryImport]. The FILETIME struct fields
    // are POD (no managed reference), so source-gen accepts them
    // once DisableRuntimeMarshalling is enabled. Method name
    // matches the entry point so 'EntryPoint' is no longer needed.
    [LibraryImport("kernel32.dll", StringMarshalling = StringMarshalling.Utf16)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetFileAttributesExW(
        string lpFileName,
        uint fInfoLevelId,
        out WIN32_FILE_ATTRIBUTE_DATA lpFileInformation);

    // --- FindFirstFile error codes we surface ------------------------------

    private const int ERROR_FILE_NOT_FOUND = 2;
    private const int ERROR_NO_MORE_FILES  = 18;
}
