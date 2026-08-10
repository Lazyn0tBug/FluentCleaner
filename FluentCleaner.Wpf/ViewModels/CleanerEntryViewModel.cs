using FluentCleaner.Models;
using FluentCleaner.Services;
using FluentCleaner.Views;
using CommunityToolkit.Mvvm.ComponentModel;

namespace FluentCleaner.ViewModels;

// One checkbox row in the left panel. Thin wrapper around CleanerEntry —
// just enough state for the UI, nothing else.
//
// Module 5 adds the Actions collection (the [...] menu items for this
// entry) and four events that the parent CleanerPageViewModel subscribes
// to in order to invoke Analyze/Clean/Explain/ShowSource on the
// selected entry.
public partial class CleanerEntryViewModel : ObservableObject
{
    public CleanerEntry Entry { get; }

    [ObservableProperty]
    private bool _isSelected;
    [ObservableProperty]
    private string _sizeText = "";

    public string  Name    => Entry.Name;
    public string? Warning => Entry.Warning;
    public bool HasWarning => !string.IsNullOrWhiteSpace(Entry.Warning);

    public System.Collections.ObjectModel.ObservableCollection<PageAction> Actions { get; }

    public event System.Action<CleanerEntryViewModel>? AnalyzeEntryRequested;
    public event System.Action<CleanerEntryViewModel>? CleanEntryRequested;
    public event System.Action<CleanerEntryViewModel>? ExplainEntryRequested;
    public event System.Action<CleanerEntryViewModel>? ShowSourceRequested;

    public CleanerEntryViewModel(CleanerEntry entry)
    {
        Entry      = entry;
        IsSelected = entry.Default;
        Actions = new System.Collections.ObjectModel.ObservableCollection<PageAction>
        {
            new(ResourceService.Get("MenuAnalyzeEntry"), () => AnalyzeEntryRequested?.Invoke(this)),
            new(ResourceService.Get("MenuCleanEntry"),   () => CleanEntryRequested?.Invoke(this)),
            new(ResourceService.Get("MenuExplainEntry"), () => ExplainEntryRequested?.Invoke(this)),
            new(ResourceService.Get("MenuShowSource"),   () => ShowSourceRequested?.Invoke(this)),
        };
    }
}
