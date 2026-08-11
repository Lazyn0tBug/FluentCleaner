using System.Collections.Concurrent;
using System.Globalization;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using FluentCleaner.Models;

namespace FluentCleaner.Services;

// Explains Winapp2 entries and generates Custom Cleaners through the provider
// selected in Settings. Results are cached per provider, language and rule.
//
// Round 5.6: instance-based (was static). Takes IAppSettingsProvider via
// ctor so settings reads come from the DI graph instead of the global
// AppSettings.Instance. Registered as Singleton in App.xaml.cs.
//
// Static fields kept:
//   - _http  : HttpClient is recommended as Singleton for connection reuse
//   - _cache : shared across the single app-lifetime instance
// Both are already effectively singletons even with the static keyword —
// keeping them static avoids needless churn in the refactor.
public class AiExplainer
{
    private static readonly HttpClient _http = new() { Timeout = TimeSpan.FromSeconds(30) };

    private static readonly ConcurrentDictionary<string, string> _cache = new(StringComparer.OrdinalIgnoreCase);
    private const int CacheCap = 256;

    private readonly IAppSettingsProvider _appSettings;

    public AiExplainer(IAppSettingsProvider appSettings)
    {
        _appSettings = appSettings;
    }

    private static (string BaseUrl, string Model) ProviderInfo(string provider) => provider switch
    {
        "OpenAI"    => ("https://api.openai.com/v1/chat/completions", "gpt-4o-mini"),
        "Anthropic" => ("https://api.anthropic.com/v1/messages", "claude-haiku-4-5-20251001"),
        _           => ("https://api.groq.com/openai/v1/chat/completions", "openai/gpt-oss-120b"),
    };

    private string? ApiKey(string provider) => provider switch
    {
        "OpenAI"    => _appSettings.Settings.OpenAiApiKey ?? Environment.GetEnvironmentVariable("OPENAI_API_KEY"),
        "Anthropic" => _appSettings.Settings.AnthropicApiKey ?? Environment.GetEnvironmentVariable("ANTHROPIC_API_KEY"),
        _           => _appSettings.Settings.GroqApiKey ?? Environment.GetEnvironmentVariable("GROQ_API_KEY"),
    };

    private static bool IsAnthropic(string provider) => provider == "Anthropic";

    public bool HasConfiguredKey =>
        !string.IsNullOrWhiteSpace(ApiKey(_appSettings.Settings.AiProvider));

    private static string ProviderMessage(string key, string provider, string detail)
    {
        var template = ResourceService.Get(key);
        return template.Contains("{1}", StringComparison.Ordinal)
            ? string.Format(template, provider, detail)
            : $"{provider}: {detail}";
    }

    private static string Sha256Hex(string s)
    {
        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes(s));
        return Convert.ToHexString(bytes);
    }

    public async Task<string> ExplainAsync(CleanerEntry entry)
    {
        var provider = _appSettings.Settings.AiProvider;
        // Cache key was "{provider}\n{lang}\n{rawText}" — using full
        // raw text meant each cache entry was up to a few KB and the
        // 256-entry cap bounded memory by entry count but not by byte
        // size. Switch to a SHA-256 prefix so the key is always 64
        // hex chars regardless of entry size.
        var lang    = _appSettings.Settings.Language;
        var rawHash = Sha256Hex(entry.RawText);
        var cacheKey = $"{provider}|{lang}|{rawHash}";
        if (_cache.TryGetValue(cacheKey, out var cached))
            return cached;

        var apiKey = ApiKey(provider);
        if (string.IsNullOrWhiteSpace(apiKey))
            return $"{provider}: {ResourceService.Get("AI_NoKeyShort")}";

        var systemPrompt = "You are a Windows PC expert. Explain Winapp2 cleaner entries concisely and accurately based on the file paths and registry keys provided." + LangInstruction();
        var (text, error) = await SendChatAsync(provider, apiKey!, systemPrompt, BuildPrompt(entry), 300);
        if (error != null)
            return ProviderMessage("AI_ApiError", provider, error);

        _cache[cacheKey] = text!;
        EvictIfFull();
        return text!;
    }

    // Generates a Winapp2 INI entry from a plain-English description.
    public Task<string> GenerateEntryAsync(string description) =>
        GenerateAsync(
            userMsg: $"Generate a Winapp2 cleaner entry for: {description}",
            errorPrefix: "; ",
            systemPrompt:
                "You are a Winapp2 database expert. Generate a valid Winapp2 INI cleaner entry from the user description. " +
                "Output ONLY raw INI — no explanation, no markdown, no code fences.\n" +
                "STRUCTURE: [App Name]\n" +
                "DETECTION (include at least one):\n" +
                "  DetectKey=HKLM\\Software\\App  or  HKLM\\Software\\App|ValueName\n" +
                "  DetectFile=%LocalAppData%\\App\\*\n" +
                "  SpecialDetect=DET_CHROME|DET_FIREFOX|DET_EDGE|DET_OPERA|DET_THUNDERBIRD|DET_IE|DET_WINSTORE\n" +
                "  Multiple detect lines use OR logic.\n" +
                "FILE KEYS:\n" +
                "  FileKey1=PATH|PATTERN  or  PATH|PATTERN|RECURSE  or  PATH|PATTERN|REMOVESELF\n" +
                "  Multiple patterns: FileKey1=PATH|*.log;*.tmp;*.bak\n" +
                "REGISTRY KEYS:\n" +
                "  RegKey1=HKCU\\Software\\App  or  HKCU\\Software\\App|ValueName\n" +
                "  Hives: HKCU HKLM HKCR HKU HKCC\n" +
                "EXCLUDE KEYS:\n" +
                "  ExcludeKey1=FILE|%AppData%\\App\\|important.dat\n" +
                "  ExcludeKey2=PATH|%AppData%\\App\\Keep\\\n" +
                "PATH VARIABLES:\n" +
                "  %AppData% %LocalAppData% %LocalLowAppData% %ProgramData%\n" +
                "  %ProgramFiles% %ProgramFiles(x86)% %UserProfile%\n" +
                "  %SystemRoot% %System% %SystemDrive% %Temp%\n" +
                "  %Documents% %Desktop% %Music% %Pictures% %Videos%\n" +
                "OTHER FIELDS: Section=  Warning=  Default=True|False");

    // Generates a PowerShell cleanup script from a plain-English description.
    public Task<string> GenerateScriptAsync(string description) =>
        GenerateAsync(
            userMsg: $"Generate a PowerShell script for: {description}",
            errorPrefix: "# ",
            systemPrompt:
                "You are a Windows PowerShell expert. Generate a practical, well-written PowerShell script based on the user description. " +
                "Output ONLY raw PowerShell — no explanation, no markdown, no code fences.\n" +
                "RULES:\n" +
                "  - First line MUST be a # comment briefly describing what the script does.\n" +
                "  - Use $env: variables where appropriate: $env:LOCALAPPDATA $env:APPDATA $env:TEMP $env:USERPROFILE $env:ProgramFiles $env:SystemRoot.\n" +
                "  - Always use -ErrorAction SilentlyContinue or try/catch — never let the script crash.\n" +
                "  - Use Write-Host to report progress.\n" +
                "  - NEVER use Invoke-Expression or download and execute remote code.");

    // Sends generation requests through the same provider selected for explanations.
    private async Task<string> GenerateAsync(string userMsg, string systemPrompt, string errorPrefix)
    {
        var provider = _appSettings.Settings.AiProvider;
        var apiKey = ApiKey(provider);
        if (string.IsNullOrWhiteSpace(apiKey))
            return $"{errorPrefix}{provider}: {ResourceService.Get("AI_NoKeyShort")}";

        var (text, error) = await SendChatAsync(provider, apiKey!, systemPrompt, userMsg, 500);
        return error == null
            ? text!
            : $"{errorPrefix}{ProviderMessage("AI_ApiError", provider, error)}";
    }

    // A small real request verifies both the key and the selected provider.
    public async Task<string> TestKeyAsync(string apiKey, string provider)
    {
        var userMsg = "Describe FluentCleaner by Belim (builtbybel) in 2 short sentences. " +
            "Facts: open-source, built solo, written in C# on .NET 10 and WinUI 3, native Windows UI, " +
            "no telemetry, uses the Winapp2 database. Do NOT mention AI, machine learning or any " +
            "AI-related features. Keep it factual." + LangInstruction();

        var (text, error) = await SendChatAsync(provider, apiKey, systemPrompt: null, userMsg, maxTokens: 512);
        return error != null ? $"✗ {error}" : $"✓ {text}";
    }

    // Groq and OpenAI use chat completions; Anthropic uses its own message shape.
    private static async Task<(string? Text, string? Error)> SendChatAsync(
        string provider, string apiKey, string? systemPrompt, string userMsg, int maxTokens)
    {
        var (baseUrl, model) = ProviderInfo(provider);

        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Post, baseUrl);

            object body;
            if (IsAnthropic(provider))
            {
                req.Headers.Add("x-api-key", apiKey);
                req.Headers.Add("anthropic-version", "2023-06-01");
                var messages = new[] { new { role = "user", content = userMsg } };
                body = systemPrompt is null
                    ? new { model, max_tokens = maxTokens, messages }
                    : new { model, max_tokens = maxTokens, system = systemPrompt, messages };
            }
            else
            {
                req.Headers.Add("Authorization", $"Bearer {apiKey}");
                var messages = systemPrompt == null
                    ? new[] { new { role = "user", content = userMsg } }
                    : new[] { new { role = "system", content = systemPrompt }, new { role = "user", content = userMsg } };

                if (provider == "Groq")
                {
                    body = new
                    {
                        model,
                        max_completion_tokens = maxTokens,
                        reasoning_effort = "low",
                        reasoning_format = "hidden",
                        messages
                    };
                }
                else
                {
                    body = new { model, max_tokens = maxTokens, messages };
                }
            }

            req.Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json");

            using var res = await _http.SendAsync(req);
            var json = await res.Content.ReadAsStringAsync();
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;

            if (root.TryGetProperty("error", out var err))
            {
                var msg = err.ValueKind == JsonValueKind.Object && err.TryGetProperty("message", out var m)
                    ? m.GetString() : err.GetString();
                return (null, msg ?? "Unknown error");
            }

            var text = IsAnthropic(provider)
                ? root.GetProperty("content")[0].GetProperty("text").GetString()
                : root.GetProperty("choices")[0].GetProperty("message").GetProperty("content").GetString();

            return string.IsNullOrWhiteSpace(text)
                ? (null, ResourceService.Get("AI_NoResponse"))
                : (text, null);
        }
        catch (Exception ex)
        {
            return (null, ProviderMessage("AI_NetworkError", provider, ex.Message));
        }
    }

    // Match the answer language to the active Modern UI language.
    private string LangInstruction()
    {
        var lang = _appSettings.Settings.Language;
        if (string.IsNullOrWhiteSpace(lang))
            lang = CultureInfo.CurrentUICulture.Name;

        if (lang.StartsWith("en", StringComparison.OrdinalIgnoreCase))
            return string.Empty;

        try
        {
            var name = CultureInfo.GetCultureInfo(lang).Parent.EnglishName;
            return $" Please respond in {name}.";
        }
        catch { return string.Empty; }
    }

    // Include the real paths so the explanation is about this rule, not its title alone.
    private static string BuildPrompt(CleanerEntry entry)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"Explain what the Winapp2 cleaner entry \"{entry.Name}\" cleans and whether it is safe to delete.");

        if (!string.IsNullOrWhiteSpace(entry.Warning))
            sb.AppendLine($"Warning from the database: {entry.Warning}");

        if (entry.FileKeys.Count > 0)
        {
            sb.AppendLine("It deletes files from these locations:");
            foreach (var fk in entry.FileKeys.Take(6))
                sb.AppendLine($"  - {fk.Path}  (pattern: {fk.Pattern})");
        }

        if (entry.RegKeys.Count > 0)
        {
            sb.AppendLine("It removes these registry keys:");
            foreach (var rk in entry.RegKeys.Take(4))
                sb.AppendLine($"  - {rk.KeyPath}");
        }

        sb.AppendLine("Answer in 2-3 sentences. Be specific and practical.");
        return sb.ToString();
    }

    // Trim the cache when it grows past the cap. Drop oldest entries by enumeration
    // order (insertion order in practice for ConcurrentDictionary's bucket layout).
    // A trim race is harmless: worst case we evict one entry twice or trim twice in a
    // row, both of which are cheap and idempotent.
    private static void EvictIfFull()
    {
        if (_cache.Count <= CacheCap) return;
        var overflow = _cache.Count - CacheCap;
        foreach (var key in _cache.Keys.Take(overflow))
            _cache.TryRemove(key, out _);
    }
}