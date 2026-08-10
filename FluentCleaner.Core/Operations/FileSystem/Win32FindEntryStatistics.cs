namespace FluentCleaner.Operations.FileSystem;

// IEntryStatistics backed by Win32 GetFileAttributesExW (via
// Win32Find.GetAttributes) for the cheap single-entry path, and
// the existing Win32 FindFirstFileExW walk for the recursive
// GetFolder path (via Win32Find.SumDirectoryBytes + a parallel
// count). Sister implementation to FileSystemEntryStatistics (BCL);
// the BCL one stays as the fallback for any future host without
// P/Invoke.
//
// Why a second implementation:
//   - The hot path here is GetEntry called once per Entry in a
//     cleaning batch. The BCL takes 3-4 syscalls (File.Exists +
//     FileInfo ctor + .Length + .LastWriteTimeUtc). The kernel's
//     GetFileAttributesExW returns all of that in ONE syscall.
//   - GetFolder's recursive sum is already on the Win32Find
//     primitive (SumDirectoryBytes skips reparse points
//     internally); this class just adds a file count to the
//     existing sum.
//
// The contract is IDENTICAL to FileSystemEntryStatistics:
//   - GetEntry: same EntryInfo shape, same Missing() handling
//   - GetFolder: same FolderStats shape, same cancellation policy
//   - All paths pass through PathNormalizer.Normalize so consumers
//     see the canonical form
public sealed class Win32FindEntryStatistics : IEntryStatistics
{
    public EntryInfo GetEntry(string path)
    {
        var normalized = PathNormalizer.Normalize(path ?? "");
        if (string.IsNullOrWhiteSpace(normalized))
            return EntryInfo.Missing("");

        var attr = Win32Find.GetAttributes(normalized);
        if (!attr.Exists)
            return EntryInfo.Missing(normalized);

        // Size is 0 for directories here -- callers needing the
        // recursive byte total MUST call GetFolder instead. This
        // matches FileSystemEntryStatistics' contract.
        long size = attr.IsDirectory ? 0 : attr.Size;

        return new EntryInfo(
            normalized,
            Exists: true,
            IsFile: !attr.IsDirectory,
            IsDirectory: attr.IsDirectory,
            Size: size,
            LastModifiedUtc: attr.LastWriteTimeUtc);
    }

    public FolderStats GetFolder(string path, CancellationToken ct)
    {
        // Honour pre-cancelled token before any IO. Without this,
        // a folder with 0 files would silently return an empty
        // FolderStats instead of throwing -- surprising for
        // callers that rely on cancellation as a fast-abort signal.
        ct.ThrowIfCancellationRequested();

        var normalized = PathNormalizer.Normalize(path ?? "");
        if (string.IsNullOrWhiteSpace(normalized))
            return FolderStats.Missing(normalized);

        var attr = Win32Find.GetAttributes(normalized);
        if (!attr.Exists || !attr.IsDirectory)
            return FolderStats.Missing(normalized);

        // Single recursive walk that returns BOTH the byte total
        // AND the file count. The previous implementation made
        // two separate walks (SumDirectoryBytes + CountFilesRecursive)
        // over the same subtree -- one walk halves the kernel
        // round-trips for the GetFolder call. The trade-off vs
        // the prior code is purely structural; observable output
        // is identical (existing parity tests cover this).
        var summary = new Win32Find.FolderSummary(0, 0);
        try
        {
            summary = Win32Find.SumBytesAndCountFiles(normalized, ct);
        }
        catch (UnauthorizedAccessException) { /* keep zeros */ }
        catch (IOException)                 { /* keep zeros */ }

        return new FolderStats(
            normalized, Exists: true, TotalBytes: summary.TotalBytes,
            FileCount: summary.FileCount, SubdirectoryCount: 0);
    }
}
