using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Clockwork.Core;
using Clockwork.Native;
using Clockwork.Tests.Core;
using Clockwork.Tests.Native;
using Clockwork.Views;
using ComboBox = System.Windows.Controls.ComboBox;
using TextBox = System.Windows.Controls.TextBox;

namespace Clockwork.Tests.Views;

[Collection("WPF")]
public class ActionWindowEdgeEditorTests(WpfHost host)
{
    private static void Invoke(Window window, string method) => window.GetType().GetMethod(method, BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(window, [window, new RoutedEventArgs()]);
    [Fact]
    public void Edge_controls_outputs_and_expressions_save_reload_and_run_without_touching_a_native_window()
    {
        string directory = Path.Combine(Path.GetTempPath(), "cw-edge-editor-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(directory);
        try { host.Invoke(() => {
            var program = ActionWindowEdgeTests.Program(); program.Steps.Clear();
            var editor = new ActionProgramWindow(program) { Left = -10000, Top = -10000, ShowActivated = false, WindowStartupLocation = WindowStartupLocation.Manual }; Exception? error = null;
            editor.Dispatcher.BeginInvoke(() => {
                try {
                    ((System.Windows.Controls.ListBox)editor.FindName("ModulePicker")).SelectedIndex = Array.FindIndex(ActionModules.All, m => m.Key == ActionWindowOperations.Key); Invoke(editor, "AddStep");
                    StackPanel Panel() => (StackPanel)editor.FindName("ParameterPanel"); ComboBox Pick(string key) => Panel().Children.OfType<ComboBox>().Last(c => Equals(c.Tag, key));
                    Pick("select:type").SelectedValue = "edgeAutoHide"; Pick("isEdgeAutoHideEnabled").SelectedValue = "enabled";
                    Pick("select:type").SelectedValue = "move"; Assert.Contains("isEdgeAutoHideEnabled", editor.Program.Steps[0].Outputs.Keys);
                    Pick("select:type").SelectedValue = "edgeAutoHide"; Pick("select:edgeAutoHideAction").SelectedValue = "enable"; Pick("select:edgeAutoHideEdge").SelectedValue = "right";
                    Panel().Children.OfType<TextBox>().Last(t => Equals(t.Tag, "edgeAutoHideRevealDip")).Text = "$= 3 * 2";
                    Panel().Children.OfType<TextBox>().Last(t => Equals(t.Tag, "edgeAutoHideDelayMs")).Text = "300";
                    Panel().Children.OfType<TextBox>().Last(t => Equals(t.Tag, "borderColor")).Text = "none";
                    Pick("isEdgeAutoHideEnabled").SelectedValue = "enabled"; Pick("isSuccess").SelectedValue = "ok"; Invoke(editor, "SaveProgram");
                } catch (Exception ex) { error = ex; editor.Close(); }
            }, DispatcherPriority.ApplicationIdle);
            Assert.True(editor.ShowDialog()); if (error != null) throw error;
            var action = new ActionDefinition { Name = "edge control", Content = editor.Program }; new ActionLibrary(Path.Combine(directory, ActionLibrary.FileName)).Save(new() { Actions = [action] });
            var document = new ActionLibrary(Path.Combine(directory, ActionLibrary.FileName)).Document; var control = new ActionWindowEdgeTests.Control(); var api = new WindowSimilarOperationsTests.Native();
            var result = new ActionRuntime().Run(document.Resolve(action.Id), new() { OpenUrl = _ => Assert.Fail("no browser"), CreateWindowOperations = () => new WindowOperationsNative(api, edges: () => control) }, document);
            Assert.True(result.Completed); Assert.True((bool)result.Variables["enabled"]); var options = Assert.Single(control.Calls).Options;
            Assert.Equal("enable", options.Action); Assert.Equal("right", options.Edge); Assert.Equal(6, options.RevealDip); Assert.Equal(300, options.DelayMs); Assert.Equal("none", options.Border.Text);
        }); } finally { Directory.Delete(directory, true); }
    }
}
