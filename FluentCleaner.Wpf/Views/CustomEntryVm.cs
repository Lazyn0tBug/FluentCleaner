using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using FluentCleaner.Services;

namespace FluentCleaner.ViewModels;

// Per-row VM for the Custom Cleaners page. Promoted out of CustomPage.xaml.cs
// so it can sit next to SettingsPageViewModel / CliViewModel / etc.
//
// Visibility helpers (ScriptVisibility / IniVisibility / EnabledOpacity /
// StatusText) are computed properties — WPF re-evaluates them when the
// source property (IsScript / IsEnabled) raises PropertyChanged.
public sealed class CustomEntryVm : ObservableObject
{
    public required string  Name        { get; init; }
    public          string  FilePath    { get; set; } = "";
    public          int     EntryCount  { get; init; }
    public          bool    IsScript    { get; init; }
    public          string? Description { get; init; }

    public Visibility ScriptVisibility => IsScript ? Visibility.Visible   : Visibility.Collapsed;
    public Visibility IniVisibility    => IsScript ? Visibility.Collapsed : Visibility.Visible;

    // card visuals: dim disabled INI entries
    public double EnabledOpacity => IsEnabled ? 1.0 : 0.7;

    public string StatusText => EntryCount switch
    {
        0 => ResourceService.Get("St_CustomEntryNone"),
        1 => ResourceService.Fmt("St_CustomEntryOne",
            ResourceService.Get(IsEnabled ? "St_CustomEntryEnabled" : "St_CustomEntryDisabled")),
        _ => ResourceService.Fmt("St_CustomEntryMany", EntryCount,
            ResourceService.Get(IsEnabled ? "St_CustomEntryEnabled" : "St_CustomEntryDisabled"))
    };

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
}
