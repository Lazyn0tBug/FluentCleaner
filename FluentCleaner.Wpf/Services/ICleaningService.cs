using FluentCleaner.Models;

namespace FluentCleaner.Services;

// Round 5.2: extract CleaningService's public API to an interface so
// VMs depend on the abstraction (mockable in tests) rather than the
// concrete class. CleaningService : ICleaningService.
//
// WinForms Modern already follows this pattern (their CleanerFormView
// ctor takes ICleaningService). We add the minimum needed: the two
// methods the WPF UI calls into.
public interface ICleaningService
{
    Task<ScanResult> AnalyzeAsync(
        CleanerEntry entry,
        IProgress<string>? progress = null,
        IProgress<SizeProgress>? sizeProgress = null,
        CancellationToken token = default);

    Task<(int count, long bytes)> CleanAsync(
        ScanResult result,
        IProgress<string>? progress = null,
        CancellationToken token = default);
}
