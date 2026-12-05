using System.Globalization;
using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using Clockwork.Core;
using Clockwork.Tests.Core;
using Clockwork.Views;
using Button = System.Windows.Controls.Button;
using TextBox = System.Windows.Controls.TextBox;
using DataGrid = System.Windows.Controls.DataGrid;
using TabControl = System.Windows.Controls.TabControl;
using TreeView = System.Windows.Controls.TreeView;
using FlowDirection = System.Windows.FlowDirection;
using KeyEventArgs = System.Windows.Input.KeyEventArgs;

namespace Clockwork.Tests.Views;

[Collection("WPF")]
public class ActionExpressionCompletionEditorTests(WpfHost host)
{
    private static Window Quiet(object content) => new() { Content = content, Width = 500, Height = 280, ShowActivated = false, WindowStartupLocation = WindowStartupLocation.Manual, Left = -32000 };
    private static void Click(Window window, string name) => ((Button)window.FindName(name)).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    private static void Complete(TextBox field) => Assert.IsType<RoutedCommand>(field.InputBindings.OfType<KeyBinding>().Single(binding => binding.Key == Key.Space && binding.Modifiers == ModifierKeys.Control).Command).Execute(null, field);
    private static KeyEventArgs KeyDown(TextBox field, Key key)
    { var args = new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(field)!, 0, key) { RoutedEvent = Keyboard.PreviewKeyDownEvent }; field.RaiseEvent(args); return args; }
    private static ActionProgramWindow Editor(ActionProgram body)
    {
        var editor = new ActionProgramWindow(body) { ShowActivated = false, WindowStartupLocation = WindowStartupLocation.Manual, Left = -32000 };
        editor.AdvancedParameters = true;
        return editor;
    }
    [Theory] [InlineData(Key.Tab)] [InlineData(Key.Enter)] [InlineData(Key.Space)]
    public void Variable_completion_accepts_through_the_real_field_command_and_keyboard_route(Key key) => host.Invoke(() =>
    {
        var field = new TextBox { Text = "$= {zw}" }; var window = Quiet(field); var assistance = ActionExpressionCompletion.Attach(field, () => [ActionExpressionCompletionTests.Hint(name: "中文变量")]);
        try
        {
            window.Show(); field.Select(6, 0); Complete(field); Assert.True(assistance.Popup.IsOpen); Assert.Single(assistance.Items.Items);
            Assert.True(KeyDown(field, key).Handled); Assert.Equal("$= {中文变量}", field.Text); Assert.False(assistance.Popup.IsOpen);
        }
        finally { window.Close(); }
    });
    [Fact]
    public void Accepting_a_member_preserves_the_suffix_and_can_be_undone_as_one_edit() => host.Invoke(() =>
    {
        var field = new TextBox { Text = "$= {token}.Length + 1" }; var window = Quiet(field); var assistance = ActionExpressionCompletion.Attach(field, () => [ActionExpressionCompletionTests.Hint("string")]);
        try
        {
            window.Show(); field.Text = "$= {token}.Lenth + 1"; field.Select("$= {token}.Le".Length, 0); field.IsUndoEnabled = false; field.IsUndoEnabled = true; Complete(field);
            assistance.Items.SelectedItem = assistance.Items.Items.Cast<ActionScriptLanguage.Item>().Single(item => item.Name == "Length"); assistance.Accept();
            Assert.Equal("$= {token}.Length + 1", field.Text); field.Undo(); Assert.Equal("$= {token}.Lenth + 1", field.Text);
        }
        finally { window.Close(); }
    });
    [Fact]
    public void Arrow_keys_select_a_candidate_without_moving_the_source_caret() => host.Invoke(() =>
    {
        var field = new TextBox { Text = "$= {t" }; var window = Quiet(field); var assistance = ActionExpressionCompletion.Attach(field, () => [new() { Name = "test" }, new() { Name = "token" }]);
        try
        {
            window.Show(); field.Select(field.Text.Length, 0); Complete(field); int caret = field.CaretIndex;
            Assert.True(KeyDown(field, Key.Up).Handled); Assert.Equal(0, assistance.Items.SelectedIndex); Assert.True(KeyDown(field, Key.Down).Handled); Assert.Equal(1, assistance.Items.SelectedIndex); Assert.Equal(caret, field.CaretIndex);
            Assert.True(KeyDown(field, Key.Enter).Handled); Assert.Equal("$= {token}", field.Text);
        }
        finally { window.Close(); }
    });
    [Theory] [InlineData("text")] [InlineData("caret")] [InlineData("type")] [InlineData("name")] [InlineData("readonly")] [InlineData("disabled")]
    public void Stale_or_readonly_candidates_cannot_change_the_field(string mutation) => host.Invoke(() =>
    {
        var variable = ActionExpressionCompletionTests.Hint("string"); var field = new TextBox { Text = "$= {token}.Le" }; var window = Quiet(field); var assistance = ActionExpressionCompletion.Attach(field, () => [variable]);
        try
        {
            window.Show(); field.Select(field.Text.Length, 0); Complete(field); Assert.True(assistance.Popup.IsOpen);
            switch (mutation) { case "text": field.AppendText("x"); break; case "caret": field.Select(0, 0); break; case "type": variable.CSharpType = "System.DateTime"; break; case "name": variable.Name = "renamed"; break; case "readonly": field.IsReadOnly = true; break; case "disabled": field.IsEnabled = false; break; }
            string before = field.Text; assistance.Accept(); Assert.Equal(before, field.Text); Assert.False(assistance.Popup.IsOpen);
        }
        finally { window.Close(); }
    });
    [Fact]
    public void Escape_and_owner_close_dismiss_candidates_without_committing() => host.Invoke(() =>
    {
        var field = new TextBox { Text = "$= {token}.Le" }; var window = Quiet(field); var assistance = ActionExpressionCompletion.Attach(field, () => [ActionExpressionCompletionTests.Hint("string")]);
        try { window.Show(); field.Select(field.Text.Length, 0); Complete(field); Assert.True(KeyDown(field, Key.Escape).Handled); Assert.False(assistance.Popup.IsOpen); Complete(field); Assert.True(assistance.Popup.IsOpen); window.Close(); Assert.False(assistance.Popup.IsOpen); Assert.Equal("$= {token}.Le", field.Text); }
        finally { window.Close(); }
    });
    [Fact]
    public void Text_input_after_a_dot_opens_and_then_filters_the_actual_attached_list() => host.Invoke(() =>
    {
        var field = new TextBox { Text = "$= {token}" }; var window = Quiet(field); var assistance = ActionExpressionCompletion.Attach(field, () => [ActionExpressionCompletionTests.Hint("string")]);
        void Type(string text)
        {
            var composition = new TextComposition(InputManager.Current, field, text);
            field.RaiseEvent(new TextCompositionEventArgs(Keyboard.PrimaryDevice, composition) { RoutedEvent = TextCompositionManager.PreviewTextInputEvent });
            int start = field.SelectionStart; field.SelectedText = text; field.Select(start + text.Length, 0);
            field.RaiseEvent(new TextCompositionEventArgs(Keyboard.PrimaryDevice, composition) { RoutedEvent = TextCompositionManager.TextInputEvent, Handled = true });
        }
        try { window.Show(); field.Select(field.Text.Length, 0); Type("."); Assert.True(assistance.Popup.IsOpen); Type("L"); Assert.True(assistance.Popup.IsOpen); Assert.Contains(assistance.Items.Items.Cast<ActionScriptLanguage.Item>(), item => item.Name == "Length"); Assert.All(assistance.Items.Items.Cast<ActionScriptLanguage.Item>(), item => Assert.StartsWith("L", item.Name, StringComparison.OrdinalIgnoreCase)); }
        finally { window.Close(); }
    });
    [Fact]
    public void Actual_parameter_fields_bind_completion_but_literal_only_fields_do_not() => host.Invoke(() =>
    {
        var step = ActionModules.Create("sys:openUrl"); var editor = Editor(new() { Variables = [ActionExpressionCompletionTests.Hint("string")], Steps = [step] });
        try
        {
            editor.Show(); ((TreeViewItem)((TreeView)editor.FindName("StepTree")).Items[0]).IsSelected = true;
            editor.CreateStepParameterEditor().Show();
            var field = ((StackPanel)editor.FindName("ParameterPanel")).Children.OfType<TextBox>().Single(item => Equals(item.Tag, "url")); field.Text = "$= {token}.Le"; field.Select(field.Text.Length, 0); Complete(field);
            var assistance = ActionExpressionCompletion.Attach(field, () => editor.Program.Variables); Complete(field); Assert.Contains(assistance.Items.Items.Cast<ActionScriptLanguage.Item>(), item => item.Name == "Length"); assistance.Accept(); Assert.Equal(field.Text, editor.Program.Steps[0].Inputs["url"].Value);
            field.Select(field.Text.Length, 0); Complete(field); Assert.True(assistance.Popup.IsOpen);
            typeof(ActionProgramWindow).GetMethod("SetDebugEditing", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(editor, [false]); Assert.False(assistance.Popup.IsOpen);
        }
        finally { editor.Close(); }
        var keys = ActionModules.Create(ActionKeyInput.Key); var keyEditor = Editor(new() { Steps = [keys] });
        try
        {
            keyEditor.Show(); ((TreeViewItem)((TreeView)keyEditor.FindName("StepTree")).Items[0]).IsSelected = true;
            var panel = (StackPanel)keyEditor.FindName("ParameterPanel");
            Assert.DoesNotContain(panel.Children.OfType<TextBox>(), field => Equals(field.Tag, "keys"));
            var recorded = panel.Children.OfType<FrameworkElement>().Single(field => field is ActionKeyChordEditor);
            Assert.DoesNotContain(recorded.InputBindings.OfType<KeyBinding>(), binding => binding.Key == Key.Space && binding.Modifiers == ModifierKeys.Control);
        }
        finally { keyEditor.Close(); }
    });
    [Fact]
    public void A_default_cell_only_completes_preceding_declarations() => host.Invoke(() =>
    {
        var editor = Editor(new() { Variables = [new() { Name = "earlier" }, new() { Name = "current", DefaultValue = "$= {" }, new() { Name = "later" }] });
        try
        {
            editor.Show(); ((TabControl)editor.FindName("ProgramTabs")).SelectedIndex = 1; editor.UpdateLayout(); var grid = (DataGrid)editor.FindName("VariablesGrid"); var column = grid.Columns[2]; var variable = editor.Program.Variables[1];
            grid.SelectedItem = variable; grid.CurrentCell = new(variable, column); Assert.True(grid.BeginEdit()); editor.UpdateLayout(); var field = Assert.IsType<TextBox>(column.GetCellContent(variable)); field.Select(field.Text.Length, 0); Complete(field);
            // Inspect the attached instance without replacing its declaration-order provider.
            var attached = typeof(ActionExpressionCompletion).GetField("Attached", BindingFlags.Static | BindingFlags.NonPublic)!.GetValue(null)!;
            var assistance = (ActionExpressionCompletion)attached.GetType().GetMethod("GetOrCreateValue")!.Invoke(attached, [field])!;
            var names = assistance.Items.Items.Cast<ActionScriptLanguage.Item>().Select(item => item.Name).ToArray(); Assert.Contains("earlier", names); Assert.DoesNotContain("current", names); Assert.DoesNotContain("later", names);
            assistance.Items.SelectedItem = assistance.Items.Items.Cast<ActionScriptLanguage.Item>().Single(item => item.Name == "earlier"); assistance.Accept(); Assert.Equal("$= {earlier}", variable.DefaultValue);
        }
        finally { editor.Close(); }
    });
    [Theory] [InlineData("de")] [InlineData("ar")]
    public void Localized_candidates_keep_code_direction_and_bounded_size(string language) => host.Invoke(() =>
    {
        var prior = CultureInfo.CurrentUICulture; CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo(language);
        var field = new TextBox { Text = "$= {token}.Le", FlowDirection = FlowDirection.LeftToRight }; var window = Quiet(field); window.FlowDirection = language == "ar" ? FlowDirection.RightToLeft : FlowDirection.LeftToRight;
        var assistance = ActionExpressionCompletion.Attach(field, () => [ActionExpressionCompletionTests.Hint("string")]);
        try { window.Show(); field.Select(field.Text.Length, 0); Complete(field); var child = (FrameworkElement)assistance.Popup.Child; child.Measure(new(820, 464)); child.Arrange(new(0, 0, child.DesiredSize.Width, child.DesiredSize.Height)); Assert.Equal(FlowDirection.LeftToRight, assistance.Items.FlowDirection); Assert.InRange(child.ActualWidth, 220, 520); Assert.InRange(child.ActualHeight, 1, 184); Assert.Contains("Ctrl+Space", field.ToolTip.ToString()); }
        finally { window.Close(); CultureInfo.CurrentUICulture = prior; }
    });
    [Fact]
    public void Any_hint_edit_save_reload_does_not_restrict_the_actual_runtime_type()
    {
        string directory = Path.Combine(Path.GetTempPath(), "cw-any-hint-editor-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(directory);
        try { host.Invoke(() =>
        {
            var original = ActionSpecifiedTypeTests.Counter(); original.Variables[0].Type = ActionValueType.Any; var editor = Editor(original); var previous = BrandDialog.Rehearse; Exception? failure = null;
            BrandDialog.Rehearse = dialog => { var field = (TextBox)dialog.FindName("AnswerBox"); Assert.Equal(FlowDirection.LeftToRight, field.FlowDirection); field.Text = "Newtonsoft.Json.Linq.JToken"; Click(dialog, "OkBtn"); };
            editor.Dispatcher.BeginInvoke(() => { try { ((TabControl)editor.FindName("ProgramTabs")).SelectedIndex = 1; ((DataGrid)editor.FindName("VariablesGrid")).SelectedIndex = 0; editor.Dispatcher.Invoke(() => { }, DispatcherPriority.DataBind); Click(editor, "CSharpTypeButton"); Click(editor, "SaveProgramButton"); } catch (Exception error) { failure = error; editor.Close(); } }, DispatcherPriority.ApplicationIdle);
            try
            {
                Assert.True(editor.ShowDialog()); Assert.Null(failure); Assert.Equal("int", original.Variables[0].CSharpType);
                string path = Path.Combine(directory, ActionLibrary.FileName); new ActionLibrary(path).Save(new() { Actions = [new() { Id = "hint", Name = "hint", Content = editor.Program }] }); var document = new ActionLibrary(path).Document; var action = document.Resolve("hint"); Assert.Equal("Newtonsoft.Json.Linq.JToken", Assert.IsType<ActionProgram>(action.Content).Variables[0].CSharpType);
                var result = new ActionRuntime().Run(action, new() { OpenUrl = _ => { } }, document); Assert.True(result.Completed, result.Failure?.Error); Assert.Equal(6, result.Variables["n"]);
            }
            finally { BrandDialog.Rehearse = previous; editor.Close(); }
        }); }
        finally { foreach (string file in Directory.GetFiles(directory)) File.Delete(file); Directory.Delete(directory); }
    }
    [Theory] [InlineData("")] [InlineData("  ")]
    public void An_Any_hint_can_be_cleared_without_changing_the_variable_kind(string blank) => host.Invoke(() =>
    {
        var body = ActionSpecifiedTypeTests.Counter(); body.Variables[0].Type = ActionValueType.Any; var editor = Editor(body); var previous = BrandDialog.Rehearse;
        BrandDialog.Rehearse = dialog => { ((TextBox)dialog.FindName("AnswerBox")).Text = blank; Click(dialog, "OkBtn"); };
        try { editor.Show(); ((TabControl)editor.FindName("ProgramTabs")).SelectedIndex = 1; ((DataGrid)editor.FindName("VariablesGrid")).SelectedIndex = 0; editor.Dispatcher.Invoke(() => { }, DispatcherPriority.DataBind); Click(editor, "CSharpTypeButton"); Assert.Equal("", editor.Program.Variables[0].CSharpType); Assert.Equal(ActionValueType.Any, editor.Program.Variables[0].Type); }
        finally { BrandDialog.Rehearse = previous; editor.Close(); }
    });
}
