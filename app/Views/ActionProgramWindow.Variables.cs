using System.Windows.Controls;
using System.Windows.Threading;
using Clockwork.Core;
using Clockwork.I18n;
using TextBox = System.Windows.Controls.TextBox;
using Button = System.Windows.Controls.Button;

namespace Clockwork.Views;

public partial class ActionProgramWindow
{
    private void SelectSidebarVariable(object sender, SelectionChangedEventArgs e) => RefreshSidebarVariableCommands();
    private void RefreshSidebarVariableCommands()
    {
        AddSidebarVariableButton.IsEnabled = !_debugRunning;
        EditSidebarVariableButton.IsEnabled = SidebarVariables.SelectedItem is ActionVariable;
        DeleteSidebarVariableButton.IsEnabled = !_debugRunning && SidebarVariables.SelectedItem is ActionVariable;
    }
    private void AddSidebarVariable(object sender, System.Windows.RoutedEventArgs e)
    { if (!_debugRunning) EditStepVariable(null); }
    private void EditSidebarVariable(object sender, System.Windows.RoutedEventArgs e)
    { if (SidebarVariables.SelectedItem is ActionVariable variable) EditStepVariable(variable); }
    private void EditSidebarVariableByDoubleClick(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        if (e.OriginalSource is System.Windows.DependencyObject source
            && ItemsControl.ContainerFromElement(SidebarVariables, source) is ListBoxItem)
            EditSidebarVariable(sender, e);
    }
    private void DeleteSidebarVariable(object sender, System.Windows.RoutedEventArgs e)
    {
        if (_debugRunning || SidebarVariables.SelectedItem is not ActionVariable variable) return;
        if (!VariablesGrid.CommitEdit(DataGridEditingUnit.Cell, true) || !VariablesGrid.CommitEdit(DataGridEditingUnit.Row, true)) return;
        int index = _variables.IndexOf(variable);
        _variables.Remove(variable);
        SidebarVariables.SelectedItem = _variables.Count == 0 ? null : _variables[Math.Min(index, _variables.Count - 1)];
        RefreshTree(Selected?.Step);
    }
    private ActionVariable? EditStepVariable(ActionVariable? variable, ActionVariable? receiver = null)
    {
        if (!_debugRunning && (!VariablesGrid.CommitEdit(DataGridEditingUnit.Cell, true) || !VariablesGrid.CommitEdit(DataGridEditingUnit.Row, true))) return null;
        ActionVariable? accepted = null;
        var editor = new ActionVariableWindow(variable ?? receiver, _isSubprogram, _debugRunning,
            candidate => {
                if (_debugRunning) throw ActionModules.Invalid(Strings.Get("Debug_Title"));
                var changed = ActionVariableEditing.Change(Program, variable, candidate, Definitions, PublicDefinitions);
                accepted = changed;
                if (variable == null) _variables.Add(changed);
                SidebarVariables.SelectedItem = changed;
                SidebarVariables.Items.Refresh();
                VariablesGrid.Items.Refresh(); RefreshTree(Selected?.Step); UpdateTableSettings();
            }, () => _variables.TakeWhile(item => !ReferenceEquals(item, variable))) { Owner = ParameterOwner };
        if (receiver != null) editor.TypePicker.IsEnabled = false;
        return editor.ShowDialog() == true ? accepted : null;
    }
    private void EditCSharpType(object sender, System.Windows.RoutedEventArgs e)
    {
        if (_debugRunning || !VariablesGrid.CommitEdit(DataGridEditingUnit.Cell, true) || !VariablesGrid.CommitEdit(DataGridEditingUnit.Row, true)
            || VariablesGrid.SelectedItem is not ActionVariable { Type: ActionValueType.Specified or ActionValueType.Any } variable) return;
        string draft = variable.CSharpType;
        while (true)
        {
            string? candidate = BrandDialog.Ask(this, Strings.Get("Flow_CSharpType"), Strings.Get(variable.Type == ActionValueType.Any ? "Flow_CSharpTypeHintPrompt" : "Flow_CSharpTypePrompt"), draft, System.Windows.FlowDirection.LeftToRight);
            if (candidate == null) return;
            if (variable.Type == ActionValueType.Any && string.IsNullOrWhiteSpace(candidate)) candidate = "";
            try
            {
                if (variable.Type == ActionValueType.Specified || !string.IsNullOrWhiteSpace(candidate))
                    ActionSpecifiedType.ValidateSyntax(new() { Name = variable.Name, Type = ActionValueType.Specified, CSharpType = candidate });
                variable.CSharpType = candidate; UpdateTableSettings(); return;
            }
            catch (Exception error) { draft = candidate; BrandDialog.Warn(this, Title, error.Message); }
        }
    }
    private void PrepareVariableDefault(object? sender, DataGridPreparingCellForEditEventArgs e)
    {
        if (e.Column == VariableDefaultColumn && e.EditingElement is TextBox field && e.Row.Item is ActionVariable variable)
            ActionExpressionCompletion.Attach(field, () => _variables.TakeWhile(item => !ReferenceEquals(item, variable)));
    }
    private void CommitVariableEdit(object? sender, DataGridCellEditEndingEventArgs e)
    {
        if (e.EditAction != DataGridEditAction.Commit) return;
        if (e.Column == VariableNameColumn && e.Row.Item is ActionVariable variable && e.EditingElement is TextBox field)
        {
            if (_debugRunning) { e.Cancel = true; return; }
            try
            {
                ActionVariableEditing.Rename(Program, variable, field.Text, Definitions, PublicDefinitions);
                field.GetBindingExpression(TextBox.TextProperty)?.UpdateTarget();
                Dispatcher.BeginInvoke(() => RefreshTree(Selected?.Step), DispatcherPriority.DataBind);
            }
            catch (Exception error)
            {
                e.Cancel = true;
                BrandDialog.Warn(this, Title, error.Message);
            }
        }
        Dispatcher.BeginInvoke(UpdateTableSettings, DispatcherPriority.DataBind);
    }
}
