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
public class ActionExplorerPathEditorTests(WpfHost host)
{
    [Theory] [InlineData("getPath")] [InlineData("setPath")]
    public void Mode_switch_binding_save_reload_and_execution_preserve_the_active_contract(string operation)
    {
        string directory = Path.Combine(Path.GetTempPath(), "cw-explorer-editor-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(directory);
        try
        {
            host.Invoke(() => {
                var body = ActionExplorerPathTests.Program(); body.Variables.Add(new() { Name = "target", DefaultValue = @"C:\next" });
                var editor = new ActionProgramWindow(body) { Left = -10000, Top = -10000, ShowActivated = false, WindowStartupLocation = WindowStartupLocation.Manual,
                    FlowDirection = System.Windows.FlowDirection.RightToLeft }; Exception? failure = null;
                editor.Dispatcher.BeginInvoke(() => {
                    try
                    {
                        ((TreeViewItem)((TreeView)editor.FindName("StepTree")).Items[0]).IsSelected = true;
                        StackPanel Panel() => (StackPanel)editor.FindName("ParameterPanel"); ComboBox Pick(string tag) => Panel().Children.OfType<ComboBox>().Single(c => Equals(c.Tag, tag));
                        Pick("select:operation").SelectedValue = "setPath"; Pick("path").SelectedValue = "target";
                        var value = Panel().Children.OfType<TextBox>().Single(t => Equals(t.Tag, "path")); Assert.Equal(System.Windows.FlowDirection.LeftToRight, value.FlowDirection);
                        Assert.DoesNotContain(Panel().Children.OfType<ComboBox>(), c => Equals(c.Tag, "lastPath"));
                        Pick("select:operation").SelectedValue = "getPath"; Assert.Equal("last", Pick("lastPath").SelectedValue);
                        Assert.DoesNotContain(Panel().Children.OfType<TextBox>(), t => Equals(t.Tag, "path"));
                        if (operation == "setPath") Pick("select:operation").SelectedValue = operation;
                        editor.Height = editor.MaxHeight = 464; editor.UpdateLayout(); var save = (System.Windows.Controls.Button)editor.FindName("SaveProgramButton");
                        var point = save.TranslatePoint(new System.Windows.Point(), editor); Assert.True(point.Y >= 0 && point.Y + save.ActualHeight <= editor.ActualHeight);
                        typeof(ActionProgramWindow).GetMethod("SaveProgram", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(editor, [editor, new RoutedEventArgs()]);
                    }
                    catch (Exception error) { failure = error; editor.Close(); }
                }, DispatcherPriority.ApplicationIdle);
                Assert.True(editor.ShowDialog()); if (failure != null) throw failure;
                var library = new ActionLibrary(Path.Combine(directory, ActionLibrary.FileName)); var action = new ActionDefinition { Name = "Explorer paths", Content = editor.Program }; library.Save(new() { Actions = [action] });
                var saved = new ActionLibrary(Path.Combine(directory, ActionLibrary.FileName)).Document;
                var result = new ActionRuntime().Run(saved.Resolve(action.Id), new() { OpenUrl = _ => { }, ExplorerPath = (request, _) => {
                    Assert.Equal(new(operation, operation == "setPath" ? @"C:\next" : ""), request); return new(true, @"C:\current", [@"C:\current"], @"C:\last");
                } }, saved);
                Assert.True(result.Completed, result.Failure?.Error); Assert.Equal(operation == "getPath" ? @"C:\last" : "old last", result.Variables["last"]);
                Assert.Equal("getPath", body.Steps[0].Inputs["operation"].Value);
            });
        }
        finally { Directory.Delete(directory, true); }
    }
}
