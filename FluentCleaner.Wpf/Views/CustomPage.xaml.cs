using System.Windows.Controls;
using FluentCleaner.Services;
using FluentCleaner.ViewModels;

namespace FluentCleaner.Views;

public partial class CustomPage : UserControl, ISearchablePage, IPageActions
{
    // Round 5.3: ViewModel is set in the (Bootstrap) ctor.
    public CustomPageViewModel ViewModel { get; } = null!;

    // Round 5.3: parameterless ctor stays for XAML reflection; the
    // (Bootstrap) ctor is what MainWindow uses so the VM is resolved
    // through the typed service-locator façade.
    public CustomPage()
        : this(Bootstrap.GetOrThrow()) { }

    public CustomPage(Bootstrap boot)
    {
        ViewModel = boot.GetRequiredService<CustomPageViewModel>();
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
