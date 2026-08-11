using FluentCleaner.Services;
using FluentAssertions;
using Xunit;

namespace FluentCleaner.Wpf.Tests.Services;

// AppSettingsProvider tests — verifies the IAppSettingsProvider contract:
// Settings returns the injected instance, ctor rejects null, interface
// assignment preserves the contract.
//
// Round 5.1: thin adapter, no behavior under test beyond identity
// + null-check. Future tests for AppSettings's own behavior live in
// Core.Tests (it lives in Wpf for legacy reasons but has no UI deps).
public class AppSettingsProviderTests
{
    [Fact]
    public void Settings_returns_the_injected_AppSettings()
    {
        var settings = new AppSettings();
        var sut       = new AppSettingsProvider(settings);

        sut.Settings.Should().BeSameAs(settings);
    }

    [Fact]
    public void Ctor_throws_on_null_settings()
    {
        var act = () => new AppSettingsProvider(null!);
        // .NET 9 ArgumentNullException: type + ParamName "settings".
        // We assert the exception type; the ParamName assertion is left
        // to a Core.Tests smoke check on ArgumentNullException behavior
        // because string message format varies between runtime versions.
        act.Should().Throw<ArgumentNullException>()
            .Where(ex => ex.ParamName == "settings");
    }

    [Fact]
    public void IAppSettingsProvider_contract_holds()
    {
        // The interface is the contract callers depend on; this test
        // catches accidental signature drift (interface change without
        // matching implementation update).
        IAppSettingsProvider sut = new AppSettingsProvider(new AppSettings());

        sut.Settings.Should().NotBeNull();
        sut.Settings.Should().BeAssignableTo<AppSettings>();
    }
}
