namespace FluentCleaner.Operations.FileSystem;

// Batch deletion contract (ADR-003 §c).
//
// Async protocol (every public method MUST follow):
//   - Task<T> return (no void async)
//   - Pre-cancelled CT throws OperationCanceledException (canonical .NET)
//   - Mid-batch cancellation returns DeleteSummary with Cancelled=true
//     (deletes-completed-so-far preserved); does NOT throw
//   - IProgress<DeleteProgress> ticked AFTER each successful delete or
//     recorded failure (NOT before — avoids cancel-on-promise race)
//   - Per-path try/catch; one bad path never aborts the batch
//   - Sequential (no parallel; ADR-003 §b)
//
// Dispatch uses Entry.IsFile / IsDirectory — captured once at Analysis
// time (ADR-003 §a). The implementation MUST NOT re-probe disk to know
// whether a path is a file; only missing-ness (Exists=false) is checked.
//
// Path normalization happens INSIDE this layer (Path.GetFullPath + ToLower);
// EntryInfo.Path is the input (any form is fine). DeleteSummary records
// normalized paths.
//
// Step 5's IBatchExecutor wraps this with folder-first ordering + planner
// dedup + whitelist policy. This interface is purely mechanical.
public interface IBatchRemover
{
    Task<DeleteSummary> DeleteAsync(
        IReadOnlyList<EntryInfo> entries,
        DeleteOptions options,
        IProgress<DeleteProgress>? progress,
        CancellationToken ct);
}
