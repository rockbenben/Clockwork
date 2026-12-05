using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Clockwork.Core;
using Clockwork.Views;
using ComboBox = System.Windows.Controls.ComboBox;
using TextBox = System.Windows.Controls.TextBox;
using TabControl = System.Windows.Controls.TabControl;

namespace Clockwork.Tests.Views;

[Collection("WPF")]
public sealed class ActionOutputBindingEditorTests(WpfHost host)
{
    [Fact]
    public void A_runtime_output_error_focuses_its_receiver_instead_of_the_variables_grid()
    {
        host.Invoke(() =>
        {
            var compute = ActionModules.Create(ActionCompute.Key);
            compute.Inputs["expression"].Value = "'bad'";
            compute.Outputs["output"] = "number";
            var program = new ActionProgram { Variables = [new() { Name = "number", Type = ActionValueType.Integer }], Steps = [compute] };
            var editor = Editor(program);
            try
            {
                editor.Show(); editor.UpdateLayout();
                var result = ActionFlowRunner.Run(editor.Program, new() { OpenUrl = _ => Assert.Fail("pure output binding") });
                var error = Assert.IsType<ActionExpressionException>(result.Failure!.ExpressionError);
                editor.CreateStepParameterEditor().Show();
                editor.SelectDiagnostic(error);
                var panel = (StackPanel)editor.FindName("ParameterPanel");
                var target = panel.Children.OfType<ComboBox>().Single(c => Equals(c.Tag, "output"));
                Assert.Equal("number", target.SelectedValue);
                Assert.Same(target, FocusManager.GetFocusedElement(Window.GetWindow(target)));
                Assert.Equal(0, ((TabControl)editor.FindName("ProgramTabs")).SelectedIndex);
            }
            finally { editor.Close(); }
        });
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Input_and_output_ports_with_the_same_key_keep_distinct_navigation(bool output)
    {
        host.Invoke(() =>
        {
            var repeat = ActionModules.Create("sys:repeat");
            repeat.Inputs["count"].Variable = "source";
            repeat.Outputs["count"] = "index";
            var program = new ActionProgram { Variables =
                [new() { Name = "source", Type = ActionValueType.Any, DefaultValue = "bad" },
                 new() { Name = "index", Type = ActionValueType.Integer }], Steps = [repeat] };
            var editor = Editor(program);
            try
            {
                editor.Show(); editor.UpdateLayout();
                // Repeat's Integer output always fits an Integer receiver; inject only that navigation diagnostic.
                var error = output ? new ActionExpressionException(ActionExpressionStage.Conversion, "index", 0, 5, "test")
                    .AtOutput(repeat, "count", "index")
                    : Assert.IsType<ActionExpressionException>(ActionFlowRunner.Run(editor.Program,
                        new() { OpenUrl = _ => Assert.Fail("pure input binding") }).Failure!.ExpressionError);
                editor.CreateStepParameterEditor().Show();
                editor.SelectDiagnostic(error);
                var panel = (StackPanel)editor.FindName("ParameterPanel");
                var choices = panel.Children.OfType<ComboBox>().Where(c => Equals(c.Tag, "count")).ToArray();
                Assert.Equal(2, choices.Length);
                var target = choices.Single(c => Equals(c.SelectedValue, output ? "index" : "source"));
                Assert.Same(target, FocusManager.GetFocusedElement(Window.GetWindow(target)));
                Assert.False(panel.Children.OfType<TextBox>().Single(t => Equals(t.Tag, "count")).IsEnabled);
            }
            finally { editor.Close(); }
        });
    }

    private static ActionProgramWindow Editor(ActionProgram program) => new(program) { ShowActivated = false,
        WindowStartupLocation = WindowStartupLocation.Manual, Left = -10000 };
}
