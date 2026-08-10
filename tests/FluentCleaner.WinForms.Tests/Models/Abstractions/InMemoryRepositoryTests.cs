using FluentCleaner.Models.Abstractions;
using Xunit;

namespace FluentCleaner.WinForms.Tests.Models.Abstractions;

// PHASE 11.2: tests for the in-memory repository. These are the
// foundation tests: once this abstraction is exercised, the
// service-level tests can use a real InMemoryRepository instead of
// mocking the IRepository interface.
public class InMemoryRepositoryTests
{
    private sealed record Item(int Id, string Name);

    [Fact]
    public void NewRepository_IsEmpty()
    {
        var repo = new InMemoryRepository<Item>();
        Assert.Empty(repo.GetAll());
    }

    [Fact]
    public void Add_ThenGetAll_ReturnsItem()
    {
        var repo = new InMemoryRepository<Item>();
        var item = new Item(1, "one");
        repo.Add(item);

        var all = repo.GetAll();
        Assert.Single(all);
        Assert.Same(item, all[0]);
    }

    [Fact]
    public void GetAll_ReturnsReadOnlyView()
    {
        // The returned list must not allow cast-back to a mutable type.
        // The interface declares IReadOnlyList<T>; verifying this here
        // guards against an accidental refactor that weakens the return
        // type to IList<T>.
        var repo = new InMemoryRepository<Item>();
        repo.Add(new Item(1, "one"));

        var all = repo.GetAll();
        Assert.IsAssignableFrom<IReadOnlyList<Item>>(all);
    }

    [Fact]
    public void Find_Match_ReturnsFirstMatching()
    {
        var repo = new InMemoryRepository<Item>();
        repo.Add(new Item(1, "alpha"));
        repo.Add(new Item(2, "beta"));
        repo.Add(new Item(3, "beta"));

        var found = repo.Find(x => x.Name == "beta");
        Assert.NotNull(found);
        Assert.Equal(2, found!.Id);
    }

    [Fact]
    public void Find_NoMatch_ReturnsNull()
    {
        var repo = new InMemoryRepository<Item>();
        repo.Add(new Item(1, "alpha"));

        Assert.Null(repo.Find(x => x.Name == "missing"));
    }

    [Fact]
    public void Find_NullPredicate_Throws()
    {
        var repo = new InMemoryRepository<Item>();
        Assert.Throws<ArgumentNullException>(() => repo.Find(null!));
    }

    [Fact]
    public void Remove_ExistingItem_LeavesOthers()
    {
        var repo = new InMemoryRepository<Item>();
        var a = new Item(1, "a");
        var b = new Item(2, "b");
        var c = new Item(3, "c");
        repo.Add(a); repo.Add(b); repo.Add(c);

        repo.Remove(b);

        var all = repo.GetAll();
        Assert.Equal(2, all.Count);
        Assert.Same(a, all[0]);
        Assert.Same(c, all[1]);
    }

    [Fact]
    public void Remove_NotPresent_NoOp()
    {
        var repo = new InMemoryRepository<Item>();
        repo.Add(new Item(1, "a"));
        repo.Remove(new Item(99, "missing"));

        Assert.Single(repo.GetAll());
    }

    [Fact]
    public void Clear_RemovesAll()
    {
        var repo = new InMemoryRepository<Item>();
        repo.Add(new Item(1, "a"));
        repo.Add(new Item(2, "b"));
        repo.Clear();

        Assert.Empty(repo.GetAll());
    }

    [Fact]
    public void Add_DuplicateItems_KeepsAll()
    {
        // The repository treats items as opaque values. It does not
        // de-duplicate by Id or any other key. If you want uniqueness,
        // it's the caller's job (or a future IRepository<T>.AddUnique).
        var repo = new InMemoryRepository<Item>();
        var item = new Item(1, "a");
        repo.Add(item);
        repo.Add(item);
        repo.Add(item);

        Assert.Equal(3, repo.GetAll().Count);
    }

    [Fact]
    public void Add_NullItem_Throws()
    {
        var repo = new InMemoryRepository<Item>();
        Assert.Throws<ArgumentNullException>(() => repo.Add(null!));
    }

    [Fact]
    public void Remove_NullItem_Throws()
    {
        var repo = new InMemoryRepository<Item>();
        Assert.Throws<ArgumentNullException>(() => repo.Remove(null!));
    }
}
