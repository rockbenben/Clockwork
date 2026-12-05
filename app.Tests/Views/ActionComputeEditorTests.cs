using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Clockwork.Core;
using Clockwork.Views;
using ComboBox = System.Windows.Controls.ComboBox;
using TextBox = System.Windows.Controls.TextBox;
using TreeView = System.Windows.Controls.TreeView;
using FlowDirection = System.Windows.FlowDirection;

namespace Clockwork.Tests.Views;

[Collection("WPF")]
public sealed class ActionComputeEditorTests(WpfHost host)
{
    private static StackPanel Parameters(Window window) => (StackPanel)window.FindName("ParameterPanel");
    private static TextBox Value(Window window, string key) => Parameters(window).Children.OfType<TextBox>().Single(v => Equals(v.Tag, key));
    private static ComboBox Pick(Window window, string key) => Parameters(window).Children.OfType<ComboBox>().Single(v => Equals(v.Tag, key));
    private static void Invoke(Window window, string method) => window.GetType().GetMethod(method, BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(window, [window, new RoutedEventArgs()]);
    private static ActionProgram Program() => new()
    {
        Variables = [new() { Name = "n", Type = ActionValueType.Integer, DefaultValue = "3" },
            new() { Name = "value", Type = ActionValueType.Any }, new() { Name = "ok", Type = ActionValueType.Boolean }],
        Steps = [ActionModules.Create(ActionCompute.Key)],
    };
    private static void Select(Window window) => ((TreeViewItem)((TreeView)window.FindName("StepTree")).Items[0]).IsSelected = true;

    [Fact]
    public void Edited_formula_modes_and_outputs_survive_save_reload_and_execution()
    {
        var directory = Path.Combine(Path.GetTempPath(), "cw-compute-editor-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            host.Invoke(() =>
            {
                var original = Program();
                var editor = new ActionProgramWindow(original) { FlowDirection = FlowDirection.RightToLeft,
                    ShowActivated = false, WindowStartupLocation = WindowStartupLocation.Manual, Left = -10000 };
                Exception? failure = null;
                editor.Dispatcher.BeginInvoke(() =>
                {
                    try
                    {
                        Select(editor);
                        Assert.True(Value(editor, "expression").AcceptsReturn);
                        Assert.Equal(FlowDirection.LeftToRight, Value(editor, "expression").FlowDirection);
                        Value(editor, "expression").Text = "Math.Pow({n},\n 2)";
                        Value(editor, "evalVar").Text = "true";
                        Value(editor, "stopIfFail").Text = "false";
                        Pick(editor, "output").SelectedValue = "value";
                        Pick(editor, "isSuccess").SelectedValue = "ok";
                        Invoke(editor, "SaveProgram");
                    }
                    catch (Exception error) { failure = error; editor.Close(); }
                }, DispatcherPriority.ApplicationIdle);
                Assert.True(editor.ShowDialog());
                Assert.Null(failure);
                Assert.Equal("1+1", original.Steps[0].Inputs["expression"].Value);
                Assert.Empty(original.Steps[0].Outputs);
                var definition = new ActionDefinition { Name = "compute", Content = editor.Program };
                var path = Path.Combine(directory, ActionLibrary.FileName);
                new ActionLibrary(path).Save(new() { Actions = [definition] });
                var restored = new ActionLibrary(path).Document;
                var result = new ActionRuntime().Run(restored.Resolve(definition.Id), new() { OpenUrl = _ => Assert.Fail("pure compute editor") }, restored);
                Assert.True(result.Completed, result.Failure?.Error);
                Assert.Equal(9d, result.Variables["value"]);
                Assert.Equal(true, result.Variables["ok"]);
            });
        }
        finally
        {
            foreach (var path in Directory.EnumerateFiles(directory)) File.Delete(path);
            Directory.Delete(directory);
        }
    }

    [Fact]
    public void Runtime_diagnostics_select_the_actual_enhanced_formula_in_the_editor()
    {
        host.Invoke(() =>
        {
            var program = Program();
            const string formula = "Math.Pow({n},2) +\n {missing}";
            program.Steps[0].Inputs["expression"].Value = formula;
            program.Steps[0].Inputs["evalVar"].Value = "true";
            var editor = new ActionProgramWindow(program) { ShowActivated = false,
                WindowStartupLocation = WindowStartupLocation.Manual, Left = -10000 };
            try
            {
                editor.Show(); editor.UpdateLayout();
                var result = ActionFlowRunner.Run(editor.Program, new() { OpenUrl = _ => Assert.Fail("pure failed formula") });
                Assert.False(result.Completed);
                editor.SelectDiagnostic(result.Failure!.ExpressionError!);
                Assert.Contains("missing", Value(editor, "expression").SelectedText);
                Assert.Equal(formula, Value(editor, "expression").Text);
            }
            finally { editor.Close(); }
        });
    }

    [Fact]
    public void The_module_picker_creates_a_compute_step_and_cancel_keeps_the_original_empty()
    {
        host.Invoke(() =>
        {
            var original = new ActionProgram();
            var editor = new ActionProgramWindow(original) { ShowActivated = false,
                WindowStartupLocation = WindowStartupLocation.Manual, Left = -10000 };
            try
            {
                editor.Show(); editor.UpdateLayout();
                ((System.Windows.Controls.ListBox)editor.FindName("ModulePicker")).SelectedIndex = Array.FindIndex(ActionModules.All, m => m.Key == ActionCompute.Key);
                Invoke(editor, "AddStep");
                Select(editor);
                Assert.Equal("1+1", Value(editor, "expression").Text);
                Assert.Equal("false", Value(editor, "evalVar").Text);
                Assert.Equal("true", Value(editor, "stopIfFail").Text);
                Assert.Single(editor.Program.Steps);
            }
            finally { editor.Close(); }
            Assert.Empty(original.Steps);
        });
    }

    [Fact]
    public void A_generated_formula_selects_its_source_binding_without_using_derived_offsets()
    {
        host.Invoke(() =>
        {
            var program = Program();
            program.Steps[0].Inputs["expression"].Value = "$= \"{missing}\"";
            program.Steps[0].Inputs["evalVar"].Value = "true";
            var editor = new ActionProgramWindow(program) { ShowActivated = false,
                WindowStartupLocation = WindowStartupLocation.Manual, Left = -10000 };
            try
            {
                editor.Show(); editor.UpdateLayout();
                var result = ActionFlowRunner.Run(editor.Program, new() { OpenUrl = _ => Assert.Fail("pure generated formula") });
                Assert.False(result.Completed);
                Assert.Equal("{missing}", result.Failure!.ExpressionError!.Expression);
                editor.SelectDiagnostic(result.Failure.ExpressionError);
                Assert.Equal(Value(editor, "expression").Text, Value(editor, "expression").SelectedText);
            }
            finally { editor.Close(); }
        });
    }
}
