using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Clockwork.Core;
using Clockwork.Tests.Core;
using Clockwork.Views;
using ComboBox = System.Windows.Controls.ComboBox;
using TextBox = System.Windows.Controls.TextBox;

namespace Clockwork.Tests.Views;

[Collection("WPF")]
public class ActionKeyboardEditorTests(WpfHost host)
{
    private static void Invoke(Window window, string method) => window.GetType().GetMethod(method, BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(window, [window, new RoutedEventArgs()]);
    [Fact]
    public void Real_editor_switches_active_fields_binds_outputs_saves_and_runs_a_reloaded_definition()
    {
        string directory = Path.Combine(Path.GetTempPath(), "cw-key-editor-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(directory);
        try
        {
            host.Invoke(() =>
            {
                var editor = new ActionProgramWindow(ActionKeyboardWaitTests.Program()) { Left = -10000, Top = -10000, ShowActivated = false, WindowStartupLocation = WindowStartupLocation.Manual };
                Exception? error = null;
                editor.Dispatcher.BeginInvoke(() =>
                {
                    try
                    {
                        ((System.Windows.Controls.ListBox)editor.FindName("ModulePicker")).SelectedIndex = Array.FindIndex(ActionModules.All, m => m.Key == ActionKeyboardWait.Key); Invoke(editor, "AddStep");
                        StackPanel Panel() => (StackPanel)editor.FindName("ParameterPanel");
                        ComboBox Pick(string key) => Panel().Children.OfType<ComboBox>().Last(c => Equals(c.Tag, key));
                        foreach (var pair in new[] { ("isSuccess", "ok"), ("keyCode", "key"), ("keyValue", "value"), ("holdTimeMs", "hold") }) Pick(pair.Item1).SelectedValue = pair.Item2;
                        Pick("select:operation").SelectedValue = "waitAllKeyUp";
                        Assert.DoesNotContain(Panel().Children.OfType<TextBox>(), b => Equals(b.Tag, "waitingKeys"));
                        Assert.DoesNotContain(Panel().Children.OfType<ComboBox>(), b => Equals(b.Tag, "holdTimeMs"));
                        Assert.Equal(4, editor.Program.Steps[0].Outputs.Count);
                        Pick("select:operation").SelectedValue = "waitKeyDown";
                        foreach (var pair in new[] { ("keyCode", "key"), ("keyValue", "value"), ("holdTimeMs", "hold") }) Pick(pair.Item1).SelectedValue = pair.Item2;
                        Panel().Children.OfType<TextBox>().Single(b => Equals(b.Tag, "help")).Text = "";
                        Panel().Children.OfType<TextBox>().Single(b => Equals(b.Tag, "waitingKeys")).Text = "$= \"A\"";
                        Invoke(editor, "SaveProgram");
                    }
                    catch (Exception ex) { error = ex; editor.Close(); }
                }, DispatcherPriority.ApplicationIdle);
                Assert.True(editor.ShowDialog()); if (error != null) throw error;
                var action = new ActionDefinition { Name = "wait", Content = editor.Program }; var store = new ActionLibrary(Path.Combine(directory, ActionLibrary.FileName));
                store.Save(new() { Actions = [action] }); var document = new ActionLibrary(Path.Combine(directory, ActionLibrary.FileName)).Document;
                var source = new ActionKeyboardWaitTests.Source { OnStart = state => state.Receive(new(65, true, false, Environment.TickCount64)) };
                var result = new ActionRuntime().Run(document.Resolve(action.Id), new() { OpenUrl = _ => Assert.Fail("pure test"), CreateKeyboardSource = _ => source }, document);
                Assert.True(result.Completed); Assert.Equal("A", result.Variables["key"]); Assert.Equal(65L, result.Variables["value"]); Assert.Equal(1, source.Disposals);
            });
        }
        finally { Directory.Delete(directory, true); }
    }
    [Theory]
    [InlineData(false)] [InlineData(true)]
    public void Prompt_is_small_bounded_nonactivating_and_has_the_requested_mouse_style(bool through)
    {
        host.Invoke(() =>
        {
            var options = ActionKeyboardWaitTests.Options() with { Help = string.Join("\n", Enumerable.Repeat("انتظار مفتاح — " + new string('W', 80), 100)), MouseThrough = through, FontFamily = "Segoe UI, Arial" };
            var window = new ActionKeyboardPrompt(options, place: false) { Left = -10000, Top = -10000 };
            try
            {
                window.Show(); window.FitToWorkArea(464, 820); window.UpdateLayout();
                Assert.False(window.ShowActivated); Assert.False(window.ShowInTaskbar); Assert.True(window.Topmost);
                Assert.InRange(window.ActualWidth, 1, 600); Assert.InRange(window.ActualHeight, 1, 440);
                var scroll = Assert.IsType<ScrollViewer>(Assert.IsType<Border>(window.Content).Child);
                Assert.InRange(scroll.ViewportHeight, 1, window.ActualHeight - 39); Assert.True(scroll.ScrollableHeight > 0);
                Assert.Equal(TextWrapping.Wrap, window.PromptText.TextWrapping); Assert.Contains("Segoe UI", window.PromptText.FontFamily.Source);
                int style = Clockwork.Native.Win32.GetWindowLong(new System.Windows.Interop.WindowInteropHelper(window).Handle, -20);
                Assert.NotEqual(0, style & 0x08000000); Assert.Equal(through, (style & 0x20) != 0);
            }
            finally { window.Close(); }
        });
    }
}
