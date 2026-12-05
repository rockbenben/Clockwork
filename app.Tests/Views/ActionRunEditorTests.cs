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
public class ActionRunEditorTests(WpfHost host)
{
    [Fact]
    public void Dynamic_run_parameters_and_capture_bindings_survive_modal_save_and_library_reload() => host.Invoke(() => {
        var original = ActionRunModuleTests.Body(); original.Steps[0].Outputs["stdoutOnly"] = "stdoutOnly"; original.Steps[0].Outputs["exitCode"] = "exitCode";
        var editor = new ActionProgramWindow(original) { ShowActivated = false, Left = -10000, Top = -10000, FlowDirection = System.Windows.FlowDirection.RightToLeft }; Exception? failure = null;
        var runtimeHost = new ActionFlowHost { OpenUrl = _ => { }, RunProcess = (request, _) => {
            Assert.True(request.Capture); Assert.True(request.AwaitExit); Assert.Equal("1", request.WindowStyle); Assert.Equal("--name \"sample\"", request.Arguments);
            Assert.Equal("user", request.Username); Assert.Equal("sample-secret", request.Password);
            return Task.FromResult(new ActionModuleResult(true, new() { ["isSuccess"] = true, ["pid"] = 7L, ["stdoutOnly"] = "answer", ["exitCode"] = 7L }));
        } };
        editor.Dispatcher.BeginInvoke(() => {
            try {
                ((TreeViewItem)((System.Windows.Controls.TreeView)editor.FindName("StepTree")).Items[0]).IsSelected = true;
                var panel = (StackPanel)editor.FindName("ParameterPanel");
                panel.Children.OfType<ComboBox>().Single(box => Equals(box.Tag, "select:windowStyle")).SelectedValue = "1";
                var arg = panel.Children.OfType<TextBox>().Single(box => Equals(box.Tag, "arg")); Assert.Equal(System.Windows.FlowDirection.LeftToRight, arg.FlowDirection); arg.Text = "$= \"--name \\\"sample\\\"\"";
                panel.Children.OfType<TextBox>().Single(box => Equals(box.Tag, "username")).Text = "user";
                var password = panel.Children.OfType<PasswordBox>().Single(box => Equals(box.Tag, "password")); password.Password = "sample-secret";
                Assert.DoesNotContain(panel.Children.OfType<TextBox>(), box => Equals(box.Tag, "password"));
                var source = panel.Children.OfType<ComboBox>().Single(box => Equals(box.Tag, "password")); source.SelectedValue = "stdoutOnly"; Assert.False(password.IsEnabled); source.SelectedValue = ""; Assert.True(password.IsEnabled);
                Assert.Equal("oem", panel.Children.OfType<ComboBox>().Single(box => Equals(box.Tag, "select:outputEncoding")).SelectedValue);
                var result = ActionFlowRunner.Run(editor.Program, runtimeHost); Assert.True(result.Completed, result.Failure?.Error); Assert.Equal("answer", result.Variables["stdoutOnly"]);
                Assert.Equal("0", original.Steps[0].Inputs["windowStyle"].Value);
                typeof(ActionProgramWindow).GetMethod("SaveProgram", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(editor, [editor, new RoutedEventArgs()]);
            } catch (Exception error) { failure = error; editor.Close(); }
        }, DispatcherPriority.ApplicationIdle);
        Assert.True(editor.ShowDialog()); if (failure != null) throw failure;
        string root = Path.GetFullPath(Path.GetTempPath()), directory = Path.Combine(root, "cw-run-editor-" + Guid.NewGuid().ToString("N"));
        try {
            Directory.CreateDirectory(directory); var library = new ActionLibrary(Path.Combine(directory, ActionLibrary.FileName)); var action = new ActionDefinition { Name = "run", Content = editor.Program }; library.Save(new() { Actions = [action] });
            var document = new ActionLibrary(Path.Combine(directory, ActionLibrary.FileName)).Document; var result = new ActionRuntime().Run(document.Resolve(action.Id), runtimeHost, document);
            Assert.True(result.Completed, result.Failure?.Error); Assert.Equal(7L, result.Variables["exitCode"]);
        } finally {
            string full = Path.GetFullPath(directory); if (!full.StartsWith(root, StringComparison.OrdinalIgnoreCase) || !Path.GetFileName(full).StartsWith("cw-run-editor-", StringComparison.Ordinal)) throw new InvalidOperationException("unexpected test directory");
            if (Directory.Exists(full)) Directory.Delete(full, true);
        }
    });
}
