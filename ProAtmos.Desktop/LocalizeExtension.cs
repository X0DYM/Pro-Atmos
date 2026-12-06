using System.ComponentModel;
using Avalonia.Data;
using Avalonia.Markup.Xaml;
using ProAtmos.Localization;

namespace ProAtmos.Desktop;

public sealed class LocalizeExtension(string key) : MarkupExtension
{
    private static readonly Dictionary<string, LocalizedValue> Values = new(StringComparer.Ordinal);

    static LocalizeExtension() => UiLanguage.Changed += () =>
    {
        foreach (var value in Values.Values.ToArray())
            value.Refresh();
    };

    public override object ProvideValue(IServiceProvider serviceProvider)
    {
        if (!Values.TryGetValue(key, out var value))
            Values[key] = value = new LocalizedValue(key);
        return new Binding(nameof(LocalizedValue.Value)) { Source = value, Mode = BindingMode.OneWay };
    }

    private sealed class LocalizedValue(string key) : INotifyPropertyChanged
    {
        public string Value => UiLanguage.Text(key);

        public event PropertyChangedEventHandler? PropertyChanged;

        public void Refresh() => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Value)));
    }
}
