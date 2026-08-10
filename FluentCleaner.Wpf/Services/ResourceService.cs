using System.IO;
using System.Xml.Linq;

namespace FluentCleaner.Services;

// WPF version of the WinUI ResourceService: still reads .resw files from
// Strings/{lang}/Resources.resw next to the exe, but parses them with
// System.Xml.Linq instead of the WinAppSDK PRI loader (which doesn't exist
// for WPF). New language: drop Strings/{lang}/Resources.resw and rebuild.
public static class ResourceService
{
    private static Dictionary<string, string>? _table;
    private static string _currentLang = "";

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
            System.Threading.Thread.CurrentThread.CurrentUICulture =
                new System.Globalization.CultureInfo(resolved);
        }
        catch { /* keep the existing culture if the tag is unknown */ }

        _currentLang = resolved;
        _table = LoadTable(resolved);
    }

    // Returns the key itself as fallback when a string is missing
    public static string Get(string key)
    {
        if (_table is null) _table = LoadTable(_currentLang);
        if (_table is not null && _table.TryGetValue(key, out var val))
            return val.Replace("\\n", "\n");
        return key;
    }

    // Format-string lookup; used for interpolated status messages.
    // e.g. ResourceService.Fmt("St_ScanComplete", files, reg, size)
    public static string Fmt(string key, params object[] args)
    {
        var template = Get(key);
        return template == key && !template.Contains('{') ? key : string.Format(template, args);
    }

    private static Dictionary<string, string>? LoadTable(string lang)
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
                var dict = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                foreach (var data in doc.Descendants("data"))
                {
                    var name = data.Attribute("name")?.Value;
                    var val  = data.Element("value")?.Value;
                    if (name is not null && val is not null)
                        dict[name] = val;
                }
                return dict;
            }
            catch { /* keep trying the next candidate */ }
        }
        return null;
    }
}
