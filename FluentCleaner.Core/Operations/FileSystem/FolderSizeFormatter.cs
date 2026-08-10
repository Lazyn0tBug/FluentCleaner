namespace FluentCleaner.Operations.FileSystem;

// Human-readable byte formatting. Uses IEC binary units (KiB / MiB / GiB)
// because they are unambiguous and match what file-system APIs actually
// report. Decimal-style overload is deferred — only add when a UI surface
// actually needs it (e.g. mimicking Windows Explorer's "1.4 GB" look).
//
// Convention:
//   - 0   -> "0 B"           (no sign, no unit-prefix math)
//   - <KiB size>           -> "N B"     (whole-number, no decimal)
//   - >=KiB size           -> "F.K UNIT" (one decimal place)
//   - negative             -> "-<format>" (recurses on the absolute value)
public static class FolderSizeFormatter
{
    private static readonly string[] Units = { "B", "KiB", "MiB", "GiB", "TiB", "PiB" };

    public static string Format(long bytes)
    {
        if (bytes == 0) return "0 B";
        if (bytes < 0)  return "-" + Format(-bytes);

        double v = bytes;
        int u = 0;
        while (v >= 1024 && u < Units.Length - 1)
        {
            v /= 1024;
            u++;
        }
        // B stays whole-number (no "5.0 B" nonsense); KiB+ shows 1 decimal.
        return u == 0
            ? $"{bytes} B"
            : $"{v:F1} {Units[u]}";
    }
}
