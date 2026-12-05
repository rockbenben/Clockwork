using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using Clockwork.Core;
using Clockwork.I18n;
using Clockwork.Native;
using CheckBox = System.Windows.Controls.CheckBox;
using TextBox = System.Windows.Controls.TextBox;

namespace Clockwork.Views;

public sealed class BasicOperationEditor : StackPanel
{
    private readonly List<Action> _capture = [];

    public void SetOperation(BasicOperation? operation)
    {
        Children.Clear();
        _capture.Clear();
        Visibility = operation == null ? Visibility.Collapsed : Visibility.Visible;
        switch (operation)
        {
            case KeysOperation keys:
                AddField("Flow_KeyInputKeys", KeyBox(keys.Combo, value => keys.Combo = value));
                break;
            case VolumeOperation volume:
                Choice("Flow_Type", volume.Operation, value => volume.Operation = value,
                    ("set", "Flow_Audio_SetDeviceVolume"), ("mute", "Vol_mute"), ("unmute", "Vol_unmute"),
                    ("toggle", "Flow_AudioToggle"), ("micMute", "Flow_BasicMicMute"), ("micUnmute", "Flow_BasicMicUnmute"));
                Field("Flow_AudioVolume", volume.Level.ToString(CultureInfo.CurrentCulture), value =>
                    volume.Level = double.TryParse(value, NumberStyles.Float, CultureInfo.CurrentCulture, out double level) ? level : -1);
                break;
            case WindowOperation window:
                var operationChoice = Choice("Flow_Type", window.Operation, value => window.Operation = value,
                    ("activate", "Flow_WindowForeground"), ("close", "Win_close"), ("minimize", "Win_minimize"),
                    ("maximize", "Win_maximize"), ("topmost", "Win_topmost"), ("sendkey", "Tpl_WindowKeys"), ("kill", "Flow_OpKill"));
                ProcessField(window, () => operationChoice.SelectedValue as string == "sendkey");
                string combo = window.KeyCombo ?? "Enter";
                var keyFields = new StackPanel();
                Children.Add(keyFields);
                var title = new TextBox { Text = window.TitleContains ?? "" };
                AddField("Flow_WindowTitleContains", title, keyFields);
                var mode = Choice("Flow_KeyInputKeys", window.KeyCombo == null ? "sequence" : "combo", null,
                    [("combo", "Flow_KeyInput"), ("sequence", "Flow_SendKeysSequence")], keyFields);
                var capture = KeyBox(combo, value => combo = value);
                var sequence = new TextBox { Text = window.SendKeys, FlowDirection = System.Windows.FlowDirection.LeftToRight };
                System.Windows.Automation.AutomationProperties.SetName(capture, Strings.Get("Flow_KeyInputKeys"));
                System.Windows.Automation.AutomationProperties.SetName(sequence, Strings.Get("Flow_SendKeysSequence"));
                keyFields.Children.Add(capture);
                keyFields.Children.Add(sequence);
                var sequenceHint = new TextBlock { Text = Strings.Get("Flow_SendKeysHint"),
                    TextWrapping = TextWrapping.Wrap, Margin = new(0, 4, 0, 0) };
                sequenceHint.SetResourceReference(StyleProperty, "Hint");
                keyFields.Children.Add(sequenceHint);
                void UpdateKeys()
                {
                    keyFields.Visibility = operationChoice.SelectedValue as string == "sendkey" ? Visibility.Visible : Visibility.Collapsed;
                    bool simple = mode.SelectedValue as string == "combo";
                    capture.Visibility = simple ? Visibility.Visible : Visibility.Collapsed;
                    sequenceHint.Visibility = sequence.Visibility = simple ? Visibility.Collapsed : Visibility.Visible;
                }
                operationChoice.SelectionChanged += (_, _) => UpdateKeys();
                mode.SelectionChanged += (_, _) => UpdateKeys();
                UpdateKeys();
                _capture.Add(() =>
                {
                    if (window.Operation != "sendkey") return;
                    window.TitleContains = string.IsNullOrWhiteSpace(title.Text) ? null : title.Text.Trim();
                    window.KeyCombo = mode.SelectedValue as string == "combo" ? combo : null;
                    window.SendKeys = sequence.Text;
                });
                Integer("Flow_WaitSeconds", window.WaitSeconds, value => window.WaitSeconds = value);
                Field("Flow_BasicWindowReadyDelayMs", window.EffectiveReadyDelayMs.ToString(CultureInfo.CurrentCulture), value =>
                {
                    window.ReadyDelayMs = long.TryParse(value, out long milliseconds) ? milliseconds : -1;
                    window.ReadyDelaySeconds = 0;
                });
                break;
            case SystemOperation system:
                var choice = Choice("Flow_Type", system.Operation, value => system.Operation = value,
                    ActionSystem.Choices("operation"));
                var box = new CheckBox { Content = Strings.Get("Ed_AllowUnattended"), IsChecked = system.AllowUnattended, Margin = new(0, 10, 0, 0) };
                void Update() => box.Visibility = choice.SelectedValue is string op && ActionSystem.RequiresUnattendedPermission(op)
                    ? Visibility.Visible : Visibility.Collapsed;
                choice.SelectionChanged += (_, _) => Update();
                Children.Add(box);
                Update();
                _capture.Add(() => system.AllowUnattended = box.IsChecked == true && box.Visibility == Visibility.Visible);
                break;
        }
    }

    public void Capture()
    {
        foreach (var capture in _capture) capture();
    }

    private void Integer(string key, int initial, Action<int> setter)
        => Field(key, initial.ToString(CultureInfo.CurrentCulture), value => setter(int.TryParse(value, out int number) ? number : -1));

    private void Field(string key, string initial, Action<string> setter)
    {
        var box = new TextBox { Text = initial, FlowDirection = System.Windows.FlowDirection.LeftToRight };
        AddField(key, box);
        _capture.Add(() => setter(box.Text));
    }

    internal static TextBox KeyBox(string initial, Action<string> setter)
    {
        var box = new TextBox { IsReadOnly = true, FlowDirection = System.Windows.FlowDirection.LeftToRight,
            ToolTip = Strings.Get("Flow_WindowKeysRecordHint") };
        string combo = initial;
        KeyCaptureBox.Attach(box, HotkeyCapture.KeyCaptureMode.SendKeys,
            value => !KeyCombo.HasUnknownModifier(value) && KeyInput.ToHotkeyParams(value) is { } hotkey && ActionKeyInput.KeyboardKey((int)hotkey.Vk)
                && !ActionKeyInput.Modifier((int)hotkey.Vk),
            () => combo, value => { combo = value; setter(value); }, allowTyping: true);
        return box;
    }

    private void ProcessField(WindowOperation window, Func<bool> includeHiddenApps)
    {
        string help = Strings.Get("Help_ProcessName");
        var box = new TextBox { Text = window.Process, FlowDirection = System.Windows.FlowDirection.LeftToRight,
            ToolTip = new TextBlock { Text = help, MaxWidth = 360, TextWrapping = TextWrapping.Wrap } };
        System.Windows.Automation.AutomationProperties.SetHelpText(box, help);
        var pick = new System.Windows.Controls.Button { Content = Strings.Get("Picker_Process"), Margin = new(8, 0, 0, 0) };
        pick.Click += (_, _) =>
        {
            if (Window.GetWindow(this) is not { } owner) return;
            try
            {
                if (Pickers.PickProcess(owner, withCurrentWindow: true, includeHiddenApps: includeHiddenApps()) is { } process)
                    box.Text = process;
            }
            catch (Exception ex) { BrandDialog.Warn(owner, Strings.Get("Picker_Process"), ex.Message); }
        };
        var row = new DockPanel();
        DockPanel.SetDock(pick, Dock.Right);
        row.Children.Add(pick);
        row.Children.Add(box);
        AddField("Col_Process", row);
        System.Windows.Automation.AutomationProperties.SetName(box, Strings.Get("Col_Process"));
        Children.Add(new TextBlock { Text = "* — " + Strings.Get("Win_current"), TextWrapping = TextWrapping.Wrap });
        _capture.Add(() => window.Process = box.Text.Trim());
    }

    private ComboBox Choice(string key, string initial, Action<string> setter, params (string Key, string Label)[] options)
        => Choice(key, initial, setter, options, this);

    private ComboBox Choice(string key, string initial, Action<string>? setter, (string Key, string Label)[] options, StackPanel parent)
    {
        var box = new ComboBox { ItemsSource = options.Select(item => new KeyValuePair<string, string>(item.Key, Strings.Get(item.Label))),
            DisplayMemberPath = "Value", SelectedValuePath = "Key" };
        box.SelectedValue = initial;
        AddField(key, box, parent);
        if (setter != null) _capture.Add(() => setter(box.SelectedValue as string ?? ""));
        return box;
    }

    private void AddField(string key, FrameworkElement field, StackPanel? parent = null)
    {
        parent ??= this;
        string label = Strings.Get(key);
        parent.Children.Add(new TextBlock { Text = label, Margin = new(0, 12, 0, 4), TextWrapping = TextWrapping.Wrap });
        System.Windows.Automation.AutomationProperties.SetName(field, label);
        parent.Children.Add(field);
    }
}
