namespace FluentCleaner.Operations.FileSystem;

// Empties `path` so it remains on disk as an empty directory.
//
// CONTRACT (mirrors IBatchRemover where applicable, ADR-003):
//   - Path normalization happens INSIDE this layer (Path.GetFullPath + ToLower).
//     The caller may pass any form; the returned summary records the
//     normalized path.
//   - Behaviour: all subdirectories and files under `path` are removed,
//     regardless of whether they are empty. `path` itself is preserved
//     as an empty directory after the call returns successfully.
//   - Per-entry try/catch; one bad path never aborts the whole prune.
//     Failures accumulate in PruneSummary.Failures, NOT thrown.
//   - Pre-cancelled CT throws OperationCanceledException (canonical .NET).
//     Mid-prune cancellation returns a partial PruneSummary with
//     Cancelled=true (entries-removed-so-far preserved); does NOT throw.
//   - No IProgress<T> here — progress is per-target not per-child-entry,
//     and the batch layer above already reports that. This interface is
//     purely mechanical.
//
// Out of scope (deliberately): whitelist policy (Step 5's executor),
// recursive descent into junction points / symlink loops (the BCL's
// Directory.Delete handles those by throwing — captured as a Failure).
public interface IEmptyDirectoryPruner
{
    Task<PruneSummary> PruneAsync(string path, CancellationToken ct);
}

public sealed record PruneSummary
{
    public required string NormalizedPath { get; init; }
    public int RemovedDirectories { get; init; }
    public int RemovedFiles { get; init; }
    public bool Cancelled { get; init; }

    // Per-entry failures with the exception that aborted that single
    // subdirectory/file. Empty on success. Order is not guaranteed.
    public IReadOnlyList<PruneFailure> Failures { get; init; }
        = Array.Empty<PruneFailure>();
}

public sealed record PruneFailure(
    string NormalizedPath,
    string Reason);
