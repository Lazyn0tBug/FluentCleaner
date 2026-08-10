using System.Windows;
using System.Windows.Controls;
using FluentCleaner.Services;
using FluentCleaner.Views;
using MahApps.Metro.Controls;

namespace FluentCleaner;

public partial class MainWindow : MetroWindow
{
    public string InsiderSubtitle => AppInfo.InsiderSubtitle;

    public MainWindow()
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
            provider.BuildActions(PageActionsList);
        else
            PageActionsList.Items.Add(new ListBoxItem
            {
                Content = ResourceService.Get("St_NoActions"),
                IsEnabled = false
            });

        PageActionsFlyout.IsOpen = true;
    }
}
