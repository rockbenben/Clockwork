using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using Clockwork.Core;
using Clockwork.Tests.Core;
using Clockwork.Views;
using ComboBox = System.Windows.Controls.ComboBox;
using TextBox = System.Windows.Controls.TextBox;
using Button = System.Windows.Controls.Button;
using Panel = System.Windows.Controls.Panel;
using ToolTip = System.Windows.Controls.ToolTip;

namespace Clockwork.Tests.Views;

[Collection("WPF")]
public class ActionKeyInputEditorTests(WpfHost host)
{
    private sealed class Session(List<string> calls) : IActionKeyInputSession
    {
        public void Stroke(ActionKeyboardChord chord, long holdMs, Func<int, bool> wait) => calls.Add(chord.Serialize() + ":" + holdMs);
        public void Dispose() => calls.Add("dispose");
    }
    [Theory] [InlineData(false)] [InlineData(true)]
    public void Real_editor_selects_multiple_fixed_keys_cancels_recording_and_saves_through_reload(bool rtl)
    {
        string folder = Path.Combine(Path.GetTempPath(), "cw-keyinput-editor-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(folder);
        try { host.Invoke(() => {
            var window = new ActionProgramWindow(new() { Steps = [ActionKeyInputTests.Step()] }) { FlowDirection = rtl ? System.Windows.FlowDirection.RightToLeft : System.Windows.FlowDirection.LeftToRight, ShowActivated = false, WindowStartupLocation = WindowStartupLocation.Manual, Left = -10000 }; Exception? error = null;
            window.Dispatcher.BeginInvoke(() => { try {
                var panel = (Panel)window.FindName("ParameterPanel"); Assert.DoesNotContain(panel.Children.OfType<ComboBox>(), c => Equals(c.Tag, "keys")); var keys = panel.Children.OfType<ActionKeyChordEditor>().Single();
                Assert.DoesNotContain(keys.Keys.Items.Cast<ActionKeyChordEditor.Choice>(), choice => choice.Code == 7);
                var pick = ((Panel)keys.Children[1]).Children.OfType<Button>().Single(b => Equals(b.Tag, "pick")); pick.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                keys.Modifiers.SelectedItems.Clear(); keys.Keys.SelectedItems.Clear();
                keys.Modifiers.SelectedItems.Add(keys.Modifiers.Items.Cast<ActionKeyChordEditor.Choice>().Single(c => c.Code == 165));
                foreach (ushort code in new ushort[] { 0x87, 0x24 }) keys.Keys.SelectedItems.Add(keys.Keys.Items.Cast<ActionKeyChordEditor.Choice>().Single(c => c.Code == code));
                var summary = Assert.IsType<TextBox>(keys.Children[0]); keys.BeginCapture();
                var escape = new System.Windows.Input.KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(window)!, 0, Key.Escape) { RoutedEvent = Keyboard.PreviewKeyDownEvent };
                summary.RaiseEvent(escape); Assert.True(escape.Handled); Assert.True(window.IsVisible);
                Assert.Equal(System.Windows.FlowDirection.LeftToRight, summary.FlowDirection); Assert.DoesNotContain("CtrlKeys", summary.Text); Assert.DoesNotContain("Choice", summary.Text);
                foreach (var box in panel.Children.OfType<TextBox>()) { Assert.Equal(System.Windows.FlowDirection.LeftToRight, box.FlowDirection); box.Text = Equals(box.Tag, "repeat") ? "2" : Equals(box.Tag, "holdMs") ? "20" : "3"; }
                typeof(ActionProgramWindow).GetMethod("SaveProgram", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(window, [window, new RoutedEventArgs()]);
            } catch (Exception ex) { error = ex; window.Close(); } }, DispatcherPriority.ApplicationIdle);
            Assert.True(window.ShowDialog()); Assert.Null(error);
            var library = new ActionLibrary(Path.Combine(folder, ActionLibrary.FileName)); var action = new ActionDefinition { Name = "recorded keys", Content = window.Program }; library.Save(new() { Actions = [action] });
            var saved = new ActionLibrary(Path.Combine(folder, ActionLibrary.FileName)).Document; var calls = new List<string>();
            Assert.True(new ActionRuntime().Run(saved.Resolve(action.Id), new() { OpenUrl = _ => { }, CreateKeyInput = _ => new Session(calls), Wait = _ => true }, saved).Completed);
            Assert.Equal(2, calls.Count(c => c == "{\"CtrlKeys\":[165],\"Keys\":[135,36]}:20")); Assert.Equal("dispose", calls.Last());
        }); } finally { Directory.Delete(folder, true); }
    }
    [Fact]
    public void Editor_shows_explanations_for_capture_and_step_picker_terms() => host.Invoke(() =>
    {
        var window = new ActionProgramWindow(new() { Steps = [ActionKeyInputTests.Step()] })
        { ShowActivated = false, WindowStartupLocation = WindowStartupLocation.Manual, Left = -10000, Top = -10000 };
        ToolTip? tip = null;
        try
        {
            window.Show();
            var panel = (Panel)window.FindName("ParameterPanel");
            var chord = panel.Children.OfType<ActionKeyChordEditor>().Single();
            var capture = ((Panel)chord.Children[1]).Children.OfType<Button>().Single(b => Equals(b.Tag, "record"));
            Assert.Equal(I18n.Strings.Get("Btn_Capture"), capture.Content);
            Assert.Equal(I18n.Strings.Get("Help_CaptureKeys"), Assert.IsType<TextBlock>(capture.ToolTip).Text);

            ((TextBox)window.FindName("ModuleSearch")).Text = I18n.Strings.Get("Flow_DictOperations");
            var picker = (System.Windows.Controls.ListBox)window.FindName("ModulePicker");
            window.UpdateLayout();
            var item = Assert.IsType<ListBoxItem>(picker.ItemContainerGenerator.ContainerFromIndex(0));
            string help = I18n.Strings.Get("Help_Dictionary");
            Assert.Equal(help, System.Windows.Automation.AutomationProperties.GetHelpText(item));
            Assert.True(ToolTipService.GetIsEnabled(item));

            tip = Assert.IsType<ToolTip>(item.ToolTip);
            tip.PlacementTarget = item;
            tip.IsOpen = true;
            tip.UpdateLayout();
            Assert.Equal(help, Assert.IsType<TextBlock>(tip.Content).Text);
        }
        finally
        {
            if (tip != null) tip.IsOpen = false;
            window.Close();
        }
    });

    [Theory] [InlineData(Key.H, 72)] [InlineData(Key.F24, 135)] [InlineData(Key.Oem3, 192)]
    public void Capture_keeps_physical_side_specific_modifiers_and_virtual_key_codes(Key key, int expected)
    {
        var chord = ActionKeyChordEditor.Capture(key, [0xa3, 0xa4, 0x5c]); Assert.NotNull(chord); Assert.Equal(new ushort[] { 0xa3, 0xa4, 0x5c }, chord.CtrlKeys); Assert.Equal(new[] { (ushort)expected }, chord.Keys);
        Assert.Null(ActionKeyChordEditor.Capture(Key.LeftCtrl, [])); Assert.Null(ActionKeyChordEditor.Capture(Key.None, []));
    }
    [Fact]
    public void Canceling_recording_keeps_the_original_serialized_chord() => host.Invoke(() => {
        string value = ActionKeyInputTests.Chord.Serialize(); var editor = new ActionKeyChordEditor(value, _ => Assert.Fail("cancellation must not publish")); editor.BeginCapture(); editor.EndCapture(); Assert.Contains("H", Assert.IsType<TextBox>(editor.Children[0]).Text);
    });
}
