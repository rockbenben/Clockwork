using System.Globalization;
using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Clockwork.Core;
using Clockwork.Tests.Core;
using Clockwork.Views;
using Button = System.Windows.Controls.Button;
using TextBox = System.Windows.Controls.TextBox;
using DataGrid = System.Windows.Controls.DataGrid;
using TabControl = System.Windows.Controls.TabControl;
using ComboBox = System.Windows.Controls.ComboBox;
using TreeView = System.Windows.Controls.TreeView;
using FlowDirection = System.Windows.FlowDirection;
using Point = System.Windows.Point;

namespace Clockwork.Tests.Views;

[Collection("WPF")]
public class ActionSpecifiedTypeEditorTests(WpfHost host)
{
    private static ActionProgramWindow Quiet(ActionProgram body) => new(body) { ShowActivated = false, WindowStartupLocation = WindowStartupLocation.Manual, Left = -10000 };
    private static void Click(Window window, string name) => ((Button)window.FindName(name)).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    private static void Select(ActionProgramWindow editor)
    {
        ((TabControl)editor.FindName("ProgramTabs")).SelectedIndex = 1; var grid = (DataGrid)editor.FindName("VariablesGrid"); grid.SelectedItem = editor.Program.Variables[0];
        editor.Dispatcher.Invoke(() => { }, DispatcherPriority.DataBind); editor.UpdateLayout();
    }
    private static void Answer(BrandDialog dialog, string value)
    { var box = (TextBox)dialog.FindName("AnswerBox"); Assert.Equal(FlowDirection.LeftToRight, box.FlowDirection); box.Text = value; Click(dialog, "OkBtn"); }
    [Fact]
    public void Editing_a_type_accepting_the_program_and_saving_the_library_preserves_strict_execution()
    {
        string directory = Path.Combine(Path.GetTempPath(), "cw-specified-editor-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(directory);
        try { host.Invoke(() =>
        {
            var original = ActionSpecifiedTypeTests.Counter(); original.Variables[0].CSharpType = ""; var editor = Quiet(original); Exception? failure = null; var previous = BrandDialog.Rehearse;
            BrandDialog.Rehearse = dialog => Answer(dialog, "int");
            editor.Dispatcher.BeginInvoke(() =>
            {
                try { Select(editor); Assert.True(((Button)editor.FindName("CSharpTypeButton")).IsEnabled); Click(editor, "CSharpTypeButton"); Assert.Equal("int", editor.Program.Variables[0].CSharpType); Click(editor, "SaveProgramButton"); }
                catch (Exception error) { failure = error; editor.Close(); }
            }, DispatcherPriority.ApplicationIdle);
            try
            {
                Assert.True(editor.ShowDialog()); Assert.Null(failure); Assert.Equal("", original.Variables[0].CSharpType);
                string path = Path.Combine(directory, ActionLibrary.FileName); new ActionLibrary(path).Save(new() { Actions = [new() { Id = "typed", Name = "typed", Content = editor.Program }] }); var loaded = new ActionLibrary(path).Document;
                var body = Assert.IsType<ActionProgram>(loaded.Resolve("typed").Content); Assert.Equal(ActionValueType.Specified, body.Variables[0].Type); Assert.Equal("int", body.Variables[0].CSharpType);
                var result = new ActionRuntime().Run(loaded.Resolve("typed"), new() { OpenUrl = _ => { } }, loaded); Assert.True(result.Completed, result.Failure?.Error); Assert.Equal(6, result.Variables["n"]);
            }
            finally { BrandDialog.Rehearse = previous; editor.Close(); }
        }); }
        finally { foreach (string path in Directory.GetFiles(directory)) File.Delete(path); Directory.Delete(directory); }
    }
    [Fact]
    public void Canceling_type_input_keeps_the_previous_declaration() => host.Invoke(() =>
    {
        var editor = Quiet(ActionSpecifiedTypeTests.Counter()); var previous = BrandDialog.Rehearse;
        BrandDialog.Rehearse = dialog => { ((TextBox)dialog.FindName("AnswerBox")).Text = "long"; dialog.Close(); };
        try { editor.Show(); Select(editor); Click(editor, "CSharpTypeButton"); Assert.Equal("int", editor.Program.Variables[0].CSharpType); }
        finally { BrandDialog.Rehearse = previous; editor.Close(); }
    });
    [Fact]
    public void Invalid_type_syntax_keeps_the_pending_input_for_correction() => host.Invoke(() =>
    {
        var editor = Quiet(ActionSpecifiedTypeTests.Counter()); int prompts = 0, warnings = 0; var previous = BrandDialog.Rehearse;
        BrandDialog.Rehearse = dialog =>
        {
            var box = (TextBox)dialog.FindName("AnswerBox");
            if (box.Visibility == Visibility.Visible)
            {
                prompts++; if (prompts == 1) Answer(dialog, "List<");
                else { Assert.Equal("List<", box.Text); Answer(dialog, "List<int>"); }
            }
            else { warnings++; Click(dialog, "OkBtn"); }
        };
        try { editor.Show(); Select(editor); Click(editor, "CSharpTypeButton"); Assert.Equal(2, prompts); Assert.Equal(1, warnings); Assert.Equal("List<int>", editor.Program.Variables[0].CSharpType); }
        finally { BrandDialog.Rehearse = previous; editor.Close(); }
    });
    [Fact]
    public void A_missing_dependency_can_be_confirmed_and_saved_without_resolving_it() => host.Invoke(() =>
    {
        var editor = Quiet(ActionSpecifiedTypeTests.Counter()); var previous = BrandDialog.Rehearse; BrandDialog.Rehearse = dialog => Answer(dialog, "Unavailable.Package.Widget");
        try
        {
            editor.Show(); Select(editor); Click(editor, "CSharpTypeButton");
            typeof(ActionProgramWindow).GetMethod("PrepareSave", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(editor, null);
            Assert.Equal("Unavailable.Package.Widget", editor.Program.Variables[0].CSharpType);
        }
        finally { BrandDialog.Rehearse = previous; editor.Close(); }
    });
    [Fact]
    public void The_type_editor_supports_Any_hints_and_is_disabled_while_debug_editing_is_locked() => host.Invoke(() =>
    {
        var editor = Quiet(ActionSpecifiedTypeTests.Counter());
        try
        {
            editor.Show(); Select(editor); var button = (Button)editor.FindName("CSharpTypeButton"); Assert.True(button.IsEnabled);
            typeof(ActionProgramWindow).GetMethod("SetDebugEditing", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(editor, [false]); Assert.False(button.IsEnabled);
            typeof(ActionProgramWindow).GetMethod("SetDebugEditing", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(editor, [true]); Assert.True(button.IsEnabled);
            editor.Program.Variables[0].Type = ActionValueType.Any; typeof(ActionProgramWindow).GetMethod("UpdateTableSettings", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(editor, null); Assert.True(button.IsEnabled); Assert.Equal("int", editor.Program.Variables[0].CSharpType);
        }
        finally { editor.Close(); }
    });
    [Fact]
    public void A_specified_Boolean_can_be_selected_as_an_If_binding() => host.Invoke(() =>
    {
        var step = ActionModules.Create("sys:if"); var body = new ActionProgram { Variables = [ActionSpecifiedTypeTests.Variable("bool", "$= true", "flag")], Steps = [step] }; var editor = Quiet(body);
        try
        {
            editor.Show(); ((TreeView)editor.FindName("StepTree")).Items.OfType<TreeViewItem>().First().IsSelected = true; editor.UpdateLayout();
            var panel = (StackPanel)editor.FindName("ParameterPanel"); var pick = panel.Children.OfType<ComboBox>().Single(item => Equals(item.Tag, "condition")); pick.SelectedValue = "flag";
            Assert.Equal("flag", editor.Program.Steps[0].Inputs["condition"].Variable); var result = new ActionRuntime().Run(new() { Name = "typed condition", Content = editor.Program }, new() { OpenUrl = _ => { } }); Assert.True(result.Completed, result.Failure?.Error);
        }
        finally { editor.Close(); }
    });
    [Theory] [InlineData("de")] [InlineData("ar")]
    public void Short_localized_windows_keep_type_settings_and_footer_visible_and_code_input_LTR(string language) => host.Invoke(() =>
    {
        var previousCulture = CultureInfo.CurrentUICulture; CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo(language); var previous = BrandDialog.Rehearse;
        try
        {
            var editor = Quiet(ActionSpecifiedTypeTests.Counter()); editor.FlowDirection = CultureInfo.CurrentUICulture.TextInfo.IsRightToLeft ? FlowDirection.RightToLeft : FlowDirection.LeftToRight;
            BrandDialog.Rehearse = dialog => Answer(dialog, "System.Collections.Generic.List<string>");
            try
            {
                editor.Show(); editor.Width = 820; editor.Height = editor.MaxHeight = 464; Select(editor);
                foreach (string name in new[] { "CSharpTypeButton", "SaveProgramButton" }) { var button = (Button)editor.FindName(name); var p = button.TranslatePoint(new Point(), editor); Assert.InRange(p.Y + button.ActualHeight, 1, editor.ActualHeight); }
                Click(editor, "CSharpTypeButton"); Assert.Equal("System.Collections.Generic.List<string>", editor.Program.Variables[0].CSharpType);
            }
            finally { editor.Close(); }
        }
        finally { BrandDialog.Rehearse = previous; CultureInfo.CurrentUICulture = previousCulture; }
    });
}
