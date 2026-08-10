using System.ComponentModel;
using System.Windows.Data;
using System.Windows.Markup;
using FluentCleaner.Services;

namespace FluentCleaner.MarkupExtensions;

// WPF equivalent of WinUI 3's x:Uid auto-mapping: a custom MarkupExtension
// that resolves a .resw key against the current ResourceService table and
// stays live — when SetLanguage swaps the table, every binding bound to a
// LocalizedString source updates automatically.
//
// Usage: <Button Content="{loc:Loc BtnClean.Content}" />
//        <TextBox  Watermark="{loc:Loc SearchBox.PlaceholderText}" />
//
// Key convention matches the existing .resw files: "BaseId.Property".
// Keys without a property suffix fall back to the literal string, same as
// ResourceService.Get().
[MarkupExtensionReturnType(typeof(string))]
public sealed class LocExtension : MarkupExtension
{
    public string Key { get; set; }

    public LocExtension(string key) => Key = key;

    public override object ProvideValue(IServiceProvider serviceProvider)
    {
        // Return a Binding, not the string itself. The Binding subscribes to
        // LocalizedString.PropertyChanged; when ResourceService.LanguageChanged
        // fires, LocalizedString updates Value and the target element refreshes.
        var binding = new Binding(nameof(LocalizedString.Value))
        {
            Source = LocalizedString.For(Key)
        };
        return binding.ProvideValue(serviceProvider);
    }
}

// One instance per .resw key, shared across all bindings. Caching avoids
// re-reading the dictionary for every control on screen and prevents
// duplicate subscriptions to ResourceService.LanguageChanged.
public sealed class LocalizedString : INotifyPropertyChanged
{
    private static readonly Dictionary<string, LocalizedString> _cache = new(StringComparer.OrdinalIgnoreCase);

    public static LocalizedString For(string key)
    {
        lock (_cache)
        {
            if (!_cache.TryGetValue(key, out var existing))
            {
                existing = new LocalizedString(key);
                _cache[key] = existing;
            }
            return existing;
        }
    }

    public string Key { get; }

    private string _value = "";
    public string Value
    {
        get => _value;
        private set
        {
            if (_value == value) return;
            _value = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Value)));
        }
    }

    private LocalizedString(string key)
    {
        Key = key;
        _value = ResourceService.Get(key);
        ResourceService.LanguageChanged += OnLanguageChanged;
    }

    private void OnLanguageChanged() => Value = ResourceService.Get(Key);

    public event PropertyChangedEventHandler? PropertyChanged;
}
