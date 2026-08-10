using System.Text.Json;

namespace FluentCleaner.Models.Abstractions;

// PHASE 12: JSON file-backed implementation of IRepository<T>. Whole-file
// rewrite on every Add/Remove/Clear — O(n) reads/writes, but our data
// (custom entries, settings) is small (≤ dozens of items). The IRepository
// surface stays the same; consumers don't care.
//
// Concurrency: not handled. The POC is single-threaded; if a future
// SQLite-backed implementation exists, the lock moves there.
//
// Serialization: System.Text.Json (no new package). The T must be
// JSON-serializable. Records with primitive / string fields work. Type
// holding an ILogger or other live service may not round-trip — the
// serializer skips such properties silently. This is a constraint
// enforced by the consumer, not the repository.
//
// Implements IDisposable so consumers can scope the repository with
// `using var repo = new JsonRepository<T>(path);`. Today there's no
// long-lived resource to release; the implication is mainly that the
// lock object is freed. Document this is a forward-compatible seam
// for the SQLite/SQL backend that will hold a real connection.
public sealed class JsonRepository<T> : IRepository<T>, IDisposable where T : class
{
    private readonly string _filePath;
    private readonly JsonSerializerOptions _jsonOptions;
    private readonly object _gate = new();
    private List<T> _items;
    private bool _disposed;

    public JsonRepository(string filePath)
    {
        if (string.IsNullOrEmpty(filePath)) throw new ArgumentException("Path required", nameof(filePath));
        _filePath = filePath;
        _jsonOptions = new JsonSerializerOptions { WriteIndented = true };
        _items = LoadFromDisk();
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        // No long-lived resource to release today. Lock object is GC-eligible
        // once the repo is unreferenced. Hook here for a future SQL connection.
    }

    public IReadOnlyList<T> GetAll()
    {
        lock (_gate) return _items.AsReadOnly();
    }

    public T? Find(Predicate<T> match)
    {
        if (match is null) throw new ArgumentNullException(nameof(match));
        lock (_gate)
        {
            foreach (var item in _items)
                if (match(item)) return item;
            return null;
        }
    }

    public void Add(T item)
    {
        if (item is null) throw new ArgumentNullException(nameof(item));
        lock (_gate)
        {
            _items.Add(item);
            SaveToDisk(_items);
        }
    }

    public void Remove(T item)
    {
        if (item is null) throw new ArgumentNullException(nameof(item));
        lock (_gate)
        {
            _items.Remove(item);
            SaveToDisk(_items);
        }
    }

    public void Clear()
    {
        lock (_gate)
        {
            _items.Clear();
            SaveToDisk(_items);
        }
    }

    // Disk I/O

    private List<T> LoadFromDisk()
    {
        var dir = Path.GetDirectoryName(_filePath);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        if (!File.Exists(_filePath)) return new List<T>();
        try
        {
            var json = File.ReadAllText(_filePath);
            return JsonSerializer.Deserialize<List<T>>(json, _jsonOptions) ?? new List<T>();
        }
        catch (JsonException)
        {
            // Malformed file: start fresh. The POC doesn't yet have a
            // "corrupt file → backup + recover" strategy; we just lose
            // the data. SQLite migration would replace this with a
            // proper error path.
            return new List<T>();
        }
    }

    private void SaveToDisk(List<T> items)
    {
        var json = JsonSerializer.Serialize(items, _jsonOptions);
        File.WriteAllText(_filePath, json);
    }
}
