namespace FluentCleaner.Operations.FileSystem;

// Final result of a batch delete. SkippedProtected is reserved by Step 2
// but populated by Step 5's executor (which owns the whitelist policy).
// Same shape means a single consumer code path handles all three cases.
public sealed record DeleteSummary
{
    public int DeletedCount { get; init; }
    public long BytesFreed { get; init; }
    public int FailedCount { get; init; }
    public int SkippedProtectedCount { get; init; }
    public bool Cancelled { get; init; }

    public IReadOnlyList<DeleteFailure> Failures { get; init; } = Array.Empty<DeleteFailure>();

    // Populated by Step 5's executor. Step 2's remover always returns empty.
    public IReadOnlyList<SkippedProtectedRecord> SkippedProtected { get; init; }
        = Array.Empty<SkippedProtectedRecord>();
}

public sealed record SkippedProtectedRecord(
    string Id,                  // whitelist Entry's ID (e.g., "WindowsDrive.002.000")
    string NormalizedPath,
    string Reason);
