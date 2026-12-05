using System.Text.Encodings.Web;
using System.Text.Json;
using System.Windows;
using System.Windows.Input;
using Clockwork.Core;
using Clockwork.I18n;
using Clockwork.Native;

namespace Clockwork.Views;

public partial class ActionDataWindow : Window
{
    private readonly ActionStateValues _values;
    private readonly string _actionId;
    private readonly string _name;
    private readonly Action<string> _openFile;
    private readonly Func<bool> _shift;
    internal ActionDataWindow(string name, string actionId, ActionStateValues values, Action<string> openFile, Func<bool>? shift = null)
    {
        InitializeComponent(); DarkWindow.Apply(this); WindowSizing.FitToWorkArea(this);
        _name = name; _actionId = actionId; _values = values; _openFile = openFile;
        _shift = shift ?? (() => (Keyboard.Modifiers & ModifierKeys.Shift) != 0);
        ActionName.Text = name + " [" + actionId + "]"; Title = Strings.Get("Action_Data") + " · " + name;
        FilePath.Text = values.SourcePath ?? "";
        RefreshData(this, new());
    }
    private void RefreshData(object sender, RoutedEventArgs e)
    {
        try
        {
            var snapshot = _values.Snapshot(_actionId);
            DataText.Text = JsonSerializer.Serialize(snapshot.OrderBy(item => item.Key, StringComparer.Ordinal).ToDictionary(item => item.Key, item => item.Value),
                new JsonSerializerOptions { WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping });
            DeleteDataButton.IsEnabled = snapshot.Count > 0;
            StatusText.Text = snapshot.Count == 0 ? Strings.Get("Action_DataEmpty") : "";
        }
        catch (Exception error) { DeleteDataButton.IsEnabled = false; ShowError(error); }
    }
    private void DeleteData(object sender, RoutedEventArgs e)
    {
        try
        {
            if (_shift()) { _openFile(_values.FileForEditing()); return; }
            if (!BrandDialog.ConfirmDelete(this, _name + " [" + _actionId + "] · " + Strings.Get("Action_Data"))) return;
            _values.DeleteAction(_actionId);
            RefreshData(this, new());
        }
        catch (Exception error) { ShowError(error); }
    }
    private void ShowError(Exception error) => StatusText.Text = Strings.Lf("Mark_Exception", error.Message);
}
