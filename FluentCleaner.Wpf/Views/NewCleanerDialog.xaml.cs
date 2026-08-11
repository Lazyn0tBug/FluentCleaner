using System.IO;
using System.Windows;
using FluentCleaner.Services;
using FluentCleaner.ViewModels;

namespace FluentCleaner.Views;

public partial class NewCleanerDialog : Window
{
    // Read by CustomPage.ShowEditorAsync after ShowDialog() == true
    public string EntryName    => nameBox.Text.Trim();
    public string EntryContent => contentBox.Text.Trim();
    public bool   IsScript     => btnPs1.IsChecked == true;

    public NewCleanerDialog(CustomEntryVm? existing)
    {
        InitializeComponent();

        // Strings that can't ride on x:Uid (placeholder text, button labels
        // we set in code-behind) go through ResourceService directly.
        // WPF TextBox has no Header property (WinUI-specific) — use Tag as a
        // semantic marker, or attach labels above. For simplicity we just
        // set Watermark and let placeholders carry the hint.
        nameBox.Text         = "";
        promptBox.Text       = "";
        contentLabel.Text    = ResourceService.Get("DlgNewCleanerContentLabel");
        testBtn.Content      = ResourceService.Get("DlgNewCleanerTest");

        Title = existing is null
            ? ResourceService.Get("DlgNewCleanerTitleNew")
            : ResourceService.Fmt("DlgNewCleanerTitleEdit", existing.Name);

        // Round 5.6: AiExplainer is instance-based + DI. Fetch via
        // the typed façade (same pattern Pages use).
        aiRow.Visibility = Bootstrap.Current.GetRequiredService<AiExplainer>().HasConfiguredKey
            ? Visibility.Visible : Visibility.Collapsed;

        if (existing is not null)
        {
            nameBox.Text     = existing.Name;
            btnIni.IsChecked = !existing.IsScript;
            btnPs1.IsChecked =  existing.IsScript;
            btnIni.IsEnabled = false;
            btnPs1.IsEnabled = false;
            try { contentBox.Text = File.ReadAllText(existing.FilePath); } catch { }
        }

        UpdateTestVisibility();
    }

    // --- Type toggle (radio-style) --------------------------------------

    private void TypeBtn_Click(object sender, RoutedEventArgs e)
    {
        var isPs1 = sender == btnPs1;
        btnIni.IsChecked = !isPs1;
        btnPs1.IsChecked =  isPs1;
        UpdateTestVisibility();
    }

    private void UpdateTestVisibility()
    {
        // Test only makes sense for ini; scripts can't be dry-run
        testBtn.Visibility = IsScript ? Visibility.Collapsed : Visibility.Visible;
    }

    // --- Action handlers ------------------------------------------------

    private void Save_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(EntryName))
        {
            nameBox.Focus();
            return;
        }
        DialogResult = true;
        Close();
    }

    private void Cancel_Click(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
        Close();
    }

    private void TestBtn_Click(object sender, RoutedEventArgs e)
    {
        if (IsScript) return;
        var dlg = new RuleLabWindow(EntryName.Length > 0 ? EntryName : "Draft", contentBox.Text)
        {
            Owner = this
        };
        dlg.ShowDialog();
    }

    private void TemplateBtn_Click(object sender, RoutedEventArgs e) =>
        contentBox.Text = IsScript ? Ps1Template : IniTemplate;

    private async void GenerateBtn_Click(object sender, RoutedEventArgs e)
    {
        var desc = promptBox.Text.Trim();
        if (string.IsNullOrEmpty(desc)) return;

        generateBtn.IsEnabled = false;
        generateBtn.Content   = ResourceService.Get("DlgNewCleanerGenerating");
        // Round 5.6: AiExplainer fetched from Bootstrap.Current.
        var explainer = Bootstrap.Current.GetRequiredService<AiExplainer>();
        contentBox.Text       = IsScript
            ? await explainer.GenerateScriptAsync(desc)
            : await explainer.GenerateEntryAsync(desc);
        generateBtn.IsEnabled = true;
        generateBtn.Content   = ResourceService.Get("DlgNewCleanerGenerateBtn");
    }

    // --- Templates -------------------------------------------------------

    private const string IniTemplate =
        "[My App Name]\n" +
        "; Section: groups this entry on the Cleaner page (optional)\n" +
        "Section=Applications\n" +
        "\n" +
        "; DetectFile: entry only appears if this path exists (optional)\n" +
        "; Variables: %LocalAppData%  %AppData%  %Temp%  %WinDir%  %ProgramFiles%  %UserProfile%\n" +
        "DetectFile=%LocalAppData%\\MyApp\\*\n" +
        "\n" +
        "; FileKey: <folder path> | <file pattern> | optional flag\n" +
        ";   flag RECURSE    — delete files in all subfolders too\n" +
        ";   flag REMOVESELF — like RECURSE, also removes empty folders afterwards\n" +
        ";   multiple patterns: *.tmp;*.log\n" +
        "FileKey1=%LocalAppData%\\MyApp\\|*.log\n" +
        "FileKey2=%LocalAppData%\\MyApp\\Cache\\|*.*|RECURSE\n" +
        "FileKey3=%AppData%\\MyApp\\Temp\\|*.tmp;*.bak|REMOVESELF\n" +
        "\n" +
        "; RegKey: <HIVE>\\<SubKey>            — deletes the entire key\n" +
        "; RegKey: <HIVE>\\<SubKey>|ValueName  — deletes only that one value\n" +
        "; Hives: HKCU  HKLM  HKCR  HKU  HKCC\n" +
        "RegKey1=HKCU\\Software\\MyApp\\RecentFiles\n" +
        "RegKey2=HKCU\\Software\\MyApp\\Settings|LastSession";

    private const string Ps1Template =
        "# PowerShell Cleanup Script\n" +
        "# Paste your PowerShell code here.\n";
}
