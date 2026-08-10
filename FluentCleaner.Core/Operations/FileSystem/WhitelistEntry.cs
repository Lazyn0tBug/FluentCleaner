namespace FluentCleaner.Operations.FileSystem;

// One protected path record (ADR-003 §8). Public so UI can display
// "this path is protected by rule <id>" and tests can construct
// canned whitelists.
public sealed record WhitelistEntry(
    string Id,                 // WindowsDrive.NNN.NNN — same shape as cleaner Entry IDs (ADR §6)
    string NormalizedPrefix,   // already-resolved path (e.g., ${AppContext.BaseDirectory} substituted)
    string Reason);            // human-readable, for logs and UI
