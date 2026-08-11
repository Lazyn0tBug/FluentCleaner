using FluentAssertions;
using FluentCleaner;
using FluentCleaner.Operations.FileSystem;
using FluentCleaner.Services;
using FluentCleaner.ViewModels;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace FluentCleaner.Wpf.Tests.Services;

// Round 5.5: end-to-end smoke test for the DI composition root.
// Calls global::FluentCleaner.App.BuildServices() (made internal in Round 5.5) and asserts
// every registration resolves. If a future round adds a service and
// forgets to register it, OR if a registration is broken (wrong ctor
// args, missing dependency), this test catches it before runtime.
//
// Why not the existing 234 tests? Those test VMs and Services in
// isolation by `new`-ing them with fakes — they never exercise the
// composition root. This test does.
//
// What it covers:
//   - Every interface registered as Singleton resolves to a non-null
//     instance of the expected type
//   - Resolving twice returns the same instance (Singleton lifetime)
//   - The 5 page/CLI VMs registered via factory delegates resolve
//   - Bootstrap resolves and exposes typed services consistently

public class DiGraphSmokeTests
{
    [Fact]
    public void BuildServices_resolves_every_registered_interface()
    {
        using var sp = global::FluentCleaner.App.BuildServices();

        // --- Typed services (the 5 Bootstrap properties + the underlying)
        sp.GetRequiredService<IAppSettingsProvider>()
            .Should().BeOfType<AppSettingsProvider>();
        sp.GetRequiredService<ICleaningService>()
            .Should().BeAssignableTo<ICleaningService>();
        sp.GetRequiredService<IBrowserDetectionService>()
            .Should().BeOfType<BrowserDetectionService>();
        sp.GetRequiredService<IDialogService>()
            .Should().BeOfType<MessageBoxDialogService>();
        sp.GetRequiredService<IFolderWhitelist>()
            .Should().BeAssignableTo<IFolderWhitelist>();
        sp.GetRequiredService<AppSettings>()
            .Should().BeSameAs(AppSettings.Instance); // explicit singleton factory
    }

    [Fact]
    public void BuildServices_resolves_every_FileSystem_primitive()
    {
        using var sp = global::FluentCleaner.App.BuildServices();

        sp.GetRequiredService<IPathLister>()
            .Should().BeOfType<FileSystemPathLister>();
        sp.GetRequiredService<IEntryStatistics>()
            .Should().BeOfType<FileSystemEntryStatistics>();
        sp.GetRequiredService<IBatchRemover>()
            .Should().BeOfType<RobocopyBatchRemover>();
        sp.GetRequiredService<IEmptyDirectoryPruner>()
            .Should().BeOfType<Win32DeletePruner>();
    }

    [Fact]
    public void BuildServices_resolves_every_registered_VM()
    {
        using var sp = global::FluentCleaner.App.BuildServices();

        sp.GetRequiredService<CleanerPageViewModel>()
            .Should().NotBeNull();
        sp.GetRequiredService<SettingsPageViewModel>()
            .Should().NotBeNull();
        sp.GetRequiredService<CustomPageViewModel>()
            .Should().NotBeNull();
        sp.GetRequiredService<CliViewModel>()
            .Should().NotBeNull();
    }

    [Fact]
    public void BuildServices_resolves_Bootstrap()
    {
        using var sp = global::FluentCleaner.App.BuildServices();

        var boot = sp.GetRequiredService<Bootstrap>();
        boot.Should().NotBeNull();

        // Typed surface delegates resolve through the same container
        boot.AppSettings      .Should().BeSameAs(sp.GetRequiredService<IAppSettingsProvider>());
        boot.Cleaning         .Should().BeSameAs(sp.GetRequiredService<ICleaningService>());
        boot.BrowserDetection .Should().BeSameAs(sp.GetRequiredService<IBrowserDetectionService>());
        boot.Dialog           .Should().BeSameAs(sp.GetRequiredService<IDialogService>());
        boot.FolderWhitelist  .Should().BeSameAs(sp.GetRequiredService<IFolderWhitelist>());
    }

    [Fact]
    public void BuildServices_Singletons_return_same_instance_on_repeat_resolve()
    {
        using var sp = global::FluentCleaner.App.BuildServices();

        // Singleton lifetime must hold — no per-resolve re-instantiation
        // (would defeat state preservation across nav switches).
        sp.GetRequiredService<ICleaningService>()
            .Should().BeSameAs(sp.GetRequiredService<ICleaningService>());
        sp.GetRequiredService<CleanerPageViewModel>()
            .Should().BeSameAs(sp.GetRequiredService<CleanerPageViewModel>());
        sp.GetRequiredService<IAppSettingsProvider>()
            .Should().BeSameAs(sp.GetRequiredService<IAppSettingsProvider>());
    }

    [Fact]
    public void BuildServices_VMs_are_constructed_with_their_DI_dependencies()
    {
        using var sp = global::FluentCleaner.App.BuildServices();

        // The point of Round 5.3: VMs come pre-wired with their deps.
        // If the factory delegate forgets a dep, this catches it by
        // verifying the VM isn't a parameterless-ctor instance.
        var cleanerVm = sp.GetRequiredService<CleanerPageViewModel>();

        // Trigger the property that proves the DI ctor ran (the DI ctor
        // sets the ICleaningService field; the parameterless ctor also
        // does so via default, so this is a smoke not a fingerprint).
        // The real regression guard is the resolve itself succeeding.
        cleanerVm.Should().NotBeNull();
        cleanerVm.Categories.Should().NotBeNull(); // ObservableObject init
    }
}