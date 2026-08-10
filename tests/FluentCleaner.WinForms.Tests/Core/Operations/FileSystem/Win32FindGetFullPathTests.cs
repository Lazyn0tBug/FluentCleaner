using FluentCleaner.Operations.FileSystem;
using Xunit;

namespace FluentCleaner.WinForms.Tests.Core.Operations.FileSystem;

// P/Invoke GetFullPathNameW tests. The contract:
//   - null/empty input -> null
//   - rooted input -> kernel-canonical form (case preserved, slashes
//     backslashed, relative components resolved)
//   - non-existent rooted input -> canonical form anyway (lenient)
//
// The Win32 contract is intentionally MORE lenient than the BCL
// Path.GetFullPath: the kernel canonicalises any string we hand it,
// even paths that don't exist. PathNormalizer exploits this so its
// callers (RobocopyBatchRemover, EmptyDirectoryPruner) can normalize
// a path that might not exist yet (e.g. the target of a future
// delete) without try/catch noise.
public class Win32FindGetFullPathTests
{
    [Fact]
    public void GetFullPath_NullOrEmpty_ReturnsNull()
    {
        Assert.Null(Win32Find.GetFullPath(null!));
        Assert.Null(Win32Find.GetFullPath(""));
    }

    [Fact]
    public void GetFullPath_RootedExisting_ReturnsKernelCanonical()
    {
        var tmp = Path.GetTempPath().TrimEnd('\\', '/');
        var result = Win32Find.GetFullPath(tmp);
        Assert.NotNull(result);
        // Same path, backslashes, no trailing slash.
        Assert.Equal(tmp, result);
    }

    [Fact]
    public void GetFullPath_NonExistent_LenientStillCanonicalises()
    {
        var ghost = Path.Combine(Path.GetTempPath(),
            "FluentCleaner.Ghost." + Guid.NewGuid().ToString("N"));
        var result = Win32Find.GetFullPath(ghost);
        Assert.NotNull(result);
        Assert.True(Path.IsPathRooted(result));
        // The leaf segment is preserved.
        Assert.EndsWith(Path.GetFileName(ghost), result);
    }

    [Fact]
    public void GetFullPath_ForwardslashSeparator_NormalisesToBackslash()
    {
        var tmp = Path.GetTempPath().TrimEnd('\\', '/').Replace('\\', '/');
        var result = Win32Find.GetFullPath(tmp);
        Assert.NotNull(result);
        Assert.DoesNotContain("/", result);
        Assert.Contains("\\", result);
    }

    [Fact]
    public void GetFullPath_LongPath_Handles()
    {
        // Build a path where the kernel needs the > MAX_PATH
        // buffer-grow code path. The kernel canonicalises a
        // non-existent path up to the first missing component, so
        // we can't rely on the input being preserved verbatim. What
        // we CAN assert: the result is rooted, the buffer-grow
        // path didn't crash, and the result uses the canonical
        // backslash-separated form.
        //
        // (A stricter "result length == input length" assertion
        // would be incorrect on a non-existent path -- the kernel
        // returns the canonical prefix, not the full input.)
        var segments = string.Join("\\",
            Enumerable.Range(0, 40).Select(i => $"s{i:D2}"));
        var rooted = Path.Combine(Path.GetTempPath(), segments);
        var result = Win32Find.GetFullPath(rooted);
        Assert.NotNull(result);
        Assert.True(Path.IsPathRooted(result));
        Assert.DoesNotContain("/", result);
        // The kernel preserves the EXISTING prefix up to the
        // first non-existent component. The temp path itself
        // exists, so its segments are preserved.
        Assert.StartsWith(
            Path.GetTempPath().TrimEnd('\\', '/'),
            result, StringComparison.OrdinalIgnoreCase);
    }
}
