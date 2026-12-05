using System.Windows.Input;
using Clockwork.I18n;
using TextBox = System.Windows.Controls.TextBox;

namespace Clockwork.Views;

internal static class ActionParameterShortcuts
{
    private static readonly RoutedCommand CycleMode = new();
    private static readonly RoutedCommand CopyBinding = new();

    internal static void Attach(TextBox field, bool allowModes, Action<string> copy, Action<Exception> report)
    {
        field.ToolTip = allowModes ? Strings.Get("Flow_BindingShortcuts") : Strings.Get("Btn_Copy") + " · Ctrl+Shift+C";
        if (allowModes)
        {
            field.InputBindings.Add(new KeyBinding(CycleMode, Key.F1, ModifierKeys.None));
            field.CommandBindings.Add(new CommandBinding(CycleMode, (_, e) =>
            {
                e.Handled = true;
                if (!field.IsEnabled || field.IsReadOnly) return;
                int oldPrefix = field.Text.StartsWith("$$", StringComparison.Ordinal) || field.Text.StartsWith("$=", StringComparison.Ordinal) ? 2 : 0;
                string prefix = oldPrefix == 0 ? "$$" : field.Text.StartsWith("$$", StringComparison.Ordinal) ? "$=" : "";
                int delta = prefix.Length - oldPrefix, start = field.SelectionStart, length = field.SelectionLength;
                int nextLength = field.Text.Length + delta;
                field.BeginChange();
                try
                {
                    field.Select(0, oldPrefix);
                    field.SelectedText = prefix;
                    int nextStart = Math.Clamp(start + delta, 0, nextLength);
                    int nextEnd = Math.Clamp(start + length + delta, nextStart, nextLength);
                    field.Select(nextStart, nextEnd - nextStart);
                }
                finally { field.EndChange(); }
            }, (_, e) => { e.CanExecute = field.IsEnabled && !field.IsReadOnly; e.Handled = true; }));
        }
        field.InputBindings.Add(new KeyBinding(CopyBinding, Key.C, ModifierKeys.Control | ModifierKeys.Shift));
        field.CommandBindings.Add(new CommandBinding(CopyBinding, (_, e) =>
        {
            e.Handled = true;
            if (!field.IsEnabled || field.Text.Length == 0) return;
            try { copy(field.Text); }
            catch (Exception error) { report(error); }
        }, (_, e) => { e.CanExecute = field.IsEnabled && field.Text.Length > 0; e.Handled = true; }));
    }
}
