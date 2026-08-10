using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using FluentCleaner.Services;
using FluentCleaner.Views;
using System.Collections.ObjectModel;

namespace FluentCleaner.ViewModels;

// Groups a bunch of entries under a shared label (e.g. "Google Chrome").
// Select/deselect all lives here because it only touches its own entries.
// Analyze/clean are handled by the page VM via the AnalyzeCategoryRequested
// and CleanCategoryRequested events — Module 5 wired these so the XAML
// builds its ContextMenu from PageActions instead of code-behind glue.
public partial class CleanerCategoryViewModel : ObservableObject
{
    public string Name { get; }
    public ObservableCollection<CleanerEntryViewModel> Entries { get; } = new();

    [ObservableProperty]
    private bool _isExpanded = false;

    [RelayCommand] private void SelectAll() => Entries.ToList().ForEach(e => e.IsSelected = true);
    [RelayCommand] private void SelectNone() => Entries.ToList().ForEach(e => e.IsSelected = false);
    [RelayCommand] private void SelectDefaults() => Entries.ToList().ForEach(e => e.IsSelected = e.Entry.Default);

    // Module 5: Actions that show up in this category's [...] menu.
    // "Local" actions (SelectAll/SelectNone/SelectDefaults) call our
    // own [RelayCommand]s. "Cross-VM" actions (Analyze / Clean) raise
    // events that the parent CleanerPageViewModel subscribes to.
    public ObservableCollection<PageAction> Actions { get; }

    public event Action<CleanerCategoryViewModel>? AnalyzeCategoryRequested;
    public event Action<CleanerCategoryViewModel>? CleanCategoryRequested;

    public CleanerCategoryViewModel(string name)
    {
        Name = name;
        Actions = new ObservableCollection<PageAction>
        {
            new(ResourceService.Get("MenuSelectAll"),      () => SelectAllCommand.Execute(null)),
            new(ResourceService.Get("MenuSelectNone"),     () => SelectNoneCommand.Execute(null)),
            new(ResourceService.Get("MenuSelectDefaults"), () => SelectDefaultsCommand.Execute(null)),
            new("", null, IsEnabled: false), // separator
            new(ResourceService.Get("MenuAnalyzeCategory"),() => AnalyzeCategoryRequested?.Invoke(this)),
            new(ResourceService.Get("MenuCleanCategory"),  () => CleanCategoryRequested?.Invoke(this)),
        };
    }
}
