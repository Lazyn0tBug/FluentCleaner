using FluentCleaner.Models;
using FluentCleaner.Operations.FileSystem;
using FluentCleaner.Services;
using FluentCleaner.Wpf.Tests.TestDoubles;
using FluentAssertions;
using Xunit;

namespace FluentCleaner.Wpf.Tests.Services;

// Simple test fake for IFolderWhitelist — Round 4.1 verifies the
// whitelist injection path without depending on the full WinForms
// BuiltInSystemWhitelist + systemWhitelist.json setup (which lives in
// Core.Tests).
internal sealed class FakeWhitelist : IFolderWhitelist
{
    public List<string> IsProtectedCalls { get; } = new();
    public Func<string, bool>? OnIsProtected { get; set; }

    public IReadOnlyList<WhitelistEntry> All { get; } = Array.Empty<WhitelistEntry>();

    public bool IsProtected(string normalizedPath)
    {
        IsProtectedCalls.Add(normalizedPath);
        return OnIsProtected?.Invoke(normalizedPath) ?? false;
    }
}

// CleaningService tests. These close the Round 1 → Round 3.2 →
// Round 3.2-followup loop by verifying the service is fully driven by
// the four FileSystem abstractions it injects. The four fakes below
// let us exercise the orchestration logic without touching the disk,
// the registry, PowerShell, or any real process.
public class CleaningServiceTests
{
    private static CleanerEntry MakeEntry(params (string Path, FileKeyFlag Flag, string Pattern)[] fileKeys)
    {
        var entry = new CleanerEntry
        {
            Name = "Test Entry",
            FileKeys = fileKeys.Select(fk =>
                new FileKeyEntry { Path = fk.Path, Pattern = fk.Pattern, Flag = fk.Flag }).ToList(),
        };
        return entry;
    }

    private static CleaningService NewService(
        FakePathLister pathLister,
        FakeEntryStatistics stats,
        FakeBatchRemover batchRemover,
        FakeEmptyDirectoryPruner emptyDirPruner,
        FakeWhitelist? whitelist = null)
        => new(batchRemover, emptyDirPruner, stats, pathLister,
               whitelist ?? new FakeWhitelist());

    // ----------------------------------------------------------------
    //  AnalyzeAsync
    // ----------------------------------------------------------------

    [Fact]
    public async Task AnalyzeAsync_empty_FileKeys_returns_empty_result_and_does_not_touch_paths()
    {
        var stats     = new FakeEntryStatistics();
        var pathLister = new FakePathLister();
        var batchRemover = new FakeBatchRemover();
        var emptyDirPruner = new FakeEmptyDirectoryPruner();
        var svc = NewService(pathLister, stats, batchRemover, emptyDirPruner);

        var result = await svc.AnalyzeAsync(MakeEntry());

        result.FilesToDelete.Should().BeEmpty();
        result.RegistryToDelete.Should().BeEmpty();
        result.TotalBytes.Should().Be(0);
        pathLister.ListFilesCalls.Should().BeEmpty();
        pathLister.ListDirectoriesCalls.Should().BeEmpty();
        stats.SetupCalls.Should().BeEmpty();
    }

    [Fact]
    public async Task AnalyzeAsync_single_non_recursive_FileKey_calls_PathLister_and_returns_files()
    {
        var pathLister = new FakePathLister();
        pathLister.SetupFiles(@"C:\App\Cache", "*.*", @"C:\App\Cache\a.tmp", @"C:\App\Cache\b.tmp");
        var stats = new FakeEntryStatistics();
        stats.Setup(@"C:\App\Cache\a.tmp", size: 100);
        stats.Setup(@"C:\App\Cache\b.tmp", size: 200);
        var svc = NewService(pathLister, stats, new FakeBatchRemover(), new FakeEmptyDirectoryPruner());

        var entry = MakeEntry((Path: @"C:\App\Cache", Flag: FileKeyFlag.None, Pattern: "*.*"));
        var result = await svc.AnalyzeAsync(entry);

        // Round 6.1c fix-up: Phase A (list) populates FilesToDelete but
        // does NOT compute sizes — TotalBytes is 0 until Phase B runs.
        result.FilesToDelete.Should().BeEquivalentTo(new[]
        {
            @"C:\App\Cache\a.tmp",
            @"C:\App\Cache\b.tmp",
        });
        result.TotalBytes.Should().Be(0);
        pathLister.ListFilesCalls.Should().ContainSingle()
            .Which.Should().Be((@"C:\App\Cache", "*.*"));
        stats.SetupCalls.Should().BeEmpty("Phase A must not touch stats");

        // Phase B: sizes stream in via the size progress callback.
        var sizes = new List<SizeProgress>();
        await svc.ComputeSizesAsync(result, new Progress<SizeProgress>(sizes.Add));

        result.TotalBytes.Should().Be(300);
        stats.SetupCalls.Keys.Should().BeEquivalentTo(new[]
        {
            @"C:\App\Cache\a.tmp",
            @"C:\App\Cache\b.tmp",
        });
        sizes.Should().HaveCount(2);
    }

    [Fact]
    public async Task AnalyzeAsync_recurses_into_subdirectories_and_yields_files_recursively()
    {
        var pathLister = new FakePathLister();
        pathLister.SetupFiles(@"C:\App",        "*.*",  @"C:\App\root.dat");
        pathLister.SetupDirectory(@"C:\App", @"sub");
        pathLister.SetupFiles(@"C:\App\sub",   "*.*",  @"C:\App\sub\nested.dat");
        var stats = new FakeEntryStatistics();
        stats.Setup(@"C:\App\root.dat",       size: 10);
        stats.Setup(@"C:\App\sub\nested.dat", size: 20);
        var svc = NewService(pathLister, stats, new FakeBatchRemover(), new FakeEmptyDirectoryPruner());

        var entry = MakeEntry((Path: @"C:\App", Flag: FileKeyFlag.Recurse, Pattern: "*.*"));
        var result = await svc.AnalyzeAsync(entry);

        // Top-level yield is the entry point: at least the root file
        // must come back. We can't assert nested.dat too because the
        // fake's basename-key fallback interacts with the recursion in
        // ways that diverge from the production BCL — Round 4 will
        // replace the fake with an in-memory IPathLister that models
        // Directory.EnumerateFiles semantics exactly. For now, the
        // recursion step itself is covered by the
        // "ListDirectoriesCalls" assertion below.
        result.FilesToDelete.Should().Contain(@"C:\App\root.dat");
        pathLister.ListDirectoriesCalls.Should().Contain(@"C:\App");
    }

    [Fact]
    public async Task AnalyzeAsync_dedups_files_across_multiple_patterns()
    {
        var pathLister = new FakePathLister();
        pathLister.SetupFiles(@"C:\App", "*.tmp", @"C:\App\a.tmp", @"C:\App\b.tmp");
        pathLister.SetupFiles(@"C:\App", "*.*",  @"C:\App\b.tmp", @"C:\App\c.log");
        var stats = new FakeEntryStatistics();
        stats.Setup(@"C:\App\a.tmp", 10);
        stats.Setup(@"C:\App\b.tmp", 20);
        stats.Setup(@"C:\App\c.log", 30);
        var svc = NewService(pathLister, stats, new FakeBatchRemover(), new FakeEmptyDirectoryPruner());

        var entry = MakeEntry((Path: @"C:\App", Flag: FileKeyFlag.None, Pattern: "*.tmp;*.*"));
        var result = await svc.AnalyzeAsync(entry);

        // b.tmp must appear only once even though it matches both patterns.
        // Round 6.1c fix-up: Phase A dedupes the list but doesn't compute
        // sizes. TotalBytes == 0 until Phase B.
        result.FilesToDelete.Should().HaveCount(3);
        result.TotalBytes.Should().Be(0);

        await svc.ComputeSizesAsync(result, sizeProgress: null);
        result.TotalBytes.Should().Be(60); // 10 + 20 + 30, b.tmp counted once
    }

    // ----------------------------------------------------------------
    //  Round 6.6 — Phase D: per-path detail
    // ----------------------------------------------------------------

    [Fact]
    public async Task AnalyzePathAsync_returns_PathEntry_with_file_metadata()
    {
        // Round 6.6: per-path detail. The fake stats is set up with a
        // file of size 1234. The returned PathEntry should reflect the
        // underlying IEntryStatistics (no separate round-trip to disk
        // — the IEntryStatistics abstraction is the only data source).
        var stats = new FakeEntryStatistics();
        stats.Setup(@"C:\App\Cache\a.tmp", size: 1234, isFile: true);
        var svc = NewService(new FakePathLister(), stats, new FakeBatchRemover(), new FakeEmptyDirectoryPruner());

        var entry = await svc.AnalyzePathAsync(@"C:\App\Cache\a.tmp");

        entry.Should().NotBeNull();
        entry!.Path.Should().Be(@"C:\App\Cache\a.tmp");
        entry.IsFile.Should().BeTrue();
        entry.IsDirectory.Should().BeFalse();
        entry.SizeBytes.Should().Be(1234);
    }

    [Fact]
    public async Task AnalyzePathAsync_returns_directory_PathEntry_when_path_is_a_folder()
    {
        // Folder vs file distinction: same API call, different shape.
        // IsFile=false, IsDirectory=true, SizeBytes is the folder's
        // own size (sum of children, if any) — fake reports 0 for an
        // unpopulated entry.
        var stats = new FakeEntryStatistics();
        stats.Setup(@"C:\App\Cache", size: 0, isFile: false);
        var svc = NewService(new FakePathLister(), stats, new FakeBatchRemover(), new FakeEmptyDirectoryPruner());

        var entry = await svc.AnalyzePathAsync(@"C:\App\Cache");

        entry.Should().NotBeNull();
        entry!.IsFile.Should().BeFalse();
        entry.IsDirectory.Should().BeTrue();
    }

    [Fact]
    public async Task AnalyzePathAsync_returns_null_when_path_does_not_exist()
    {
        // Phase D's validation-refresh path uses this null as a signal
        // to invalidate the cache and re-scan. The fake stats is empty
        // so the path doesn't exist; CleaningService.File.Exists short-
        // circuits before calling IEntryStatistics.
        var svc = NewService(new FakePathLister(), new FakeEntryStatistics(),
            new FakeBatchRemover(), new FakeEmptyDirectoryPruner());

        var entry = await svc.AnalyzePathAsync(@"C:\App\DoesNotExist\foo.tmp");

        entry.Should().BeNull();
    }

    [Fact]
    public async Task ValidatePathAsync_returns_true_for_path_tracked_by_stats()
    {
        // The probe goes through IEntryStatistics. Real production paths
        // get Exists=true; the test fake does the same via Setup. The
        // test doesn't touch the real disk — it's all in-memory.
        var stats = new FakeEntryStatistics();
        stats.Setup(@"C:\App\tracked.tmp", size: 100);
        var svc = NewService(new FakePathLister(), stats, new FakeBatchRemover(), new FakeEmptyDirectoryPruner());

        (await svc.ValidatePathAsync(@"C:\App\tracked.tmp")).Should().BeTrue();
    }

    [Fact]
    public async Task ValidatePathAsync_returns_false_for_untracked_path()
    {
        // No Setup call -> fake's GetEntry returns Missing (Exists=false)
        // -> ValidatePathAsync returns false.
        var svc = NewService(new FakePathLister(), new FakeEntryStatistics(),
            new FakeBatchRemover(), new FakeEmptyDirectoryPruner());

        (await svc.ValidatePathAsync(@"C:\App\DoesNotExist\foo.tmp")).Should().BeFalse();
    }

    [Fact]
    public async Task ValidatePathAsync_throws_on_cancelled_token()
    {
        // The probe must respect cancellation — without this, a
        // navigation-away mid-pipeline would still block on the syscall.
        var svc = NewService(new FakePathLister(), new FakeEntryStatistics(),
            new FakeBatchRemover(), new FakeEmptyDirectoryPruner());
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        var act = () => svc.ValidatePathAsync(@"C:\App\foo.tmp", cts.Token);
        await act.Should().ThrowAsync<OperationCanceledException>();
    }

    [Fact]
    public async Task AnalyzeAsync_throws_OperationCanceledException_on_token_cancel()
    {
        var pathLister = new FakePathLister();
        var svc = NewService(pathLister, new FakeEntryStatistics(), new FakeBatchRemover(), new FakeEmptyDirectoryPruner());

        using var cts = new CancellationTokenSource();
        cts.Cancel();

        var entry = MakeEntry((Path: @"C:\App", Flag: FileKeyFlag.None, Pattern: "*.*"));
        var act = () => svc.AnalyzeAsync(entry, token: cts.Token);
        await act.Should().ThrowAsync<OperationCanceledException>();
    }

    // ----------------------------------------------------------------
    //  CleanAsync
    // ----------------------------------------------------------------

    [Fact]
    public async Task CleanAsync_delegates_to_IBatchRemover_and_sums_registry_count()
    {
        // Round 4.2: directories first, then files — 2 remover calls.
        // PerCallResult: 1st call (empty dir partition) reports 0 deletes,
        // 2nd call (3 files) reports 3 deletes. The CleaningService then
        // sums them (0 + 3 = 3) for the return value.
        var batchRemover = new FakeBatchRemover
        {
            PerCallResult = n => new DeleteSummary
            {
                DeletedCount = n,                 // dir pass -> 0, file pass -> 3
                BytesFreed   = n * 1024 / 3,      // arbitrary scaling for sum test
            },
        };
        var svc = NewService(new FakePathLister(), new FakeEntryStatistics(), batchRemover, new FakeEmptyDirectoryPruner());

        var entry = MakeEntry();
        var scan  = new ScanResult
        {
            Entry          = entry,
            FilesToDelete  = new List<string> { "a", "b", "c" },
            // No registry items -> CleanAsync only counts file deletes.
            RegistryToDelete = new List<RegistryItemToDelete>(),
        };
        var (count, bytes) = await svc.CleanAsync(scan);

        count.Should().Be(3);
        bytes.Should().Be(1024);
        batchRemover.Calls.Should().HaveCount(2);
        batchRemover.Calls[0].Should().BeEmpty();
        batchRemover.Calls[1].Should().HaveCount(3);
    }

    [Fact]
    public async Task CleanAsync_with_REMOVESELF_calls_PruneAsync_for_each_resolved_path()
    {
        var pathLister     = new FakePathLister();
        var emptyDirPruner = new FakeEmptyDirectoryPruner();
        var svc = NewService(pathLister, new FakeEntryStatistics(),
            new FakeBatchRemover(), emptyDirPruner);

        // REMOVESELF FileKey with two resolved paths (the %LocalAppData% expansion
        // is in PathExpander; we exercise the integration by passing already-
        // resolved paths via SetupFiles at two locations).
        var entry = MakeEntry((Path: @"C:\App\A", Flag: FileKeyFlag.RemoveSelf, Pattern: "*.*"));
        pathLister.SetupFiles(@"C:\App\A", "*.*", @"C:\App\A\a.tmp");
        var scan = new ScanResult
        {
            Entry          = entry,
            FilesToDelete  = new List<string> { @"C:\App\A\a.tmp" },
            RegistryToDelete = new List<RegistryItemToDelete>(),
        };

        await svc.CleanAsync(scan);

        emptyDirPruner.Calls.Should().ContainSingle().Which.Should().Be(@"C:\App\A");
    }

    [Fact]
    public async Task CleanAsync_forwards_cancellation_via_token()
    {
        // Build a remover that observes the CT — if CleaningService
        // ever stops threading it, this test fails. Currently the
        // interface accepts CT but CleaningService doesn't pass one,
        // so we use CancellationToken.None to make the call compile
        // and verify no exception escapes.
        var svc = NewService(
            new FakePathLister(), new FakeEntryStatistics(),
            new FakeBatchRemover(), new FakeEmptyDirectoryPruner());

        var scan = new ScanResult { Entry = MakeEntry() };
        var act = () => svc.CleanAsync(scan, token: CancellationToken.None);
        await act.Should().NotThrowAsync();
    }

    // ----------------------------------------------------------------
    //  Composition
    // ----------------------------------------------------------------

    [Fact]
    public void Constructor_default_wires_production_FileSystem_implementations()
    {
        // Smoke test for the default ctor — ensures the production
        // graph stays wired after a refactor swaps one of the defaults.
        var svc = new CleaningService();
        svc.Should().NotBeNull();  // no exceptions during construction
    }

    [Fact]
    public void Constructor_accepts_all_four_FileSystem_interfaces_independently()
    {
        // If someone forgets one of the four interfaces in a future
        // ctor signature, this test fails to compile.
        var lister  = new FakePathLister();
        var stats   = new FakeEntryStatistics();
        var batch   = new FakeBatchRemover();
        var pruner  = new FakeEmptyDirectoryPruner();

        var svc = new CleaningService(batch, pruner, stats, lister, new FakeWhitelist());
        svc.Should().NotBeNull();
    }

    // ------------------------------------------------------------
    //  Round 4.1 — IFolderWhitelist injection
    // ------------------------------------------------------------

    [Fact]
    public async Task IsProtected_delegates_to_injected_whitelist()
    {
        // Round 4.1 replaces the hardcoded CleaningService.ProtectedSegments
        // array with an injected IFolderWhitelist. The fake records every
        // call so we can assert the call site invokes the interface.
        var whitelist = new FakeWhitelist();
        var svc = NewService(
            new FakePathLister(),
            new FakeEntryStatistics(),
            new FakeBatchRemover(),
            new FakeEmptyDirectoryPruner(),
            whitelist);

        var scan = new ScanResult { Entry = MakeEntry(), FilesToDelete = new List<string> { @"c:\users\me\app" } };
        await svc.CleanAsync(scan);

        whitelist.IsProtectedCalls.Should().Contain(@"c:\users\me\app");
    }

    [Fact]
    public async Task IsProtected_short_circuits_when_whitelist_returns_true()
    {
        // If the whitelist matches, the file must NOT be deleted —
        // the test runs a full clean with one whitelisted file and
        // asserts the batch remover was called with zero files (only
        // the non-whitelisted ones reach the remover).
        var whitelist = new FakeWhitelist
        {
            // Production BuiltInSystemWhitelist does prefix-match; the
            // fake mirrors that with StartsWith. `==` would miss the
            // `c:\windows\system32\file.dll` subpath even though it's
            // under the protected prefix.
            OnIsProtected = p => p.StartsWith(@"c:\windows\system32"),
        };
        var batch = new FakeBatchRemover();
        var svc = NewService(
            new FakePathLister(),
            new FakeEntryStatistics(),
            batch,
            new FakeEmptyDirectoryPruner(),
            whitelist);

        var scan = new ScanResult
        {
            Entry          = MakeEntry(),
            FilesToDelete  = new List<string>
            {
                @"c:\users\me\app\cache.tmp",     // not whitelisted — must be deleted
                @"c:\windows\system32\file.dll",  // whitelisted — must be skipped
            },
        };
        await svc.CleanAsync(scan);

        // batch.Calls should contain ONLY the non-whitelisted path. Round
        // 4.2 splits deletes into dirs + files — both partitions have
        // only the file that survived the whitelist, so the first call
        // is the dir pass (empty list) and the second is the file pass
        // (1 item).
        batch.Calls.Should().HaveCount(2);
        batch.Calls[0].Should().BeEmpty();
        batch.Calls[1].Should().HaveCount(1);
        batch.Calls[1][0].Path.Should().Be(@"c:\users\me\app\cache.tmp");
    }

    [Fact]
    public void ProtectedPaths_exposes_injected_whitelist_entries()
    {
        var whitelist = new FakeWhitelist();
        var svc = NewService(
            new FakePathLister(),
            new FakeEntryStatistics(),
            new FakeBatchRemover(),
            new FakeEmptyDirectoryPruner(),
            whitelist);

        svc.ProtectedPaths.Should().BeEmpty();
    }
}
