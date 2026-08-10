namespace FluentCleaner.Operations.FileSystem;

// Per-path failure record. `Exception` is the original thrown/inner
// exception; `Path` is the normalized form (matches what was actually
// attempted after IBatchRemover.L5 normalization).
public sealed record DeleteFailure(string Path, string Reason, Exception Exception);
