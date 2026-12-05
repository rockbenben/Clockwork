using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using System.Reflection;
using System.IO;
using Clockwork.Core;
using Clockwork.Views;
using DataGrid = System.Windows.Controls.DataGrid;
using TabControl = System.Windows.Controls.TabControl;
using TextBox = System.Windows.Controls.TextBox;
using ComboBox = System.Windows.Controls.ComboBox;

namespace Clockwork.Tests.Views;

[Collection("WPF")]
public sealed class ActionVariableRenameEditorTests(WpfHost host)
{
    [Fact]
    public void A_new_row_can_be_named_then_cancelled_without_keeping_a_phantom_declaration()
    {
        host.Invoke(() =>
        {
            var editor = Editor(Seed());
            try
            {
                editor.Show(); ((TabControl)editor.FindName("ProgramTabs")).SelectedIndex = 1; editor.UpdateLayout();
                var grid = (DataGrid)editor.FindName("VariablesGrid");
                var view = (System.ComponentModel.IEditableCollectionView)grid.Items;
                var variable = Assert.IsType<ActionVariable>(view.AddNew());
                Assert.Contains(variable, editor.Program.Variables);
                grid.SelectedItem = variable; grid.CurrentCell = new DataGridCellInfo(variable, grid.Columns[0]); editor.UpdateLayout();
                Assert.True(grid.BeginEdit()); editor.UpdateLayout();
                Assert.IsType<TextBox>(grid.Columns[0].GetCellContent(variable)).Text = "newCount";
                Assert.True(grid.CommitEdit(DataGridEditingUnit.Cell, true)); Assert.Equal("newCount", variable.Name);
                Assert.Empty(editor.Program.Steps[0].Inputs["stopIfFail"].Variable);
                Assert.True(grid.CancelEdit(DataGridEditingUnit.Row));
                Assert.DoesNotContain(variable, editor.Program.Variables); Assert.Equal(2, editor.Program.Variables.Count);
            }
            finally { editor.Close(); }
        });
    }

    private static ActionProgram Seed()
    {
        var assign = ActionModules.Create(ActionAssignment.Key); assign.Inputs["input"].Variable = "n"; assign.Outputs["output"] = "n";
        return new() { Variables = [new() { Name = "n", Type = ActionValueType.Integer, DefaultValue = "2" },
            new() { Name = "copy", Type = ActionValueType.Integer, DefaultValue = "$= {n} + 1" }], Steps = [assign] };
    }
    private static ActionProgramWindow Editor(ActionProgram program) => new(program) { ShowActivated = false,
        WindowStartupLocation = WindowStartupLocation.Manual, Left = -10000 };
    private static (DataGrid Grid, TextBox Field) EditName(ActionProgramWindow editor, string name)
    {
        ((TabControl)editor.FindName("ProgramTabs")).SelectedIndex = 1; editor.UpdateLayout();
        var grid = (DataGrid)editor.FindName("VariablesGrid"); var variable = editor.Program.Variables[0];
        grid.SelectedItem = variable; grid.CurrentCell = new DataGridCellInfo(variable, grid.Columns[0]);
        Assert.True(grid.BeginEdit()); editor.UpdateLayout();
        var field = Assert.IsType<TextBox>(grid.Columns[0].GetCellContent(variable)); field.Text = name;
        return (grid, field);
    }

    [Fact]
    public void Cancelling_the_name_cell_leaves_the_declaration_and_all_references_unchanged()
    {
        host.Invoke(() =>
        {
            var editor = Editor(Seed());
            try
            {
                editor.Show(); var (grid, _) = EditName(editor, "count");
                Assert.Equal("n", editor.Program.Variables[0].Name);
                Assert.True(grid.CancelEdit(DataGridEditingUnit.Cell));
                Assert.Equal("n", editor.Program.Variables[0].Name);
                Assert.Equal("$= {n} + 1", editor.Program.Variables[1].DefaultValue);
                Assert.Equal("n", editor.Program.Steps[0].Inputs["input"].Variable);
            }
            finally { editor.Close(); }
        });
    }

    [Fact]
    public void Confirmed_renames_refresh_other_default_rows_and_parameter_choices()
    {
        host.Invoke(() =>
        {
            var editor = Editor(Seed());
            try
            {
                editor.Show(); var (grid, _) = EditName(editor, "count");
                Assert.True(grid.CommitEdit(DataGridEditingUnit.Cell, true)); editor.UpdateLayout();
                var display = Assert.IsType<TextBlock>(grid.Columns[2].GetCellContent(editor.Program.Variables[1]));
                Assert.Equal("$= {count} + 1", display.Text);
                ((TabControl)editor.FindName("ProgramTabs")).SelectedIndex = 0;
                editor.Dispatcher.Invoke(() => { }, DispatcherPriority.ContextIdle);
                var source = ((StackPanel)editor.FindName("ParameterPanel")).Children.OfType<ComboBox>().Single(c => Equals(c.Tag, "input"));
                Assert.Equal("count", source.SelectedValue);
                Assert.Contains(source.Items.Cast<object>(), item => item.ToString() == "count");
                Assert.DoesNotContain(source.Items.Cast<object>(), item => item.ToString() == "n");
            }
            finally { editor.Close(); }
        });
    }

    [Fact]
    public void A_duplicate_name_warns_without_changing_the_draft_and_the_same_cell_can_be_corrected()
    {
        host.Invoke(() =>
        {
            var editor = Editor(Seed());
            try
            {
                editor.Show(); var (grid, field) = EditName(editor, "copy");
                editor.Dispatcher.BeginInvoke(() => System.Windows.Application.Current.Windows.OfType<BrandDialog>().Single(w => w.Owner == editor).Close(), DispatcherPriority.ApplicationIdle);
                Assert.False(grid.CommitEdit(DataGridEditingUnit.Cell, true));
                Assert.Equal("n", editor.Program.Variables[0].Name); Assert.Equal("n", editor.Program.Steps[0].Outputs["output"]);
                field.Text = "count"; Assert.True(grid.CommitEdit(DataGridEditingUnit.Cell, true));
                Assert.Equal("count", editor.Program.Variables[0].Name); Assert.Equal("count", editor.Program.Steps[0].Outputs["output"]);
            }
            finally { editor.Close(); }
        });
    }

    [Fact]
    public void A_renamed_draft_survives_actual_save_reload_and_execution()
    {
        var directory = Path.Combine(Path.GetTempPath(), "cw-variable-rename-editor-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(directory);
        try
        {
            host.Invoke(() =>
            {
                var original = Seed(); var editor = Editor(original); Exception? failure = null;
                editor.Dispatcher.BeginInvoke(() =>
                {
                    try
                    {
                        var (grid, _) = EditName(editor, "count"); Assert.True(grid.CommitEdit(DataGridEditingUnit.Cell, true));
                        editor.GetType().GetMethod("SaveProgram", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(editor, [editor, new RoutedEventArgs()]);
                    }
                    catch (Exception error) { failure = error; editor.Close(); }
                }, DispatcherPriority.ApplicationIdle);
                Assert.True(editor.ShowDialog()); Assert.Null(failure); Assert.Equal("n", original.Variables[0].Name);
                var definition = new ActionDefinition { Name = "renamed", Content = editor.Program };
                var path = Path.Combine(directory, ActionLibrary.FileName); new ActionLibrary(path).Save(new() { Actions = [definition] });
                var library = new ActionLibrary(path).Document;
                var result = new ActionRuntime().Run(library.Resolve(definition.Id), new() { OpenUrl = _ => Assert.Fail("pure renamed draft") }, library);
                Assert.True(result.Completed, result.Failure?.Error); Assert.Equal(2L, result.Variables["count"]); Assert.Equal(3L, result.Variables["copy"]);
            });
        }
        finally { foreach (var path in Directory.EnumerateFiles(directory)) File.Delete(path); Directory.Delete(directory); }
    }

    [Fact]
    public void Committing_a_variable_name_updates_the_existing_input_and_output_bindings()
    {
        host.Invoke(() =>
        {
            var assign = ActionModules.Create(ActionAssignment.Key);
            assign.Inputs["input"].Variable = "n"; assign.Outputs["output"] = "n";
            var program = new ActionProgram { Variables = [new() { Name = "n", Type = ActionValueType.Integer, DefaultValue = "2" }], Steps = [assign] };
            var editor = new ActionProgramWindow(program) { ShowActivated = false,
                WindowStartupLocation = WindowStartupLocation.Manual, Left = -10000 };
            try
            {
                editor.Show(); ((TabControl)editor.FindName("ProgramTabs")).SelectedIndex = 1; editor.UpdateLayout();
                var grid = (DataGrid)editor.FindName("VariablesGrid"); var variable = editor.Program.Variables[0];
                grid.SelectedItem = variable; grid.CurrentCell = new DataGridCellInfo(variable, grid.Columns[0]);
                Assert.True(grid.BeginEdit()); editor.UpdateLayout();
                var field = Assert.IsType<TextBox>(grid.Columns[0].GetCellContent(variable)); field.Text = "count";
                Assert.True(grid.CommitEdit(DataGridEditingUnit.Cell, true));
                editor.Dispatcher.Invoke(() => { }, DispatcherPriority.ContextIdle);
                Assert.Equal("count", variable.Name);
                Assert.Equal("count", editor.Program.Steps[0].Inputs["input"].Variable);
                Assert.Equal("count", editor.Program.Steps[0].Outputs["output"]);
                var result = ActionFlowRunner.Run(editor.Program, new() { OpenUrl = _ => Assert.Fail("pure variable edit") });
                Assert.True(result.Completed, result.Failure?.Error); Assert.Equal(2L, result.Variables["count"]);
                Assert.Equal("n", program.Variables[0].Name); Assert.Equal("n", program.Steps[0].Outputs["output"]);
            }
            finally { editor.Close(); }
        });
    }
}
