using FluentCleaner.Core.Configuration;
using FluentCleaner.Operations.FileSystem;
using FluentCleaner.Services;
using FluentCleaner.Wpf.Tests.TestDoubles;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace FluentCleaner.Wpf.Tests.App;

// Round 5.2 smoke tests for the DI graph. The wiring lives in App's
// BuildServices — these tests verify the graph resolves cleanly with
// the production registrations. Per Round 5.4 plan, AppSettings.Instance
// stays for now (these tests don't migrate it).
public class AppServicesTests
{
    [Fact]
    public void DI_graph_resolves_all_registrations()
    {
        var services = new ServiceCollection();

        // Mirror App.BuildServices registrations.
        services.AddSingleton(_ => AppSettings.Instance);
        services.AddSingleton<IAppSettingsProvider>(sp =>
            new AppSettingsProvider(sp.GetRequiredService<AppSettings>()));

        services.AddSingleton<IPathLister,           FileSystemPathLister>();
        services.AddSingleton<IEntryStatistics,       FileSystemEntryStatistics>();
        services.AddSingleton<IBatchRemover,         RobocopyBatchRemover>();
        services.AddSingleton<IEmptyDirectoryPruner,  Win32DeletePruner>();
        // Round 5.2 DI smoke: don't fail on missing systemWhitelist.json
        // (test bin dir may lack it). Empty whitelist keeps IsProtected=false.
        services.AddSingleton<IFolderWhitelist>(_ =>
            new BuiltInSystemWhitelist(Array.Empty<WhitelistEntry>()));

        services.AddSingleton<IBrowserDetectionService, BrowserDetectionService>();
        services.AddSingleton<IDialogService,           MessageBoxDialogService>();
        services.AddSingleton<ICleaningService>(sp => new CleaningService(
            sp.GetRequiredService<IBatchRemover>(),
            sp.GetRequiredService<IEmptyDirectoryPruner>(),
            sp.GetRequiredService<IEntryStatistics>(),
            sp.GetRequiredService<IPathLister>(),
            sp.GetRequiredService<IFolderWhitelist>(),
            sp.GetRequiredService<IAppSettingsProvider>()));

        using var sp = services.BuildServiceProvider();

        sp.GetRequiredService<AppSettings>().Should().NotBeNull();
        sp.GetRequiredService<IAppSettingsProvider>().Should().NotBeNull();
        sp.GetRequiredService<IPathLister>().Should().NotBeNull();
        sp.GetRequiredService<IEntryStatistics>().Should().NotBeNull();
        sp.GetRequiredService<IBatchRemover>().Should().NotBeNull();
        sp.GetRequiredService<IEmptyDirectoryPruner>().Should().NotBeNull();
        sp.GetRequiredService<IFolderWhitelist>().Should().NotBeNull();
        sp.GetRequiredService<ICleaningService>().Should().NotBeNull();
        sp.GetRequiredService<IBrowserDetectionService>().Should().NotBeNull();
        sp.GetRequiredService<IDialogService>().Should().NotBeNull();
    }

    [Fact]
    public void ICleaningService_resolves_to_singleton_instance()
    {
        // Singleton lifetime means the same instance is returned across
        // calls — matches the "WPF app has one scope" design (ADR-007).
        var services = new ServiceCollection();
        services.AddSingleton<IBatchRemover,         RobocopyBatchRemover>();
        services.AddSingleton<IEmptyDirectoryPruner,  Win32DeletePruner>();
        services.AddSingleton<IEntryStatistics,       FileSystemEntryStatistics>();
        services.AddSingleton<IPathLister,           FileSystemPathLister>();
        // Round 5.2 DI smoke: don't fail on missing systemWhitelist.json
        // (test bin dir may lack it). Empty whitelist keeps IsProtected=false.
        services.AddSingleton<IFolderWhitelist>(_ =>
            new BuiltInSystemWhitelist(Array.Empty<WhitelistEntry>()));
        services.AddSingleton<IAppSettingsProvider>(sp =>
            new AppSettingsProvider(AppSettings.Instance));
        services.AddSingleton<ICleaningService>(sp => new CleaningService(
            sp.GetRequiredService<IBatchRemover>(),
            sp.GetRequiredService<IEmptyDirectoryPruner>(),
            sp.GetRequiredService<IEntryStatistics>(),
            sp.GetRequiredService<IPathLister>(),
            sp.GetRequiredService<IFolderWhitelist>(),
            sp.GetRequiredService<IAppSettingsProvider>()));

        using var sp = services.BuildServiceProvider();

        var first  = sp.GetRequiredService<ICleaningService>();
        var second = sp.GetRequiredService<ICleaningService>();

        first.Should().BeSameAs(second);
    }
}
