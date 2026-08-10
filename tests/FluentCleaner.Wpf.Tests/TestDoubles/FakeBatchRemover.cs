using FluentCleaner.Operations.FileSystem;

namespace FluentCleaner.Wpf.Tests.TestDoubles;

// Fake IBatchRemover for CleaningService tests. Captures the entries
// passed in and lets the test control DeleteCount/BytesFreed/skipped
// counts so we can assert on CleaningService's orchestration behavior
// without touching disk.
public sealed class FakeBatchRemover : IBatchRemover
{
    public List<IReadOnlyList<EntryInfo>> Calls { get; } = new();

    public int    DeletedCount      { get; set; } = 0;
    public long   BytesFreed        { get; set; } = 0;
    public int    FailedCount       { get; set; } = 0;
    public int    SkippedProtectedCount { get; set; } = 0;
    public IReadOnlyList<DeleteFailure> Failures { get; set; } = Array.Empty<DeleteFailure>();

    public Task<DeleteSummary> DeleteAsync(
        IReadOnlyList<EntryInfo> entries, DeleteOptions options,
        IProgress<DeleteProgress>? progress, CancellationToken ct)
    {
        Calls.Add(entries);
        progress?.Report(new DeleteProgress(
            Done: entries.Count, Total: entries.Count,
            CurrentPath: entries.LastOrDefault()?.Path, BytesFreedSoFar: BytesFreed));
        return Task.FromResult(new DeleteSummary
        {
            DeletedCount      = DeletedCount,
            BytesFreed        = BytesFreed,
            FailedCount       = FailedCount,
            SkippedProtectedCount = SkippedProtectedCount,
            Failures          = Failures,
        });
    }
}
