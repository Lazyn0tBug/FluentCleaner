using System.Collections.Immutable;
using System.IO;
using System.Threading;
using System.Xml.Linq;

namespace FluentCleaner.Services;

// WPF version of the WinUI ResourceService: still reads .resw files from
// Strings/{lang}/Resources.resw next to the exe, but parses them with
// System.Xml.Linq instead of the WinAppSDK PRI loader (which doesn't exist
// for WPF). New language: drop Strings/{lang}/Resources.resw and rebuild.
//
// Thread-safety: tables are read by the UI thread AND by VM async paths.
// We never mutate a table — SetLanguage replaces the field with a brand-new
// ImmutableDictionary and publishes it via Volatile.Write, so every reader
// either sees the old table or the new one, never a half-updated one.
public static class ResourceService
{
    private static ImmutableDictionary<string, string>? _table;
    private static string _currentLang = "";

    // Fires after SetLanguage successfully swaps the table. The Loc markup
    // extension subscribes to refresh its bindings; code that caches a single
    // string value (e.g. window titles) can also re-call Get() from here.
    public static event Action? LanguageChanged;

    // Scans Strings\{lang}\ folders next to the exe for installed languages
    public static IReadOnlyList<string> GetAvailableLanguages()
    {
        var result = new List<string>();
        var dir = Path.Combine(AppContext.BaseDirectory, "Strings");
        if (!Directory.Exists(dir)) return result;

        foreach (var sub in Directory.GetDirectories(dir))
            if (File.Exists(Path.Combine(sub, "Resources.resw")))
                result.Add(Path.GetFileName(sub));

        return result;
    }

    // null / "" = follow Windows display language
    public static void SetLanguage(string? lang)
    {
        var resolved = string.IsNullOrWhiteSpace(lang)
            ? System.Globalization.CultureInfo.CurrentUICulture.Name
            : lang;

        try
        {
            Thread.CurrentThread.CurrentUICulture =
                new System.Globalization.CultureInfo(resolved);
        }
        catch
        {
            // Invalid culture tag — keep the existing culture and table.
            return;
        }

        var newTable = LoadTable(resolved);
        if (newTable is null) return;   // no .resw found for this language; leave existing table

        Volatile.Write(ref _table, newTable);
        Volatile.Write(ref _currentLang, resolved);
        LanguageChanged?.Invoke();
    }

    // Returns the key itself as fallback when a string is missing
    public static string Get(string key)
    {
        var table = Volatile.Read(ref _table);
        if (table is not null && table.TryGetValue(key, out var val))
            return val.Replace("\\n", "\n");
        return key;
    }

    // Returns true when a translation exists for this key (vs returning the
    // raw key as a fallback). Used by Fmt() to decide whether to apply
    // string.Format — without this, a missing translation whose key happens
    // to equal a real string would skip formatting silently.
    private static bool TryGet(string key, out string template)
    {
        var table = Volatile.Read(ref _table);
        if (table is not null && table.TryGetValue(key, out var v))
        {
            template = v;
            return true;
        }
        template = key;
        return false;
    }

    // Format-string lookup; used for interpolated status messages.
    // e.g. ResourceService.Fmt("St_ScanComplete", files, reg, size)
    public static string Fmt(string key, params object[] args)
    {
        if (!TryGet(key, out var template))
            return key;
        // No placeholders → return the translated string verbatim
        if (!template.Contains('{')) return template;
        return string.Format(template, args);
    }

    private static ImmutableDictionary<string, string>? LoadTable(string lang)
    {
        // Try the requested language, then its neutral parent, then en-US, then nothing.
        var candidates = new List<string> { lang };
        if (lang.Contains('-')) candidates.Add(lang[..lang.IndexOf('-')]);
        if (!candidates.Contains("en-US")) candidates.Add("en-US");

        foreach (var tag in candidates)
        {
            var path = Path.Combine(AppContext.BaseDirectory, "Strings", tag, "Resources.resw");
            if (!File.Exists(path)) continue;

            try
            {
                var doc = XDocument.Load(path);
                var builder = ImmutableDictionary.CreateBuilder<string, string>(StringComparer.OrdinalIgnoreCase);
                foreach (var data in doc.Descendants("data"))
                {
                    var name = data.Attribute("name")?.Value;
                    var val  = data.Element("value")?.Value;
                    if (name is not null && val is not null)
                        builder[name] = val;
                }
                return builder.ToImmutable();
            }
            catch { /* keep trying the next candidate */ }
        }
        return null;
    }
}
