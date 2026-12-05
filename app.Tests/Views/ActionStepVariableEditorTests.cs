using System.Globalization;
using System.IO;
using System.Reflection;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Clockwork.Core;
using Clockwork.Tests.Core;
using Clockwork.Views;
using Button = System.Windows.Controls.Button;
using TextBox = System.Windows.Controls.TextBox;
using ComboBox = System.Windows.Controls.ComboBox;
using CheckBox = System.Windows.Controls.CheckBox;
using TreeView = System.Windows.Controls.TreeView;
using DataGrid = System.Windows.Controls.DataGrid;
using FlowDirection = System.Windows.FlowDirection;
using ListBox = System.Windows.Controls.ListBox;

namespace Clockwork.Tests.Views;

[Collection("WPF")]
public class ActionStepVariableEditorTests(WpfHost host)
{
    private static T Field<T>(Window window, string name) => (T)window.FindName(name);
    private static void Click(Window window, string name) => Field<Button>(window, name).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    private static ActionProgramWindow Editor(ActionProgram body, ActionProgramEditorContext? context = null) => new(body, context) { ShowActivated = false, WindowStartupLocation = WindowStartupLocation.Manual, Left = -32000 };
    private static void Select(ActionProgramWindow editor) { if (Field<TreeView>(editor, "StepTree").Items.Count > 0) ((TreeViewItem)Field<TreeView>(editor, "StepTree").Items[0]).IsSelected = true; editor.UpdateLayout(); }
    private static void PickFirst(ActionProgramWindow editor)
    { Field<ListBox>(editor, "SidebarVariables").SelectedIndex = 0; Click(editor, "EditSidebarVariableButton"); }
    [Fact]
    public void Sidebar_creates_a_variable_then_parameter_binding_save_reload_and_execution_use_it()
    {
        string directory = Path.Combine(Path.GetTempPath(), "cw-step-variable-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(directory);
        try { host.Invoke(() =>
        {
            var original = new ActionProgram { Steps = [ActionModules.Create("sys:openUrl")] }; var editor = Editor(original); var previous = ActionVariableWindow.Rehearse; Exception? failure = null; int shown = 0;
            ActionVariableWindow.Rehearse = dialog => { shown++; Field<TextBox>(dialog, "NameBox").Text = "target"; Field<TextBox>(dialog, "DefaultBox").Text = "https://example.invalid/variable"; Click(dialog, "SaveVariableButton"); };
            editor.Dispatcher.BeginInvoke(() => { try { Select(editor); Click(editor, "AddSidebarVariableButton"); Assert.Equal(1, shown); var variable = Assert.Single(editor.Program.Variables); Assert.Equal("target", variable.Name); var source = Field<StackPanel>(editor, "ParameterPanel").Children.OfType<ComboBox>().Single(item => Equals(item.Tag, "url")); source.SelectedValue = "target"; Click(editor, "SaveProgramButton"); } catch (Exception error) { failure = error; editor.Close(); } }, DispatcherPriority.ApplicationIdle);
            try
            {
                Assert.True(editor.ShowDialog()); Assert.Null(failure); Assert.Empty(original.Variables);
                string path = Path.Combine(directory, ActionLibrary.FileName); new ActionLibrary(path).Save(new() { Actions = [new() { Id = "created", Name = "created", Content = editor.Program }] }); var document = new ActionLibrary(path).Document; var opened = new List<string>();
                var result = new ActionRuntime().Run(document.Resolve("created"), new() { OpenUrl = opened.Add }, document); Assert.True(result.Completed, result.Failure?.Error); Assert.Equal("https://example.invalid/variable", Assert.Single(opened));
            }
            finally { ActionVariableWindow.Rehearse = previous; editor.Close(); }
        }); }
        finally { foreach (string file in Directory.GetFiles(directory)) File.Delete(file); Directory.Delete(directory); }
    }
    [Fact]
    public void Canceling_a_variable_edit_keeps_all_definition_data_and_bindings_unchanged() => host.Invoke(() =>
    {
        var editor = Editor(ActionSpecifiedTypeTests.Counter()); var previous = ActionVariableWindow.Rehearse;
        ActionVariableWindow.Rehearse = dialog => { Field<TextBox>(dialog, "NameBox").Text = "discarded"; Field<TextBox>(dialog, "DefaultBox").Text = "$= 99"; dialog.Close(); };
        try { editor.Show(); Select(editor); string before = JsonSerializer.Serialize(editor.Program); PickFirst(editor); Assert.Equal(before, JsonSerializer.Serialize(editor.Program)); }
        finally { ActionVariableWindow.Rehearse = previous; editor.Close(); }
    });
    [Fact]
    public void Confirmed_rename_updates_step_and_default_references_and_survives_other_parameter_undo() => host.Invoke(() =>
    {
        var body = ActionSpecifiedTypeTests.Counter(); body.Variables.Add(new() { Name = "later", Type = ActionValueType.Integer, DefaultValue = "$= {n} + 1" }); var editor = Editor(body); var previous = ActionVariableWindow.Rehearse;
        ActionVariableWindow.Rehearse = dialog => { Field<TextBox>(dialog, "NameBox").Text = "count"; Click(dialog, "SaveVariableButton"); };
        try
        {
            editor.Show(); Select(editor); PickFirst(editor); Assert.Equal("count", editor.Program.Variables[0].Name); Assert.Equal("$= {count} + 1", editor.Program.Variables[1].DefaultValue); Assert.Equal("count", editor.Program.Steps[0].Outputs["output"]);
            var field = Field<StackPanel>(editor, "ParameterPanel").Children.OfType<TextBox>().Single(item => Equals(item.Tag, "input")); Assert.Equal("$= {count} + 1", field.Text); field.Select(field.Text.Length, 0); field.SelectedText = " + 2"; field.Undo(); Assert.Equal("count", editor.Program.Variables[0].Name);
        }
        finally { ActionVariableWindow.Rehearse = previous; editor.Close(); }
    });
    [Fact]
    public void Failed_confirmation_retains_the_modal_draft_and_does_not_half_rename_the_program() => host.Invoke(() =>
    {
        var editor = Editor(ActionSpecifiedTypeTests.Counter()); var previous = ActionVariableWindow.Rehearse;
        ActionVariableWindow.Rehearse = dialog =>
        {
            Field<TextBox>(dialog, "NameBox").Text = "count"; Field<TextBox>(dialog, "CSharpBox").Text = "List<"; Click(dialog, "SaveVariableButton");
            Assert.True(dialog.IsVisible); Assert.NotEmpty(Field<TextBlock>(dialog, "ErrorText").Text); Assert.Equal("n", editor.Program.Variables[0].Name); Assert.Equal("$= {n} + 1", editor.Program.Steps[0].Inputs["input"].Value); Assert.Equal("count", Field<TextBox>(dialog, "NameBox").Text);
            Field<TextBox>(dialog, "CSharpBox").Text = "int"; Click(dialog, "SaveVariableButton");
        };
        try { editor.Show(); Select(editor); PickFirst(editor); Assert.Equal("count", editor.Program.Variables[0].Name); }
        finally { ActionVariableWindow.Rehearse = previous; editor.Close(); }
    });
    [Fact]
    public void Debug_sidebar_views_existing_definitions_without_create_or_save_actions() => host.Invoke(() =>
    {
        var editor = Editor(ActionSpecifiedTypeTests.Counter()); var previous = ActionVariableWindow.Rehearse; int viewed = 0;
        ActionVariableWindow.Rehearse = dialog => { viewed++; Assert.True(Field<TextBox>(dialog, "NameBox").IsReadOnly); Assert.True(Field<TextBox>(dialog, "DefaultBox").IsReadOnly); Assert.False(Field<ComboBox>(dialog, "TypePicker").IsEnabled); Assert.Equal(Visibility.Collapsed, Field<Button>(dialog, "SaveVariableButton").Visibility); Field<TextBox>(dialog, "NameBox").Text = "cannotSave"; Click(dialog, "SaveVariableButton"); Assert.True(dialog.IsVisible); dialog.Close(); };
        try
        {
            editor.Show(); Select(editor); typeof(ActionProgramWindow).GetField("_debugRunning", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(editor, true); typeof(ActionProgramWindow).GetMethod("SetDebugEditing", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(editor, [false]);
            Assert.False(Field<Button>(editor, "AddSidebarVariableButton").IsEnabled); PickFirst(editor); Assert.Equal(1, viewed); Assert.Equal("n", editor.Program.Variables[0].Name);
            typeof(ActionProgramWindow).GetField("_debugRunning", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(editor, false);
        }
        finally { ActionVariableWindow.Rehearse = previous; editor.Close(); }
    });
    [Fact]
    public void Readonly_table_definitions_cannot_create_rows_or_confirm_changes() => host.Invoke(() =>
    {
        var variable = ActionTableTests.Variable(); var dialog = new ActionTableColumnsWindow(variable.TableColumns, true) { ShowActivated = false, WindowStartupLocation = WindowStartupLocation.Manual, Left = -32000 };
        try { dialog.Show(); var grid = Field<DataGrid>(dialog, "ColumnsGrid"); Assert.True(grid.IsReadOnly); Assert.False(grid.CanUserAddRows); Assert.False(grid.CanUserDeleteRows); Click(dialog, "SaveColumnsButton"); Assert.True(dialog.IsVisible); Assert.Equal("id", variable.TableColumns![0].Name); }
        finally { dialog.Close(); }
    });
    [Fact]
    public void An_empty_readonly_sidebar_cannot_create_a_variable_even_if_its_click_is_raised() => host.Invoke(() =>
    {
        var editor = Editor(new() { Steps = [ActionModules.Create("sys:openUrl")] }); var previous = ActionVariableWindow.Rehearse; int opened = 0;
        ActionVariableWindow.Rehearse = dialog => { opened++; dialog.Close(); };
        try
        {
            editor.Show(); typeof(ActionProgramWindow).GetField("_debugRunning", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(editor, true); typeof(ActionProgramWindow).GetMethod("SetDebugEditing", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(editor, [false]);
            Assert.False(Field<Button>(editor, "AddSidebarVariableButton").IsEnabled); Click(editor, "AddSidebarVariableButton"); Assert.Equal(0, opened); Assert.Empty(editor.Program.Variables);
        }
        finally { typeof(ActionProgramWindow).GetField("_debugRunning", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(editor, false); ActionVariableWindow.Rehearse = previous; editor.Close(); }
    });
    [Fact]
    public void The_modal_default_completion_uses_only_preceding_owner_declarations() => host.Invoke(() =>
    {
        var editor = Editor(new() { Variables = [new() { Name = "earlier" }, new() { Name = "current", DefaultValue = "$= {" }, new() { Name = "later" }] }); var previous = ActionVariableWindow.Rehearse;
        ActionVariableWindow.Rehearse = dialog => {
            var field = Field<TextBox>(dialog, "DefaultBox"); field.Select(field.Text.Length, 0);
            var binding = field.InputBindings.OfType<System.Windows.Input.KeyBinding>().Single(item => item.Key == System.Windows.Input.Key.Space && item.Modifiers == System.Windows.Input.ModifierKeys.Control); ((System.Windows.Input.RoutedCommand)binding.Command).Execute(null, field);
            var table = typeof(ActionExpressionCompletion).GetField("Attached", BindingFlags.Static | BindingFlags.NonPublic)!.GetValue(null)!; var assistance = (ActionExpressionCompletion)table.GetType().GetMethod("GetOrCreateValue")!.Invoke(table, [field])!;
            var names = assistance.Items.Items.Cast<ActionScriptLanguage.Item>().Select(item => item.Name).ToArray(); Assert.Contains("earlier", names); Assert.DoesNotContain("current", names); Assert.DoesNotContain("later", names);
            assistance.Items.SelectedItem = assistance.Items.Items.Cast<ActionScriptLanguage.Item>().Single(item => item.Name == "earlier"); assistance.Accept(); Click(dialog, "SaveVariableButton");
        };
        try { editor.Show(); Field<ListBox>(editor, "SidebarVariables").SelectedIndex = 1; Click(editor, "EditSidebarVariableButton"); Assert.Equal("$= {earlier}", editor.Program.Variables[1].DefaultValue); }
        finally { ActionVariableWindow.Rehearse = previous; editor.Close(); }
    });
    [Theory] [InlineData(ActionValueType.Text)] [InlineData(ActionValueType.Boolean)] [InlineData(ActionValueType.Number)] [InlineData(ActionValueType.Integer)] [InlineData(ActionValueType.DateTime)] [InlineData(ActionValueType.List)] [InlineData(ActionValueType.Dictionary)] [InlineData(ActionValueType.Image)] [InlineData(ActionValueType.Table)] [InlineData(ActionValueType.Any)] [InlineData(ActionValueType.Specified)]
    public void Every_variable_kind_can_be_confirmed_through_the_modal_controls(ActionValueType type) => host.Invoke(() =>
    {
        var previous = ActionVariableWindow.Rehearse; ActionVariable? accepted = null;
        ActionVariableWindow.Rehearse = dialog => { Field<TextBox>(dialog, "NameBox").Text = "value"; Field<ComboBox>(dialog, "TypePicker").SelectedValue = type; if (type == ActionValueType.Specified) Field<TextBox>(dialog, "CSharpBox").Text = "int"; Click(dialog, "SaveVariableButton"); };
        var window = new ActionVariableWindow(save: candidate => { ActionProgramValidator.Validate(new() { Variables = [candidate] }); accepted = candidate; });
        try { Assert.True(window.ShowDialog()); Assert.NotNull(accepted); Assert.Equal(type, accepted.Type); Assert.Equal("value", accepted.Name); }
        finally { ActionVariableWindow.Rehearse = previous; window.Close(); }
    });
    [Theory] [InlineData("de")] [InlineData("ar")]
    public void Tight_localized_windows_scroll_the_body_and_keep_code_and_footer_usable(string language) => host.Invoke(() =>
    {
        var prior = CultureInfo.CurrentUICulture; CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo(language); var previous = ActionVariableWindow.Rehearse;
        ActionVariableWindow.Rehearse = null; var window = new ActionVariableWindow(ActionExpressionCompletionTests.Hint(), true) { ShowActivated = false, WindowStartupLocation = WindowStartupLocation.Manual, Left = -32000 };
        try
        {
            window.Show(); window.MaxHeight = 464; window.Width = 640; window.UpdateLayout(); Assert.InRange(window.ActualHeight, 1, 464);
            var body = Field<ScrollViewer>(window, "BodyScroll"); Assert.InRange(body.ActualHeight, 1, 284); var button = Field<Button>(window, "SaveVariableButton"); var point = button.TranslatePoint(new(), window); Assert.InRange(point.Y + button.ActualHeight, 0, window.ActualHeight);
            Assert.Equal(FlowDirection.LeftToRight, Field<TextBox>(window, "NameBox").FlowDirection); Assert.Equal(FlowDirection.LeftToRight, Field<TextBox>(window, "CSharpBox").FlowDirection); Assert.Equal(FlowDirection.LeftToRight, Field<TextBox>(window, "DefaultBox").FlowDirection);
        }
        finally { window.Close(); ActionVariableWindow.Rehearse = previous; CultureInfo.CurrentUICulture = prior; }
    });
    [Fact]
    public void A_local_subprogram_editor_uses_its_own_variable_scope_and_port_flags() => host.Invoke(() =>
    {
        var body = ActionSpecifiedTypeTests.Counter(); var editor = Editor(body, new(SubprogramId: "local", Scope: ActionSubprogramScope.Local)); var previous = ActionVariableWindow.Rehearse;
        ActionVariableWindow.Rehearse = dialog => { Assert.Equal(Visibility.Visible, Field<WrapPanel>(dialog, "PortsPanel").Visibility); Field<TextBox>(dialog, "NameBox").Text = "inside"; Field<CheckBox>(dialog, "InputCheck").IsChecked = true; Field<CheckBox>(dialog, "OutputCheck").IsChecked = true; Click(dialog, "SaveVariableButton"); };
        try { editor.Show(); Select(editor); PickFirst(editor); Assert.Equal("inside", editor.Program.Variables[0].Name); Assert.True(editor.Program.Variables[0].IsInput); Assert.True(editor.Program.Variables[0].IsOutput); Assert.Equal("n", body.Variables[0].Name); }
        finally { ActionVariableWindow.Rehearse = previous; editor.Close(); }
    });
    [Theory] [InlineData("de")] [InlineData("ar")]
    public void The_real_type_picker_displays_the_localized_label_instead_of_record_metadata(string language) => host.Invoke(() =>
    {
        var prior = CultureInfo.CurrentUICulture; CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo(language); var dialog = new ActionVariableWindow(ActionSpecifiedTypeTests.Variable()) { ShowActivated = false, WindowStartupLocation = WindowStartupLocation.Manual, Left = -32000 };
        IEnumerable<DependencyObject> Descendants(DependencyObject root)
        { yield return root; for (int i = 0; i < System.Windows.Media.VisualTreeHelper.GetChildrenCount(root); i++) foreach (var item in Descendants(System.Windows.Media.VisualTreeHelper.GetChild(root, i))) yield return item; }
        try
        {
            dialog.Show(); dialog.UpdateLayout(); var picker = Field<ComboBox>(dialog, "TypePicker"); var text = Descendants(picker).OfType<TextBlock>().Select(item => item.Text).ToArray();
            Assert.Contains(Clockwork.I18n.Strings.Get("Flow_SpecifiedType"), text); Assert.DoesNotContain(text, item => item.Contains("Choice {", StringComparison.Ordinal));
        }
        finally { dialog.Close(); CultureInfo.CurrentUICulture = prior; }
    });
}
