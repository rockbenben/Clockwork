using System.ComponentModel;
using Binding = System.Windows.Data.Binding;
using Color = System.Windows.Media.Color;

namespace Clockwork;

public sealed class ThemeColors : INotifyPropertyChanged
{
    public static ThemeColors Current { get; } = new();

    public Color this[string key] => (Color)System.Windows.Application.Current.FindResource(key);

    public event PropertyChangedEventHandler? PropertyChanged;

    internal void Refresh() => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(Binding.IndexerName));
}
