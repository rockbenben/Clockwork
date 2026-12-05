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
public class ActionAudioEditorTests(WpfHost host)
{
    [Theory] [InlineData("SetDeviceMute")] [InlineData("SetDeviceVolume")] [InlineData("SetDefaultDeviceById")]
    public void Operation_changes_bindings_draft_execution_and_save_reload_use_the_target_contract(string operation) => host.Invoke(() =>
    {
        var original = ActionAudioTests.Body("GetOutputDeviceList");
        original.Variables.Add(new() { Name = "id", DefaultValue = "microphone" });
        original.Variables.Add(new() { Name = "level", Type = ActionValueType.Number, DefaultValue = "$= .25 + .25" });
        var editor = new ActionProgramWindow(original) { ShowActivated = false, Left = -10000, Top = -10000, FlowDirection = System.Windows.FlowDirection.RightToLeft };
        Exception? failure = null; int calls = 0;
        var flowHost = ActionAudioTests.Host((request, _) => { calls++; Assert.Equal(operation, request.Operation); Assert.Equal("microphone", request.Id); if (operation == "SetDeviceVolume") Assert.Equal(.5, request.Volume); else if (operation == "SetDeviceMute") Assert.Equal("toggle", request.Mute); return new(true, []); });
        editor.Dispatcher.BeginInvoke(() =>
        {
            try
            {
                ((TreeViewItem)((System.Windows.Controls.TreeView)editor.FindName("StepTree")).Items[0]).IsSelected = true;
                StackPanel Fields() => (StackPanel)editor.FindName("ParameterPanel");
                ComboBox Pick(string tag) => Fields().Children.OfType<ComboBox>().Single(c => Equals(c.Tag, tag));
                Pick("select:operation").SelectedValue = operation;
                Assert.DoesNotContain(Fields().Children.OfType<TextBox>(), t => Equals(t.Tag, "deviceName") || Equals(t.Tag, "returnAll"));
                Pick("id").SelectedValue = "id";
                Assert.Equal(System.Windows.FlowDirection.LeftToRight, Fields().Children.OfType<TextBox>().Single(t => Equals(t.Tag, "id")).FlowDirection);
                if (operation == "SetDeviceVolume") Pick("volume").SelectedValue = "level"; else if (operation == "SetDeviceMute") Pick("select:mute").SelectedValue = "toggle";
                var draft = new ActionRuntime().Run(new() { Name = "audio draft", Content = editor.Program }, flowHost);
                Assert.True(draft.Completed, draft.Failure?.Error); Assert.Equal("GetOutputDeviceList", original.Steps[0].Inputs["operation"].Value);
                typeof(ActionProgramWindow).GetMethod("SaveProgram", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(editor, [editor, new RoutedEventArgs()]);
            }
            catch (Exception error) { failure = error; editor.Close(); }
        }, DispatcherPriority.ApplicationIdle);
        Assert.True(editor.ShowDialog()); if (failure != null) throw failure;
        string temporary = Path.GetFullPath(Path.GetTempPath()), directory = Path.Combine(temporary, "cw-audio-editor-" + Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(directory);
            var library = new ActionLibrary(Path.Combine(directory, ActionLibrary.FileName)); var action = new ActionDefinition { Name = "audio", Content = editor.Program };
            library.Save(new() { Actions = [action] }); var saved = new ActionLibrary(Path.Combine(directory, ActionLibrary.FileName)).Document;
            var result = new ActionRuntime().Run(saved.Resolve(action.Id), flowHost, saved); Assert.True(result.Completed, result.Failure?.Error); Assert.Equal(2, calls);
        }
        finally
        {
            string full = Path.GetFullPath(directory);
            if (!full.StartsWith(temporary, StringComparison.OrdinalIgnoreCase) || !Path.GetFileName(full).StartsWith("cw-audio-editor-", StringComparison.Ordinal)) throw new InvalidOperationException("unexpected test directory");
            if (Directory.Exists(full)) Directory.Delete(full, true);
        }
    });
}
