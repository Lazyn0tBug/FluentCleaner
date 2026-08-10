using System.Text.Json;

namespace FluentCleaner.Models.Abstractions;

// PHASE 12: single-value (settings) variant of the JSON-on-disk store.
// Whereas JsonRepository<T> wraps a LIST of T (for collections such as
// custom cleaner entries), JsonSettingsStore<T> wraps a SINGLE T (for
// settings files such as AppSettings).
//
// The shape mirrors the AppSettings API: Load() returns the current
// value or null if the file is missing; Save(T value) overwrites the file.
// There is no "Add" / "Remove" / "Find" — the equivalent operations are
// "create or read T" and "replace T".
//
// Like JsonRepository this is single-threaded. The lock guards reads
// against concurrent writes (rare in the POC, but cheap to add).
public sealed class JsonSettingsStore<T> where T : class
{
    private readonly string _filePath;
    private readonly JsonSerializerOptions _jsonOptions;
    private readonly object _gate = new();
    private bool _disposed;

    public JsonSettingsStore(string filePath)
    {
        if (string.IsNullOrEmpty(filePath)) throw new ArgumentException("Path required", nameof(filePath));
        _filePath = filePath;
        _jsonOptions = new JsonSerializerOptions { WriteIndented = true };
    }

    public T? Load()
    {
        if (_disposed) throw new ObjectDisposedException(nameof(JsonSettingsStore<T>));
        if (!File.Exists(_filePath)) return null;
        var dir = Path.GetDirectoryName(_filePath);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);

        lock (_gate)
        {
            try
            {
                var json = File.ReadAllText(_filePath);
                return JsonSerializer.Deserialize<T>(json, _jsonOptions);
            }
            catch (JsonException)
            {
                // Malformed settings file: treat as missing. The POC
                // doesn't have a "corrupt file backup" strategy; callers
                // will get a null T and decide what to do.
                return null;
            }
        }
    }

    public void Save(T value)
    {
        if (_disposed) throw new ObjectDisposedException(nameof(JsonSettingsStore<T>));
        if (value is null) throw new ArgumentNullException(nameof(value));
        var dir = Path.GetDirectoryName(_filePath);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);

        lock (_gate)
        {
            var json = JsonSerializer.Serialize(value, _jsonOptions);
            File.WriteAllText(_filePath, json);
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        // No long-lived resource to release. Lock object is GC-eligible
        // once the store is unreferenced. Sealed for the future SQL backend.
    }
}
