using FluentCleaner.Operations.FileSystem;
using Xunit;

namespace FluentCleaner.WinForms.Tests.Core.Operations.FileSystem;

// Win32Find.GetAttributes is the kernel primitive that powers
// Win32FindEntryStatistics.GetEntry. Pinned here so the one-syscall
// contract is independently testable.
public class Win32GetAttributesTests : IDisposable
{
    private readonly string _dir;
    public Win32GetAttributesTests()
    {
        _dir = Path.Combine(Path.GetTempPath(),
            "FluentCleaner.W32GA." + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_dir);
    }

    public void Dispose()
    {
        if (Directory.Exists(_dir))
            try { Directory.Delete(_dir, recursive: true); } catch { /* ignore */ }
    }

    [Fact]
    public void GetAttributes_NullOrEmpty_ReturnsNotExists()
    {
        var a = Win32Find.GetAttributes(null!);
        Assert.False(a.Exists);

        var b = Win32Find.GetAttributes("");
        Assert.False(b.Exists);
    }

    [Fact]
    public void GetAttributes_ExistingFile_PopulatesAllFields()
    {
        var bytes = new byte[42];
        var path = Path.Combine(_dir, "f.bin");
        File.WriteAllBytes(path, bytes);

        var a = Win32Find.GetAttributes(path);
        Assert.True(a.Exists);
        Assert.False(a.IsDirectory);
        Assert.False(a.IsReparsePoint);
        Assert.Equal(42, a.Size);
        Assert.NotNull(a.LastWriteTimeUtc);
    }

    [Fact]
    public void GetAttributes_ExistingDirectory_PopulatesIsDirSizeZero()
    {
        var sub = Path.Combine(_dir, "sub");
        Directory.CreateDirectory(sub);

        var a = Win32Find.GetAttributes(sub);
        Assert.True(a.Exists);
        Assert.True(a.IsDirectory);
        Assert.Equal(0, a.Size);
        Assert.NotNull(a.LastWriteTimeUtc);
    }

    [Fact]
    public void GetAttributes_NonExistent_ReturnsNotExists()
    {
        var ghost = Path.Combine(_dir, "nope");
        var a = Win32Find.GetAttributes(ghost);
        Assert.False(a.Exists);
    }

    [Fact]
    public void GetAttributes_ReparsePoint_FlagsIsReparsePoint()
    {
        var external = Path.Combine(_dir, "external");
        Directory.CreateDirectory(external);
        var junction = Path.Combine(_dir, "link");
        CreateJunction(junction, external);
        try
        {
            var a = Win32Find.GetAttributes(junction);
            Assert.True(a.Exists);
            Assert.True(a.IsDirectory);
            Assert.True(a.IsReparsePoint);
        }
        finally
        {
            try { Directory.Delete(junction, recursive: false); } catch { /* ignore */ }
        }
    }

    private static void CreateJunction(string link, string target)
    {
        var psi = new System.Diagnostics.ProcessStartInfo
        {
            FileName = "cmd.exe",
            Arguments = $"/c mklink /J \"{link}\" \"{target}\"",
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        using var p = System.Diagnostics.Process.Start(psi)
            ?? throw new InvalidOperationException("mklink failed to start");
        p.WaitForExit();
    }
}
