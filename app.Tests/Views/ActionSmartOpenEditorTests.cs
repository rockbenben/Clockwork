using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Clockwork.Core;
using Clockwork.Tests.Core;
using Clockwork.Views;
using TextBox = System.Windows.Controls.TextBox;
using ComboBox = System.Windows.Controls.ComboBox;

namespace Clockwork.Tests.Views;

[Collection("WPF")]
public class ActionSmartOpenEditorTests(WpfHost host)
{
    [Fact]
    public void Dynamic_text_and_named_outputs_survive_modal_edit_save_reload_and_the_same_runtime() => host.Invoke(() => {
        var original = ActionSmartOpenTests.Body(); var editor = new ActionProgramWindow(original) { ShowActivated = false, Left = -10000, Top = -10000, FlowDirection = System.Windows.FlowDirection.RightToLeft }; Exception? failure = null;
        editor.Dispatcher.BeginInvoke(() => {
            try {
                ((TreeViewItem)((System.Windows.Controls.TreeView)editor.FindName("StepTree")).Items[0]).IsSelected = true;
                var panel = (StackPanel)editor.FindName("ParameterPanel"); var text = panel.Children.OfType<TextBox>().Single(box => Equals(box.Tag, "text"));
                Assert.Equal(System.Windows.FlowDirection.LeftToRight, text.FlowDirection); text.Text = "$= \"example.com/docs\"";
                Assert.Equal("example.com", original.Steps[0].Inputs["text"].Value);
                Assert.Equal("target", editor.Program.Steps[0].Outputs["target"]);
                typeof(ActionProgramWindow).GetMethod("SaveProgram", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(editor, [editor, new RoutedEventArgs()]);
            } catch (Exception error) { failure = error; editor.Close(); }
        }, DispatcherPriority.ApplicationIdle);
        Assert.True(editor.ShowDialog()); if (failure != null) throw failure;
        string root = Path.GetFullPath(Path.GetTempPath()), directory = Path.Combine(root, "cw-smart-open-editor-" + Guid.NewGuid().ToString("N"));
        try {
            Directory.CreateDirectory(directory); var library = new ActionLibrary(Path.Combine(directory, ActionLibrary.FileName)); var action = new ActionDefinition { Name = "smart open", Content = editor.Program }; library.Save(new() { Actions = [action] });
            var document = new ActionLibrary(Path.Combine(directory, ActionLibrary.FileName)).Document; var requests = new List<ActionSmartOpenRequest>();
            var result = new ActionRuntime().Run(document.Resolve(action.Id), new() { OpenUrl = _ => { }, SmartOpen = (request, _) => requests.Add(request) }, document);
            Assert.True(result.Completed, result.Failure?.Error); Assert.Equal("https://example.com/docs", Assert.Single(requests).Target.Target); Assert.Equal("url", result.Variables["kind"]); Assert.Equal("https://example.com/docs", result.Variables["target"]);
        } finally {
            string full = Path.GetFullPath(directory); if (!full.StartsWith(root, StringComparison.OrdinalIgnoreCase) || !Path.GetFileName(full).StartsWith("cw-smart-open-editor-", StringComparison.Ordinal)) throw new InvalidOperationException("unexpected test directory");
            if (Directory.Exists(full)) Directory.Delete(full, true);
        }
    });
    [Fact]
    public void A_variable_binding_to_selection_text_can_be_edited_without_changing_the_original() => host.Invoke(() => {
        var body = ActionSmartOpenTests.Body(); body.Variables.Add(new() { Name = "selected", DefaultValue = "example.com" });
        var editor = new ActionProgramWindow(body) { ShowActivated = false, Left = -10000, Top = -10000 }; Exception? failure = null;
        editor.Dispatcher.BeginInvoke(() => {
            try {
                ((TreeViewItem)((System.Windows.Controls.TreeView)editor.FindName("StepTree")).Items[0]).IsSelected = true;
                var panel = (StackPanel)editor.FindName("ParameterPanel"); panel.Children.OfType<ComboBox>().Single(box => Equals(box.Tag, "text")).SelectedValue = "selected";
                Assert.Equal("selected", editor.Program.Steps[0].Inputs["text"].Variable); Assert.Equal("", body.Steps[0].Inputs["text"].Variable);
                Assert.False(panel.Children.OfType<TextBox>().Single(box => Equals(box.Tag, "text")).IsEnabled); editor.Close();
            } catch (Exception error) { failure = error; editor.Close(); }
        }, DispatcherPriority.ApplicationIdle);
        editor.ShowDialog(); if (failure != null) throw failure;
    });
}
