namespace FluentCleaner.Models;

// 8g.7: per-entry record in the last-scan cache. Captures
// enough state to render the Cleaner page (left entry list with
// size badges + right per-section results) without re-running
// the scan. Detailed file paths are not cached; they live in
// ScanResult and are re-collected on demand (or re-scanned).
//
// Serialized as `last-scan.json` next to `operations-store.json`.
// The cache is **read on startup** and **written after Analyze**.
// Stale entries (entry removed from Winapp2.ini) are filtered on
// load by matching against the freshly-parsed entries.
public sealed record LastScanEntry(
    // Mirror of the original Cleaner's identity fields. The
    // WinForms UI uses Name + Section to populate the left
    // panel; the rest is for the right panel's Results list.
    string Name,
    string Section,
    int LangSecRef,
    long TotalBytes,
    string FormattedSize,
    // Per-section result rows derived from the original scan.
    // Each ScanResultLine ties to a per-entry result; the count
    // is derived from ScanResult.FilesToDelete.Count + RegKeyEntry.
    List<ScanResultLine> ResultLines);
