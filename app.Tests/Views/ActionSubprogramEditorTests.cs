using System.Collections.ObjectModel;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using System.Windows.Input;
using Clockwork.Core;
using Clockwork.Views;
using ComboBox = System.Windows.Controls.ComboBox;
using DataGrid = System.Windows.Controls.DataGrid;
using ListBox = System.Windows.Controls.ListBox;
using TabControl = System.Windows.Controls.TabControl;
using TextBox = System.Windows.Controls.TextBox;

namespace Clockwork.Tests.Views;

[Collection("WPF")]
public class ActionSubprogramEditorTests(WpfHost host)
{
    private static void Invoke(ActionProgramWindow editor, string method) => typeof(ActionProgramWindow)
        .GetMethod(method, BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(editor, [editor, new RoutedEventArgs()]);

    [Fact]
    public void Editor_creates_edits_and_binds_a_local_subprogram_through_the_modal_chain()
    {
        host.Invoke(() =>
        {
            var original = new ActionProgram { Variables = [new() { Name = "value", Type = ActionValueType.Number, DefaultValue = "10" },
                new() { Name = "answer", Type = ActionValueType.Number }] };
            var copiedParameters = new List<string>();
            var editor = new ActionProgramWindow(original, new(CopyParameterText: copiedParameters.Add)) { ShowActivated = false, WindowStartupLocation = WindowStartupLocation.Manual, Left = -10000 };
            Exception? failure = null;
            editor.Dispatcher.BeginInvoke(() =>
            {
                try
                {
                    ((TabControl)editor.FindName("ProgramTabs")).SelectedIndex = 2;
                    Invoke(editor, "AddSubprogram");
                    ((TextBox)editor.FindName("SubprogramName")).Text = "Double";
                    editor.Dispatcher.BeginInvoke(() =>
                    {
                        var child = System.Windows.Application.Current.Windows.OfType<ActionProgramWindow>().Single(w => w.Owner == editor);
                        try
                        {
                            Assert.Equal(Visibility.Collapsed, ((TabItem)child.FindName("SubprogramsTab")).Visibility);
                            Assert.Equal(Visibility.Visible, ((DataGridColumn)child.FindName("SubprogramInputColumn")).Visibility);
                            var variables = (ObservableCollection<ActionVariable>)((DataGrid)child.FindName("VariablesGrid")).ItemsSource;
                            variables.Add(new() { Name = "value", Type = ActionValueType.Number, DefaultValue = "3", IsInput = true });
                            variables.Add(new() { Name = "answer", Type = ActionValueType.Number, IsOutput = true });
                            ((System.Windows.Controls.ListBox)child.FindName("ModulePicker")).SelectedIndex = Array.FindIndex(ActionModules.All, m => m.Key == "sys:repeat");
                            Invoke(child, "AddStep");
                            var fields = ((StackPanel)child.FindName("ParameterPanel")).Children;
                            var input = fields.OfType<TextBox>().Single(t => Equals(t.Tag, "startIndex"));
                            input.Text = "$= {value} * 2";
                            var copy = input.InputBindings.OfType<KeyBinding>().Single(b => b.Key == Key.C && b.Modifiers == (ModifierKeys.Control | ModifierKeys.Shift));
                            Assert.IsType<RoutedCommand>(copy.Command).Execute(null, input);
                            Assert.Equal([input.Text], copiedParameters);
                            fields.OfType<ComboBox>().Last(c => Equals(c.Tag, "count")).SelectedValue = "answer";
                            Invoke(child, "SaveProgram");
                        }
                        catch (Exception ex) { failure = ex; child.Close(); }
                    }, DispatcherPriority.ApplicationIdle);
                    Invoke(editor, "EditSubprogram");
                    Assert.Null(failure);
                    ((TabControl)editor.FindName("ProgramTabs")).SelectedIndex = 0;
                    ((System.Windows.Controls.ListBox)editor.FindName("ModulePicker")).SelectedIndex = Array.FindIndex(ActionModules.All, m => m.Key == "sys:subprogram");
                    Invoke(editor, "AddStep");
                    var fields = ((StackPanel)editor.FindName("ParameterPanel")).Children;
                    fields.OfType<ComboBox>().Single(c => Equals(c.Tag, "subprogram")).SelectedValue = "Local:" + editor.Program.Subprograms.Single().Id;
                    var call = editor.Program.Steps.Single();
                    Assert.False(call.Inputs.ContainsKey("input:value"));
                    fields.OfType<ComboBox>().Single(c => Equals(c.Tag, "input:value")).SelectedValue = "value";
                    fields.OfType<ComboBox>().Single(c => Equals(c.Tag, "output:answer")).SelectedValue = "answer";
                    fields.OfType<ComboBox>().Single(c => Equals(c.Tag, "subprogram")).SelectedValue = "";
                    fields.OfType<ComboBox>().Single(c => Equals(c.Tag, "subprogram")).SelectedValue = "Local:" + editor.Program.Subprograms.Single().Id;
                    Assert.False(call.Inputs.ContainsKey("input:value")); Assert.False(call.Outputs.ContainsKey("output:answer"));
                    var source = fields.OfType<ComboBox>().Single(c => Equals(c.Tag, "input:value"));
                    source.SelectedValue = "value"; source.SelectedValue = "\0";
                    Assert.False(call.Inputs.ContainsKey("input:value"));
                    source.SelectedValue = "value";
                    fields.OfType<ComboBox>().Single(c => Equals(c.Tag, "output:answer")).SelectedValue = "answer";
                    Invoke(editor, "SaveProgram");
                }
                catch (Exception ex) { failure = ex; editor.Close(); }
            }, DispatcherPriority.ApplicationIdle);
            var saved = editor.ShowDialog(); Assert.Null(failure); Assert.True(saved);
            Assert.Empty(original.Subprograms); Assert.Empty(original.Steps);
            var result = ActionFlowRunner.Run(editor.Program, new() { OpenUrl = _ => { } });
            Assert.True(result.Completed); Assert.Equal(20d, result.Variables["answer"]);
            Assert.Equal("Double", editor.Program.Subprograms.Single().Name);
        });
    }

    [Fact]
    public void Nested_diagnostics_and_cancelled_drafts_preserve_the_original_definition()
    {
        host.Invoke(() =>
        {
            var bad = ActionModules.Create("sys:openUrl"); bad.Inputs["url"].Value = "$= {missing}";
            var sub = new ActionSubprogram { Name = "Broken", Steps = [bad] };
            var program = new ActionProgram { Subprograms = [sub] };
            var editor = new ActionProgramWindow(program);
            try
            {
                var error = Assert.Throws<ActionExpressionException>(() => ActionProgramValidator.Validate(editor.Program));
                Assert.Equal(sub.Id, error.SubprogramId); editor.SelectDiagnostic(error);
                Assert.Equal(2, ((TabControl)editor.FindName("ProgramTabs")).SelectedIndex);
                Assert.Equal(sub.Id, ((ActionSubprogram)((ListBox)editor.FindName("SubprogramList")).SelectedItem).Id);
                var child = new ActionProgramWindow(new() { Steps = sub.Steps },
                    new(SubprogramId: sub.Id, Scope: ActionSubprogramScope.Local, LocalDefinitions: editor.Program.Subprograms));
                try
                {
                    child.SelectDiagnostic(error);
                    Assert.Equal("{missing}", ((StackPanel)child.FindName("ParameterPanel")).Children.OfType<TextBox>().First().SelectedText);
                    child.Program.Steps[0].Inputs["url"].Value = "https://example.com";
                }
                finally { child.Close(); }
                Assert.Equal("$= {missing}", sub.Steps[0].Inputs["url"].Value);
                Assert.Equal("$= {missing}", editor.Program.Subprograms[0].Steps[0].Inputs["url"].Value);
            }
            finally { editor.Close(); }
        });
    }
}
