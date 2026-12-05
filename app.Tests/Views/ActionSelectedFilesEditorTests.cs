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
using TreeView = System.Windows.Controls.TreeView;

namespace Clockwork.Tests.Views;

[Collection("WPF")]
public class ActionSelectedFilesEditorTests(WpfHost host)
{
    [Theory] [InlineData("getSelection")] [InlineData("setSelection")]
    public void Operation_fields_bind_save_reload_and_run_only_the_active_contract(string operation)
    {
        string directory = Path.Combine(Path.GetTempPath(), "cw-file-editor-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(directory);
        try
        {
            host.Invoke(() => {
                var original = ActionSelectedFilesTests.Program(); original.Variables.Add(new() { Name = "handle", Type = ActionValueType.Integer, DefaultValue = "42" });
                var editor = new ActionProgramWindow(original) { Left = -10000, Top = -10000, ShowActivated = false, WindowStartupLocation = WindowStartupLocation.Manual,
                    FlowDirection = System.Windows.FlowDirection.RightToLeft }; Exception? failure = null;
                editor.Dispatcher.BeginInvoke(() => {
                    try
                    {
                        ((TreeViewItem)((TreeView)editor.FindName("StepTree")).Items[0]).IsSelected = true;
                        StackPanel Panel() => (StackPanel)editor.FindName("ParameterPanel");
                        ComboBox Pick(string tag) => Panel().Children.OfType<ComboBox>().Single(c => Equals(c.Tag, tag));
                        TextBox Value(string tag) => Panel().Children.OfType<TextBox>().Single(c => Equals(c.Tag, tag));
                        Pick("select:operation").SelectedValue = "setSelection"; Value("pathList").Text = "one.txt\npinyin:zw";
                        Assert.True(Value("pathList").AcceptsReturn); Assert.Equal(System.Windows.FlowDirection.LeftToRight, Value("pathList").FlowDirection);
                        Assert.DoesNotContain(Panel().Children.OfType<ComboBox>(), c => Equals(c.Tag, "files"));
                        Assert.Equal("files", editor.Program.Steps[0].Outputs["files"]);
                        Pick("winHandle").SelectedValue = "handle";
                        Pick("select:operation").SelectedValue = "getSelection"; Assert.Equal(12, Pick("select:sortType").Items.Count);
                        Value("waitMs").Text = "$= 300L"; Pick("select:sortType").SelectedValue = "FileSizeDesc";
                        if (operation == "setSelection") { Pick("select:operation").SelectedValue = operation; Assert.Equal("one.txt\npinyin:zw", Value("pathList").Text); }
                        editor.Height = editor.MaxHeight = 464; editor.UpdateLayout();
                        var save = (System.Windows.Controls.Button)editor.FindName("SaveProgramButton"); var point = save.TranslatePoint(new System.Windows.Point(), editor);
                        Assert.True(point.Y >= 0 && point.Y + save.ActualHeight <= editor.ActualHeight);
                        typeof(ActionProgramWindow).GetMethod("SaveProgram", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(editor, [editor, new RoutedEventArgs()]);
                    }
                    catch (Exception error) { failure = error; editor.Close(); }
                }, DispatcherPriority.ApplicationIdle);
                Assert.True(editor.ShowDialog()); if (failure != null) throw failure;
                var library = new ActionLibrary(Path.Combine(directory, ActionLibrary.FileName)); var definition = new ActionDefinition { Name = "file selection", Content = editor.Program }; library.Save(new() { Actions = [definition] });
                var saved = new ActionLibrary(Path.Combine(directory, ActionLibrary.FileName)).Document;
                var result = new ActionRuntime().Run(saved.Resolve(definition.Id), new() { OpenUrl = _ => { }, SelectFiles = (request, _) => {
                    Assert.Equal(operation, request.Operation); Assert.Equal(operation == "getSelection" ? 300 : 0, request.WaitMs);
                    Assert.Equal(operation == "getSelection" ? "FileSizeDesc" : "Origin", request.SortType);
                    Assert.Equal(operation == "getSelection" ? 0 : 42, request.WindowHandle); return new(true, [@"C:\one.txt"], 2);
                } }, saved);
                Assert.True(result.Completed, result.Failure?.Error); Assert.Equal(operation == "getSelection" ? 1L : 2L, result.Variables["count"]);
                Assert.Equal("getSelection", original.Steps[0].Inputs["operation"].Value);
                var step = ((ActionProgram)saved.Resolve(definition.Id).Content).Steps[0];
                Assert.DoesNotContain(operation == "getSelection" ? "pathList" : "sortType", step.Inputs.Keys);
            });
        }
        finally { Directory.Delete(directory, true); }
    }
}
