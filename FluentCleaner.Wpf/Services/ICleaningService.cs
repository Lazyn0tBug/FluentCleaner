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

    // Round 6.6: per-path detail (file/dir + size) for one absolute
    // path. Computed on demand from the user's click in Phase D; the
    // VM caches the result in _pathEntries. Returns null when the path
    // no longer exists at call time (e.g. browser cache cleaned between
    // Phase C and click).
    Task<PathEntry?> AnalyzePathAsync(
        string path,
        CancellationToken token = default);

    // Round 6.6: existence probe — single cheap syscall; called from
    // the Phase D handler before rendering. False triggers a single-
    // path re-scan via AnalyzePathAsync.
    Task<bool> ValidatePathAsync(
        string path,
        CancellationToken token = default);

    Task<(int count, long bytes)> CleanAsync(
        ScanResult result,
        IProgress<string>? progress = null,
        CancellationToken token = default);
}
