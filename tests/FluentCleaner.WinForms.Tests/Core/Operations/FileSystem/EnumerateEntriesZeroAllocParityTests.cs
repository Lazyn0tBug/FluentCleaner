using FluentCleaner.Operations.FileSystem;
using Xunit;

namespace FluentCleaner.WinForms.Tests.Core.Operations.FileSystem;

// P1 (L-5 review): parity test guard for Win32Find.EnumerateEntriesZeroAlloc
// (the LowAlloc [DllImport] + [Out] byte[] + ArrayPool sibling of the
// historical Win32Find.EnumerateEntries). Until production routes through
// this method via Win32FindPathLister, this is the contract test that
// pins "the two paths produce the same observable output for the same
// input shape".
//
// Black-box contract: both methods emit the same set of
// (Path, IsDirectory, IsReparsePoint) tuples under identical inputs.
// Differences would be a regression.
public class EnumerateEntriesZeroAllocParityTests : IDisposable
{
    private readonly string _dir;

    public EnumerateEntriesZeroAllocParityTests()
    {
        _dir = Path.Combine(Path.GetTempPath(),
            "FluentCleaner.LowAllocParity." + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_dir);
    }

    public void Dispose()
    {
        if (Directory.Exists(_dir))
            try { Directory.Delete(_dir, recursive: true); } catch { /* ignore */ }
    }

    // --- Shared walker that adapts the visitor-callback API into a list -

    private static IReadOnlyList<Win32Find.FoundEntry> Collect(
        string parent, string pattern, CancellationToken ct)
    {
        var acc = new List<Win32Find.FoundEntry>();
        Win32Find.EnumerateEntriesZeroAlloc(parent, pattern, ct, e => acc.Add(e));
        return acc;
    }

    // --- Parity with the original EnumerateEntries -------------------

    [Fact]
    public void Empty_Dir_Both_Paths_Return_Empty()
    {
        var baseline = Win32Find.EnumerateEntries(_dir, "*", CancellationToken.None);
        var lowAlloc = Collect(_dir, "*", CancellationToken.None);
        Assert.Empty(baseline);
        Assert.Empty(lowAlloc);
    }

    [Fact]
    public void NonExistent_Dir_Both_Paths_Return_Empty()
    {
        var ghost = Path.Combine(_dir, "nope");
        var baseline = Win32Find.EnumerateEntries(ghost, "*", CancellationToken.None);
        var lowAlloc = Collect(ghost, "*", CancellationToken.None);
        Assert.Empty(baseline);
        Assert.Empty(lowAlloc);
    }

    [Fact]
    public void Files_And_Subdirs_Produce_Same_Set()
    {
        Directory.CreateDirectory(Path.Combine(_dir, "a"));
        Directory.CreateDirectory(Path.Combine(_dir, "b"));
        File.WriteAllText(Path.Combine(_dir, "f1.txt"), "x");
        File.WriteAllText(Path.Combine(_dir, "f2.ini"), "y");
        File.WriteAllText(Path.Combine(_dir, "f3.log"), "z");

        var baseline = Win32Find.EnumerateEntries(_dir, "*", CancellationToken.None);
        var lowAlloc = Collect(_dir, "*", CancellationToken.None);

        // Sort by Path for order-independence.
        var baseOrder = baseline.OrderBy(e => e.Path).ToList();
        var lowOrder  = lowAlloc .OrderBy(e => e.Path).ToList();

        Assert.Equal(baseOrder.Count, lowOrder.Count);
        for (int i = 0; i < baseOrder.Count; i++)
        {
            Assert.Equal(baseOrder[i].Path,                  lowOrder[i].Path);
            Assert.Equal(baseOrder[i].IsDirectory,           lowOrder[i].IsDirectory);
            Assert.Equal(baseOrder[i].IsReparsePoint,        lowOrder[i].IsReparsePoint);
            Assert.Equal(baseOrder[i].IsReparsePointDirectory, lowOrder[i].IsReparsePointDirectory);
        }
    }

    [Fact]
    public void Junction_Is_Not_Directory_Under_Both_Paths()
    {
        // L-5 domain semantic: junction's data is foreign, so
        // FoundEntry.IsDirectory must be false under BOTH paths.
        Directory.CreateDirectory(Path.Combine(_dir, "real"));
        var external = Path.Combine(_dir, "external");
        Directory.CreateDirectory(external);
        var link = Path.Combine(_dir, "link");
        CreateJunction(link, external);

        try
        {
            var baseline = Win32Find.EnumerateEntries(_dir, "*", CancellationToken.None);
            var lowAlloc = Collect(_dir, "*", CancellationToken.None);

            // Locate the junction entry under each path.
            var baselineLink = baseline.FirstOrDefault(e => e.Path.EndsWith("link"));
            var lowAllocLink = lowAlloc .FirstOrDefault(e => e.Path.EndsWith("link"));

            Assert.NotEqual(default, baselineLink);
            Assert.NotEqual(default, lowAllocLink);

            // Both must classify the junction as NOT a directory.
            // (Reparse-point-bit stays true so callers can detect it.)
            Assert.False(baselineLink.IsDirectory,
                "baseline path must mask reparse-point out of IsDirectory");
            Assert.False(lowAllocLink.IsDirectory,
                "low-alloc path must mask reparse-point out of IsDirectory");
            Assert.True(baselineLink.IsReparsePoint);
            Assert.True(lowAllocLink.IsReparsePoint);
            // IsReparsePointDirectory is the raw (DIR && REPARSE)
            // bit -- it is precisely the discriminator between a
            // directory junction (true) and a file symlink (false).
            Assert.True(baselineLink.IsReparsePointDirectory);
            Assert.True(lowAllocLink.IsReparsePointDirectory);
        }
        finally
        {
            try { Directory.Delete(link, recursive: false); } catch { /* ignore */ }
        }
    }

    [Fact]
    public void Cancellation_Stops_The_LowAlloc_Walk()
    {
        // Build a directory with enough entries that a cancelled token
        // thrown mid-walk is observable. Walk a sub-directory of many
        // files with a CT already cancelled.
        var sub = Path.Combine(_dir, "sub");
        Directory.CreateDirectory(sub);
        for (int i = 0; i < 200; i++)
            File.WriteAllText(Path.Combine(sub, $"f{i:0000}"), "x");

        using var cts = new CancellationTokenSource();
        cts.Cancel();

        Assert.Throws<OperationCanceledException>(() =>
        {
            // The first iteration of any real entry will throw because
            // ct.ThrowIfCancellationRequested() fires inside the
            // visitor loop. (For an empty or single-entry dir the
            // throw may not fire -- 200 is far enough to guarantee.)
            _ = Collect(sub, "*", cts.Token);
        });
    }

    // --- mklink /J helper (same as PathListerParityTests) ------------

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
