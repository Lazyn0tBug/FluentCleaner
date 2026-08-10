using FluentCleaner.Models.Abstractions;
using Xunit;

namespace FluentCleaner.WinForms.Tests.Models.Abstractions;

// PHASE 12 tests for the JSON file-backed IRepository. Each test uses
// a fresh temp file so they don't interfere with each other.
public class JsonRepositoryTests : IDisposable
{
    private readonly string _filePath;

    public JsonRepositoryTests()
    {
        _filePath = Path.Combine(Path.GetTempPath(),
            $"fcleaner-jsonrepo-{Guid.NewGuid():N}.json");
    }

    public void Dispose()
    {
        try { File.Delete(_filePath); } catch { /* ignore */ }
    }

    private sealed record Item(int Id, string Name);

    [Fact]
    public void NewRepo_MissingFile_ReturnsEmpty()
    {
        var repo = new JsonRepository<Item>(_filePath);
        Assert.Empty(repo.GetAll());
    }

    [Fact]
    public void Add_ThenGetAll_ReturnsItem()
    {
        var repo = new JsonRepository<Item>(_filePath);
        var item = new Item(1, "one");
        repo.Add(item);

        Assert.Single(repo.GetAll());
        Assert.Same(item, repo.GetAll()[0]);
    }

    [Fact]
    public void PersistsAcrossInstances()
    {
        var item = new Item(42, "answer");
        using (var repo = new JsonRepository<Item>(_filePath))
            repo.Add(item);

        // New repo instance on the same file should see the persisted item.
        var repo2 = new JsonRepository<Item>(_filePath);
        Assert.Single(repo2.GetAll());
        Assert.Equal(42, repo2.GetAll()[0].Id);
    }

    [Fact]
    public void Remove_PersistsRemoval()
    {
        var repo = new JsonRepository<Item>(_filePath);
        var a = new Item(1, "a");
        var b = new Item(2, "b");
        repo.Add(a);
        repo.Add(b);
        repo.Remove(a);

        Assert.Single(repo.GetAll());
        Assert.Equal(2, repo.GetAll()[0].Id);
    }

    [Fact]
    public void Clear_PersistsEmpty()
    {
        var repo = new JsonRepository<Item>(_filePath);
        repo.Add(new Item(1, "a"));
        repo.Add(new Item(2, "b"));
        repo.Clear();

        Assert.Empty(repo.GetAll());
        using var repo2 = new JsonRepository<Item>(_filePath);
        Assert.Empty(repo2.GetAll());
    }

    [Fact]
    public void Find_PersistedPredicate()
    {
        var repo = new JsonRepository<Item>(_filePath);
        repo.Add(new Item(1, "alpha"));
        repo.Add(new Item(2, "beta"));

        var found = repo.Find(x => x.Name == "beta");
        Assert.NotNull(found);
        Assert.Equal(2, found!.Id);
    }

    [Fact]
    public void CorruptJsonFile_StartsEmpty()
    {
        // The POC doesn't yet have a "corrupt file backup" strategy: we
        // just start fresh. The lock test confirms we don't crash.
        File.WriteAllText(_filePath, "{ this is not valid json");
        var repo = new JsonRepository<Item>(_filePath);

        Assert.Empty(repo.GetAll());
    }

    [Fact]
    public void EmptyFilePath_Throws()
    {
        // .NET 9's ArgumentException.ThrowIfNullOrEmpty throws
        // ArgumentNullException for both null and empty (the helper
        // delegates to ArgumentNullException.ThrowIfNull first). Accept
        // either ArgumentException or any subclass.
        Assert.ThrowsAny<ArgumentException>(() => new JsonRepository<Item>(""));
        Assert.ThrowsAny<ArgumentException>(() => new JsonRepository<Item>(null!));
    }
}
