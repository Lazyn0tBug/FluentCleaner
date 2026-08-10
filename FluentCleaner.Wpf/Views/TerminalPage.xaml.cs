using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using FluentCleaner.ViewModels;

namespace FluentCleaner.Views;

public partial class TerminalPage : UserControl, ISearchablePage
{
    public CliViewModel ViewModel { get; } = new();

    private bool _initialized;
    private List<string> _suggestions = [];

    public TerminalPage()
    {
        InitializeComponent();
        DataContext = ViewModel;

        ViewModel.Output.CollectionChanged += (_, _) =>
            OutputScroller.ScrollToEnd();

        Loaded += async (_, _) =>
        {
            if (_initialized) return;
            _initialized = true;
            await ViewModel.InitAsync();
        };
    }

    public void OnSearch(string text) { /* terminal page ignores search */ }

    // --- Input handling ----------------------------------------------------

    private void Input_TextChanged(object sender, TextChangedEventArgs e)
    {
        _suggestions = ViewModel.GetSuggestions(InputBox.Text);
        SuggestionsList.ItemsSource = _suggestions;
        SuggestionsPopup.IsOpen = _suggestions.Count > 0 && InputBox.IsFocused;
    }

    private async void Input_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            // If a suggestion is highlighted, use it; otherwise submit the raw text
            var text = SuggestionsList.SelectedItem as string ?? InputBox.Text;
            await SubmitAsync(text);
        }
        else if (e.Key == Key.Escape && SuggestionsPopup.IsOpen)
        {
            SuggestionsPopup.IsOpen = false;
            e.Handled = true;
        }
    }

    private void Send_Click(object sender, RoutedEventArgs e)
    {
        var text = SuggestionsList.SelectedItem as string ?? InputBox.Text;
        _ = SubmitAsync(text);
    }

    private void Suggestion_DoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (SuggestionsList.SelectedItem is string s)
            _ = SubmitAsync(s);
    }

    private void Suggestion_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && SuggestionsList.SelectedItem is string s)
        {
            _ = SubmitAsync(s);
            e.Handled = true;
        }
    }

    private async Task SubmitAsync(string? text)
    {
        text = (text ?? "").Trim();
        if (string.IsNullOrWhiteSpace(text)) return;

        InputBox.Text = "";
        SuggestionsPopup.IsOpen = false;
        await ViewModel.ExecuteAsync(text);
    }
}
