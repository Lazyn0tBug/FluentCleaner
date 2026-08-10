using FluentCleaner.Models.Abstractions;
using Xunit;

namespace FluentCleaner.WinForms.Tests.Models.Abstractions;

// PHASE 12 tests for JsonSettingsStore<T>.
public class JsonSettingsStoreTests : IDisposable
{
    private readonly string _filePath;

    public JsonSettingsStoreTests()
    {
        _filePath = Path.Combine(Path.GetTempPath(),
            $"fcleaner-jsonsetting-{Guid.NewGuid():N}.json");
    }

    public void Dispose()
    {
        try { File.Delete(_filePath); } catch { /* ignore */ }
    }

    private sealed record Settings(int Volume, bool Mute);

    [Fact]
    public void Load_MissingFile_ReturnsNull()
    {
        var store = new JsonSettingsStore<Settings>(_filePath);
        Assert.Null(store.Load());
    }

    [Fact]
    public void SaveThenLoad_RoundTrips()
    {
        var store1 = new JsonSettingsStore<Settings>(_filePath);
        store1.Save(new Settings(Volume: 50, Mute: true));

        var store2 = new JsonSettingsStore<Settings>(_filePath);
        var loaded = store2.Load();
        Assert.NotNull(loaded);
        Assert.Equal(50, loaded!.Volume);
        Assert.True(loaded.Mute);
    }

    [Fact]
    public void Save_OverwritesOldValue()
    {
        var store = new JsonSettingsStore<Settings>(_filePath);
        store.Save(new Settings(Volume: 10, Mute: false));
        store.Save(new Settings(Volume: 99, Mute: true));

        var loaded = store.Load();
        Assert.Equal(99, loaded!.Volume);
        Assert.True(loaded.Mute);
    }

    [Fact]
    public void Save_NullValue_Throws()
    {
        var store = new JsonSettingsStore<Settings>(_filePath);
        Assert.Throws<ArgumentNullException>(() => store.Save(null!));
    }

    [Fact]
    public void EmptyFilePath_Throws()
    {
        Assert.ThrowsAny<ArgumentException>(() => new JsonSettingsStore<Settings>(""));
        Assert.ThrowsAny<ArgumentException>(() => new JsonSettingsStore<Settings>(null!));
    }

    [Fact]
    public void CorruptJsonFile_ReturnsNull()
    {
        // Mirrors the JsonRepository contract: malformed file is
        // treated as missing rather than crashing. Caller decides
        // whether to fall back to defaults.
        File.WriteAllText(_filePath, "{ not valid json");
        var store = new JsonSettingsStore<Settings>(_filePath);
        Assert.Null(store.Load());
    }

    [Fact]
    public void IDisposable_AfterDispose_Throws()
    {
        var store = new JsonSettingsStore<Settings>(_filePath);
        store.Dispose();
        Assert.Throws<ObjectDisposedException>(() => store.Load());
        Assert.Throws<ObjectDisposedException>(() => store.Save(new Settings(1, false)));
    }
}
