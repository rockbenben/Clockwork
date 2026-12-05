using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Clockwork.Core;
using Clockwork.I18n;
using Clockwork.Native;
using Button = System.Windows.Controls.Button;
using ListBox = System.Windows.Controls.ListBox;
using TextBox = System.Windows.Controls.TextBox;
using WinKeys = System.Windows.Forms.Keys;
using Direction = System.Windows.FlowDirection;
using Selection = System.Windows.Controls.SelectionMode;

namespace Clockwork.Views;

internal sealed class ActionKeyChordEditor : StackPanel
{
    internal sealed record Choice(ushort Code, string Label);
    private readonly TextBox _summary = new() { IsReadOnly = true, FlowDirection = Direction.LeftToRight };
    internal readonly ListBox Modifiers = new() { SelectionMode = Selection.Multiple, MaxHeight = 110, DisplayMemberPath = "Label", FlowDirection = Direction.LeftToRight };
    internal readonly ListBox Keys = new() { SelectionMode = Selection.Multiple, MaxHeight = 140, DisplayMemberPath = "Label", FlowDirection = Direction.LeftToRight };
    private readonly StackPanel _choices = new() { Visibility = Visibility.Collapsed };
    private readonly Action<string> _set;
    private bool _loading, _capturing;
    private ActionKeyboardChord _chord = new([], []);
    private static readonly ushort[] CaptureModifiers = [0xa2, 0xa3, 0xa0, 0xa1, 0xa4, 0xa5, 0x5b, 0x5c];

    internal ActionKeyChordEditor(string value, Action<string> set)
    {
        _set = set; Tag = "keys";
        try { _chord = ActionKeyInput.Parse(value); } catch (Exception) { }
        Choice Item(ushort key) => new(key, Enum.GetName((WinKeys)key) ?? key.ToString(System.Globalization.CultureInfo.InvariantCulture));
        Modifiers.ItemsSource = new ushort[] { 0x11, 0x10, 0x12, 0x5b, 0x5c, 0xa2, 0xa3, 0xa0, 0xa1, 0xa4, 0xa5 }.Select(Item).ToArray();
        Keys.ItemsSource = Enumerable.Range(1, 254).Where(k => ActionKeyInput.KeyboardKey(k) && !ActionKeyInput.Modifier(k)
            && (Enum.GetName((WinKeys)k) != null || _chord.Keys.Contains((ushort)k))).Select(k => Item((ushort)k)).ToArray();
        Children.Add(_summary); InputMethod.SetIsInputMethodEnabled(_summary, false);
        var tools = new StackPanel { Orientation = System.Windows.Controls.Orientation.Horizontal, Margin = new Thickness(0, 4, 0, 0) };
        string captureHelp = Strings.Get("Help_CaptureKeys");
        var record = new Button { Content = Strings.Get("Btn_Capture"), Tag = "record", Margin = new Thickness(0, 0, 6, 0),
            ToolTip = new TextBlock { Text = captureHelp, MaxWidth = 360, TextWrapping = TextWrapping.Wrap } };
        System.Windows.Automation.AutomationProperties.SetHelpText(record, captureHelp);
        var pick = new Button { Content = Strings.Get("Btn_Pick"), Tag = "pick" };
        record.Click += (_, _) => BeginCapture(); pick.Click += (_, _) => { EndCapture(); _choices.Visibility = _choices.Visibility == Visibility.Visible ? Visibility.Collapsed : Visibility.Visible; };
        tools.Children.Add(record); tools.Children.Add(pick); Children.Add(tools);
        _choices.Children.Add(new TextBlock { Text = Strings.Get("Flow_KeyModifiers"), Margin = new Thickness(0, 8, 0, 4) }); _choices.Children.Add(Modifiers);
        _choices.Children.Add(new TextBlock { Text = Strings.Get("Flow_KeyInputKeys"), Margin = new Thickness(0, 8, 0, 4) }); _choices.Children.Add(Keys); Children.Add(_choices);
        LoadSelection(); Modifiers.SelectionChanged += (_, _) => Select(); Keys.SelectionChanged += (_, _) => Select();
        _summary.LostKeyboardFocus += (_, _) => EndCapture(); Unloaded += (_, _) => EndCapture();
        Loaded += (_, _) => { if (Window.GetWindow(this) is { } window) window.Closed += (_, _) => EndCapture(); };
        _summary.PreviewKeyDown += (_, e) => {
            if (!_capturing) return;
            e.Handled = true; var key = HotkeyCapture.ResolveKey(e.Key, e.SystemKey, e.ImeProcessedKey, e.DeadCharProcessedKey);
            if (key == Key.Escape) { EndCapture(); Keyboard.ClearFocus(); return; }
            var captured = Capture(key, CaptureModifiers.Where(k => Keyboard.IsKeyDown(KeyInterop.KeyFromVirtualKey(k))));
            if (captured == null) return;
            _chord = captured; _set(_chord.Serialize()); LoadSelection(); EndCapture(); Keyboard.ClearFocus();
        };
        _summary.PreviewKeyUp += (_, e) => {
            if (!_capturing) return;
            var key = HotkeyCapture.ResolveKey(e.Key, e.SystemKey, e.ImeProcessedKey, e.DeadCharProcessedKey); int code = KeyInterop.VirtualKeyFromKey(key);
            if (!ActionKeyInput.Modifier(code)) return;
            e.Handled = true;
            _chord = new(CaptureModifiers.Where(k => Keyboard.IsKeyDown(KeyInterop.KeyFromVirtualKey(k))).Append((ushort)code).Distinct().ToArray(), []);
            _set(_chord.Serialize()); LoadSelection(); EndCapture(); Keyboard.ClearFocus();
        };
    }
    internal static ActionKeyboardChord? Capture(Key key, IEnumerable<ushort> modifiers)
    {
        int code = KeyInterop.VirtualKeyFromKey(key);
        if (!ActionKeyInput.KeyboardKey(code) || ActionKeyInput.Modifier(code)) return null;
        var chord = new ActionKeyboardChord(modifiers.Distinct().ToArray(), [(ushort)code]); ActionKeyInput.Validate(chord); return chord;
    }
    internal void BeginCapture()
    {
        if (_capturing) return;
        _capturing = true; _summary.Text = Strings.Get("Hotkey_PressPrompt"); _summary.Focus(); App.Instance?.SuspendHotkeys();
    }
    internal void EndCapture()
    {
        if (_capturing) { _capturing = false; App.Instance?.ResumeHotkeys(); }
        _summary.Text = _chord.Keys.Length + _chord.CtrlKeys.Length == 0 ? Strings.Get("Sum_Unset") : string.Join(" + ", _chord.CtrlKeys.Concat(_chord.Keys).Select(k => Enum.GetName((WinKeys)k) ?? k.ToString(System.Globalization.CultureInfo.InvariantCulture)));
    }
    private void LoadSelection()
    {
        _loading = true;
        try {
            Modifiers.SelectedItems.Clear(); Keys.SelectedItems.Clear();
            foreach (ushort key in _chord.CtrlKeys) Modifiers.SelectedItems.Add(Modifiers.Items.Cast<Choice>().Single(c => c.Code == key));
            foreach (ushort key in _chord.Keys) Keys.SelectedItems.Add(Keys.Items.Cast<Choice>().Single(c => c.Code == key));
        } finally { _loading = false; }
        EndCapture();
    }
    private void Select()
    {
        if (_loading) return;
        _chord = new(Modifiers.SelectedItems.Cast<Choice>().Select(c => c.Code).ToArray(), Keys.SelectedItems.Cast<Choice>().Select(c => c.Code).ToArray());
        _set(_chord.Serialize()); EndCapture();
    }
}
