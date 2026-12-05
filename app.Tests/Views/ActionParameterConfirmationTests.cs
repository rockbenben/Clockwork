using System.Reflection;
using System.Windows;
using Clockwork.Core;
using Clockwork.Tests.Core;
using Clockwork.Views;
using ComboBox = System.Windows.Controls.ComboBox;
using Panel = System.Windows.Controls.Panel;
using TextBox = System.Windows.Controls.TextBox;

namespace Clockwork.Tests.Views;

[Collection("WPF")]
public class ActionParameterConfirmationTests(WpfHost host)
{
    private static Panel Parameters(ActionProgramWindow window) => (Panel)window.FindName("ParameterPanel");
    private static ComboBox Pick(ActionProgramWindow window, string tag) => Parameters(window).Children.OfType<ComboBox>().Single(c => Equals(c.Tag, tag));
    private static void Confirm(ActionProgramWindow window)
        => typeof(ActionProgramWindow).GetMethod("PrepareSave", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(window, null);
    private void Edit(ActionProgram program, Action<ActionProgramWindow> edit, ActionProgramEditorContext? context = null) => host.Invoke(() =>
    {
        var window = new ActionProgramWindow(program, context) { ShowActivated = false, WindowStartupLocation = WindowStartupLocation.Manual, Left = -10000 };
        try { window.Show(); window.UpdateLayout(); edit(window); }
        finally { window.Close(); }
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Switching_back_restores_bindings_after_a_trial_or_debug_run(bool debug)
    {
        ActionDefinition? preview = null;
        Task<ActionFlowResult> Run(ActionDefinition action, ActionLibraryDocument document)
        {
            preview = action;
            Assert.Same(action, document.Resolve(action.Id));
            return Task.FromResult(ActionFlowRunner.Run((ActionProgram)action.Content, ActionKeyOperationTests.Host(new())));
        }
        Edit(ActionKeyOperationTests.Program(ActionKeyOperationTests.Step()), window =>
        {
            var step = window.Program.Steps[0]; var inputs = step.Inputs; var outputs = step.Outputs;
            Pick(window, "select:type").SelectedValue = "key_down";
            Assert.Same(inputs, step.Inputs); Assert.Same(outputs, step.Outputs); Assert.Equal(2, outputs.Count);
            var button = (System.Windows.Controls.Button)window.FindName(debug ? "DebugStartButton" : "RunProgramButton");
            button.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
            var executed = Assert.IsType<ActionProgram>(Assert.IsType<ActionDefinition>(preview).Content).Steps.Single();
            Assert.NotSame(step, executed); Assert.Equal(step.Id, executed.Id);
            Assert.Empty(executed.Outputs); Assert.False(executed.Inputs.ContainsKey("keepMs"));
            Assert.Same(inputs, step.Inputs); Assert.Same(outputs, step.Outputs);
            Assert.Equal(2, step.Outputs.Count); Assert.True(step.Inputs.ContainsKey("keepMs"));
            Pick(window, "select:type").SelectedValue = "get_key_state";
            Assert.Equal("down", Pick(window, "isDown").SelectedValue);
            Assert.Equal("locked", Pick(window, "isToggled").SelectedValue);
            Pick(window, "select:type").SelectedValue = "key_up";
            Confirm(window);
            Assert.Empty(step.Outputs); Assert.Equal(new[] { "key", "type" }, step.Inputs.Keys.Order().ToArray());
        }, new(TrialRunner: Run, DebugRunner: (action, document, _, _) => Run(action, document)));
    }

    [Theory]
    [InlineData("variable")] [InlineData("expression")] [InlineData("unknown")]
    public void Indeterminate_controls_preserve_configuration_without_evaluating_expressions(string kind)
    {
        var body = ActionKeyOperationTests.Program(ActionKeyOperationTests.Step());
        body.Variables.Add(new() { Name = "mode", DefaultValue = "key_down" });
        Edit(body, window =>
        {
            if (kind == "variable") Pick(window, "type").SelectedValue = "mode";
            else Parameters(window).Children.OfType<TextBox>().Single(c => Equals(c.Tag, "type")).Text = kind == "unknown" ? "future-operation" : "$= int.Parse(\"must not run on save\").ToString()";
            Confirm(window);
            Assert.Equal(2, window.Program.Steps[0].Outputs.Count);
            Assert.Equal(4, window.Program.Steps[0].Inputs.Count);
        });
    }

    [Fact]
    public void Failed_confirmation_restores_dictionary_identity_and_hidden_configuration()
    {
        Edit(ActionKeyOperationTests.Program(ActionKeyOperationTests.Step()), window =>
        {
            var step = window.Program.Steps[0]; var inputs = step.Inputs; var outputs = step.Outputs;
            Pick(window, "select:type").SelectedValue = "key_down";
            window.Program.Variables[0].DefaultValue = "$= invalid +";
            var failure = Assert.Throws<TargetInvocationException>(() => Confirm(window)); Assert.IsType<ActionExpressionException>(failure.InnerException);
            Assert.Same(inputs, step.Inputs); Assert.Same(outputs, step.Outputs);
            Assert.Equal(4, inputs.Count); Assert.Equal(2, outputs.Count);
            window.Program.Variables[0].DefaultValue = "false";
            Pick(window, "select:type").SelectedValue = "get_key_state";
            Assert.Equal("down", Pick(window, "isDown").SelectedValue);
        });
    }

    [Fact]
    public void Ordinary_confirmation_preserves_unedited_configuration()
    {
        var step = ActionKeyOperationTests.Step("key_down"); step.Outputs["isDown"] = "down";
        Edit(ActionKeyOperationTests.Program(step), window =>
        {
            Confirm(window); Assert.Single(window.Program.Steps[0].Outputs); Assert.Equal(4, window.Program.Steps[0].Inputs.Count);
        });
    }

    [Fact]
    public void Editing_a_parent_control_does_not_clean_its_unedited_child()
    {
        var parent = ActionModules.Create(ActionAppointment.StepsModule); parent.Inputs["afterMinutes"].Value = "3";
        var child = ActionKeyOperationTests.Step("key_up"); child.Outputs["isDown"] = "down"; parent.Then.Add(child);
        var body = ActionKeyOperationTests.Program(parent); body.Variables.Add(new() { Name = "date", Type = ActionValueType.DateTime, DefaultValue = "2030-01-01T12:00:00" });
        Edit(body, window =>
        {
            Pick(window, "select:mode").SelectedValue = "at"; Pick(window, "at").SelectedValue = "date";
            Confirm(window);
            Assert.False(window.Program.Steps[0].Inputs.ContainsKey("afterMinutes"));
            var savedChild = window.Program.Steps[0].Then.Single(); Assert.Equal(4, savedChild.Inputs.Count); Assert.Single(savedChild.Outputs);
        });
    }
}
