namespace FluentCleaner.Operations.FileSystem;

// One progress tick emitted AFTER each successful delete (or recorded
// failure). The contract is "after", not "before" — this avoids the
// race where a user cancels based on a promised-but-not-yet-finished
// delete (ADR-003 §c).
public sealed record DeleteProgress(
    int Done,
    int Total,
    string? CurrentPath,        // null until the first tick
    long BytesFreedSoFar);
