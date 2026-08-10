namespace FluentCleaner.Models.Abstractions;

// PHASE 11.2: IRepository — the minimal CRUD-shaped abstraction every
// collection-shaped service depends on. InMemoryRepository is the only
// implementation for now; a SQLite/JSON implementation can drop in
// later because every service talks to IRepository, not to a concrete
// type.
//
// Design choices taken deliberately (and worth re-examining at Step 2's
// completion):
//   - Sync (not async). In-memory is sync; SQLite adds async only when
//     the storage backend does. Adding async now would force every
//     caller to await even though the operation is cheap.
//   - Predicate&lt;T&gt; for Find. Predicates are simple, composable,
//     and don't require Expression&lt;Func&gt; trees or LINQ providers.
//     A future SQLite-backed implementation can translate them to
//     SQL WHERE clauses if needed; for now this is the lightest
//     option that works.
//   - IReadOnlyList&lt;T&gt; from GetAll. Services must not mutate the
//     stored collection; add/remove go through the IRepository.
//
// The interface is intentionally small. Methods that the current
// services don't need (count, batch save, transactions) are deliberately
// not added — YAGNI. They'll come when an actual consumer needs them.
public interface IRepository<T> where T : class
{
    IReadOnlyList<T> GetAll();

    // Returns the first item matching the predicate, or null if none.
    // Null on no-match is the standard "Find" contract; consumers do
    // `result ?? default(T)` or branch on null.
    T? Find(Predicate<T> match);

    void Add(T item);

    void Remove(T item);

    // Resets the repository to empty. Useful for tests and for
    // "discard all custom entries" type operations.
    void Clear();
}
