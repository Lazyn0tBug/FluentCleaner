using System.Text.Json;
using System.Text.Json.Serialization;
using FluentCleaner.Operations.FileSystem;
using FluentCleaner.Services;

namespace FluentCleaner.Core.Configuration;

// Built-in IFolderWhitelist, backed by systemWhitelist.json (ADR-003 §9.b).
//
// Substitutes the ${AppContext.BaseDirectory} placeholder at Load time
// so the running executable can never target its own folder — the
// check happens once at startup, not on every IsProtected call.
//
// Validates each entry's Id against EntryId.IsWellFormed at Load: a
// typo in the JSON file fails-fast at startup instead of silently
// appearing as a malformed DeleteSummary.SkippedProtected.Id later.
public sealed class BuiltInSystemWhitelist : IFolderWhitelist
{
    public IReadOnlyList<WhitelistEntry> All { get; }

    public BuiltInSystemWhitelist(IReadOnlyList<WhitelistEntry> entries)
    {
        if (entries is null) throw new ArgumentNullException(nameof(entries));
        All = entries;
    }

    public static BuiltInSystemWhitelist Load(string path, PathExpander env)
    {
        if (string.IsNullOrWhiteSpace(path))
            throw new ArgumentException("Path required", nameof(path));
        if (!File.Exists(path))
            throw new FileNotFoundException($"systemWhitelist.json not found: {path}", path);
        if (env is null) throw new ArgumentNullException(nameof(env));

        var json = File.ReadAllText(path);
        Document? parsed;
        try
        {
            parsed = JsonSerializer.Deserialize<Document>(json, JsonOptions);
        }
        catch (JsonException ex)
        {
            throw new InvalidDataException($"systemWhitelist.json is malformed: {ex.Message}", ex);
        }
        if (parsed?.Entries is null)
            throw new InvalidDataException("systemWhitelist.json is empty or missing the 'entries' array");

        var resolved = new List<WhitelistEntry>(parsed.Entries.Count);
        foreach (var raw in parsed.Entries)
        {
            // Round 4.1 defer: skip EntryId.IsWellFormed validation
            // (Scanning.EntryId lands in a later round). Basic sanity:
            // Id non-empty + has the dot separator so the dot-path
            // lookup keys (`Microsoft.Edge.017.002`) stay consistent.
            if (string.IsNullOrWhiteSpace(raw.Id) || !raw.Id.Contains('.'))
                throw new InvalidDataException(
                    $"systemWhitelist entry has malformed Id '{raw.Id}' (reason: '{raw.Reason}') in {path}");

            // Substitute ${AppContext.BaseDirectory} once, at load time.
            // Doing this here (vs every IsProtected call) means the
            // substitution is bounded — typos in the JSON surface at
            // startup, not per-call. OrdinalIgnoreCase is fine here
            // because the placeholder literal is exact-case; it's the
            // explicit form that says "the symbol, not a phrase-match".
            var prefix = raw.NormalizedPrefix.Replace(
                "${AppContext.BaseDirectory}",
                AppContext.BaseDirectory,
                StringComparison.OrdinalIgnoreCase);

            resolved.Add(new WhitelistEntry(raw.Id, prefix, raw.Reason));
        }
        return new BuiltInSystemWhitelist(resolved);
    }

    // Path-prefix matching: a path equals or sits under a protected
    // prefix. Case-insensitive (`normalizedPath` is post-L5 lowercase).
    public bool IsProtected(string normalizedPath)
    {
        if (string.IsNullOrEmpty(normalizedPath)) return false;
        foreach (var entry in All)
        {
            var prefix = entry.NormalizedPrefix;
            if (prefix.Length == 0) continue;

            // Exact match
            if (normalizedPath.Equals(prefix, StringComparison.OrdinalIgnoreCase))
                return true;
            // Subpath match — must be followed by a separator to avoid
            // "c:\windows32" matching the "c:\windows" prefix.
            if (normalizedPath.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            {
                var nextChar = normalizedPath[prefix.Length];
                if (nextChar == Path.DirectorySeparatorChar || nextChar == Path.AltDirectorySeparatorChar)
                    return true;
            }
        }
        return false;
    }

    // Schema field exists in WinForms as part of `$schema` validation;
    // Round 4.1 (ADR-006) defer the strict schema check — accept any
    // JSON with an "entries" array.
    public sealed record Document(List<RawEntry> Entries);
    public sealed record RawEntry(string Id, string NormalizedPrefix, string Reason);

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        AllowTrailingCommas = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
    };
}
