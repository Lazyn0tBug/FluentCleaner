namespace FluentCleaner.Operations.FileSystem;

// L-4.2: robocopy /MIR exit-code parser.
//
// robocopy returns a BITMASK where bits 0-3 describe what happened and
// bit 3 (value 8) is the ONLY error indicator. Per user's pitfall #5:
//   bit 0 (1) = files copied successfully
//   bit 1 (2) = "extra" files/dirs found at destination (i.e. deleted by /MIR)
//   bit 2 (4) = "extra" dirs deleted successfully
//   bit 3 (8) = errors encountered (locked files, perms denied, etc.)
//
// For our use case (empty source, /MIR) bit 0 (copied) is always 0 because
// nothing is being copied. The typical success code is 1 (no errors +
// nothing happened, exit 0 is rare here) or 2/3 (extra files/dirs deleted).
// Exit codes > 7 typically aren't produced here (we don't use /L).
//
// The user's safety-complete command string (no /NFL/NDL/etc.) emits
// `*EXTRA File` and `*EXTRA Dir` lines on stdout for accounting.
public sealed record RobocopyResult(
    int ExitCode,
    int FilesDeleted,
    int DirsDeleted,
    bool ErrorsSeen,
    bool IsFatal)
{
    /// <summary>
    /// Interpret an ExitCode integer. Anything without bit 3 set is
    /// "things happened but it's OK". A non-zero exit WITHOUT bit 3
    /// (1, 2, 4, 5) is the normal "I did something" signal.
    /// </summary>
    public static RobocopyResult FromExitCode(int exitCode)
    {
        bool errorsSeen = (exitCode & 0x8) != 0;
        // Bits 1+2 (values 2 and 4) are the "extra deleted" reports;
        // when running with an empty source the actual count isn't in
        // the exit code — the parsed "*EXTRA File" / "*EXTRA Dir" lines
        // from stdout fill those in. Here we only carry the bit flags;
        // the caller combines with stdout parsing if it cares about
        // exact counts. Bit-for-bit shape matches MSDN.
        int filesDeleted = (exitCode & 0x1) != 0 ? 1 : 0;   // bit 0: copied (sentinel; counts from stdout)
        int dirsDeleted  = ((exitCode & 0x2) != 0 ? 1 : 0)
                         + ((exitCode & 0x4) != 0 ? 1 : 0);  // bits 1+2: extra files + extra dirs
        return new RobocopyResult(
            ExitCode: exitCode,
            FilesDeleted: filesDeleted,
            DirsDeleted: dirsDeleted,
            ErrorsSeen: errorsSeen,
            // Fatal = errors seen. Exit codes > 7 (technically 8 and up) also
            // mean fatal under MS docs. We treat the bit-mask as the canonical
            // signal — anything else is just "many deletes happened".
            IsFatal: errorsSeen || exitCode >= 8);
    }

    // Convenience: "this run was fine"
    public bool Succeeded => !IsFatal;
}
