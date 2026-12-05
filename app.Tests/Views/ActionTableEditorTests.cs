using System.Data;
using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Clockwork.Core;
using Clockwork.Tests.Core;
using Clockwork.Views;
using Button = System.Windows.Controls.Button;
using DataGrid = System.Windows.Controls.DataGrid;
using ComboBox = System.Windows.Controls.ComboBox;
using TabControl = System.Windows.Controls.TabControl;

namespace Clockwork.Tests.Views;

[Collection("WPF")]
public class ActionTableEditorTests(WpfHost host)
{
    private static void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    [Theory] [InlineData(true)] [InlineData(false)]
    public void Owned_column_editor_works_on_a_copy_and_only_returns_confirmed_changes(bool accept) => host.Invoke(() =>
    {
        var original = ActionTableTests.Variable(); var columns = new ActionTableColumnsWindow(original.TableColumns) { ShowActivated = false, Left = -10000, Top = -10000, WindowStartupLocation = WindowStartupLocation.Manual, FlowDirection = System.Windows.FlowDirection.RightToLeft };
        Exception? failure = null;
        columns.Dispatcher.BeginInvoke(() => {
            try {
                columns.Columns[1].Caption = "Edited"; columns.Columns[3].Type = ActionValueType.Integer;
                Assert.Equal("Display name", original.TableColumns![1].Caption); Assert.Equal(ActionValueType.Number, original.TableColumns[3].Type);
                Assert.Equal(System.Windows.FlowDirection.LeftToRight, ((DataGridTextColumn)((DataGrid)columns.FindName("ColumnsGrid")).Columns[0]).ElementStyle.Setters.OfType<Setter>().Single().Value);
                if (accept) Click((Button)columns.FindName("SaveColumnsButton")); else columns.Close();
            } catch (Exception error) { failure = error; columns.Close(); }
        }, DispatcherPriority.ApplicationIdle);
        Assert.Equal(accept, columns.ShowDialog() == true); if (failure != null) throw failure;
        Assert.Equal("Display name", original.TableColumns![1].Caption);
        if (accept) { original.TableColumns = columns.Columns; using var initialized = ActionTables.Create(original); Assert.Equal("Edited", initialized.Columns["name"]!.Caption); Assert.Equal(typeof(long), initialized.Columns["price"]!.DataType); }
    });
    [Fact]
    public void An_invalid_formula_is_shown_without_closing_and_can_be_corrected() => host.Invoke(() =>
    {
        var columns = new ActionTableColumnsWindow(ActionTableTests.Variable().TableColumns) { ShowActivated = false, Left = -10000, Top = -10000, WindowStartupLocation = WindowStartupLocation.Manual };
        Exception? failure = null;
        columns.Dispatcher.BeginInvoke(() => {
            try {
                columns.Columns[2].Expression = "missing * 2"; Click((Button)columns.FindName("SaveColumnsButton"));
                Assert.True(columns.IsVisible); Assert.NotEmpty(((TextBlock)columns.FindName("ErrorText")).Text);
                columns.Columns[2].Expression = "price * 3"; Click((Button)columns.FindName("SaveColumnsButton"));
            } catch (Exception error) { failure = error; columns.Close(); }
        }, DispatcherPriority.ApplicationIdle);
        Assert.True(columns.ShowDialog()); if (failure != null) throw failure;
    });
    [Fact]
    public void Table_schema_survives_editor_confirmation_library_reload_and_trial_without_persisting_rows() => host.Invoke(() =>
    {
        var original = new ActionProgram { Variables = [ActionTableTests.Variable(), new() { Name = "text" }] };
        var seed = ActionModules.Create(ActionAssignment.Key); seed.Inputs["input"].Value = "$= {table}.Rows.Add(new object[] { null, \"draft\", null, 3d }).Table.Rows.Count"; original.Steps = [seed];
        var editor = new ActionProgramWindow(original) { ShowActivated = false, Left = -10000, Top = -10000 }; Exception? failure = null;
        editor.Dispatcher.BeginInvoke(() => {
            try {
                var grid = (DataGrid)editor.FindName("VariablesGrid"); grid.SelectedItem = editor.Program.Variables[0];
                ((TabControl)editor.FindName("ProgramTabs")).SelectedIndex = 1; editor.UpdateLayout();
                editor.Dispatcher.Invoke(() => { }, DispatcherPriority.ContextIdle);
                Assert.True(((Button)editor.FindName("TableSettingsButton")).IsEnabled);
                grid.SelectedItem = editor.Program.Variables[1]; editor.Dispatcher.Invoke(() => { }, DispatcherPriority.ContextIdle); Assert.False(((Button)editor.FindName("TableSettingsButton")).IsEnabled);
                grid.CurrentCell = new DataGridCellInfo(editor.Program.Variables[1], grid.Columns[1]); Assert.True(grid.BeginEdit()); editor.UpdateLayout();
                var picker = Assert.IsType<ComboBox>(grid.Columns[1].GetCellContent(editor.Program.Variables[1])); picker.SelectedValue = ActionValueType.Table;
                Assert.True(grid.CommitEdit(DataGridEditingUnit.Cell, true)); editor.Dispatcher.Invoke(() => { }, DispatcherPriority.ContextIdle);
                Assert.Equal(ActionValueType.Table, editor.Program.Variables[1].Type); Assert.True(((Button)editor.FindName("TableSettingsButton")).IsEnabled);
                editor.Program.Variables[0].TableColumns![1].Caption = "Draft caption";
                var trial = ActionFlowRunner.Run(editor.Program, new() { OpenUrl = _ => { } }); Assert.True(trial.Completed, trial.Failure?.Error); Assert.Single(Assert.IsType<DataTable>(trial.Variables["table"]).Rows);
                Assert.Equal("Display name", original.Variables[0].TableColumns![1].Caption);
                typeof(ActionProgramWindow).GetMethod("SaveProgram", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(editor, [editor, new RoutedEventArgs()]);
            } catch (Exception error) { failure = error; editor.Close(); }
        }, DispatcherPriority.ApplicationIdle);
        Assert.True(editor.ShowDialog()); if (failure != null) throw failure;
        string temporary = Path.GetFullPath(Path.GetTempPath()), directory = Path.Combine(temporary, "cw-table-editor-" + Guid.NewGuid().ToString("N"));
        try {
            Directory.CreateDirectory(directory); var library = new ActionLibrary(Path.Combine(directory, ActionLibrary.FileName)); var action = new ActionDefinition { Name = "table", Content = editor.Program }; library.Save(new() { Actions = [action] });
            var loaded = new ActionLibrary(Path.Combine(directory, ActionLibrary.FileName)).Document; var program = Assert.IsType<ActionProgram>(loaded.Resolve(action.Id).Content);
            using var initial = ActionTables.Create(program.Variables[0]); Assert.Empty(initial.Rows); Assert.Equal("Draft caption", initial.Columns["name"]!.Caption);
            var result = ActionFlowRunner.Run(program, new() { OpenUrl = _ => { } }); Assert.True(result.Completed, result.Failure?.Error); Assert.Single(Assert.IsType<DataTable>(result.Variables["table"]).Rows);
        } finally {
            string full = Path.GetFullPath(directory); if (!full.StartsWith(temporary, StringComparison.OrdinalIgnoreCase) || !Path.GetFileName(full).StartsWith("cw-table-editor-", StringComparison.Ordinal)) throw new InvalidOperationException("unexpected test directory");
            if (Directory.Exists(full)) Directory.Delete(full, true);
        }
    });
}
