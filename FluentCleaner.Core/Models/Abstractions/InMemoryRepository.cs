namespace FluentCleaner.Models.Abstractions;

// PHASE 11.2: in-memory implementation of IRepository<T>. Single
// storage location for now: a List<T>. Future SQLite-backed
// implementations replace this class without touching consumers.
//
// Thread-safety: NOT thread-safe by design. The POC runs in a single
// UI thread; the WinForms Forms/Controls hand the repository to
// services synchronously. If we ever go async (and we will, at the
// latest when this gets a SQLite backend), this class should be
// either:
//   - wrapped in a lock (cheap, but blocks the UI thread), or
//   - rebuilt as a thread-safe snapshot store (ConcurrentDictionary
//     or similar).
// This is documented here so we don't introduce a bug when the
// SQLite work starts.
//
// Mutability: the internal List<T> is mutable; the public API returns
// only IReadOnlyList<T> views. Consumers can never get a reference they
// could mutate in place.
public sealed class InMemoryRepository<T> : IRepository<T> where T : class
{
    private readonly List<T> _items = new();

    public IReadOnlyList<T> GetAll() => _items.AsReadOnly();

    public T? Find(Predicate<T> match)
    {
        if (match is null) throw new ArgumentNullException(nameof(match));
        foreach (var item in _items)
            if (match(item)) return item;
        return null;
    }

    public void Add(T item)
    {
        if (item is null) throw new ArgumentNullException(nameof(item));
        _items.Add(item);
    }

    public void Remove(T item)
    {
        if (item is null) throw new ArgumentNullException(nameof(item));
        _items.Remove(item);
    }

    public void Clear() => _items.Clear();
}
