namespace FluentCleaner.Models;

// 8g.7 port (from WinUI 3 baseline 9828b3a): one row in the
// Cleaner page's right-panel Results list. Backs both the
// summary view and the per-entry drill-down. CountSummary and
// Summary are computed from FileCount/RegCount/Size so the XAML
// can bind to a single record.
public record ScanResultLine(
    string AppName,
    int FileCount,
    int RegCount,
    string Size,
    ScanResult? Result = null)
{
    // "3988 files · 2 registry" -- compact list-row body.
    public string CountSummary
    {
        get
        {
            var parts = new List<string>();
            if (FileCount > 0) parts.Add($"{FileCount} files");
            if (RegCount  > 0) parts.Add($"{RegCount} registry");
            return string.Join(" · ", parts);
        }
    }

    // Compact single-line used in the detail panel header.
    public string Summary =>
        FileCount > 0 || RegCount > 0
            ? $"{FileCount} files, {RegCount} registry  {Size}"
            : "Cleaning complete";
}
