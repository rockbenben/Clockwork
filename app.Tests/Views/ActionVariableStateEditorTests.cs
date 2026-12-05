using System.Globalization;
using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Threading;
using Clockwork.Core;
using Clockwork.Tests.Core;
using Clockwork.Views;
using Button = System.Windows.Controls.Button;
using CheckBox = System.Windows.Controls.CheckBox;
using DataGrid = System.Windows.Controls.DataGrid;
using TabControl = System.Windows.Controls.TabControl;
using FlowDirection = System.Windows.FlowDirection;
using Point = System.Windows.Point;

namespace Clockwork.Tests.Views;

[Collection("WPF")]
public class ActionVariableStateEditorTests(WpfHost host)
{
    private static ActionProgramWindow Editor(ActionProgram body) => new(body) { ShowActivated = false, WindowStartupLocation = WindowStartupLocation.Manual, Left = -10000 };
    private static CheckBox State(ActionProgramWindow editor)
    {
        ((TabControl)editor.FindName("ProgramTabs")).SelectedIndex = 1; editor.UpdateLayout();
        var grid = (DataGrid)editor.FindName("VariablesGrid"); var variable = editor.Program.Variables[0]; grid.ScrollIntoView(variable); editor.UpdateLayout();
        var column = (DataGridTemplateColumn)editor.FindName("VariableStateColumn");
        return Assert.IsType<CheckBox>(Assert.IsType<ContentPresenter>(column.GetCellContent(variable)).ContentTemplate!.FindName("StateCheck", (ContentPresenter)column.GetCellContent(variable)));
    }
    [Fact]
    public void Checkbox_acceptance_is_saved_reloaded_and_used_by_the_runtime()
    {
        string directory = Path.Combine(Path.GetTempPath(), "cw-variable-state-editor-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(directory);
        try { host.Invoke(() =>
        {
            var source = ActionVariableStateTests.Counter(); source.Variables[0].IsState = false; var editor = Editor(source); Exception? failure = null;
            editor.Dispatcher.BeginInvoke(() =>
            {
                try { State(editor).SetCurrentValue(ToggleButton.IsCheckedProperty, true); ((Button)editor.FindName("SaveProgramButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); }
                catch (Exception error) { failure = error; editor.Close(); }
            }, DispatcherPriority.ApplicationIdle);
            Assert.True(editor.ShowDialog()); Assert.Null(failure); Assert.False(source.Variables[0].IsState); Assert.True(editor.Program.Variables[0].IsState);
            string path = Path.Combine(directory, ActionLibrary.FileName); new ActionLibrary(path).Save(new() { Actions = [new() { Id = "counter", Name = "Counter", Content = editor.Program }] });
            var loaded = new ActionLibrary(path).Document; Assert.True(Assert.IsType<ActionProgram>(loaded.Resolve("counter").Content).Variables[0].IsState);
            var runtime = new ActionRuntime(); var target = loaded.Resolve("counter"); var flowHost = new ActionFlowHost { OpenUrl = _ => { }, SavedActionIds = new HashSet<string> { target.Id } };
            Assert.True(runtime.Run(target, flowHost, loaded).Completed); var result = runtime.Run(target, flowHost, loaded);
            Assert.True(result.Completed, result.Failure?.Error); Assert.Equal(7L, result.Variables["n"]);
        }); }
        finally { foreach (string file in Directory.GetFiles(directory)) File.Delete(file); Directory.Delete(directory); }
    }
    [Fact]
    public void Cancelling_the_editor_does_not_change_the_original_state_option() => host.Invoke(() =>
    {
        var source = ActionVariableStateTests.Counter(); source.Variables[0].IsState = false; var editor = Editor(source);
        try { editor.Show(); State(editor).SetCurrentValue(ToggleButton.IsCheckedProperty, true); Assert.True(editor.Program.Variables[0].IsState); }
        finally { editor.Close(); }
        Assert.False(source.Variables[0].IsState);
    });
    [Fact]
    public void Debug_edit_lock_disables_the_state_checkbox() => host.Invoke(() =>
    {
        var editor = Editor(ActionVariableStateTests.Counter());
        try
        {
            editor.Show(); var check = State(editor); Assert.True(check.IsEnabled);
            typeof(ActionProgramWindow).GetMethod("SetDebugEditing", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(editor, [false]); Assert.False(check.IsEnabled);
            typeof(ActionProgramWindow).GetMethod("SetDebugEditing", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(editor, [true]); Assert.True(check.IsEnabled);
        }
        finally { editor.Close(); }
    });
    [Theory] [InlineData("de")] [InlineData("ar")]
    public void State_column_and_footer_are_visible_in_short_localized_windows(string language) => host.Invoke(() =>
    {
        var previous = CultureInfo.CurrentUICulture; CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo(language);
        try
        {
            var editor = Editor(ActionVariableStateTests.Counter()); editor.FlowDirection = CultureInfo.CurrentUICulture.TextInfo.IsRightToLeft ? FlowDirection.RightToLeft : FlowDirection.LeftToRight;
            try
            {
                editor.Show(); editor.Width = 820; editor.Height = editor.MaxHeight = 464; var check = State(editor); editor.UpdateLayout(); Assert.True(check.IsVisible); Assert.True(check.IsChecked);
                var grid = (DataGrid)editor.FindName("VariablesGrid");
                foreach (int column in new[] { 0, 2 }) Assert.Equal(FlowDirection.LeftToRight, grid.Columns[column].GetCellContent(editor.Program.Variables[0]).FlowDirection);
                var p = check.TranslatePoint(new Point(), editor); Assert.InRange(p.X, 0, editor.ActualWidth - check.ActualWidth);
                var save = (Button)editor.FindName("SaveProgramButton"); p = save.TranslatePoint(new Point(), editor); Assert.InRange(p.Y + save.ActualHeight, 1, editor.ActualHeight);
            }
            finally { editor.Close(); }
        }
        finally { CultureInfo.CurrentUICulture = previous; }
    });
}
