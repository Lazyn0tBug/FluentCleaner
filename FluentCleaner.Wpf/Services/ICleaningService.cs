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
    // Phase A: enumerate files for this entry. Fast — no per-file size
    // I/O. The returned ScanResult has FilesToDelete populated but
    // TotalBytes is 0 and SizeByFile is empty. The caller renders the
    // list immediately.
    Task<ScanResult> AnalyzeAsync(
        CleanerEntry entry,
        IProgress<string>? progress = null,
        CancellationToken token = default);

    // Phase B: compute per-file sizes for an already-enumerated
    // ScanResult. Slow — one syscall per file — but streamable: each
    // size is reported via the IProgress callback as soon as it's
    // known, so the UI updates incrementally.
    Task ComputeSizesAsync(
        ScanResult result,
        IProgress<SizeProgress>? sizeProgress = null,
        CancellationToken token = default);

    Task<(int count, long bytes)> CleanAsync(
        ScanResult result,
        IProgress<string>? progress = null,
        CancellationToken token = default);
}
