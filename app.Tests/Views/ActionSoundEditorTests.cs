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
public class ActionSoundEditorTests(WpfHost host)
{
    [Theory] [InlineData("LOCAL")] [InlineData("EXTERN")] [InlineData("TTS")]
    public void Mode_changes_bindings_trial_and_save_reload_preserve_the_target_inputs(string type) => host.Invoke(() =>
    {
        var original = ActionSoundTests.Body(); original.Variables.Add(new() { Name = "source", DefaultValue = type == "TTS" ? "Read this" : "sample.mp3" });
        var editor = new ActionProgramWindow(original) { ShowActivated = false, Left = -10000, Top = -10000, FlowDirection = System.Windows.FlowDirection.RightToLeft };
        Exception? failure = null; int calls = 0;
        var flowHost = new ActionFlowHost { OpenUrl = _ => { }, PlaySound = (request, _) => { calls++; Assert.Equal(type, request.Type); Assert.Equal(type == "LOCAL" ? "succeed" : type == "TTS" ? "Read this" : "sample.mp3", request.Source); Assert.Equal(type == "TTS" ? 1 : .5, request.Gain); return Task.CompletedTask; } };
        editor.Dispatcher.BeginInvoke(() =>
        {
            try
            {
                ((TreeViewItem)((System.Windows.Controls.TreeView)editor.FindName("StepTree")).Items[0]).IsSelected = true;
                StackPanel Fields() => (StackPanel)editor.FindName("ParameterPanel"); ComboBox Pick(string key) => Fields().Children.OfType<ComboBox>().Single(c => Equals(c.Tag, key));
                Pick("select:type").SelectedValue = type;
                if (type == "LOCAL") Pick("select:localSound").SelectedValue = "succeed";
                else Pick(type == "EXTERN" ? "uri" : "text").SelectedValue = "source";
                if (type != "TTS") Fields().Children.OfType<TextBox>().Single(t => Equals(t.Tag, "volumeGain")).Text = "$= 1d / 2";
                else Assert.DoesNotContain(Fields().Children.OfType<TextBox>(), t => Equals(t.Tag, "volumeGain") || Equals(t.Tag, "localSound") || Equals(t.Tag, "uri"));
                if (type == "EXTERN") Assert.Equal(System.Windows.FlowDirection.LeftToRight, Fields().Children.OfType<TextBox>().Single(t => Equals(t.Tag, "uri")).FlowDirection);
                var trial = new ActionRuntime().Run(new() { Name = "sound draft", Content = editor.Program }, flowHost);
                Assert.True(trial.Completed, trial.Failure?.Error); Assert.Equal("LOCAL", original.Steps[0].Inputs["type"].Value); Assert.Equal("1.0", original.Steps[0].Inputs["volumeGain"].Value);
                typeof(ActionProgramWindow).GetMethod("SaveProgram", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(editor, [editor, new RoutedEventArgs()]);
            }
            catch (Exception error) { failure = error; editor.Close(); }
        }, DispatcherPriority.ApplicationIdle);
        Assert.True(editor.ShowDialog()); if (failure != null) throw failure;
        string temporary = Path.GetFullPath(Path.GetTempPath()), directory = Path.Combine(temporary, "cw-sound-editor-" + Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(directory); var library = new ActionLibrary(Path.Combine(directory, ActionLibrary.FileName));
            var definition = new ActionDefinition { Name = "sound", Content = editor.Program }; library.Save(new() { Actions = [definition] });
            var saved = new ActionLibrary(Path.Combine(directory, ActionLibrary.FileName)).Document;
            var result = new ActionRuntime().Run(saved.Resolve(definition.Id), flowHost, saved); Assert.True(result.Completed, result.Failure?.Error); Assert.Equal(2, calls);
        }
        finally
        {
            string full = Path.GetFullPath(directory);
            if (!full.StartsWith(temporary, StringComparison.OrdinalIgnoreCase) || !Path.GetFileName(full).StartsWith("cw-sound-editor-", StringComparison.Ordinal)) throw new InvalidOperationException("unexpected test directory");
            if (Directory.Exists(full)) Directory.Delete(full, true);
        }
    });
}
