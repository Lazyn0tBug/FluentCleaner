using FluentCleaner.Operations.FileSystem;
using Xunit;

namespace FluentCleaner.WinForms.Tests.Core.Operations.FileSystem;

public class FolderSizeFormatterTests
{
    [Theory]
    [InlineData(0L,         "0 B")]
    [InlineData(1L,         "1 B")]
    [InlineData(1023L,      "1023 B")]
    [InlineData(1024L,      "1.0 KiB")]
    [InlineData(1500L,      "1.5 KiB")]
    [InlineData(1048576L,   "1.0 MiB")]
    [InlineData(1073741824L,"1.0 GiB")]
    public void Format_KnownValues(long bytes, string expected)
        => Assert.Equal(expected, FolderSizeFormatter.Format(bytes));

    [Fact]
    public void Format_Negative_IsRecursive()
        => Assert.Equal("-2.5 KiB", FolderSizeFormatter.Format(-2560));

    [Fact]
    public void Format_LargeValue_StopsAtPiB()
    {
        // 3 * 1024^5 = 3 PiB. The Units array caps at PiB so we don't
        // emit a fake "EiB" label — values that overflow stay as the
        // highest available unit with whatever value they have.
        long threePiB = 3L * 1024 * 1024 * 1024 * 1024 * 1024;
        Assert.Equal("3.0 PiB", FolderSizeFormatter.Format(threePiB));
    }
}
