using FluentCleaner.Services;

namespace FluentCleaner.Operations.Bootstrapping;

// Production IAppSettingsProvider: a thin adapter around the existing
// AppSettings singleton (Round 2 JsonSettingsStore). Keeps the JSON-
// file load + save behavior unchanged — Round 5.1 only adds the
// abstraction layer so callers don't have to reach through the
// singleton for testability.
public sealed class AppSettingsProvider : IAppSettingsProvider
{
    private readonly AppSettings _settings;

    public AppSettingsProvider(AppSettings settings)
    {
        _settings = settings ?? throw new ArgumentNullException(nameof(settings));
    }

    public AppSettings Settings => _settings;
}
