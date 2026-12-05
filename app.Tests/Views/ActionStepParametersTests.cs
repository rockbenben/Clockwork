using System.Reflection;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Clockwork.Core;
using Clockwork.Views;
using Button = System.Windows.Controls.Button;
using CheckBox = System.Windows.Controls.CheckBox;
using ComboBox = System.Windows.Controls.ComboBox;
using TextBox = System.Windows.Controls.TextBox;
using TreeView = System.Windows.Controls.TreeView;
using KeyEventArgs = System.Windows.Input.KeyEventArgs;

namespace Clockwork.Tests.Views;

[Collection("WPF")]
public class ActionStepParametersTests(WpfHost host)
{
    private static T Field<T>(Window window, string name) => (T)window.FindName(name);
    private static void Invoke(Window window, string method) => window.GetType().GetMethod(method, BindingFlags.Instance | BindingFlags.NonPublic)!
        .Invoke(window, [window, new RoutedEventArgs()]);
    private static ActionProgramWindow Open(ActionProgram program, ActionProgramEditorContext? context = null)
    {
        var editor = new ActionProgramWindow(program, context) { ShowActivated = false,
            WindowStartupLocation = WindowStartupLocation.Manual, Left = -10000, Top = -10000 };
        editor.Show(); editor.UpdateLayout(); return editor;
    }

    [Fact]
    public void Simple_parameters_use_a_compact_window_and_advanced_fields_keep_the_footer_reachable() => host.Invoke(() =>
    {
        var editor = Open(new() { Steps = [ActionModules.Create("sys:openUrl")] });
        editor.AdvancedParameters = false;
        var dialog = editor.CreateStepParameterEditor();
        try
        {
            dialog.ShowActivated = false; dialog.WindowStartupLocation = WindowStartupLocation.Manual;
            dialog.Left = dialog.Top = -10000;
            dialog.Show(); dialog.UpdateLayout();
            Assert.InRange(dialog.ActualHeight, 200, 450);
            dialog.MaxHeight = 392;
            Field<CheckBox>(dialog, "AdvancedToggle").IsChecked = true;
            dialog.UpdateLayout();
            var save = Field<Button>(dialog, "AcceptButton");
            var position = save.TranslatePoint(new System.Windows.Point(), dialog);
            Assert.InRange(position.Y + save.ActualHeight, 1, dialog.ActualHeight);
            Assert.True(Field<ScrollViewer>(editor, "ParameterScroll").ViewportHeight >= 28);
        }
        finally { dialog.Close(); editor.Close(); }
    });

    [Fact]
    public void Enter_opens_owned_parameters_cancel_restores_bindings_and_apply_keeps_only_the_draft() => host.Invoke(() =>
    {
        var step = ActionModules.Create(ActionCompute.Key); step.Inputs["expression"].Value = "'before'";
        var original = new ActionProgram { Variables = [new() { Name = "target" }], Steps = [step] };
        var editor = Open(original); var previous = ActionStepParametersWindow.Rehearse;
        try
        {
            Assert.True(Field<StackPanel>(editor, "ParameterPanel").IsVisible);
            string before = JsonSerializer.Serialize(editor.Program);
            bool seen = false;
            void Change(ActionStepParametersWindow dialog)
            {
                seen = true; Assert.Same(editor, dialog.Owner);
                Field<CheckBox>(dialog, "AdvancedToggle").IsChecked = true;
                var panel = Field<StackPanel>(editor, "ParameterPanel"); Assert.True(panel.IsVisible);
                panel.Children.OfType<TextBox>().Single(f => Equals(f.Tag, "expression")).Text = "'changed'";
                panel.Children.OfType<ComboBox>().Single(f => Equals(f.Tag, "output")).SelectedValue = "target";
            }
            ActionStepParametersWindow.Rehearse = dialog => { Change(dialog); dialog.Close(); };
            var tree = Field<TreeView>(editor, "StepTree");
            var enter = new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(tree), 0, Key.Enter)
                { RoutedEvent = UIElement.PreviewKeyDownEvent };
            tree.RaiseEvent(enter);
            Assert.True(seen); Assert.True(enter.Handled);
            Assert.Equal(before, JsonSerializer.Serialize(editor.Program));
            Assert.True(Field<StackPanel>(editor, "ParameterPanel").IsVisible);
            ActionStepParametersWindow.Rehearse = dialog => { Change(dialog); Field<Button>(dialog, "AcceptButton").RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); };
            Invoke(editor, "EditSelectedStep");
            Assert.Equal("'changed'", editor.Program.Steps[0].Inputs["expression"].Value);
            Assert.Equal("target", editor.Program.Steps[0].Outputs["output"]);
            Assert.Equal("'before'", original.Steps[0].Inputs["expression"].Value);
            Assert.Empty(original.Steps[0].Outputs);
        }
        finally { ActionStepParametersWindow.Rehearse = previous; editor.Close(); }
    });

    [Fact]
    public void Selection_and_mode_changes_do_not_materialize_omitted_parameter_defaults() => host.Invoke(() =>
    {
        var original = new ActionProgram { Steps = [new() { Module = "sys:delay" }, new() { Module = "sys:openUrl" }] };
        var editor = Open(original);
        try
        {
            string before = JsonSerializer.Serialize(original);
            var tree = Field<TreeView>(editor, "StepTree");
            ((TreeViewItem)tree.Items[1]).IsSelected = true;
            editor.AdvancedParameters = true;
            ((TreeViewItem)tree.Items[0]).IsSelected = true;
            editor.AdvancedParameters = false;
            Assert.Equal(before, JsonSerializer.Serialize(editor.Program));
        }
        finally { editor.Close(); }
    });

    [Fact]
    public void Action_settings_are_copied_back_with_the_body_without_mutating_the_callers_definition() => host.Invoke(() =>
    {
        var step = ActionModules.Create("sys:openUrl"); step.Inputs["url"].Value = "https://example.com";
        var definition = new ActionDefinition { Name = "Original", Content = new ActionProgram { Steps = [step] } };
        var document = new ActionLibraryDocument { Actions = [definition] };
        var editor = Open((ActionProgram)definition.Content, new(document, definition.Id));
        try
        {
            Field<System.Windows.Controls.TabControl>(editor, "InspectorTabs").SelectedItem = Field<TabItem>(editor, "ActionSettingsTab");
            editor.UpdateLayout();
            Assert.True(Field<FrameworkElement>(editor, "ActionSettingsEditor").IsVisible);
            Field<TextBox>(editor, "ActionNameBox").Text = "Changed";
            Field<TextBox>(editor, "ActionDescriptionBox").Text = "From the designer";
            Field<TextBox>(editor, "ActionIconBox").Text = "C:\\example.ico";
            Field<CheckBox>(editor, "ActionSingleInstanceBox").IsChecked = true;
            Field<CheckBox>(editor, "ActionIgnoreStopBox").IsChecked = true;
            editor.GetType().GetMethod("PrepareSave", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(editor, null);
            var result = ConfigStore.DeepClone(definition); editor.CopyActionSettingsTo(result);
            Assert.Equal("Changed", result.Name); Assert.Equal("From the designer", result.Description);
            Assert.Equal("C:\\example.ico", result.Icon); Assert.True(result.RunOptions.SingleInstance); Assert.True(result.RunOptions.IgnoreGlobalStop);
            Assert.Equal("Original", definition.Name); Assert.False(definition.RunOptions.SingleInstance);
        }
        finally { editor.Close(); }
    });
}
