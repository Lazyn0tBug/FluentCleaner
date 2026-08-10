namespace FluentCleaner.Operations.FileSystem;

// Knobs for IBatchRemover.DeleteAsync. v1 keeps this minimal:
// only one behavioural option (DryRun) is meaningful; the rest of
// the contract (sequential, async+CT+progress) is non-negotiable per ADR-003.
public sealed record DeleteOptions
{
    public bool DryRun { get; init; } = false;

    public static readonly DeleteOptions Default = new();
}
