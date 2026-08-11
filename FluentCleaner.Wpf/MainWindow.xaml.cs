using System.Windows;
using System.Windows.Controls;
using FluentCleaner.Services;
using FluentCleaner.Views;
using MahApps.Metro.Controls;

namespace FluentCleaner;

public partial class MainWindow : MetroWindow
{
    public string InsiderSubtitle => AppInfo.InsiderSubtitle;

    // Round 5.2: parameterless ctor stays for XAML compatibility
    // (MainWindow is App.xaml's StartupUri and XAML's reflection
    // needs parameterless). The DI path comes through App.xaml.cs
    // which now passes Services (IServiceProvider).
    public MainWindow() : this(App.Services) { }

    public MainWindow(IServiceProvider? services)
    {
        InitializeComponent();

        // Default selection
        NavList.SelectedIndex = 0;

        // Show donation tip once; never again after the user dismisses it
        // (TODO Phase 4: bring back the donation Flyout with PayPal/KoFi/GitHub buttons)
    }

    private void NavList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (NavList.SelectedItem is not ListBoxItem item) return;
        SearchBox.Text = "";

        var tag = item.Tag as string;
        PageHost.Content = tag switch
        {
            "Cleaner"  => new CleanerPage(),
            "Custom"   => new CustomPage(),
            "Terminal" => new TerminalPage(),
            "Settings" => new SettingsPage(),
            _          => new CleanerPage(),
        };

        SyncSearchState();
    }

    private void SyncSearchState()
    {
        bool searchable = PageHost.Content is ISearchablePage;
        SearchBox.IsEnabled = searchable;
        // P3: explain *why* the box is disabled — needs St_SearchNotAvailable in
        // every .resw, deferred until translators have a chance to add it
    }

    private void SearchBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (PageHost.Content is ISearchablePage page)
            page.OnSearch(SearchBox.Text);
    }

    private void PageActions_Click(object sender, RoutedEventArgs e)
    {
        PageActionsList.Items.Clear();

        if (PageHost.Content is IPageActions provider)
        {
            var actions = new List<PageAction>();
            provider.BuildActions(actions);
            foreach (var action in actions)
            {
                // Use Button (not ListBoxItem): ListBoxItem has no Click event,
                // and Button gives keyboard activation + accessibility for free.
                var btn = new Button
                {
                    Content = action.Label,
                    IsEnabled = action.IsEnabled,
                    HorizontalContentAlignment = HorizontalAlignment.Left,
                    HorizontalAlignment = HorizontalAlignment.Stretch,
                    Margin = new Thickness(0, 2, 0, 2)
                };
                if (action.OnClick is not null)
                    btn.Click += (_, _) => action.OnClick();
                PageActionsList.Items.Add(btn);
            }
        }
        else
        {
            PageActionsList.Items.Add(new TextBlock
            {
                Text = ResourceService.Get("St_NoActions"),
                Opacity = 0.5,
                Margin = new Thickness(4)
            });
        }

        PageActionsFlyout.IsOpen = true;
    }
}
