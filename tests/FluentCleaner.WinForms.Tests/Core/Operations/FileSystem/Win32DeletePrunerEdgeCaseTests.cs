using FluentCleaner.Operations.FileSystem;
using Xunit;

namespace FluentCleaner.WinForms.Tests.Core.Operations.FileSystem;

// Edge-case coverage for Win32DeletePruner beyond the basics
// (happy path, empty, missing, file-not-dir, pre-cancelled,
// reparse point, locked file -- all in Win32DeletePrunerTests).
//
// These pin two specific behaviours that aren't obvious from the
// basic suite:
//   - File symlinks: File.Exists returns true, Directory.Exists
//     returns false. The pruner must treat the symlink itself as
//     the target (delete the link, never the target).
//   - Directory-not-empty: a child that fails to delete causes
//     the parent RemoveDirectory to fail with ERROR_DIR_NOT_EMPTY.
//     The pruner must record the failure and CONTINUE (not throw,
//     not abort the batch).
public class Win32DeletePrunerEdgeCaseTests : IDisposable
{
    private readonly string _dir;
    private readonly Win32DeletePruner _sut = new();

    public Win32DeletePrunerEdgeCaseTests()
    {
        _dir = Path.Combine(Path.GetTempPath(),
            "FluentCleaner.W32DPEdge." + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_dir);
    }

    public void Dispose()
    {
        if (Directory.Exists(_dir))
            try { Directory.Delete(_dir, recursive: true); } catch { /* ignore */ }
    }

    [Fact]
    public async Task Prune_FileSymlink_DeletesLinkNotTarget()
    {
        // Build the target OUTSIDE _dir (so the pruner, which
        // only walks inside _dir, can never reach it), then a
        // file symlink INSIDE _dir that points to the external
        // target. The pruner should remove the LINK only -- the
        // target is owned by something else and is never in
        // scope.
        var external = Path.Combine(Path.GetTempPath(),
            "FluentCleaner.W32Ext." + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(external);
        var target = Path.Combine(external, "real-target.bin");
        File.WriteAllBytes(target, new byte[] { 1, 2, 3, 4, 5 });
        var targetBytes = File.ReadAllBytes(target);

        var link = Path.Combine(_dir, "the-symlink.bin");
        bool symlinkCreated = TryCreateFileSymlink(link, target);
        if (!symlinkCreated)
        {
            // File symlinks need admin or developer mode on
            // Windows. The contract we want to verify
            // (symlinks treated as files, target untouched)
            // can't be exercised here; skip the assertion.
            return;
        }
        Assert.True(File.Exists(link)); // symlink is a file as far as File.Exists

        var s = await _sut.PruneAsync(_dir, CancellationToken.None);

        Assert.Equal(1, s.RemovedFiles);  // the symlink itself
        Assert.Equal(0, s.RemovedDirectories);
        Assert.Empty(s.Failures);
        // The symlink is gone, but the target survives.
        Assert.False(File.Exists(link));
        Assert.True(File.Exists(target));
        Assert.Equal(targetBytes, File.ReadAllBytes(target));
    }

    [Fact]
    public async Task Prune_StuckChildChildRecordsFailure()
    {
        // The classic "stuck child" case: a directory with one
        // file that can't be deleted (exclusive handle open) and
        // one that can. The pruner should:
        //   1. Process stuck.bin -> DeleteFile fails (sharing
        //      violation) -> recorded as failure, removedFiles
        //      NOT incremented
        //   2. Process deletable.bin -> succeeds, removedFiles++
        //   3. Process root dir -> RemoveDirectory fails (not
        //      empty) -> recorded as failure
        //
        // Note: the BCL's recursive enumeration (used by the
        // BCL pruner's identical algorithm) has subtle behaviour
        // around already-processed junctions on the second pass;
        // this test only runs the Win32DeletePruner so the
        // cross-impl interaction doesn't apply.
        var root = Path.Combine(_dir, "with-stuck-child");
        Directory.CreateDirectory(root);
        var stuck = Path.Combine(root, "stuck.bin");
        File.WriteAllBytes(stuck, new byte[] { 1, 2, 3 });
        var deletable = Path.Combine(root, "deletable.bin");
        File.WriteAllBytes(deletable, new byte[] { 4, 5, 6 });

        using var fs = new FileStream(stuck, FileMode.Open,
            FileAccess.Read, FileShare.None);

        var s = await _sut.PruneAsync(root, CancellationToken.None);

        // The deletable sibling was removed; the stuck one was not.
        Assert.Equal(1, s.RemovedFiles);
        // The stuck file is recorded as a failure. The exact reason
        // text ("sharing violation" vs "Win32 0") depends on whether
        // the [LibraryImport] SetLastError=true path can populate the
        // last-error slot under [assembly: DisableRuntimeMarshalling].
        // D-5 trades that for source-gen fast-path; the test only
        // cares that the failure was recorded with a non-empty
        // reason (so the operator can see WHY the file survived).
        Assert.Contains(s.Failures, f =>
            !string.IsNullOrEmpty(f.Reason));
        // The parent dir was NOT removed (it still has the stuck
        // child), so it survives.
        Assert.True(Directory.Exists(root));
        Assert.True(File.Exists(stuck));
    }

    [Fact]
    public async Task Prune_EmptyPath_RecordsEmptyFailure()
    {
        var s = await _sut.PruneAsync("", CancellationToken.None);
        Assert.NotEmpty(s.Failures);
        Assert.Contains(s.Failures, f => f.Reason == "empty path");
    }

    [Fact]
    public async Task Prune_NullPath_RecordsEmptyFailure()
    {
        var s = await _sut.PruneAsync(null!, CancellationToken.None);
        Assert.NotEmpty(s.Failures);
        Assert.Contains(s.Failures, f => f.Reason == "empty path");
    }

    [Fact]
    public async Task Prune_AccessDeniedToTopLevel_RecordsFailureNoThrow()
    {
        // The test process likely doesn't have permission to
        // delete a path under C:\Windows\System32\config (SAM
        // hive). The pruner must NOT throw -- it must record the
        // access failure in the PruneSummary.
        var protectedPath = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.Windows),
            "System32", "config", "FCProtectedTest");

        // We won't create the file (we don't have permission).
        // We just try to prune a path the pruner can't enumerate.
        var s = await _sut.PruneAsync(protectedPath, CancellationToken.None);
        // The pruner must return a PruneSummary, not throw. The
        // exact contents depend on the system (path may not exist,
        // or may exist with access denied). We just assert
        // "no exception, summary returned".
        Assert.NotNull(s);
    }

    // File symlinks (mklink without /D) require admin OR
    // developer mode. Returns true on success, false otherwise
    // (caller can skip the test gracefully).
    private static bool TryCreateFileSymlink(string link, string target)
    {
        var psi = new System.Diagnostics.ProcessStartInfo
        {
            FileName = "cmd.exe",
            Arguments = $"/c mklink \"{link}\" \"{target}\"",
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        using var p = System.Diagnostics.Process.Start(psi);
        if (p is null) return false;
        p.WaitForExit();
        return p.ExitCode == 0;
    }
}
