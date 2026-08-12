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
//
// Round 6.1: IsSelected checkbox — the user-facing category-level master
// toggle. Flipping it propagates to all entries; the [...] menu's
// SelectAll/SelectNone/SelectDefaults commands keep it in sync. The
// checkbox state is "what the bulk action set it to" — individual
// entry toggles don't update IsSelected (one-way sync to keep the
// partial-state question simple; tri-state would need a nullable bool).
public partial class CleanerCategoryViewModel : ObservableObject
{
    public string Name { get; }
    public ObservableCollection<CleanerEntryViewModel> Entries { get; } = new();

    [ObservableProperty]
    private bool _isExpanded = false;

    [ObservableProperty]
    private bool _isSelected = false;

    // Round 6.1: when the checkbox flips, propagate to every entry.
    // No-op when Entries is empty (avoid a no-op notify storm on a
    // freshly-built category before entries are wired up).
    partial void OnIsSelectedChanged(bool value)
    {
        foreach (var e in Entries)
            e.IsSelected = value;
    }

    // Round 6.1b: bulk-set the checkbox without triggering entry
    // propagation. Used by RebuildCategories to reflect aggregate
    // per-entry state ("all selected") without overwriting entries'
    // already-configured IsSelected. The ObservableProperty
    // attribute generates a public setter that fires OnIsSelectedChanged;
    // this internal method bypasses that path entirely.
    internal void SetIsSelectedSilent(bool value)
    {
        // Direct field access is intentional — we want to bypass the
        // public setter (and its OnIsSelectedChanged propagation).
#pragma warning disable MVVMTK0034
        _isSelected = value;
#pragma warning restore MVVMTK0034
        OnPropertyChanged(nameof(IsSelected));
    }

    [RelayCommand] private void SelectAll() => IsSelected = true;
    [RelayCommand] private void SelectNone() => IsSelected = false;
    [RelayCommand] private void SelectDefaults()
    {
        // SelectDefaults per-entry (not just IsSelected=false then re-set,
        // which would double-toggle). We bypass the partial-change
        // propagation by writing entries directly; IsSelected then
        // reflects the "defaults applied" state, not the per-entry state.
        foreach (var e in Entries)
            e.IsSelected = e.Entry.Default;
        // Update IsSelected to "matches defaults". Simple heuristic: if
        // every entry matches its Default value, treat as IsSelected=true;
        // otherwise leave it as-is. Tri-state is out of scope for 6.1.
        var allDefaults = Entries.All(e => e.IsSelected == e.Entry.Default);
#pragma warning disable MVVMTK0034
        _isSelected = allDefaults;
#pragma warning restore MVVMTK0034
        OnPropertyChanged(nameof(IsSelected));
    }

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
        IsExpanded = false;    // Round 6.4: per user spec — don't auto-expand even for the first category. User wanted the tree collapsed; clicking the expander chevron is the explicit gesture.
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
