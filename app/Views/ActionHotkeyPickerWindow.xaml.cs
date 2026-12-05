using System.Windows;
using System.Windows.Input;
using Clockwork.Core;
using Clockwork.I18n;
using Clockwork.Native;

namespace Clockwork.Views;

public partial class ActionHotkeyPickerWindow : Window
{
    private sealed record Choice(uint Code, string Token, string Label)
    {
        public override string ToString() => Label;
    }

    internal string Shortcut { get; private set; } = "";

    internal ActionHotkeyPickerWindow(string current)
    {
        InitializeComponent();
        DarkWindow.Apply(this);
        WindowSizing.FitToWorkArea(this, fitWidth: true);
        var keys = KeyChoices().ToArray();
        PrefixKey.ItemsSource = keys.Where(k => ActionHotkeyChord.CanHold(k.Code))
            .Prepend(new(0, "", Strings.Get("Ed_OnYes_None"))).ToArray();
        MainKey.ItemsSource = keys;
        var chord = ActionHotkeyChord.Parse(current);
        PrefixKey.SelectedValue = ActionHotkeyChord.HeldPrefix(current);
        MainKey.SelectedValue = chord?.Key;
        var mods = (ModifierKeys)(chord?.Modifiers ?? 0);
        CtrlBox.IsChecked = mods.HasFlag(ModifierKeys.Control);
        AltBox.IsChecked = mods.HasFlag(ModifierKeys.Alt);
        ShiftBox.IsChecked = mods.HasFlag(ModifierKeys.Shift);
        WinBox.IsChecked = mods.HasFlag(ModifierKeys.Windows);
        KeyCaptureBox.Attach(MainKeyCapture, HotkeyCapture.KeyCaptureMode.SingleKey, null,
            () => (MainKey.SelectedItem as Choice)?.Token ?? "",
            token => MainKey.SelectedValue = (uint)KeyInput.KeysVk(token));
    }

    private static IEnumerable<Choice> KeyChoices()
    {
        // Put common suffixes first and keep main-row digits distinct from the numeric keypad.
        var codes = Enumerable.Range('0', 10).Concat(Enumerable.Range('A', 26)).Concat(Enumerable.Range(1, 254)).Distinct();
        foreach (int code in codes) {
            if (HotkeyCapture.SingleKeyToken(code) is not string token) continue;
            var label = HotkeyCapture.PrettyCombo(token);
            yield return new((uint)code, token, label == token ? token : $"{label} ({token})");
        }
    }

    private void MainKeyChanged(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
    {
        MainKeyCapture.Text = HotkeyCapture.PrettyCombo((MainKey.SelectedItem as Choice)?.Token);
        ErrorText.Text = "";
    }
    private void ShowKeyList(object sender, RoutedEventArgs e)
    {
        MainKey.Visibility = Visibility.Visible;
        MainKey.Focus();
        MainKey.IsDropDownOpen = true;
    }
    private void CloseKeyList(object? sender, EventArgs e)
    {
        if (MainKey.IsKeyboardFocusWithin) ListButton.Focus();
        MainKey.Visibility = Visibility.Collapsed;
    }

    private void Accept(object sender, RoutedEventArgs e)
    {
        var parts = new List<string>();
        if (PrefixKey.SelectedItem is Choice { Code: > 0 } prefix) parts.Add(prefix.Token);
        if (CtrlBox.IsChecked == true) parts.Add("Ctrl");
        if (AltBox.IsChecked == true) parts.Add("Alt");
        if (ShiftBox.IsChecked == true) parts.Add("Shift");
        if (WinBox.IsChecked == true) parts.Add("Win");
        if (MainKey.SelectedItem is not Choice main) { MainKeyCapture.Focus(); return; }
        parts.Add(main.Token);
        var value = string.Join("+", parts);
        if (ActionHotkeyChord.BindingError(value) is { } error) { ErrorText.Text = error; return; }
        Shortcut = value;
        DialogResult = true;
    }
}
