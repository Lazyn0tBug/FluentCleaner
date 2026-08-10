namespace FluentCleaner.Services;

// Browser metadata: process name + display name + the LangSecRef values
// from Winapp2.ini that this browser is responsible for cleaning.
public sealed record BrowserInfo(string ProcessName, string DisplayName, int[] LangSecRefs);