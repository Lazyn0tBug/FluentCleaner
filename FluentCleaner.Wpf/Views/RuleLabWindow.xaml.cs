using System.Windows;
using FluentCleaner.Models;
using FluentCleaner.Services;

namespace FluentCleaner.Views;

/* Rule Lab — standalone window that inspects and tests a Winapp2 ini block.
   The rules are editable; Dry Run re-parses whatever's in the box and
   scans it read-only (AnalyzeAsync deletes nothing), so a rule can be
   tweaked and the hits previewed instantly. Nothing is ever written back. */
public partial class RuleLabWindow : Window
{
    private CancellationTokenSource? _cts;
    private bool _scanning;   // while true, the Dry Run button acts as Cancel

    public RuleLabWindow(string title, string rawIni)
    {
        InitializeComponent();

        Title = ResourceService.Fmt("RuleLabTitle", title);

        // Labels (kept in code because they change on scan/cancel)
        DryRunButton.Content = ResourceService.Get("DlgSourceDryRun");
        Summary.Text         = ResourceService.Get("DlgSourceHint");
        CopyButton.Content   = ResourceService.Get("DlgSourceCopy");
        ReportButton.Content = ResourceService.Get("DlgSourceReport");
        CloseButton.Content  = ResourceService.Get("DlgExplainClose");

        // WinUI TextBox collapses \r\n to first line; normalize to \n
        SourceBox.Text = rawIni.Replace("\r\n", "\n").Replace("\r", "\n");

        // kill any in-flight scan when the window closes
        Closed += (_, _) => { _cts?.Cancel(); _cts?.Dispose(); };
    }

    private async void DryRun_Click(object sender, RoutedEventArgs e)
    {
        // second click while scanning = cancel; the button doubles as Cancel
        if (_scanning)
        {
            _cts?.Cancel();
            return;
        }

        _cts?.Dispose();
        _cts = new CancellationTokenSource();
        var token = _cts.Token;

        _scanning            = true;
        DryRunButton.Content = ResourceService.Get("DlgSourceCancel");
        Ring.IsActive        = true;
        Summary.Text         = ResourceService.Get("DlgSourceScanning");
        ResultsBox.Text      = "";

        try
        {
            var parsed = new Winapp2Parser().Parse(SourceBox.Text);
            if (parsed.Count == 0)
            {
                Summary.Text = ResourceService.Get("DlgSourceNoEntry");
                return;
            }

            // scan every section — a custom file often bundles many
            var svc         = new CleaningService();
            var lines       = new List<string>();
            long totalBytes = 0;
            int  totalFiles = 0;

            foreach (var entry in parsed)
            {
                var res = await svc.AnalyzeAsync(entry, token: token);
                totalFiles += res.FilesToDelete.Count;
                totalBytes += res.TotalBytes;

                if (res.FilesToDelete.Count == 0 && res.RegistryToDelete.Count == 0)
                    continue;

                lines.Add("[" + entry.Name + "]");
                lines.AddRange(res.FilesToDelete.Take(1000));
                foreach (var rk in res.RegistryToDelete)
                    lines.Add("[reg] " + rk.KeyPath + (rk.ValueName is null ? "" : "\\" + rk.ValueName));
                if (res.FilesToDelete.Count > 1000)
                    lines.Add(ResourceService.Fmt("DlgSourceMore", res.FilesToDelete.Count - 1000));
                lines.Add("");
            }

            // join with \n; \r\n would collapse the box to a single line
            ResultsBox.Text = string.Join("\n", lines);
            Summary.Text    = ResourceService.Fmt("DlgSourceFound", totalFiles, ScanResult.FormatBytes(totalBytes));
        }
        catch (OperationCanceledException)
        {
            Summary.Text = ResourceService.Get("DlgSourceCancelled");
        }
        catch (Exception ex)
        {
            Summary.Text = ResourceService.Fmt("DlgSourceError", ex.Message);
        }
        finally
        {
            _scanning            = false;
            DryRunButton.Content = ResourceService.Get("DlgSourceDryRun");
            Ring.IsActive        = false;
        }
    }

    private void Copy_Click(object sender, RoutedEventArgs e) =>
        CopyToClipboard(SourceBox.Text);

    private async void Report_Click(object sender, RoutedEventArgs e)
    {
        CopyToClipboard(SourceBox.Text);
        await AppLinks.OpenAsync(AppLinks.Issues);
    }

    private void Close_Click(object sender, RoutedEventArgs e) => Close();

    // System.Windows.Clipboard is the WPF equivalent of WinUI's
    // DataPackage + Clipboard.SetContent — one call replaces both.
    private static void CopyToClipboard(string text)
    {
        try { Clipboard.SetText(text); } catch { /* clipboard occasionally locked by other apps */ }
    }
}
