using System.Windows;
using System.Windows.Controls;
using FluentCleaner.Views;

namespace FluentCleaner.Resources;

// Round 6.4 fix-up: code-behind for AppResources.xaml — required for
// EventSetter references inside a ResourceDictionary. WPF EventSetter
// can only resolve handlers on the XAML file's code-behind class, so
// OnPageActionClick lives here (not on CleanerPage as originally tried).
//
// Each MenuItem styled by PageActionMenuItemStyle has a PageAction as
// its DataContext. Clicking the menu item invokes the action's OnClick
// lambda. The earlier Round 5 wiring set only Header/IsEnabled, so
// clicks did nothing — visible symptom was "MenuSelectAll / None /
// Defaults don't work".
public partial class AppResources
{
    public void OnPageActionClick(object sender, RoutedEventArgs e)
    {
        if (sender is MenuItem mi
            && mi.DataContext is PageAction action)
        {
            action.OnClick?.Invoke();
            e.Handled = true;
        }
    }
}