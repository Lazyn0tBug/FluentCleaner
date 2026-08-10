using FluentCleaner.Services;
using Xunit;

namespace FluentCleaner.Wpf.Tests;

// AppSettings.Instance is a global singleton persisted to disk.
// Tests that mutate it (AddFileExclusion, AddFolderExclusion, etc.)
// run sequentially and each one takes a snapshot + restores in
// finally. To keep them robust against stale disk state from earlier
// (crashed) test runs, every test class that touches GlobalExclusions
// implements IClassFixture<AppSettingsFixture>.
//
// The fixture clears + reloads AppSettings.Instance.GlobalExclusions
// before any test in the class runs. This isolates the tests from
// state left on disk by a previous crashed run.
public sealed class AppSettingsFixture
{
    public AppSettingsFixture()
    {
        var settings = AppSettings.Instance;
        settings.GlobalExclusions.Clear();
        // Don't save — we just want the in-memory singleton cleared.
    }
}

[CollectionDefinition("AppSettings")]
public sealed class AppSettingsCollection : ICollectionFixture<AppSettingsFixture> { }
