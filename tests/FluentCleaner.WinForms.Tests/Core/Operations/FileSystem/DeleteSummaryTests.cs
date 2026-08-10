using FluentCleaner.Operations.FileSystem;
using Xunit;

namespace FluentCleaner.WinForms.Tests.Core.Operations.FileSystem;

// Tests for the DeleteSummary record. Step 2's IBatchRemover will populate
// most of these; Step 5's executor will populate SkippedProtected.
// These tests pin the contract that both consumers depend on.
public class DeleteSummaryTests
{
    [Fact]
    public void Default_HasEmptyCollections()
    {
        var s = new DeleteSummary();
        Assert.Equal(0, s.DeletedCount);
        Assert.Equal(0, s.FailedCount);
        Assert.Equal(0, s.SkippedProtectedCount);
        Assert.False(s.Cancelled);
        Assert.Empty(s.Failures);
        Assert.Empty(s.SkippedProtected);
    }

    [Fact]
    public void CancelledFlag_PassesThrough()
    {
        var s = new DeleteSummary { Cancelled = true, DeletedCount = 3 };
        Assert.True(s.Cancelled);
        Assert.Equal(3, s.DeletedCount);
    }

    [Fact]
    public void SkippedProtectedRecord_HoldsIdPathReason()
    {
        var rec = new SkippedProtectedRecord("WindowsDrive.002.000", @"c:\windows", "OS runtime");
        Assert.Equal("WindowsDrive.002.000", rec.Id);
        Assert.Equal(@"c:\windows", rec.NormalizedPath);
        Assert.Equal("OS runtime", rec.Reason);
    }

    [Fact]
    public void DeleteFailure_HoldsPathReasonException()
    {
        var ex = new IOException("locked");
        var f = new DeleteFailure(@"c:\foo", "io", ex);
        Assert.Equal(@"c:\foo", f.Path);
        Assert.Equal("io", f.Reason);
        Assert.Same(ex, f.Exception);
    }
}
