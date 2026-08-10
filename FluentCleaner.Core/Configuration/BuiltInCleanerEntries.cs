using System.Text.Json;
using System.Text.Json.Serialization;

namespace FluentCleaner.Core.Configuration;

// Loader for cleanerEntries.json — the canonical ordinal registry
// for known Winapp2 sections (ADR-003 §9.a).
//
// Loader is a pure function: reads JSON, returns immutable dict. No
// statics, no caching side-effects. Caller decides whether to cache.
//
// Schema (v1):
//   {
//     "$schema": "fcs/cleaner-entries/v1",
//     "entries": [
//       { "section": "Microsoft Edge", "ordinal": 17 }
//     ]
//   }
//
// Unregistered sections get an auto-assigned ordinal starting at 900
// (well above the curated registry) so dynamic Winapp2 entries still
// get stable IDs without colliding with manually-assigned ones. The
// fallback is delegated to the caller via GetOrdinal(dict, sectionName)
// — returned ordinal 0 means "not in the registry, caller decides".
public static class BuiltInCleanerEntries
{
    // The auto-assigned ordinal floor for unregistered sections.
    public const int FallbackOrdinalFloor = 900;

    public sealed record Entry(string Section, int Ordinal);

    private sealed record Document(string Schema, List<Entry> Entries);

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        AllowTrailingCommas = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
    };

    public static IReadOnlyDictionary<string, int> Load(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
            throw new ArgumentException("Path required", nameof(path));
        if (!File.Exists(path))
            throw new FileNotFoundException($"cleanerEntries.json not found: {path}", path);

        var json = File.ReadAllText(path);
        Document? parsed;
        try
        {
            parsed = JsonSerializer.Deserialize<Document>(json, JsonOptions);
        }
        catch (JsonException ex)
        {
            // Wrap so callers handle one exception type, not the
            // System.Text.Json internals.
            throw new InvalidDataException($"cleanerEntries.json is malformed: {ex.Message}", ex);
        }
        if (parsed is null || parsed.Entries is null)
            throw new InvalidDataException("cleanerEntries.json is empty or missing the 'entries' array");

        var dict = new Dictionary<string, int>(parsed.Entries.Count, StringComparer.Ordinal);
        foreach (var e in parsed.Entries)
        {
            if (string.IsNullOrWhiteSpace(e.Section))
                continue;    // skip malformed entries silently — they're data, not code
            if (e.Ordinal < 0 || e.Ordinal > 999)
                throw new InvalidDataException($"Ordinal out of range 0..999 for section '{e.Section}'");
            dict[e.Section] = e.Ordinal;
        }
        return dict;
    }

    // Helper: ordinal for a known section, or auto-assigned from the floor
    // when missing. Returns the FULL ordinal (3-digit zero-padded would
    // happen at ID-build time). The counter `nextAutoOrdinal` is owned by
    // the caller (so multiple lookups get distinct ordinals).
    //
    // Floor behaviour: `nextAutoOrdinal` is always clamped to be
    // >= FallbackOrdinalFloor before being returned. A caller that
    // passes `nextAutoOrdinal = -5` will receive `900` and bump to
    // `901` on the next call. This keeps the 0..999 contract intact even
    // if caller's auto-counter drifts.
    public static int ResolveOrdinal(
        IReadOnlyDictionary<string, int> registry,
        string sectionName,
        ref int nextAutoOrdinal)
    {
        if (registry.TryGetValue(sectionName, out var ord))
            return ord;
        if (nextAutoOrdinal < FallbackOrdinalFloor)
            nextAutoOrdinal = FallbackOrdinalFloor;
        var result = nextAutoOrdinal;
        nextAutoOrdinal++;
        return result;
    }
}
