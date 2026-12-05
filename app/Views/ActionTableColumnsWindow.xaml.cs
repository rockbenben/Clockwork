using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using Clockwork.Core;
using Clockwork.I18n;
using Clockwork.Native;

namespace Clockwork.Views;

public partial class ActionTableColumnsWindow : Window
{
    private sealed record Choice(ActionValueType Key, string Label);
    private readonly ObservableCollection<ActionTableColumn> _columns;
    private readonly bool _readOnly;
    public List<ActionTableColumn> Columns => _columns.ToList();
    public ActionTableColumnsWindow(IReadOnlyList<ActionTableColumn>? columns, bool readOnly = false)
    {
        InitializeComponent(); DarkWindow.Apply(this); WindowSizing.FitToWorkArea(this);
        _columns = new(ConfigStore.DeepClone(columns?.ToList() ?? [])); ColumnsGrid.ItemsSource = _columns;
        _readOnly = readOnly;
        if (readOnly) { ColumnsGrid.IsReadOnly = true; ColumnsGrid.CanUserAddRows = ColumnsGrid.CanUserDeleteRows = false; SaveColumnsButton.Visibility = Visibility.Collapsed; CloseColumnsButton.Content = Strings.Get("Btn_Close"); }
        ColumnTypePicker.ItemsSource = ActionTables.ColumnTypes.Select(type => new Choice(type, Strings.Get(type switch {
            ActionValueType.Text => "Flow_Text", ActionValueType.Integer => "Flow_Integer", ActionValueType.Number => "Flow_Number",
            ActionValueType.Boolean => "Flow_Boolean", ActionValueType.DateTime => "Flow_DateTime", _ => "Flow_Any",
        }))).ToArray();
    }
    private void SaveColumns(object sender, RoutedEventArgs e)
    {
        if (_readOnly) return;
        if (!ColumnsGrid.CommitEdit(DataGridEditingUnit.Cell, true) || !ColumnsGrid.CommitEdit(DataGridEditingUnit.Row, true)) return;
        try { using var table = ActionTables.Create(new() { Name = "table", Type = ActionValueType.Table, TableColumns = Columns }); DialogResult = true; }
        catch (Exception error) { ErrorText.Text = StepHelpers.Ellipsis(error.Message, 2000); }
    }
}
