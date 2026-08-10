using System.Windows.Controls;
using FluentCleaner.ViewModels;

namespace FluentCleaner.Views;

public partial class CustomPage : UserControl, ISearchablePage, IPageActions
{
    public CustomPageViewModel ViewModel { get; } = new();

    public CustomPage()
    {
        InitializeComponent();
        DataContext = ViewModel;

        Loaded += async (_, _) =>
        {
            ViewModel.ActivePage = this;
            await ViewModel.LoadAsync();
        };
    }

    // ISearchablePage — wire to the VM's SearchText property
    public void OnSearch(string text) => ViewModel.SearchText = text;

    // Module 8: BuildActions delegates to the VM (the View still
    // implements IPageActions so MainWindow finds it via the page
    // type rather than digging into DataContext).
    public void BuildActions(IList<PageAction> actions) =>
        ViewModel.BuildActions(actions);
}
