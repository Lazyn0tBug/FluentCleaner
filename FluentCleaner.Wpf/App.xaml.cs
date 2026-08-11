using System.Windows;
using System.Windows.Media;
using FluentCleaner.Core.Configuration;
using FluentCleaner.Services;
using FluentCleaner.Operations.FileSystem;
using FluentCleaner.ViewModels;
using MahApps.Metro;
using ControlzEx.Theming;
using Microsoft.Extensions.DependencyInjection;

namespace FluentCleaner;

public partial class App : Application
{
    // Renamed from MainWindow to avoid hiding System.Windows.Application.MainWindow.
    // External callers should use Application.Current.MainWindow.
    public MainWindow? ShellWindow { get; private set; }

    // Round 5.5: App.Services removed — it was dead after Round 5.3
    // dropped MainWindow's (IServiceProvider) ctor. The DI container
    // still exists as a private field inside BuildServices(); anything
    // that needs to resolve a service at runtime goes through
    // Bootstrap.Current instead.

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

        // Round 5.2: build the DI graph once at app startup.
        // All services are Singleton — the WPF app has one scope for
        // its lifetime, no per-request boundaries needed.
        var services = BuildServices();

        // Round 5.3: Bootstrap.Current is the typed façade that the
        // View layer (Pages + MainWindow) reaches for. Resolved from
        // the container so its IServiceProvider is the one we just
        // built — Bootstrap is itself a Singleton.
        Bootstrap.Current = services.GetRequiredService<Bootstrap>();

        // Headless /AUTO or /SHUTDOWN — same CLI contract as the WinUI build
        var cmdArgs = e.Args;
        bool isAuto     = cmdArgs.Any(a => a.Equals("/AUTO",     StringComparison.OrdinalIgnoreCase));
        bool isShutdown = cmdArgs.Any(a => a.Equals("/SHUTDOWN", StringComparison.OrdinalIgnoreCase));

        if (isAuto)
        {
            // Fire-and-forget: SilentRunner is responsible for invoking Shutdown()
            // on the dispatcher once its async work (log file, post-clean, /SHUTDOWN
            // command) is done. Calling Shutdown() here would tear down the message
            // pump before RunAsync finishes, so the log would never be written and
            // the shutdown command would never run.
            //
            // Round 5.6: SilentRunner is resolved from DI (was a static class).
            // The provider flows in through its IAppSettingsProvider ctor.
            _ = Bootstrap.Current.GetRequiredService<SilentRunner>().RunAsync(isShutdown);
            return;
        }

        // Apply saved theme; MahApps.Metro ships Light + Dark accent themes
        ApplyTheme(AppSettings.Instance.Theme);

        ShellWindow = new MainWindow();
        RestoreWindowSize(ShellWindow);
        ShellWindow.Show();
    }

    // Round 5.5: internal (was private) so the WPF test project can call
    // it directly via DiGraphSmokeTests — keeps production and test
    // registration in lockstep.
    // Round 5.5: internal (was private) so the WPF test project can call
    // it directly via DiGraphSmokeTests — keeps production and test
    // registration in lockstep. Return type widened from IServiceProvider
    // to ServiceProvider so tests can dispose the container cleanly.
    internal static ServiceProvider BuildServices()
    {
        var services = new ServiceCollection();

        // AppSettings stays the existing singleton; IAppSettingsProvider
        // wraps it. Both Singleton because there is no per-request scope
        // and the JSON-load + save flow must be coherent across the app.
        services.AddSingleton(_ => AppSettings.Instance);
        services.AddSingleton<IAppSettingsProvider>(sp =>
            new AppSettingsProvider(sp.GetRequiredService<AppSettings>()));

        // FileSystem primitives — Round 1 production implementations,
        // all Singleton. The interface-first registration matches the
        // IFolderWhitelist / IPathLister pattern Round 1/3/4 established.
        services.AddSingleton<IPathLister,        FileSystemPathLister>();
        services.AddSingleton<IEntryStatistics,   FileSystemEntryStatistics>();
        services.AddSingleton<IBatchRemover,       RobocopyBatchRemover>();
        services.AddSingleton<IEmptyDirectoryPruner, Win32DeletePruner>();

        // IFolderWhitelist loads systemWhitelist.json once via the static
        // Load(path, env) factory — BuiltInSystemWhitelist's 1-arg ctor
        // takes an already-parsed entry list. ADR-006 §9.b.
        //
        // Round 5.5 smoke-test fix: Load() throws if the JSON is missing.
        // BuiltInSystemWhitelist's empty-array ctor is the safe fallback
        // (IsProtected returns false for everything). Production ships
        // the file next to the binary; this branch only fires in test
        // bins and dev runs where the file wasn't copied.
        services.AddSingleton<IFolderWhitelist>(_ =>
        {
            var path = Path.Combine(AppContext.BaseDirectory, "systemWhitelist.json");
            if (File.Exists(path))
                return BuiltInSystemWhitelist.Load(path, new PathExpander());
            return new BuiltInSystemWhitelist(Array.Empty<WhitelistEntry>());
        });

        // Round 5.2: ICleaningService abstraction — VMs depend on this,
        // not on the concrete CleaningService. Tests inject a fake. The
        // factory gives DI a single point where CleaningService is built.
        services.AddSingleton<ICleaningService>(sp => new CleaningService(
            sp.GetRequiredService<IBatchRemover>(),
            sp.GetRequiredService<IEmptyDirectoryPruner>(),
            sp.GetRequiredService<IEntryStatistics>(),
            sp.GetRequiredService<IPathLister>(),
            sp.GetRequiredService<IFolderWhitelist>(),
            sp.GetRequiredService<IAppSettingsProvider>()));

        // UI-coupled services — Singleton because they're stateless and
        // tied to the UI thread which lives for the app's lifetime.
        services.AddSingleton<IBrowserDetectionService, BrowserDetectionService>();
        services.AddSingleton<IDialogService,           MessageBoxDialogService>();

        // Round 5.3: page VMs registered as Singletons. WPF pages have
        // app-lifetime scope (a Page lives as long as the user keeps
        // navigating to it) and the VMs hold observable state (loaded
        // categories, settings cache) that should be preserved across
        // nav switches — Singleton matches that scope.
        //
        // The factory delegates are the single point where each VM's
        // DI ctor is called. Tests bypass these by `new`-ing VMs
        // directly with fakes.
        services.AddSingleton<CleanerPageViewModel>(sp => new CleanerPageViewModel(
            sp.GetRequiredService<IAppSettingsProvider>(),
            sp.GetRequiredService<ICleaningService>(),
            sp.GetRequiredService<IBrowserDetectionService>(),
            sp.GetRequiredService<IDialogService>()));
        services.AddSingleton<SettingsPageViewModel>(sp => new SettingsPageViewModel(
            sp.GetRequiredService<IAppSettingsProvider>()));
        services.AddSingleton<CustomPageViewModel>(sp => new CustomPageViewModel(
            sp.GetRequiredService<IAppSettingsProvider>(),
            sp.GetRequiredService<IDialogService>()));

        // Round 5.4: CliViewModel is the headless /AUTO terminal VM
        // (also used by TerminalPage). Resolved through Bootstrap so
        // its Cli*Module children get the same IAppSettingsProvider.
        services.AddSingleton<CliViewModel>(sp =>
            new CliViewModel(sp.GetRequiredService<IAppSettingsProvider>()));

        // Round 5.3: Bootstrap is the typed façade between DI and the
        // View layer. Registered as Singleton so it can be resolved
        // by App.OnStartup and assigned to Bootstrap.Current.
        services.AddSingleton<Bootstrap>(sp => new Bootstrap(sp));

        // Round 5.6: SilentRunner is now instance-based (was static).
        // Resolved via Bootstrap.Current from App.OnStartup's /AUTO
        // branch — settings flow in through IAppSettingsProvider.
        services.AddSingleton<SilentRunner>();

        // Round 5.6: AiExplainer is now instance-based (was static).
        // VMs and Views that need AI explaination resolve it from
        // Bootstrap.Current — settings come via IAppSettingsProvider.
        services.AddSingleton<AiExplainer>();

        return services.BuildServiceProvider();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        // Persist window size — same contract as WinUI build
        if (ShellWindow is not null)
        {
            AppSettings.Instance.WindowWidth  = (int)ShellWindow.Width;
            AppSettings.Instance.WindowHeight = (int)ShellWindow.Height;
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
        // Unknown theme names follow the system default — same contract as WinUI's
        // ElementTheme.Default behavior. Hardcoded "Blue" accent is the closest
        // match to the original Fluent palette.
        var baseTheme = theme?.ToLowerInvariant() switch
        {
            "light" => "Light",
            "dark"  => "Dark",
            _       => "Light.Blue", // unknown / empty -> start with light+blue, user can change
        };

        var themeName = baseTheme + ".Blue";
        try
        {
            ThemeManager.Current.ChangeTheme(Current, themeName);
        }
        catch
        {
            // Theme resources missing or invalid (e.g. MahApps.Metro version skew).
            // Fall back to the framework default — the app must still launch.
            ThemeManager.Current.ChangeTheme(Current, "Light.Blue");
        }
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
