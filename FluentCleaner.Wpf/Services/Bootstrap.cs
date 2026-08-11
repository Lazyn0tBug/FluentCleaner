using FluentCleaner.Operations.FileSystem;
using FluentCleaner.ViewModels;
using Microsoft.Extensions.DependencyInjection;

namespace FluentCleaner.Services;

// Round 5.3: typed service-locator façade between the DI container
// and the View layer. Mirrors the WinForms Modern OperationsHost
// pattern — Pages depend on a strongly-typed object, never on
// IServiceProvider directly.
//
// Lifecycle:
//   1. App.OnStartup calls BuildServices() (returns the container)
//   2. App.OnStartup then resolves a Bootstrap from the container
//      and assigns it to Bootstrap.Current.
//   3. Pages (and MainWindow) reach it via Bootstrap.Current — they
//      do NOT need their own ctor parameters in the common case.
//   4. Tests bypass by `new`-ing their own Bootstrap with a test
//      IServiceProvider and either assigning Current or passing the
//      test Bootstrap into Page ctors directly.
//
// Why typed properties (not raw IServiceProvider)?
//   - Pages can't accidentally resolve the wrong type
//   - The list of "public services a Page can ask for" is explicit
//     and reviewable in one place (here)
//   - Adding a service means adding a property — discoverable in IDE
//
// Why also expose GetRequiredService<T>()?
//   - Pages still need their VMs (which aren't typed properties
//     because they're per-page). Centralizing the resolution on
//     Bootstrap keeps the Pages' relationship to DI consistent.
public sealed class Bootstrap
{
    private readonly IServiceProvider _services;

    public Bootstrap(IServiceProvider services)
    {
        _services = services ?? throw new ArgumentNullException(nameof(services));
    }

    // App.OnStartup sets this after BuildServices completes. Setter is
    // `internal` so the production app can write it but tests can't
    // accidentally clobber it from another assembly.
    public static Bootstrap Current { get; internal set; } = null!;

    // --- Typed service surface -------------------------------------------
    // These are the services a Page or VM may legitimately reach for.
    // New services go here; don't add IServiceProvider to Pages.

    public IAppSettingsProvider      AppSettings      => _services.GetRequiredService<IAppSettingsProvider>();
    public ICleaningService         Cleaning         => _services.GetRequiredService<ICleaningService>();
    public IBrowserDetectionService BrowserDetection => _services.GetRequiredService<IBrowserDetectionService>();
    public IDialogService           Dialog           => _services.GetRequiredService<IDialogService>();
    public IFolderWhitelist         FolderWhitelist  => _services.GetRequiredService<IFolderWhitelist>();

    // --- VM resolution --------------------------------------------------
    // VMs aren't typed properties because each Page owns its own VM type.
    // Centralizing the call here means we never expose IServiceProvider
    // to the View layer — Pages see a typed <T>, not the container.

    public T GetRequiredService<T>() where T : notnull
        => _services.GetRequiredService<T>();

    // --- Static surface ----------------------------------------------------
    // Round 5.5: Page parameterless ctors used to repeat the same
    // `Bootstrap.Current ?? throw new InvalidOperationException(...)`
    // guard three times. Centralized here so the error message is in
    // one place and the Pages stay terse.

    /// <summary>
    /// Returns the currently-assigned Bootstrap, or throws if no
    /// production app has set one. Safe to call from Page parameterless
    /// ctors (which WPF XAML reflection may invoke at design time —
    /// this throw surfaces that misconfiguration loudly).
    /// </summary>
    public static Bootstrap GetOrThrow()
        => Current ?? throw new InvalidOperationException(
            "Bootstrap.Current not initialized — MainWindow must be created by App.OnStartup");
}