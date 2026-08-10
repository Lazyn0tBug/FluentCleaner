using System.Diagnostics;

namespace FluentCleaner.Services;

// One entry from Winappx.ini
public record AppxEntry(string Name, string PackageName, string? Warning);

//Standalone PowerShell-backed service for AppX debloating.
// No dependency on CleanerEntry, ScanResult, or any other cleaner infrastructure
public static class AppxService
{
    // --- Parse Winappx.ini -------------------------------------------------------

    // Reads all [Section] blocks and maps them to AppxEntry records.
    // Lines starting with ';' and blank lines are ignored.
    public static async Task<List<AppxEntry>> ParseDatabaseAsync(string path)
    {
        var entries = new List<AppxEntry>();
        string? name = null, packageName = null, warning = null;

        foreach (var raw in await File.ReadAllLinesAsync(path))
        {
            var line = raw.Trim();
            if (line.Length == 0 || line.StartsWith(';')) continue;

            if (line.StartsWith('[') && line.EndsWith(']'))
            {
                // Flush the previous block before starting a new one
                if (name is not null && packageName is not null)
                    entries.Add(new AppxEntry(name, packageName, warning));

                // Strip trailing " *" that winapp2-style names sometimes use
                name        = line[1..^1].TrimEnd('*', ' ').Trim();
                packageName = null;
                warning     = null;
            }
            else if (line.StartsWith("PackageName=", StringComparison.OrdinalIgnoreCase))
                packageName = line[12..].Trim();
            else if (line.StartsWith("Warning=", StringComparison.OrdinalIgnoreCase))
                warning = line[8..].Trim();
        }

        // Flush the last block
        if (name is not null && packageName is not null)
            entries.Add(new AppxEntry(name, packageName, warning));

        return entries;
    }

    // --- Detection ---------------------------------------------------------------

    // Returns the subset of entries that are currently installed on this machine.
    public static async Task<List<AppxEntry>> ScanInstalledAsync(IEnumerable<AppxEntry> entries)
    {
        var installed = await GetInstalledNamesAsync();
        return entries
            .Where(e => installed.Any(n => n.Contains(e.PackageName, StringComparison.OrdinalIgnoreCase)))
            .ToList();
    }

    // All package Names (not FullName) currently installed for the current user.
    public static async Task<List<string>> GetInstalledNamesAsync()
    {
        var output = await RunPsOutputAsync("(Get-AppxPackage).Name", TimeSpan.FromMinutes(2));
        return [.. output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)];
    }

    // --- Removal -----------------------------------------------------------------

    // Removes every package matching the entry's PackageName wildcard.
    // Returns true when PowerShell exits with code 0 (package gone or never existed).
    public static async Task<bool> RemoveAsync(AppxEntry entry)
    {
        // Package names are embedded inside a PowerShell single-quoted string.
        // A single quote in PackageName would otherwise close the literal and
        // let the rest execute as PowerShell — escape it as '' (PowerShell's
        // own escape for single quotes inside a single-quoted string).
        var safeName = entry.PackageName.Replace("'", "''");
        var exitCode = await RunPsAsync(
            $"Get-AppxPackage -Name '*{safeName}*' | Remove-AppxPackage",
            TimeSpan.FromMinutes(2));
        return exitCode == 0;
    }

    // --- PowerShell helpers ------------------------------------------------------

    // Each PowerShell call gets its own timeout so a hung Get-AppxPackage
    // (e.g. provider hung in AppX runtime) can't block the UI thread forever.
    private static async Task<int> RunPsAsync(string command, TimeSpan timeout)
    {
        using var p = new Process { StartInfo = BuildPsi(command) };
        p.Start();
        using var cts = new CancellationTokenSource(timeout);
        try
        {
            await p.WaitForExitAsync(cts.Token);
        }
        catch (OperationCanceledException)
        {
            try { if (!p.HasExited) p.Kill(entireProcessTree: true); } catch { }
            throw new TimeoutException($"PowerShell command timed out after {timeout.TotalSeconds:N0}s: {command}");
        }
        return p.ExitCode;
    }

    private static async Task<string> RunPsOutputAsync(string command, TimeSpan timeout)
    {
        var psi = BuildPsi(command);
        psi.RedirectStandardOutput = true;

        using var p = new Process { StartInfo = psi };
        p.Start();
        using var cts = new CancellationTokenSource(timeout);
        var outputTask = p.StandardOutput.ReadToEndAsync();
        try
        {
            await p.WaitForExitAsync(cts.Token);
        }
        catch (OperationCanceledException)
        {
            try { if (!p.HasExited) p.Kill(entireProcessTree: true); } catch { }
            throw new TimeoutException($"PowerShell command timed out after {timeout.TotalSeconds:N0}s: {command}");
        }
        // After exit, the output stream is closed — ReadToEndAsync completes.
        return await outputTask;
    }

    private static ProcessStartInfo BuildPsi(string command) => new("powershell.exe",
        $"-NoProfile -ExecutionPolicy Bypass -Command \"{command.Replace("\"", "\\\"")}\"")
    {
        UseShellExecute = false,
        CreateNoWindow  = true,
    };
}
