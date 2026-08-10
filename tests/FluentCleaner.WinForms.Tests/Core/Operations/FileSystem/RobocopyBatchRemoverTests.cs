using System.Diagnostics;
using FluentCleaner.Operations.FileSystem;
using Xunit;

namespace FluentCleaner.WinForms.Tests.Core.Operations.FileSystem;

// L-4.5: end-to-end tests against the real robocopy.exe binary.
// robocopy.exe ships at %SystemDirectory%\robocopy.exe on every Windows
// install, so we skip the whole fixture if it's not where we expect.
public class RobocopyBatchRemoverTests : IDisposable
{
    private readonly string _dir;
    private readonly RobocopyBatchRemover _sut = new();
    private readonly string _robocopyPath;

    public RobocopyBatchRemoverTests()
    {
        _dir = Path.Combine(Path.GetTempPath(),
            "FluentCleaner.RoboBR." + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_dir);

        _robocopyPath = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.System),
            "robocopy.exe");
        // Test runner is Windows; if someone ran these on a host without
        // robocopy (extremely unusual), we want the failure to be loud.
        if (!File.Exists(_robocopyPath))
            throw new InvalidOperationException(
                "robocopy.exe not present at " + _robocopyPath);
    }

    public void Dispose()
    {
        if (Directory.Exists(_dir))
            try { Directory.Delete(_dir, recursive: true); } catch { /* ignore */ }
    }

    // --- Helpers -------------------------------------------------------

    private EntryInfo FileEntry(string name, byte[] content)
    {
        var p = Path.Combine(_dir, name);
        File.WriteAllBytes(p, content);
        return new EntryInfo(p, Exists: true, IsFile: true, IsDirectory: false,
            Size: content.Length, LastModifiedUtc: File.GetLastWriteTimeUtc(p));
    }

    private EntryInfo DirEntry(string name, Action<string> populate)
    {
        var p = Path.Combine(_dir, name);
        Directory.CreateDirectory(p);
        populate(p);
        return new EntryInfo(p, Exists: true, IsFile: false, IsDirectory: true,
            Size: 0, LastModifiedUtc: Directory.GetLastWriteTimeUtc(p));
    }

    // Synchronous IProgress<T> for tests. Progress<T> dispatches via
    // SynchronizationContext / ThreadPool, so callbacks may run AFTER
    // the producing await returns and progress assertions become flaky.
    // This captures in the calling thread so a `await sut.DeleteAsync()`
    // followed by `Assert` sees every progress event.
    private sealed class SyncProgress<T> : IProgress<T>
    {
        private readonly Action<T> _onNext;
        public SyncProgress(Action<T> onNext) => _onNext = onNext;
        public void Report(T value) => _onNext(value);
    }

    // --- Tests ---------------------------------------------------------

    [Fact]
    public async Task EmptyList_EmptySummary()
    {
        var s = await _sut.DeleteAsync(
            Array.Empty<EntryInfo>(), DeleteOptions.Default, null, CancellationToken.None);
        Assert.Equal(0, s.DeletedCount);
        Assert.Equal(0, s.BytesFreed);
        Assert.False(s.Cancelled);
        Assert.Empty(s.Failures);
    }

    [Fact]
    public async Task DeleteAsync_FileEntry_FreesSize()
    {
        var entry = FileEntry("a.bin", new byte[100]);
        var s = await _sut.DeleteAsync(new[] { entry }, DeleteOptions.Default, null, CancellationToken.None);

        Assert.Equal(1, s.DeletedCount);
        Assert.False(File.Exists(entry.Path));
        Assert.Equal(100, s.BytesFreed);
    }

    [Fact]
    public async Task DeleteAsync_DirectoryEntry_EmptiesContents_LeavesShell()
    {
        // Requirement #1: empty the contents, do NOT remove the folder shell.
        var entry = DirEntry("target", d =>
        {
            File.WriteAllBytes(Path.Combine(d, "a.bin"), new byte[200]);
            File.WriteAllBytes(Path.Combine(d, "b.bin"), new byte[300]);
        });

        var s = await _sut.DeleteAsync(new[] { entry }, DeleteOptions.Default, null, CancellationToken.None);

        Assert.Equal(1, s.DeletedCount);
        // Shell survives
        Assert.True(Directory.Exists(entry.Path));
        // Contents gone
        Assert.Empty(Directory.GetFileSystemEntries(entry.Path));
        // Bytes freed = sum of nested files (500)
        Assert.Equal(500, s.BytesFreed);
    }

    [Fact]
    public async Task DeleteAsync_MissingEntry_SilentSkip()
    {
        // Per IBatchRemover contract (long-standing convention):
        // missing entries are silently skipped -- DeletedCount NOT bumped.
        var missing = EntryInfo.Missing(Path.Combine(_dir, "ghost"));
        var s = await _sut.DeleteAsync(new[] { missing }, DeleteOptions.Default, null, CancellationToken.None);

        Assert.Equal(0, s.DeletedCount);
        Assert.Equal(0, s.BytesFreed);
        Assert.Empty(s.Failures);
    }

    [Fact]
    public async Task DeleteAsync_DryRun_NoMutation()
    {
        // DryRun must not shell out to robocopy or delete files.
        var entry = DirEntry("target", d =>
            File.WriteAllBytes(Path.Combine(d, "x.bin"), new byte[256]));

        var s = await _sut.DeleteAsync(
            new[] { entry }, new DeleteOptions { DryRun = true }, null, CancellationToken.None);

        Assert.Equal(1, s.DeletedCount);
        Assert.True(Directory.Exists(entry.Path));
        Assert.True(File.Exists(Path.Combine(entry.Path, "x.bin")));
        // BytesFreed still reported (the hypothetical)
        Assert.Equal(256, s.BytesFreed);
    }

    [Fact]
    public async Task DeleteAsync_DirectoryJunction_NotFollowed()
    {
        // Requirement #1 implication: junctions inside the dir must not
        // be followed into external data, even if they have external
        // files in them. robocopy /XJ is what guarantees this; this
        // test verifies the integration.
        var external = Path.Combine(_dir, "external");
        Directory.CreateDirectory(external);
        var externalFile = Path.Combine(external, "must-survive.bin");
        File.WriteAllBytes(externalFile, new byte[512]);

        bool linkSetupOk = false;
        var entry = DirEntry("target", d =>
        {
            File.WriteAllBytes(Path.Combine(d, "killme.bin"), new byte[100]);
            var link = Path.Combine(d, "link");
            var psi = new ProcessStartInfo
            {
                FileName = "cmd.exe",
                Arguments = $"/c mklink /J \"{link}\" \"{external}\"",
                UseShellExecute = false,
                CreateNoWindow = true,
            };
            using var proc = Process.Start(psi);
            proc!.WaitForExit(5000);
            // Best-effort: if the host blocked junction creation, we
            // skip the assertion that depends on the link. The state of
            // the test still validates the file deletion part.
            linkSetupOk = Directory.Exists(link);
        });

        var s = await _sut.DeleteAsync(new[] { entry }, DeleteOptions.Default, null, CancellationToken.None);

        Assert.Equal(1, s.DeletedCount);
        Assert.True(Directory.Exists(entry.Path));              // shell preserved
        Assert.Empty(Directory.GetFiles(entry.Path));           // killme.bin gone
        Assert.True(File.Exists(externalFile),                 // external untouched
            "robocopy should have skipped the junction (XJ)");
        // FilesFreed = 100 (killme.bin only). Junction target's bytes
        // are NOT counted -- the user's pitfall #4 spec.
        Assert.Equal(100, s.BytesFreed);
    }

    [Fact]
    public async Task DeleteAsync_PerEntryProgress_AfterEachEntry()
    {
        // Requirement #3: progress ticks after each entry, not per-file
        // inside robocopy's run. Use a synchronous collector (NOT
        // Progress<T> -- that one's async and the second callback may
        // not have fired by the time the await returns).
        var e1 = FileEntry("a.bin", new byte[10]);
        var e2 = FileEntry("b.bin", new byte[20]);
        var progressEvents = new List<DeleteProgress>();

        var syncProgress = new SyncProgress<DeleteProgress>(p => progressEvents.Add(p));
        await _sut.DeleteAsync(
            new[] { e1, e2 },
            DeleteOptions.Default,
            syncProgress,
            CancellationToken.None);

        Assert.Equal(2, progressEvents.Count);
        Assert.Equal(1, progressEvents[0].Done);
        Assert.Equal(2, progressEvents[1].Done);
        Assert.Equal(2, progressEvents[0].Total);
        // BytesFreedSoFar increases monotonically.
        Assert.True(progressEvents[1].BytesFreedSoFar >= progressEvents[0].BytesFreedSoFar);
    }

    [Fact]
    public async Task DeleteAsync_CancellationMidBatch_StopsWithCancelledTrue()
    {
        // Three entries; cancel right after the first.
        var entries = new[]
        {
            FileEntry("a.bin", new byte[10]),
            FileEntry("b.bin", new byte[20]),
            FileEntry("c.bin", new byte[30]),
        };
        using var cts = new CancellationTokenSource();
        var syncProgress = new SyncProgress<DeleteProgress>(p =>
        {
            if (p.Done == 1) cts.Cancel();   // cancel after first tick
        });

        var s = await _sut.DeleteAsync(entries, DeleteOptions.Default, syncProgress, cts.Token);

        Assert.True(s.Cancelled);
        Assert.True(s.DeletedCount >= 1,    "at least the first entry should have completed before cancel");
        Assert.True(s.DeletedCount < 3,     "cancellation must prevent later entries");
    }

    // --- L-5: extend the no-follow guarantee to file symlinks ----------

    [Fact]
    public async Task DeleteAsync_FileSymlink_DoesNotFollowIntoTarget()
    {
        // L-5: robocopy's behavior on file symlinks is asymmetric with
        // directory junctions: symlinks are deleted-as-symlinks, with
        // the external target untouched. This test pins that behavior
        // so a future "helpful" refactor that re-walks through symlinks
        // would have to consciously re-confirm the safety claim.
        var external = Path.Combine(_dir, "external");
        Directory.CreateDirectory(external);
        var externalFile = Path.Combine(external, "must-survive.txt");
        File.WriteAllBytes(externalFile, new byte[256]);

        var entry = DirEntry("target", d =>
        {
            File.WriteAllBytes(Path.Combine(d, "killme.txt"), new byte[64]);
            var link = Path.Combine(d, "symlink.txt");
            var psi = new ProcessStartInfo
            {
                FileName = "cmd.exe",
                Arguments = $"/c mklink \"{link}\" \"{externalFile}\"",
                UseShellExecute = false,
                CreateNoWindow = true,
            };
            using var proc = Process.Start(psi);
            proc!.WaitForExit(5000);
            Assert.True(File.Exists(link), "file-symlink setup failed");
        });

        var s = await _sut.DeleteAsync(new[] { entry }, DeleteOptions.Default, null, CancellationToken.None);

        Assert.Equal(1, s.DeletedCount);
        // Shell preserved, killme gone, external file untouched:
        Assert.True(Directory.Exists(entry.Path));
        Assert.True(File.Exists(externalFile),
            "robocopy must delete file symlinks without following them");
        // Note: robocopy DOES delete the symlink itself (it's a file
        // from robocopy's perspective). That's safe -- what matters is
        // the EXTERNAL TARGET survives. Either "symlink gone" or
        // "symlink left as broken link" is acceptable.
        // BytesFreed: just the killme bytes; symlink target's bytes
        // are NOT counted (Win32Find skips file reparse points during
        // recursive size walk, matching the no-follow safety claim).
        Assert.Equal(64, s.BytesFreed);
    }

    [Fact]
    public async Task DeleteAsync_MixedJunctionAndFileSymlink_PreservesBothExternals()
    {
        // Same target tree contains a directory junction AND a file
        // symlink. Both external targets must survive. The junction
        // gets the /XD treatment; the symlink falls through to
        // robocopy's default delete-as-symlink handling.
        var externalDir = Path.Combine(_dir, "external-dir");
        Directory.CreateDirectory(externalDir);
        var externalFile = Path.Combine(externalDir, "must-survive-in-dir.bin");
        File.WriteAllBytes(externalFile, new byte[128]);

        var externalFileTarget = Path.Combine(_dir, "external-file.txt");
        File.WriteAllBytes(externalFileTarget, new byte[64]);

        var entry = DirEntry("target", d =>
        {
            File.WriteAllBytes(Path.Combine(d, "killme.bin"), new byte[32]);

            // Mklink /J -- directory junction
            var dirLink = Path.Combine(d, "dir-link");
            var dirLinkPsi = new ProcessStartInfo
            {
                FileName = "cmd.exe",
                Arguments = $"/c mklink /J \"{dirLink}\" \"{externalDir}\"",
                UseShellExecute = false,
                CreateNoWindow = true,
            };
            using (var p = Process.Start(dirLinkPsi))
                p!.WaitForExit(5000);
            Assert.True(Directory.Exists(dirLink), "junction setup failed");

            // Mklink (no /J) -- file symlink
            var fileLink = Path.Combine(d, "file-link.txt");
            var fileLinkPsi = new ProcessStartInfo
            {
                FileName = "cmd.exe",
                Arguments = $"/c mklink \"{fileLink}\" \"{externalFileTarget}\"",
                UseShellExecute = false,
                CreateNoWindow = true,
            };
            using (var p = Process.Start(fileLinkPsi))
                p!.WaitForExit(5000);
            Assert.True(File.Exists(fileLink), "file-symlink setup failed");
        });

        var s = await _sut.DeleteAsync(new[] { entry }, DeleteOptions.Default, null, CancellationToken.None);

        Assert.Equal(1, s.DeletedCount);
        Assert.True(File.Exists(externalFile),
            "directory junction traversal must NOT delete external-dir/must-survive-in-dir.bin");
        Assert.True(File.Exists(externalFileTarget),
            "file symlink must NOT follow to external-file.txt");
        // BytesFreed = 32 (killme.bin only). Both external targets
        // are excluded -- directory by /XD exclusion, file symlink by
        // Win32Find attribute-skip.
        Assert.Equal(32, s.BytesFreed);
    }
}
