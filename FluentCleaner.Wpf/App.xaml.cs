using System.Windows;
using System.Windows.Media;
using FluentCleaner.Services;
using MahApps.Metro;
using ControlzEx.Theming;

namespace FluentCleaner;

public partial class App : Application
{
    public new MainWindow? MainWindow { get; private set; }

    public App()
    {
        // Language must be applied BEFORE InitializeComponent so MahApps.Metro picks it up
        try
        {
            var lang = AppSettings.Instance.Language;
            if (!string.IsNullOrWhiteSpace(lang))
                System.Threading.Thread.CurrentThread.CurrentUICulture =
                    new System.Globalization.CultureInfo(lang);
        }
        catch { /* if settings broken, fall back to system language */ }

        DispatcherUnhandledException += (_, e) =>
        {
            e.Handled = true; // don't kill the app on UI thread exceptions
            LogCrash(e.Exception);
        };
    }

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        AppSettings.Reload();
        ResourceService.SetLanguage(AppSettings.Instance.Language);

        // Headless /AUTO or /SHUTDOWN — same CLI contract as the WinUI build
        var cmdArgs = e.Args;
        bool isAuto     = cmdArgs.Any(a => a.Equals("/AUTO",     StringComparison.OrdinalIgnoreCase));
        bool isShutdown = cmdArgs.Any(a => a.Equals("/SHUTDOWN", StringComparison.OrdinalIgnoreCase));

        if (isAuto)
        {
            _ = SilentRunner.RunAsync(isShutdown);
            Shutdown();
            return;
        }

        // Apply saved theme; MahApps.Metro ships Light + Dark accent themes
        ApplyTheme(AppSettings.Instance.Theme);

        MainWindow = new MainWindow();
        RestoreWindowSize(MainWindow);
        MainWindow.Show();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        // Persist window size — same contract as WinUI build
        if (MainWindow is not null)
        {
            AppSettings.Instance.WindowWidth  = (int)MainWindow.Width;
            AppSettings.Instance.WindowHeight = (int)MainWindow.Height;
            AppSettings.Instance.Save();
        }
        base.OnExit(e);
    }

    private static void RestoreWindowSize(Window w)
    {
        var width  = AppSettings.Instance.WindowWidth  > 0 ? AppSettings.Instance.WindowWidth  : 960;
        var height = AppSettings.Instance.WindowHeight > 0 ? AppSettings.Instance.WindowHeight : 620;
        w.Width  = width;
        w.Height = height;

        // Center on primary display
        w.WindowStartupLocation = WindowStartupLocation.CenterScreen;
    }

    public void ApplyTheme(string? theme)
    {
        // MahApps.Metro ships Light/Dark themes with built-in accent schemes.
        // We use "Blue" as the accent; the base theme comes from AppSettings.
        var baseTheme = theme?.ToLowerInvariant() switch
        {
            "light" => "Light",
            "dark"  => "Dark",
            _       => "Dark", // WPF defaults feel closer to Fluent when starting dark
        };
        ThemeManager.Current.ChangeTheme(Current, baseTheme + ".Blue");
    }

    // No-op stub for terminal `backdrop` command — Mica/Acrylic is not available
    // in WPF, but the CLI surface stays so users on the WinUI build don't notice
    // the option has been retired.
    public void ApplyBackdrop(string? backdrop) { }

    private static void LogCrash(Exception ex)
    {
        try
        {
            var path = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                "FluentCleaner", "crash.log");
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.AppendAllText(path,
                $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}]\n{ex}\n{new string('-', 60)}\n\n");
        }
        catch { /* logging must never be the thing that crashes us */ }
    }
}
