using System.Windows;

namespace FluentCleaner.Services;

// WPF implementation of IDialogService. Translates DialogSeverity into
// MessageBoxImage; the caller never sees WPF types.
public sealed class MessageBoxDialogService : IDialogService
{
    public Task<bool> ConfirmAsync(string title, string message, DialogSeverity severity)
    {
        var image = severity switch
        {
            DialogSeverity.Warning  => MessageBoxImage.Warning,
            DialogSeverity.Error    => MessageBoxImage.Error,
            DialogSeverity.Question => MessageBoxImage.Question,
            _                       => MessageBoxImage.Information,
        };

        var result = MessageBox.Show(message, title, MessageBoxButton.YesNo, image, MessageBoxResult.No);
        return Task.FromResult(result == MessageBoxResult.Yes);
    }
}
