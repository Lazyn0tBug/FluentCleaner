using FluentCleaner.Operations.FileSystem;
using Xunit;

namespace FluentCleaner.WinForms.Tests.Core.Operations.FileSystem;

// L-4.5: pure-logic tests for the robocopy exit-code parser. No I/O.
public class RobocopyResultTests
{
    [Fact]
    public void FromExitCode_Zero_NoErrors_IsNotFatal()
    {
        var r = RobocopyResult.FromExitCode(0);
        Assert.False(r.ErrorsSeen);
        Assert.False(r.IsFatal);
        Assert.True(r.Succeeded);
        Assert.Equal(0, r.ExitCode);
    }

    [Fact]
    public void FromExitCode_One_FilesCopied_NoErrors_IsNotFatal()
    {
        // 0x1 = "files copied successfully" (we don't use this bit in
        // /MIR + empty source, but a stray 1 must NOT be treated as fatal)
        var r = RobocopyResult.FromExitCode(1);
        Assert.False(r.IsFatal);
        Assert.True(r.Succeeded);
        Assert.Equal(1, r.FilesDeleted);
    }

    [Fact]
    public void FromExitCode_Two_ExtraFilesDeleted_NoErrors_IsNotFatal()
    {
        // 0x2 = "extra file or directory detected". For /MIR with empty
        // source this is the typical success code (deletions happened).
        var r = RobocopyResult.FromExitCode(2);
        Assert.False(r.IsFatal);
        Assert.True(r.Succeeded);
        Assert.Equal(1, r.DirsDeleted);
    }

    [Fact]
    public void FromExitCode_Three_CopiesPlusExtras_NoErrors_IsNotFatal()
    {
        // 0x3 = bits 0+1 set: copied files + extra files detected. Still
        // no errors -- MS docs say bit 3 (value 8) is the only error bit.
        var r = RobocopyResult.FromExitCode(3);
        Assert.False(r.ErrorsSeen);
        Assert.False(r.IsFatal);
    }

    [Fact]
    public void FromExitCode_Eight_ErrorsSeen_IsFatal()
    {
        // 0x8 = bit 3 set: at least one file/dir hit an error.
        var r = RobocopyResult.FromExitCode(8);
        Assert.True(r.ErrorsSeen);
        Assert.True(r.IsFatal);
        Assert.False(r.Succeeded);
    }

    [Fact]
    public void FromExitCode_Ten_ErrorsPlusExtras_IsFatal()
    {
        // 0xA = bits 1+3: extras + errors. ErrorsSeen true AND bit 3 set.
        var r = RobocopyResult.FromExitCode(10);
        Assert.True(r.ErrorsSeen);
        Assert.True(r.IsFatal);
    }

    [Fact]
    public void FromExitCode_HighValue_StillFatalIfBit3Set()
    {
        // MS docs treat exit codes >= 8 as fatal. The bit check covers
        // this implicitly because the bits > 0x8 collide with bit 3 in
        // common patterns; verify the parser holds up regardless.
        var r = RobocopyResult.FromExitCode(0xFF);
        Assert.True(r.ErrorsSeen);
        Assert.True(r.IsFatal);
    }
}
