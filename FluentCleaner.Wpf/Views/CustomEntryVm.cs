using System.Collections.ObjectModel;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using FluentCleaner.Services;
using FluentCleaner.Views;

namespace FluentCleaner.ViewModels;

// Per-row VM for the Custom Cleaners page. Promoted out of CustomPage.xaml.cs
// so it can sit next to SettingsPageViewModel / CliViewModel / etc.
//
// Visibility helpers (ScriptVisibility / IniVisibility / EnabledOpacity /
// StatusText) are computed properties — WPF re-evaluates them when the
// source property (IsScript / IsEnabled) raises PropertyChanged.
//
// Module 5: Actions is the [..] dropdown menu. CustomPageViewModel
// subscribes to ActionsRequested (set in the LoadAsync wiring) so it
// can dispatch to the right method without CustomEntryVm knowing
// about NewCleanerDialog / RuleLabWindow / etc.
public sealed class CustomEntryVm : ObservableObject
{
    public required string  Name        { get; init; }
    public          string  FilePath    { get; set; } = "";
    public          int     EntryCount  { get; init; }
    public          bool    IsScript    { get; init; }
    public          string? Description { get; init; }

    public Visibility ScriptVisibility => IsScript ? Visibility.Visible   : Visibility.Collapsed;
    public Visibility IniVisibility    => IsScript ? Visibility.Collapsed : Visibility.Visible;

    public double EnabledOpacity => IsEnabled ? 1.0 : 0.7;

    public string StatusText => EntryCount switch
    {
        0 => ResourceService.Get("St_CustomEntryNone"),
        1 => ResourceService.Fmt("St_CustomEntryOne",
            ResourceService.Get(IsEnabled ? "St_CustomEntryEnabled" : "St_CustomEntryDisabled")),
        _ => ResourceService.Fmt("St_CustomEntryMany", EntryCount,
            ResourceService.Get(IsEnabled ? "St_CustomEntryEnabled" : "St_CustomEntryDisabled"))
    };

    public ObservableCollection<PageAction> Actions { get; }

    // Fires when a MenuItem bound to one of Actions is clicked.
    // The enum identifies the action; subscribers (the page VM)
    // translate it to the right service call.
    public event EventHandler<CustomEntryVmActions>? ActionsRequested;

    public event EventHandler<bool>? IsEnabledChanged;

    private bool _isEnabled;
    public bool IsEnabled
    {
        get => _isEnabled;
        set
        {
            if (SetProperty(ref _isEnabled, value))
            {
                OnPropertyChanged(nameof(StatusText));
                OnPropertyChanged(nameof(EnabledOpacity));
                IsEnabledChanged?.Invoke(this, value);
            }
        }
    }

    public CustomEntryVm()
    {
        Actions = new ObservableCollection<PageAction>
        {
            new(ResourceService.Get("MenuEditEntry"),
                () => ActionsRequested?.Invoke(this, CustomEntryVmActions.Edit)),
            new(ResourceService.Get("MenuDeleteEntry"),
                () => ActionsRequested?.Invoke(this, CustomEntryVmActions.Delete)),
        };

        // 'Test in lab' is ini-only; scripts can't be dry-run.
        // The page VM adds it after construction by checking IsScript —
        // simpler than juggling the collection here.
    }
}
