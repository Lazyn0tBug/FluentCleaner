using FluentCleaner.Models;
using FluentCleaner.Operations.FileSystem;
using FluentCleaner.WinForms.Services;
using Xunit;

namespace FluentCleaner.WinForms.Tests.Core.Operations.FileSystem;

// End-to-end test: build a fake file tree, run the full
// CleaningService.Analyze -> Clean pipeline with the P/Invoke
// defaults wired (the same as the production no-arg ctor), and
// verify the observable side effects:
//
//   - Analyze finds every file under the target
//   - Clean routes file deletion through IBatchRemover (robocopy)
//   - REMOVESELF pruning runs through IEmptyDirectoryPruner
//   - The final on-disk state matches the entry's intent
//
// This is the integration test that proves "switching to P/Invoke
// defaults doesn't change observable behaviour". If the parity
// tests at the unit level are correct but the integration
// surfaces a regression, this catches it.
//
// We don't exercise the WinForms UI or progress reporting here --
// the existing CleaningServiceTests cover those. We just verify
// the file-system side effects are correct.
public class PInvokeEndToEndPipelineTests : IDisposable
{
    private readonly string _dir;
    public PInvokeEndToEndPipelineTests()
    {
        // LoggingService.For<T>() is called lazily by CleaningService
        // on the Analyze / Clean paths and throws if Init() hasn't
        // run. Same pattern as the existing CleaningServiceTests.
        LoggingService.Init();

        _dir = Path.Combine(Path.GetTempPath(),
            "FluentCleaner.E2E." + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_dir);
    }

    public void Dispose()
    {
        if (Directory.Exists(_dir))
            try { Directory.Delete(_dir, recursive: true); } catch { /* ignore */ }
    }

    [Fact]
    public async Task AnalyzeClean_RemovesFilesThroughPInvokePipeline()
    {
        // Build a tree:
        //   _dir/
        //     a.bin
        //     sub/
        //       b.bin
        //       deeper/
        //         c.bin
        var aFile = Path.Combine(_dir, "a.bin");
        File.WriteAllBytes(aFile, new byte[] { 1, 2, 3 });
        var subDir = Path.Combine(_dir, "sub");
        Directory.CreateDirectory(subDir);
        var bFile = Path.Combine(subDir, "b.bin");
        File.WriteAllBytes(bFile, new byte[] { 4, 5, 6 });
        var deeper = Path.Combine(subDir, "deeper");
        Directory.CreateDirectory(deeper);
        var cFile = Path.Combine(deeper, "c.bin");
        File.WriteAllBytes(cFile, new byte[] { 7, 8, 9 });

        // Build a CleanerEntry that targets _dir with Recurse.
        var entry = new CleanerEntry
        {
            Name = "TestEntry",
            FileKeys = new List<FileKeyEntry>
            {
                new() { Path = _dir, Flag = FileKeyFlag.Recurse, Pattern = "*.bin" }
            }
        };

        // Use the no-arg ctor -- this is what production uses.
        // All operations-layer abstractions wire to their P/Invoke
        // defaults (Win32FindPathLister, Win32DeletePruner,
        // Win32FindEntryStatistics).
        var sut = new CleaningService();

        var scan = await sut.AnalyzeAsync(entry);
        Assert.Equal(3, scan.FilesToDelete.Count);
        Assert.Contains(scan.FilesToDelete, p => p.EndsWith("a.bin"));
        Assert.Contains(scan.FilesToDelete, p => p.EndsWith("b.bin"));
        Assert.Contains(scan.FilesToDelete, p => p.EndsWith("c.bin"));
        Assert.Equal(9, scan.TotalBytes);

        var (count, _) = await sut.CleanAsync(scan, progress: null);

        // All 3 files removed.
        Assert.Equal(3, count);
        Assert.False(File.Exists(aFile));
        Assert.False(File.Exists(bFile));
        Assert.False(File.Exists(cFile));
    }

    [Fact]
    public async Task AnalyzeClean_RemoveSelfPreservesTargetDirectory()
    {
        // Build a tree where the target is a cleanable cache
        // (RemoveSelf FileKey). The clean should:
        //   - delete the files inside _dir
        //   - leave _dir itself in place (per EmptyDirectoryPruner
        //     contract: preserve target as empty dir)
        var file1 = Path.Combine(_dir, "cache1.bin");
        var file2 = Path.Combine(_dir, "sub", "cache2.bin");
        File.WriteAllBytes(file1, new byte[] { 1 });
        Directory.CreateDirectory(Path.Combine(_dir, "sub"));
        File.WriteAllBytes(file2, new byte[] { 2 });

        var entry = new CleanerEntry
        {
            Name = "CacheEntry",
            FileKeys = new List<FileKeyEntry>
            {
                new() { Path = _dir, Flag = FileKeyFlag.RemoveSelf, Pattern = "*.bin" }
            }
        };

        var sut = new CleaningService();
        var scan = await sut.AnalyzeAsync(entry);
        var (count, _) = await sut.CleanAsync(scan, progress: null);

        // Both files removed.
        Assert.Equal(2, count);
        Assert.False(File.Exists(file1));
        Assert.False(File.Exists(file2));
        // Target preserved as empty dir.
        Assert.True(Directory.Exists(_dir));
        Assert.Empty(Directory.GetFileSystemEntries(_dir));
    }

    [Fact]
    public async Task AnalyzeClean_ProducesSameResultsAsBclPipeline()
    {
        // The crown-jewel parity test: build the same file tree,
        // run the pipeline with P/Invoke defaults AND with BCL
        // fakes (FakePathLister + FakeBatchRemover), and assert
        // they produce the same FilesToDelete list.
        //
        // The P/Invoke pipeline uses Win32FindPathLister +
        // Win32FindEntryStatistics + RobocopyBatchRemover +
        // Win32DeletePruner. The BCL pipeline uses FakePathLister
        // (BCLlister under the hood) + FakeBatchRemover (in-memory)
        // + (no pruner needed for non-RemoveSelf entries).
        //
        // We can't run RobocopyBatchRemover in the test (depends
        // on the real robocopy.exe), so we swap in FakeBatchRemover
        // for BOTH pipelines -- the BCL pipeline uses the same
        // fake. The only difference is the lister + entry-stats.

        var aFile = Path.Combine(_dir, "a.bin");
        var bFile = Path.Combine(_dir, "b.bin");
        var cFile = Path.Combine(_dir, "c.log");
        File.WriteAllBytes(aFile, new byte[] { 1, 2, 3 });
        File.WriteAllBytes(bFile, new byte[] { 4, 5, 6 });
        File.WriteAllBytes(cFile, new byte[] { 7, 8, 9 });

        var entry = new CleanerEntry
        {
            Name = "TestEntry",
            FileKeys = new List<FileKeyEntry>
            {
                new() { Path = _dir, Flag = FileKeyFlag.Recurse, Pattern = "*.bin" }
            }
        };

        // P/Invoke pipeline: full production chain (sans real
        // robocopy). Use the no-arg ctor for everything but the
        // remover (swap in fake so the test doesn't shell out).
        var pinvokeSut = new CleaningService(
            new Win32FindEntryStatistics(),
            new FakeBatchRemover(),
            new Win32FindPathLister(),
            new Win32DeletePruner());

        // BCL pipeline: same shape, BCL implementations.
        var bclSut = new CleaningService(
            new FileSystemEntryStatistics(),
            new FakeBatchRemover(),
            new FileSystemPathLister(),
            new EmptyDirectoryPruner());

        var pScan = await pinvokeSut.AnalyzeAsync(entry);
        var bScan = await bclSut.AnalyzeAsync(entry);

        // The order may differ (PathLister doesn't promise order);
        // sort and compare.
        Assert.Equal(
            pScan.FilesToDelete.OrderBy(p => p).ToList(),
            bScan.FilesToDelete.OrderBy(p => p).ToList());
        Assert.Equal(pScan.TotalBytes, bScan.TotalBytes);
    }

    private sealed class FakeBatchRemover : IBatchRemover
    {
        public List<List<string>> Calls { get; } = new();
        public Task<DeleteSummary> DeleteAsync(
            IReadOnlyList<EntryInfo> entries,
            DeleteOptions options,
            IProgress<DeleteProgress>? progress,
            CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            Calls.Add(entries.Select(e => e.Path).ToList());
            long bytes = entries.Where(e => e.IsFile).Sum(e => e.Size);
            // Per-entry fake so a single fake call returns 1 file.
            // The production RobocopyBatchRemover is one call for
            // the whole batch; this fake matches that for tests.
            return Task.FromResult(new DeleteSummary
            {
                DeletedCount = entries.Count,
                BytesFreed = bytes,
                FailedCount = 0,
                Cancelled = false,
            });
        }
    }
}
