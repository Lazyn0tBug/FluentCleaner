namespace FluentCleaner.Services;

// Host-agnostic access to user-configurable settings.
//
// Round 5.1 picks up the IFolderWhitelist pattern from Round 4.1:
//   - The interface is the single source of truth ("I want settings X")
//   - The production impl is a thin adapter around the existing
//     AppSettings singleton (so no behavior change — same JSON file,
//     same load semantics)
//   - Tests use an in-memory fake
//
// v1 surface: one property returning the AppSettings value object. Add
// members (e.g. typed Get<T>() WinForms uses) only when a real caller
// needs them. Until then a single property is the simplest contract.
public interface IAppSettingsProvider
{
    // The current AppSettings snapshot. Implementations may return the
    // singleton (production) or a test-owned instance (tests).
    AppSettings Settings { get; }
}
