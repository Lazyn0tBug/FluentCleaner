using System.Windows.Controls;

namespace FluentCleaner.Views;

/// <summary>Pages that support the global TitleBar search box implement this.</summary>
public interface ISearchablePage
{
    void OnSearch(string text);
}

/// <summary>
/// Declarative action descriptor pushed by a page into the TitleBar [...] flyout.
/// Decouples the page from any specific UI container — MainWindow decides how
/// to render these (ListBoxItem, MenuItem, Button, etc.).
/// </summary>
public sealed record PageAction(string Label, Action? OnClick, bool IsEnabled = true);

/// <summary>
/// Pages that want to expose contextual actions in the TitleBar [...] button
/// implement this. The provider pushes actions into the list; the host window
/// is responsible for rendering them into its chosen container.
/// </summary>
public interface IPageActions
{
    void BuildActions(IList<PageAction> actions);
}
