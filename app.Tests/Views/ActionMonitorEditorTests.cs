using System.Data;
using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Clockwork.Core;
using Clockwork.Tests.Core;
using Clockwork.Views;
using Button = System.Windows.Controls.Button;
using ComboBox = System.Windows.Controls.ComboBox;
using TextBox = System.Windows.Controls.TextBox;

namespace Clockwork.Tests.Views;

[Collection("WPF")]
public class ActionMonitorEditorTests(WpfHost host)
{
    [Theory] [InlineData("getMonitor")] [InlineData("set")]
    public void Picker_owned_callback_trial_save_and_reload_share_the_typed_monitor_contract(string operation) => host.Invoke(() =>
    {
        var original = ActionMonitorTests.Body("listMonitors"); Window? pickerOwner = null;
        var editor = new ActionProgramWindow(original, new(PickMonitor: owner => { pickerOwner = owner; return "screen-b"; })) { ShowActivated = false, Left = -10000, Top = -10000, FlowDirection = System.Windows.FlowDirection.RightToLeft };
        Exception? failure = null;
        editor.Dispatcher.BeginInvoke(() => {
            try {
                ((TreeViewItem)((System.Windows.Controls.TreeView)editor.FindName("StepTree")).Items[0]).IsSelected = true;
                StackPanel Fields() => (StackPanel)editor.FindName("ParameterPanel"); ComboBox Pick(string key) => Fields().Children.OfType<ComboBox>().Single(c => Equals(c.Tag, key));
                Pick("select:operation").SelectedValue = operation; Pick("select:target").SelectedValue = "specified";
                Fields().Children.OfType<Button>().Single(b => Equals(b.Tag, "pick:monitor")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert.Same(editor, pickerOwner); Assert.Equal("screen-b", editor.Program.Steps[0].Inputs["screenId"].Value);
                Assert.Equal(System.Windows.FlowDirection.LeftToRight, Fields().Children.OfType<TextBox>().Single(t => Equals(t.Tag, "screenId")).FlowDirection);
                if (operation == "set") Fields().Children.OfType<TextBox>().Single(t => Equals(t.Tag, "targetBrightness")).Text = "$= 50 + 3";
                var trial = ActionFlowRunner.Run(editor.Program, ActionMonitorTests.Host(new())); Assert.True(trial.Completed, trial.Failure?.Error); Assert.Equal("screen-b", trial.Variables["id"]);
                Assert.IsType<DataTable>(trial.Variables["results"]); Assert.Equal("listMonitors", original.Steps[0].Inputs["operation"].Value);
                typeof(ActionProgramWindow).GetMethod("SaveProgram", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(editor, [editor, new RoutedEventArgs()]);
            } catch (Exception error) { failure = error; editor.Close(); }
        }, DispatcherPriority.ApplicationIdle);
        Assert.True(editor.ShowDialog()); if (failure != null) throw failure;
        string temporary = Path.GetFullPath(Path.GetTempPath()), directory = Path.Combine(temporary, "cw-monitor-editor-" + Guid.NewGuid().ToString("N"));
        try {
            Directory.CreateDirectory(directory); var library = new ActionLibrary(Path.Combine(directory, ActionLibrary.FileName)); var action = new ActionDefinition { Name = "monitor", Content = editor.Program }; library.Save(new() { Actions = [action] });
            var document = new ActionLibrary(Path.Combine(directory, ActionLibrary.FileName)).Document; var result = new ActionRuntime().Run(document.Resolve(action.Id), ActionMonitorTests.Host(new()), document);
            Assert.True(result.Completed, result.Failure?.Error); Assert.Equal("screen-b", result.Variables["id"]); if (operation == "set") Assert.Equal(55d, result.Variables["value"]);
        } finally {
            string full = Path.GetFullPath(directory); if (!full.StartsWith(temporary, StringComparison.OrdinalIgnoreCase) || !Path.GetFileName(full).StartsWith("cw-monitor-editor-", StringComparison.Ordinal)) throw new InvalidOperationException("unexpected test directory");
            if (Directory.Exists(full)) Directory.Delete(full, true);
        }
    });
}
