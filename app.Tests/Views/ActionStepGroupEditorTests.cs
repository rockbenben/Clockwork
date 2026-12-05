using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Threading;
using Clockwork.Core;
using Clockwork.Tests.Core;
using Clockwork.Views;
using ComboBox = System.Windows.Controls.ComboBox;
using Panel = System.Windows.Controls.Panel;
using TextBox = System.Windows.Controls.TextBox;
using TreeView = System.Windows.Controls.TreeView;
using TreeViewItem = System.Windows.Controls.TreeViewItem;

namespace Clockwork.Tests.Views;

[Collection("WPF")]
public class ActionStepGroupEditorTests(WpfHost host)
{
    private static void Invoke(Window window, string method) => typeof(ActionProgramWindow).GetMethod(method, BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(window, [window, new RoutedEventArgs()]);
    [Theory] [InlineData(false, false, false)] [InlineData(true, false, false)] [InlineData(true, true, false)] [InlineData(true, true, true)]
    public void Toolbox_group_child_slot_bindings_and_saved_reload_execute_the_same_scope_boundary(bool parallel, bool waitAny, bool cancel)
    {
        string directory = Path.Combine(Path.GetTempPath(), "cw-stepgroup-editor-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(directory);
        try { host.Invoke(() => {
            var body = ActionStepGroupTests.Body(); body.Variables.Add(new() { Name = "ignore", Type = ActionValueType.Boolean, DefaultValue = "true" });
            var window = new ActionProgramWindow(body) { FlowDirection = System.Windows.FlowDirection.RightToLeft, ShowActivated = false, WindowStartupLocation = WindowStartupLocation.Manual, Left = -10000 }; Exception? failure = null;
            window.Dispatcher.BeginInvoke(() => { try {
                Panel Fields() => (Panel)window.FindName("ParameterPanel"); TreeView Tree() => (TreeView)window.FindName("StepTree");
                ComboBox Pick(string tag) => Fields().Children.OfType<ComboBox>().Single(c => Equals(c.Tag, tag));
                TextBox Value(string tag) => Fields().Children.OfType<TextBox>().Single(c => Equals(c.Tag, tag));
                void Add(string module) { ((System.Windows.Controls.ListBox)window.FindName("ModulePicker")).SelectedIndex = Array.FindIndex(ActionModules.All, m => m.Key == module); Invoke(window, "AddStep"); }
                Add(ActionStepGroup.Key); Pick("skipErr").SelectedValue = "ignore"; Value("skipWhenDebugging").Text = "$= true";
                Value("useMultiThread").Text = parallel ? "$= true" : "false";
                Value("waitAny").Text = waitAny ? "$= true" : "false"; Value("cancelRemainingOnWaitAny").Text = cancel ? "$= true" : "false";
                Assert.Equal(System.Windows.FlowDirection.LeftToRight, Value("skipWhenDebugging").FlowDirection);
                Pick("isSuccess").SelectedValue = "ok"; Pick("errorMessage").SelectedValue = "error";
                ((TreeViewItem)((TreeViewItem)Tree().Items[0]).Items[0]).IsSelected = true;
                Add("sys:stop"); Value("isError").Text = "true"; Value("return").Text = "ui-failure";
                ((TreeViewItem)Tree().Items[0]).IsSelected = true;
                Assert.Equal("ignore", Pick("skipErr").SelectedValue); Assert.Equal("error", Pick("errorMessage").SelectedValue);
                Add("sys:openUrl"); Value("url").Text = "https://example.com/after-group";
                Invoke(window, "SaveProgram");
            } catch (Exception ex) { failure = ex; window.Close(); } }, DispatcherPriority.ApplicationIdle);
            Assert.True(window.ShowDialog()); Assert.Null(failure); Assert.Empty(body.Steps);
            var action = new ActionDefinition { Name = "step group", Content = window.Program }; string path = Path.Combine(directory, ActionLibrary.FileName);
            new ActionLibrary(path).Save(new() { Actions = [action] }); var saved = new ActionLibrary(path).Document; int opened = 0;
            var result = new ActionRuntime().Run(saved.Resolve(action.Id), new() { OpenUrl = _ => opened++ }, saved);
            Assert.True(result.Completed); Assert.False(result.Stopped); Assert.Equal(1, opened); Assert.Equal(false, result.Variables["ok"]); Assert.Equal("ui-failure", result.Variables["error"]);
            Assert.True(result.Events[0].SuppressDebug); Assert.Equal(window.Program.Steps[0].Id, Assert.Single(result.Events[0].GroupPath));
            Assert.Equal(parallel, result.Events[0].Concurrent);
            Assert.DoesNotContain("\"groupPath\"", File.ReadAllText(path)); Assert.DoesNotContain("\"suppressDebug\"", File.ReadAllText(path));
        }); } finally { Directory.Delete(directory, true); }
    }
    [Fact]
    public void Nested_group_expression_errors_select_the_actual_child_field()
    {
        host.Invoke(() => {
            var bad = ActionStepGroupTests.Open("unused"); bad.Inputs["url"].Value = "$= {missing}";
            var body = ActionStepGroupTests.Body(ActionStepGroupTests.Group(true, ActionStepGroupTests.Group(false, bad)));
            var window = new ActionProgramWindow(body) { ShowActivated = false, WindowStartupLocation = WindowStartupLocation.Manual, Left = -10000 };
            try {
                window.Show(); window.UpdateLayout();
                var error = Assert.Throws<ActionExpressionException>(() => ActionProgramValidator.Validate(window.Program)); window.SelectDiagnostic(error);
                var field = ((Panel)window.FindName("ParameterPanel")).Children.OfType<TextBox>().Single(c => Equals(c.Tag, "url"));
                Assert.Equal(bad.Id, error.StepId); Assert.Equal("url", error.Field); Assert.Equal("{missing}", field.SelectedText);
            } finally { window.Close(); }
        });
    }
}
