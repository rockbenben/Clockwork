using System.Collections.ObjectModel;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Clockwork.Core;
using Clockwork.Views;
using TextBox = System.Windows.Controls.TextBox;
using ComboBox = System.Windows.Controls.ComboBox;
using DataGrid = System.Windows.Controls.DataGrid;
using TreeView = System.Windows.Controls.TreeView;
using TabControl = System.Windows.Controls.TabControl;

namespace Clockwork.Tests.Views;

[Collection("WPF")]
public class ActionProgramEditorTests(WpfHost host)
{
    [Theory]
    [InlineData("sys:runAction")]
    [InlineData(ActionAppointment.Module)]
    public void Action_targets_show_ids_only_to_distinguish_same_name_actions(string module)
    {
        host.Invoke(() =>
        {
            var unique = new ActionDefinition { Id = "v3-8e2e76966d", Name = "Shutdown" };
            var first = new ActionDefinition { Id = "12345678-first", Name = "Browser" };
            var second = new ActionDefinition { Id = "12345678-second", Name = "Browser" };
            var third = new ActionDefinition { Id = "87654321-third", Name = "Browser" };
            var step = ActionModules.Create(module);
            step.Inputs["actionId"].Value = unique.Id;
            var caller = new ActionDefinition { Name = "Caller", Content = new ActionProgram { Steps = [step] } };
            var editor = new ActionProgramWindow((ActionProgram)caller.Content,
                new(new() { Actions = [unique, first, second, third, caller] }, caller.Id))
            { ShowActivated = false, WindowStartupLocation = WindowStartupLocation.Manual, Left = -10000 };

            try
            {
                editor.Show();
                var tree = (TreeView)editor.FindName("StepTree");
                ((TreeViewItem)tree.Items[0]).IsSelected = true;
                var panel = (StackPanel)editor.FindName("ParameterPanel");
                var selector = panel.Children.OfType<ComboBox>().Single(combo => Equals(combo.Tag, "select:actionId"));

                Assert.Equal(unique.Name, selector.SelectedItem.ToString());
                Assert.Equal(new[] { "Browser [12345678-first]", "Browser [12345678-second]", "Browser [87654321]" },
                    selector.Items.Cast<object>().Select(item => item.ToString()).Skip(1).Take(3));
                selector.SelectedValue = second.Id;
                Assert.Equal(second.Id, editor.Program.Steps[0].Inputs["actionId"].Value);
            }
            finally { editor.Close(); }
        });
    }

    [Fact]
    public void Expression_diagnostics_select_the_nested_field_or_default_variable()
    {
        host.Invoke(() =>
        {
            var program = ActionModules.SearchSelection();
            var badStep = program.Steps[1].Then[0];
            badStep.Inputs["url"].Value = "$= {unknown} + 1";
            var editor = new ActionProgramWindow(program) { ShowActivated = false,
                WindowStartupLocation = WindowStartupLocation.Manual, Left = -10000 };
            try
            {
                editor.Show(); editor.UpdateLayout();
                var error = Assert.Throws<ActionExpressionException>(() => ActionProgramValidator.Validate(editor.Program));
                editor.SelectDiagnostic(error);
                var field = ((StackPanel)editor.FindName("ParameterPanel")).Children.OfType<TextBox>().Single(t => Equals(t.Tag, "url"));
                Assert.Equal("{unknown}", field.SelectedText);
                Assert.Equal(badStep.Id, error.StepId);
                editor.Program.Variables[0].DefaultValue = "$= {notInitialized}";
                error = Assert.Throws<ActionExpressionException>(() => ActionProgramValidator.Validate(editor.Program));
                editor.SelectDiagnostic(error);
                Assert.Equal("selectedText", ((ActionVariable)((DataGrid)editor.FindName("VariablesGrid")).SelectedItem).Name);
                Assert.Equal(1, ((TabControl)editor.FindName("ProgramTabs")).SelectedIndex);
            }
            finally { editor.Close(); }
        });
    }

    [Fact]
    public void Editor_adds_and_moves_steps_inside_a_loop_body_and_saves_control_flow()
    {
        host.Invoke(() =>
        {
            var loop = ActionModules.Create("sys:repeat");
            loop.Inputs["count"].Value = "2";
            loop.Inputs["repeatDelayMs"].Value = "0";
            loop.Outputs["count"] = "index";
            var editor = new ActionProgramWindow(new()
            {
                Variables = [new() { Name = "index", Type = ActionValueType.Number }], Steps = [loop],
            });
            editor.ShowActivated = false;
            editor.WindowStartupLocation = WindowStartupLocation.Manual;
            editor.Left = -10000;
            Exception? failure = null;
            void Invoke(string method) => typeof(ActionProgramWindow).GetMethod(method,
                BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(editor, [editor, new RoutedEventArgs()]);
            editor.Dispatcher.BeginInvoke(() =>
            {
                try
                {
                    var tree = (TreeView)editor.FindName("StepTree");
                    ((TreeViewItem)((TreeViewItem)tree.Items[0]).Items[0]).IsSelected = true;
                    var picker = (System.Windows.Controls.ListBox)editor.FindName("ModulePicker");
                    picker.SelectedIndex = Array.FindIndex(ActionModules.All, m => m.Key == "sys:continue");
                    Invoke("AddStep");
                    picker.SelectedIndex = Array.FindIndex(ActionModules.All, m => m.Key == "sys:openUrl");
                    Invoke("AddStep");
                    ((StackPanel)editor.FindName("ParameterPanel")).Children.OfType<TextBox>().First().Text
                        = "$$https://example.com/{index}";
                    Invoke("MoveUp");
                    Invoke("SaveProgram");
                }
                catch (Exception ex) { failure = ex; editor.Close(); }
            }, DispatcherPriority.ApplicationIdle);
            Assert.True(editor.ShowDialog());
            Assert.Null(failure);
            Assert.Empty(loop.Then);
            Assert.Equal(new[] { "sys:openUrl", "sys:continue" }, editor.Program.Steps[0].Then.Select(s => s.Module));
            var opened = new List<string>();
            Assert.True(ActionFlowRunner.Run(editor.Program, new() { OpenUrl = opened.Add }).Completed);
            Assert.Equal(new[] { "https://example.com/0", "https://example.com/1" }, opened);
        });
    }

    [Fact]
    public void Editor_binds_independent_outputs_and_edits_nested_branch_parameters()
    {
        host.Invoke(() =>
        {
            var original = ActionModules.SearchSelection();
            var editor = new ActionProgramWindow(original);
            editor.ShowActivated = false;
            editor.WindowStartupLocation = WindowStartupLocation.Manual;
            editor.Left = -10000;
            Exception? failure = null;
            editor.Dispatcher.BeginInvoke(() =>
            {
                try
                {
                    var grid = (DataGrid)editor.FindName("VariablesGrid");
                    Assert.Equal(Clockwork.I18n.Strings.Get("Kind_copySelection"),
                        ((System.Windows.Controls.ListBox)editor.FindName("ModulePicker")).SelectedItem.ToString());
                    ((ObservableCollection<ActionVariable>)grid.ItemsSource).Add(new() { Name = "query" });
                    var tree = (TreeView)editor.FindName("StepTree");
                    ((TreeViewItem)tree.Items[1]).IsSelected = true;
                    ((TreeViewItem)tree.Items[0]).IsSelected = true;
                    var fields = (StackPanel)editor.FindName("ParameterPanel");
                    Assert.Equal(Clockwork.I18n.Strings.Get("Input_Fixed"),
                        fields.Children.OfType<ComboBox>().First().SelectedItem.ToString());
                    fields.Children.OfType<TextBox>().Single(t => Equals(t.Tag, "useActionParam")).Text = "true";
                    var encoded = fields.Children.OfType<ComboBox>().Single(c => Equals(c.SelectedValue, "encodedText"));
                    encoded.SelectedValue = "query";
                    var branch = (TreeViewItem)tree.Items[1];
                    branch.IsSelected = true;
                    var condition = Assert.Single(fields.Children.OfType<ComboBox>());
                    Assert.Equal("selected", condition.SelectedValue);
                    var then = (TreeViewItem)branch.Items[0];
                    ((TreeViewItem)then.Items[0]).IsSelected = true;
                    fields.Children.OfType<TextBox>().First().Text = "$$https://example.com/?q={query}";
                    typeof(ActionProgramWindow).GetMethod("SaveProgram", BindingFlags.Instance | BindingFlags.NonPublic)!
                        .Invoke(editor, [editor, new RoutedEventArgs()]);
                }
                catch (Exception ex) { failure = ex; editor.Close(); }
            }, DispatcherPriority.ApplicationIdle);
            Assert.True(editor.ShowDialog());
            Assert.Null(failure);
            Assert.Equal("encodedText", original.Steps[0].Outputs["outputEncoded"]);
            Assert.Equal("query", editor.Program.Steps[0].Outputs["outputEncoded"]);
            Assert.Equal("false", original.Steps[0].Inputs["useActionParam"].Value);
            Assert.Equal("true", editor.Program.Steps[0].Inputs["useActionParam"].Value);
            var opened = new List<string>();
            var result = ActionFlowRunner.Run(editor.Program, new() { OpenUrl = opened.Add, ReadSelectedText = (_, _) => new(true, "a&b") });
            Assert.True(result.Completed);
            Assert.Equal("https://example.com/?q=a%26b", Assert.Single(opened));
            opened.Clear();
            result = new ActionRuntime().Run(new() { Name = "edited", Content = editor.Program },
                new() { OpenUrl = opened.Add, ReadSelectedText = (_, _) => throw new Exception("parameter must bypass copying") },
                inputParameter: "a&b");
            Assert.True(result.Completed);
            Assert.Equal("https://example.com/?q=a%26b", Assert.Single(opened));
        });
    }
}
