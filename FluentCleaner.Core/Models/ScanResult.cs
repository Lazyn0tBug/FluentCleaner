namespace FluentCleaner.Models;

/* One ScanResult per entry always. "Analyze All" just creates a list of these.
   After scanning, im passing it straight into CleaningService.Clean to delete everything. */
public class ScanResult
{
    public CleanerEntry Entry { get; set; } = null!;                        // The entry that was analyzed; used after cleaning for REMOVESELF logic.
    public List<string> FilesToDelete { get; set; } = new();                // Absolute file paths collected during analysis that are safe to delete.
    public List<RegistryItemToDelete> RegistryToDelete { get; set; } = new(); // Registry keys/values collected during analysis that are safe to delete.
    public long TotalBytes { get; set; }                                    // Sum of file sizes at scan time, updated incrementally as files are found.
    public string FormattedSize => FormatBytes(TotalBytes);                 // Just the human-readable size string (e.g. "1.2 MB") derived from TotalBytes.

    // Round 6.1c: per-file size cache, populated by CleaningService as
    // it computes each file's size on disk. Drives the "size fills in
    // per-file" UI behavior — see SizeProgress. Keys are absolute file
    // paths (same as FilesToDelete). Sum of all values must equal
    // TotalBytes; consumers can rely on that invariant.
    public Dictionary<string, long> SizeByFile { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    public static string FormatBytes(long bytes)
    {
        if (bytes < 1024) return $"{bytes} B";
        if (bytes < 1024L * 1024) return $"{bytes / 1024.0:F1} KB";
        if (bytes < 1024L * 1024 * 1024) return $"{bytes / (1024.0 * 1024):F1} MB";
        return $"{bytes / (1024.0 * 1024 * 1024):F2} GB";
    }
}

// Round 6.1c: streaming per-file size report from CleaningService.AnalyzeAsync.
// Yielded once per file after the size syscall returns. View subscribes via
// IProgress<SizeProgress> and updates the matching ScanResultLine live —
// list renders immediately, sizes fill in as the disk responds.
public record SizeProgress(string Path, long SizeBytes);

/* Describes a single registry key or value to delete.
   If ValueName is null the entire key tree is removed; otherwise only that value is deleted. */
public class RegistryItemToDelete
{
    public string KeyPath { get; set; } = "";       // Full registry path, e.g. "HKCU\Software\Microsoft\Windows\Foo".
    public string? ValueName { get; set; }          // If set, only this named value under KeyPath is deleted.
    public bool IsDeleteKey => ValueName == null;   // True when the whole key (not just a value) is targeted for deletion.

    public override string ToString() =>
        ValueName != null ? $"{KeyPath} → {ValueName}" : KeyPath;
}

// Round 6.6: per-path detail record. Computed lazily on click via
// ICleaningService.AnalyzePathAsync; cached in
// CleanerPageViewModel._pathEntries so subsequent clicks are instant.
// ChildCount deliberately omitted — folder enumeration is a separate
// drill-down (Phase E), keeping this lightweight.
public record PathEntry(
    string Path,
    bool   IsFile,
    bool   IsDirectory,
    long   SizeBytes);
