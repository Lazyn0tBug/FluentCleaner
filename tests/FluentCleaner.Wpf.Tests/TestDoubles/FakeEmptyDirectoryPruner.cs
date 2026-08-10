using FluentCleaner.Operations.FileSystem;

namespace FluentCleaner.Wpf.Tests.TestDoubles;

// Fake IEmptyDirectoryPruner that records the paths it was asked to
// prune. The test inspects Calls after CleanAsync returns.
public sealed class FakeEmptyDirectoryPruner : IEmptyDirectoryPruner
{
    public List<string> Calls { get; } = new();

    public int RemovedDirectories { get; set; } = 0;
    public int FailedPrunes        { get; set; } = 0;
    public long BytesFreed          { get; set; } = 0;

    public Task<PruneSummary> PruneAsync(string path, CancellationToken ct)
    {
        Calls.Add(path);
        // PruneSummary's `required` properties only support object-
        // initializer syntax (no positional ctor in C# records with
        // required members).
        return Task.FromResult(new PruneSummary
        {
            NormalizedPath      = path,
            RemovedDirectories  = RemovedDirectories,
            RemovedFiles        = 0,
            Cancelled           = false,
            Failures            = Array.Empty<PruneFailure>(),
        });
    }
}
