using FluentCleaner.Operations.FileSystem;
using Xunit;

namespace FluentCleaner.WinForms.Tests.Core.Operations.FileSystem;

public class PathNormalizerTests
{
    [Fact]
    public void Normalize_RootedPath_ReturnsFullPathLowercased()
    {
        // Use a known-absolute path so the test is portable across
        // machines (Path.GetFullPath needs rooted input; GetTempPath()
        // is platform-absolute on both Windows + Linux).
        var tmp = Path.GetTempPath().TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var rooted = tmp.ToUpperInvariant();   // intentionally mixed-case
        var normalized = PathNormalizer.Normalize(rooted);
        Assert.Equal(Path.GetFullPath(rooted), normalized, ignoreCase: true);
        Assert.Equal(normalized, normalized.ToLowerInvariant());
    }

    [Fact]
    public void Normalize_UnrootedPath_JustLowercase()
    {
        var normalized = PathNormalizer.Normalize("Foo\\Bar");
        Assert.Equal("foo\\bar", normalized);    // lowercased, no full-path resolution
        Assert.False(Path.IsPathRooted(normalized));
    }

    [Fact]
    public void Normalize_Idempotent()
    {
        var tmp = Path.GetTempPath().TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var once  = PathNormalizer.Normalize(tmp);
        var twice = PathNormalizer.Normalize(once);
        Assert.Equal(once, twice);
    }

    [Fact]
    public void Normalize_NullOrEmpty_StaysEmpty()
    {
        Assert.Equal("", PathNormalizer.Normalize(""));
        Assert.Equal("", PathNormalizer.Normalize(null!));
    }

    [Fact]
    public void Normalize_WhitespaceUnrooted_LowercasesOnly()
    {
        // Whitespace-only unrooted input is accepted (IsNullOrEmpty
        // is false; the consumer's IsNullOrWhiteSpace check handles it).
        Assert.Equal("   ", PathNormalizer.Normalize("   "));
    }

    [Fact]
    public void Normalize_ForwardslashSeparator_OnRooted_StillBackslash()
    {
        // Build a rooted path with forward slashes (e.g., what a
        // cross-platform tool might emit). Normalize must canonicalize
        // to backslash-only on Windows — it's not arbitrary form.
        var tmp = Path.GetTempPath().TrimEnd('/', '\\').Replace('\\', '/');
        var normalized = PathNormalizer.Normalize(tmp);
        Assert.Equal(Path.GetFullPath(tmp), normalized, ignoreCase: true);
        Assert.DoesNotContain("/", normalized);   // normalized to backslash
    }

    [Fact]
    public void Normalize_NonExistentRooted_Lenient_PathStillCanonicalised()
    {
        // P/Invoke GetFullPathNameW accepts non-existent paths and
        // returns the canonical form anyway. The BCL's Path.GetFullPath
        // does the same on .NET 9 (it used to throw on Windows
        // pre-Vista). The contract is "don't throw, return the
        // canonical form" -- pin it so a future .NET regression
        // doesn't break our callers.
        var ghost = Path.Combine(Path.GetTempPath(),
            "FluentCleaner.DoesNotExist-" + Guid.NewGuid().ToString("N"),
            "deep", "leaf.txt");
        var normalized = PathNormalizer.Normalize(ghost);
        // Lowercased and absolute -- even if the path doesn't exist.
        Assert.True(Path.IsPathRooted(normalized));
        Assert.Equal(normalized, normalized.ToLowerInvariant());
        // Trailing backslash from the join was preserved (kernel
        // doesn't strip the leaf filename off).
        Assert.EndsWith("leaf.txt", normalized);
    }

    [Fact]
    public void Normalize_LongPath_StillCanonicalises()
    {
        // Build a path longer than MAX_PATH (260) by repeating a
        // segment. GetFullPathNameW handles long paths via the
        // \\?\ prefix when the input starts with it; for plain long
        // inputs the BCL on .NET 9+ also handles them. Pin the
        // canonical form so we know neither side regresses.
        var segments = string.Join("\\",
            Enumerable.Range(0, 30).Select(i => $"seg{i:D2}"));
        var rooted = Path.Combine(Path.GetTempPath(), segments);
        var normalized = PathNormalizer.Normalize(rooted);
        Assert.True(Path.IsPathRooted(normalized));
        Assert.Equal(normalized, normalized.ToLowerInvariant());
        // All segments present.
        for (int i = 0; i < 30; i++)
            Assert.Contains($"seg{i:D2}", normalized);
    }
}
