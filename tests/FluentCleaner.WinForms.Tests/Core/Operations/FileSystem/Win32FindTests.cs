using System.Diagnostics;
using FluentCleaner.Operations.FileSystem;
using Xunit;

namespace FluentCleaner.WinForms.Tests.Core.Operations.FileSystem;

// L-4.5: Win32Find P/Invoke wrapper tests. Per-file size, recursive
// directory sum, reparse-point detection. Uses real Win32 API on the
// test runner's actual filesystem (kernel32 is always present on
// net9.0-windows).
public class Win32FindTests : IDisposable
{
    private readonly string _dir;

    public Win32FindTests()
    {
        _dir = Path.Combine(Path.GetTempPath(),
            "FluentCleaner.Win32Find." + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_dir);
    }

    public void Dispose()
    {
        if (Directory.Exists(_dir))
            try { Directory.Delete(_dir, recursive: true); } catch { /* ignore */ }
    }

    [Fact]
    public void GetFileBytes_RealFile_ReturnsFileSize()
    {
        var bytes = new byte[] { 1, 2, 3, 4, 5, 6, 7, 8, 9, 10 };   // 10 bytes
        var path = Path.Combine(_dir, "ten.bin");
        File.WriteAllBytes(path, bytes);
        Assert.Equal(10, Win32Find.GetFileBytes(path));
    }

    [Fact]
    public void GetFileBytes_Nonexistent_ReturnsZero()
    {
        var path = Path.Combine(_dir, "does-not-exist.bin");
        Assert.Equal(0, Win32Find.GetFileBytes(path));
    }

    [Fact]
    public void GetFileBytes_EmptyPath_ReturnsZero()
    {
        // Defensive: an empty path should not crash the Win32 call.
        Assert.Equal(0, Win32Find.GetFileBytes(""));
        Assert.Equal(0, Win32Find.GetFileBytes(null!));
    }

    [Fact]
    public void SumDirectoryBytes_NestedFiles_CorrectTotal()
    {
        // a/1.bin   100 bytes
        // a/2.bin   200 bytes
        // a/sub/3.bin 50 bytes
        // b/4.bin   75 bytes
        // expected: 425
        var a = Path.Combine(_dir, "a");
        var sub = Path.Combine(a, "sub");
        var b = Path.Combine(_dir, "b");
        Directory.CreateDirectory(a);
        Directory.CreateDirectory(sub);
        Directory.CreateDirectory(b);
        File.WriteAllBytes(Path.Combine(a, "1.bin"), new byte[100]);
        File.WriteAllBytes(Path.Combine(a, "2.bin"), new byte[200]);
        File.WriteAllBytes(Path.Combine(sub, "3.bin"), new byte[50]);
        File.WriteAllBytes(Path.Combine(b, "4.bin"),   new byte[75]);

        var total = Win32Find.SumDirectoryBytes(_dir, CancellationToken.None);
        Assert.Equal(425, total);
    }

    [Fact]
    public void SumDirectoryBytes_EmptyDirectory_ReturnsZero()
    {
        Assert.Equal(0, Win32Find.SumDirectoryBytes(_dir, CancellationToken.None));
    }

    [Fact]
    public void SumDirectoryBytes_NonexistentDirectory_ReturnsZero()
    {
        var ghost = Path.Combine(_dir, "no-such-dir");
        Assert.Equal(0, Win32Find.SumDirectoryBytes(ghost, CancellationToken.None));
    }

    [Fact]
    public void IsReparsePoint_OnRegularFile_ReturnsFalse()
    {
        var path = Path.Combine(_dir, "plain.txt");
        File.WriteAllText(path, "hello");
        Assert.False(Win32Find.IsReparsePoint(path));
    }

    [Fact]
    public void IsReparsePoint_OnJunction_ReturnsTrue()
    {
        // Create a junction inside _dir pointing back to _dir itself.
        // Cycle is fine -- /XJ's job is to skip them entirely.
        // mklink is built into cmd on Windows and junctions don't
        // require elevation.
        var link = Path.Combine(_dir, "link");
        var psi = new ProcessStartInfo
        {
            FileName = "cmd.exe",
            Arguments = $"/c mklink /J \"{link}\" \"{_dir}\"",
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        using var proc = Process.Start(psi);
        proc!.WaitForExit(5000);
        Assert.True(Directory.Exists(link), "junction setup failed");
        Assert.True(Win32Find.IsReparsePoint(link));
    }

    [Fact]
    public void IsReparsePoint_OnFileSymlink_ReturnsTrue()
    {
        var target = Path.Combine(_dir, "real.txt");
        File.WriteAllText(target, "x");
        var link = Path.Combine(_dir, "symlink.txt");
        var psi = new ProcessStartInfo
        {
            FileName = "cmd.exe",
            Arguments = $"/c mklink \"{link}\" \"{target}\"",
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        using var proc = Process.Start(psi);
        proc!.WaitForExit(5000);
        Assert.True(File.Exists(link), "file-symlink setup failed");
        Assert.True(Win32Find.IsReparsePoint(link));
    }

    [Fact]
    public void EnumerateJunctions_DirectoryJunction_ReturnsIt_FileSymlinkDoesNot()
    {
        // L-5: EnumerateJunctions is a NARROWER API than the original
        // EnumerateReparsePoints. It returns DIRECTORY junctions only,
        // because those are the ones robocopy /MIR can't safely handle
        // without /XD. File symlinks fall through to normal robocopy
        // handling, where they're deleted-as-symlinks (no traversal).
        var external = Path.Combine(_dir, "external");
        Directory.CreateDirectory(external);
        File.WriteAllBytes(Path.Combine(external, "external.bin"), new byte[100]);

        var root = Path.Combine(_dir, "root");
        Directory.CreateDirectory(root);

        // Mklink /J -- directory junction -- should appear.
        var dirLink = Path.Combine(root, "dir-link");
        RunMklink($"/J \"{dirLink}\" \"{external}\"", expectSuccess: true);

        // Mklink (without /J) -- file symlink to a real file -- should NOT
        // appear in the enumeration (we don't filter it; we just don't
        // record it).
        var realFile = Path.Combine(root, "real.txt");
        File.WriteAllText(realFile, "hi");
        var fileLink = Path.Combine(root, "file-link.txt");
        RunMklink($"\"{fileLink}\" \"{realFile}\"", expectSuccess: true);

        var junctions = Win32Find.EnumerateJunctions(root, CancellationToken.None);
        Assert.Contains("dir-link", junctions);
        Assert.DoesNotContain("file-link.txt", junctions);
    }

    [Fact]
    public void EnumerateJunctions_NestedJunctions_BothIncluded()
    {
        // Outer/external + outer/sub/innerlink -> outer/external.
        // Enumeration should record innerlink (relative to root).
        var external = Path.Combine(_dir, "external");
        Directory.CreateDirectory(external);
        File.WriteAllBytes(Path.Combine(external, "data.bin"), new byte[50]);

        var root = Path.Combine(_dir, "root");
        var sub = Path.Combine(root, "sub");
        Directory.CreateDirectory(root);
        Directory.CreateDirectory(sub);

        var innerLink = Path.Combine(sub, "inner-link");
        RunMklink($"/J \"{innerLink}\" \"{external}\"", expectSuccess: true);

        var junctions = Win32Find.EnumerateJunctions(root, CancellationToken.None);
        var rel = junctions.SingleOrDefault(p => p.Replace('\\','/') == "sub/inner-link");
        Assert.NotNull(rel);
    }

    private static void RunMklink(string args, bool expectSuccess)
    {
        var psi = new ProcessStartInfo
        {
            FileName = "cmd.exe",
            Arguments = "/c mklink " + args,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        using var proc = Process.Start(psi);
        proc!.WaitForExit(5000);
        // Best-effort: if expectSuccess is true and the mklink actually
        // failed (proc.ExitCode != 0), we throw. The throw's message will
        // xUnit's report to make it obvious that the test environment is
        // the problem, not the code under test.
        if (expectSuccess && proc.ExitCode != 0)
            throw new InvalidOperationException(
                $"mklink failed (exit={proc.ExitCode}) for args: {args}");
    }

    [Fact]
    public void SumDirectoryBytes_SkipsJunctionContents()
    {
        // External target with a known number of bytes we can verify
        // gets EXCLUDED from the recursive sum.
        var external = Path.Combine(_dir, "external");
        Directory.CreateDirectory(external);
        File.WriteAllBytes(Path.Combine(external, "ghost.bin"), new byte[999]);

        var root = Path.Combine(_dir, "root");
        Directory.CreateDirectory(root);
        File.WriteAllBytes(Path.Combine(root, "real.bin"), new byte[42]);

        var link = Path.Combine(root, "link-to-external");
        var psi = new ProcessStartInfo
        {
            FileName = "cmd.exe",
            Arguments = $"/c mklink /J \"{link}\" \"{external}\"",
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        using var proc = Process.Start(psi);
        proc!.WaitForExit(5000);
        if (!Directory.Exists(link)) return;   // best-effort skip if host blocks junctions

        // Total should be 42 (real.bin), NOT 42 + 999.
        Assert.Equal(42, Win32Find.SumDirectoryBytes(root, CancellationToken.None));
    }

    [Fact]
    public void SumDirectoryBytes_HonorsCancellation()
    {
        var a = Path.Combine(_dir, "a");
        Directory.CreateDirectory(a);
        for (int i = 0; i < 50; i++)
            File.WriteAllBytes(Path.Combine(a, $"f{i}.bin"), new byte[10]);

        using var cts = new CancellationTokenSource();
        cts.Cancel();
        Assert.Throws<OperationCanceledException>(() =>
            Win32Find.SumDirectoryBytes(_dir, cts.Token));
    }
}
