using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Clockwork.Core;
using Clockwork.Views;
using ComboBox = System.Windows.Controls.ComboBox;
using TextBox = System.Windows.Controls.TextBox;

namespace Clockwork.Tests.Views;

[Collection("WPF")]
public class ActionCallEditorTests(WpfHost host)
{
    private static void Save(ActionProgramWindow editor) => typeof(ActionProgramWindow)
        .GetMethod("SaveProgram", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(editor, [editor, new RoutedEventArgs()]);

    [Fact]
    public void Editor_selects_an_action_and_binds_its_parameter_and_return_value()
    {
        host.Invoke(() =>
        {
            var stop = ActionModules.Create("sys:stop"); stop.Inputs["return"].Value = "$= {quicker_in_param}.ToUpperInvariant()";
            var child = new ActionDefinition { Name = "Selected target", Content = new ActionProgram { Steps = [stop] } };
            var call = ActionModules.Create("sys:runAction");
            var program = new ActionProgram { Variables = [new() { Name = "answer" }, new() { Name = "capture", Type = ActionValueType.Boolean, DefaultValue = "true" }], Steps = [call] };
            var editor = new ActionProgramWindow(program, new(new() { Actions = [child] }))
                { ShowActivated = false, WindowStartupLocation = WindowStartupLocation.Manual, Left = -10000 };
            Exception? failure = null;
            editor.Dispatcher.BeginInvoke(() =>
            {
                try
                {
                    var fields = ((StackPanel)editor.FindName("ParameterPanel")).Children;
                    fields.OfType<ComboBox>().Single(c => Equals(c.Tag, "select:actionId")).SelectedValue = child.Id;
                    Assert.Equal(child.Id, fields.OfType<TextBox>().Single(t => Equals(t.Tag, "actionId")).Text);
                    fields.OfType<ComboBox>().Single(c => Equals(c.Tag, "inputParam")).SelectedValue = ActionModules.InputParameterName;
                    fields.OfType<ComboBox>().Single(c => Equals(c.Tag, "debug")).SelectedValue = "capture";
                    fields.OfType<ComboBox>().Single(c => Equals(c.Tag, "output")).SelectedValue = "answer";
                    Save(editor);
                }
                catch (Exception ex) { failure = ex; editor.Close(); }
            }, DispatcherPriority.ApplicationIdle);
            var saved = editor.ShowDialog(); Assert.Null(failure); Assert.True(saved);
            Assert.Empty(call.Inputs["actionId"].Value);
            var action = new ActionDefinition { Name = "caller", Content = editor.Program };
            ActionTraceReport? report = null;
            var result = new ActionRuntime().Run(action, new() { OpenUrl = _ => { }, ReportTrace = value => report = value }, new() { Actions = [child] }, "query");
            Assert.True(result.Completed); Assert.Equal("QUERY", result.Variables["answer"]);
            Assert.NotNull(report); Assert.Equal(child.Id, report.ActionId);
        });
    }

    [Fact]
    public void Menu_operation_editor_saves_dynamic_custom_only_binding_and_hides_start_outputs()
    {
        host.Invoke(() =>
        {
            var target = new ActionDefinition { Name = "menu", MenuDefinition = "Custom|raw", Content = new UrlOperation { Url = "https://example.com" } };
            var call = ActionModules.Create("sys:runAction");
            var program = new ActionProgram { Variables = [new() { Name = "custom", Type = ActionValueType.Boolean, DefaultValue = "true" }], Steps = [call] };
            var document = new ActionLibraryDocument { Actions = [target] };
            var editor = new ActionProgramWindow(program, new(document)) { ShowActivated = false, WindowStartupLocation = WindowStartupLocation.Manual, Left = -10000 };
            Exception? failure = null;
            editor.Dispatcher.BeginInvoke(() =>
            {
                try
                {
                    var fields = ((StackPanel)editor.FindName("ParameterPanel")).Children;
                    fields.OfType<ComboBox>().Single(c => Equals(c.Tag, "select:type")).SelectedValue = "ShowActionContextMenu";
                    fields.OfType<ComboBox>().Single(c => Equals(c.Tag, "select:actionId")).SelectedValue = target.Id;
                    fields.OfType<ComboBox>().Single(c => Equals(c.Tag, "onlyCustomMenu")).SelectedValue = "custom";
                    Assert.DoesNotContain(fields.OfType<ComboBox>(), c => c.Tag is string key && key is "debug" or "wait" or "actionTitle" or "output" or "count");
                    Save(editor);
                }
                catch (Exception ex) { failure = ex; editor.Close(); }
            }, DispatcherPriority.ApplicationIdle);
            Assert.True(editor.ShowDialog()); Assert.Null(failure);
            Assert.Equal("custom", editor.Program.Steps[0].Inputs["onlyCustomMenu"].Variable);
            int opens = 0;
            var result = new ActionRuntime().Run(new() { Name = "caller", Content = editor.Program }, new() { OpenUrl = _ => { }, ShowActionMenu = (request, _) => { Assert.True(request.OnlyCustom); opens++; return true; } }, document);
            Assert.True(result.Completed); Assert.Equal(1, opens);
        });
    }

    [Fact]
    public void Operation_selector_exposes_applicable_fields_and_preserves_inactive_draft_values()
    {
        host.Invoke(() =>
        {
            var call = ActionModules.Create("sys:runAction");
            call.Inputs["inputParam"].Value = "$= )";
            var program = new ActionProgram { Variables = [new() { Name = "count", Type = ActionValueType.Number }], Steps = [call] };
            var action = new ActionDefinition { Name = "count self", Content = program };
            var editor = new ActionProgramWindow(program, new(new() { Actions = [action] }, action.Id))
                { ShowActivated = false, WindowStartupLocation = WindowStartupLocation.Manual, Left = -10000 };
            Exception? failure = null;
            editor.Dispatcher.BeginInvoke(() =>
            {
                try
                {
                    var fields = ((StackPanel)editor.FindName("ParameterPanel")).Children;
                    fields.OfType<ComboBox>().Single(c => Equals(c.Tag, "select:type")).SelectedValue = "GetRunningActionCount";
                    Assert.DoesNotContain(fields.OfType<TextBox>(), t => Equals(t.Tag, "wait") || Equals(t.Tag, "inputParam"));
                    fields.OfType<ComboBox>().Single(c => Equals(c.Tag, "select:actionId")).SelectedValue = action.Id;
                    fields.OfType<ComboBox>().Single(c => Equals(c.Tag, "count")).SelectedValue = "count";
                    Save(editor);
                }
                catch (Exception ex) { failure = ex; editor.Close(); }
            }, DispatcherPriority.ApplicationIdle);
            var saved = editor.ShowDialog(); Assert.Null(failure); Assert.True(saved);
            Assert.False(editor.Program.Steps[0].Inputs.ContainsKey("inputParam"));
            action.Content = editor.Program;
            var result = new ActionRuntime().Run(action, new() { OpenUrl = _ => { } });
            Assert.True(result.Completed); Assert.Equal(1d, result.Variables["count"]);
        });
    }
}
