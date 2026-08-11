using System.Diagnostics;
using System.IO;
using System.Text;
using System.Windows;
using FluentCleaner.Models;

namespace FluentCleaner.Services;

// Handles /AUTO and /AUTO /SHUTDOWN command-line flags for silent cleaning
// without UI. Called from App.OnStartup when the flag is detected; writes a
// detailed log and exits. WPF version: uses Application.Current.Shutdown()
// instead of WinUI's Application.Current.Exit().
//
// Round 5.6: instance-based (was static). Takes IAppSettingsProvider via
// ctor so settings reads come from the DI graph instead of the global
// AppSettings.Instance. Registered as Singleton in App.xaml.cs.
public class SilentRunner
{
    private static readonly string LogFile = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        "FluentCleaner", "auto.log");

    private readonly IAppSettingsProvider _appSettings;

    public SilentRunner(IAppSettingsProvider appSettings)
    {
        _appSettings = appSettings;
    }

    public async Task RunAsync(bool shutdown)
    {
        var paths = _appSettings.Settings.ResolveDatabasePaths().ToList();
        if (paths.Count == 0)
            paths.Add(Path.Combine(AppContext.BaseDirectory, "Winapp2.ini"));

        var parser    = new Winapp2Parser();
        var detection = new DetectionService();
        var cleaner   = new CleaningService();

        var allEntries = new List<CleanerEntry>();
        foreach (var p in paths)
            allEntries.AddRange(await parser.ParseFileAsync(p));

        // Custom/ folder entries; same as the GUI does via CustomEntryService
        allEntries.AddRange(await new CustomEntryService().LoadEnabledEntriesAsync());

        allEntries = allEntries
            .DistinctBy(e => e.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();

        var saved    = _appSettings.Settings.SelectedEntries;
        var selected = allEntries
            .Where(detection.IsInstalled)
            .Where(e => saved.Count > 0 ? saved.Contains(e.Name) : e.Default)
            .ToList();

        var log          = new StringBuilder();
        int  totalItems  = 0;
        long totalBytes  = 0;

        log.AppendLine($"[{DateTime.Now:yyyy-MM-dd HH:mm}]  FluentCleaner /AUTO{(shutdown ? " /SHUTDOWN" : "")}");
        log.AppendLine(new string('─', 60));

        foreach (var entry in selected)
        {
            var result = await cleaner.AnalyzeAsync(entry);

            if (result.FilesToDelete.Count == 0 && result.RegistryToDelete.Count == 0)
                continue;

            var (count, bytes) = await cleaner.CleanAsync(result);
            totalItems += count;
            totalBytes += bytes;

            log.AppendLine();
            log.AppendLine(entry.Name);

            foreach (var file in result.FilesToDelete)
                log.AppendLine($"  {file}");

            foreach (var reg in result.RegistryToDelete)
                log.AppendLine($"  {reg}");

            log.AppendLine($"  → {count} items · {ScanResult.FormatBytes(bytes)}");
        }

        log.AppendLine();
        log.AppendLine(new string('─', 60));
        log.AppendLine($"Total: {totalItems} items · {ScanResult.FormatBytes(totalBytes)}");
        log.AppendLine();

        await WriteLogAsync(log.ToString());
        await RunPostCleanTasksAsync();

        if (shutdown)
        {
            // 5-second grace period before shutdown.exe runs. In headless
            // mode (FCleaner.exe /AUTO /SHUTDOWN from a scheduled task or
            // shortcut) Ctrl+C isn't reachable; the delay gives the OS
            // task scheduler a chance to abort if the trigger was a
            // mistake. If the user really wants immediate shutdown,
            // /t 0 is preserved at the OS layer.
            Process.Start("shutdown.exe", "/s /t 5");
        }

        Application.Current.Dispatcher.Invoke(() => Application.Current.Shutdown());
    }

    private async Task RunPostCleanTasksAsync()
    {
        if (!_appSettings.Settings.PostCleanEnabled) return;

        var lines = _appSettings.Settings.PostCleanCommands
            .Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

        foreach (var line in lines)
        {
            try
            {
                using var p = Process.Start(new ProcessStartInfo
                {
                    FileName        = "cmd.exe",
                    Arguments       = $"/c {line}",
                    UseShellExecute = false,
                    CreateNoWindow  = true
                });
                if (p is not null)
                {
                    using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
                    try { await p.WaitForExitAsync(cts.Token); } catch (OperationCanceledException) { }
                }
            }
            catch { }
        }
    }

    private static async Task WriteLogAsync(string content)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(LogFile)!);
            await File.AppendAllTextAsync(LogFile, content);
        }
        catch { }
    }
}
