namespace FluentCleaner.Services;

// Platform-agnostic severity for IDialogService. The implementation
// (MessageBoxDialogService today) maps this onto WPF's MessageBoxImage;
// a future non-WPF UI can map it onto its own equivalent.
public enum DialogSeverity { Info, Warning, Error, Question }

// Confirms with the user (returns true for Yes/OK, false for No/Cancel).
// Module 2 of the CleanerPage refactor — wraps the two MessageBox.Show
// calls in CleanerPage so the View stops reaching for WPF directly.
public interface IDialogService
{
    Task<bool> ConfirmAsync(string title, string message, DialogSeverity severity);
}
