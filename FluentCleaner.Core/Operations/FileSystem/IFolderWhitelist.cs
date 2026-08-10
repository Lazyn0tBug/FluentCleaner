namespace FluentCleaner.Operations.FileSystem;

// Whitelist interface — implemented by BuiltInSystemWhitelist (core)
// and (later) by a user-configurable whitelist (deferred per ADR §Consequences).
//
// Surface kept minimal: Step 5's IBatchExecutor only needs two operations
// (query + introspect-for-UI). Add things only when a real caller appears.
public interface IFolderWhitelist
{
    // True if normalizedPath equals or is contained in a protected prefix
    // (e.g., "c:\windows\system32" matches the "c:\windows" entry).
    bool IsProtected(string normalizedPath);

    // All whitelist records — used by UI to display "protected by rule X"
    // and by the executor to populate DeleteSummary.SkippedProtected.
    IReadOnlyList<WhitelistEntry> All { get; }
}
