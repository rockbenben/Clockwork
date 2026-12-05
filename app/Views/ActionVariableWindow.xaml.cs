using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Clockwork.Core;
using Clockwork.I18n;
using Clockwork.Native;

namespace Clockwork.Views;

public partial class ActionVariableWindow : Window
{
    internal sealed record Choice(ActionValueType Key, string Label)
    {
        public override string ToString() => Label;
    }
    internal static Choice[] TypeItems => new[] { ActionValueType.Text, ActionValueType.Boolean, ActionValueType.Number, ActionValueType.Integer,
        ActionValueType.DateTime, ActionValueType.List, ActionValueType.Dictionary, ActionValueType.Image, ActionValueType.Table, ActionValueType.Any, ActionValueType.Specified }
        .Select(type => new Choice(type, Strings.Get(type switch {
        ActionValueType.Text => "Flow_Text", ActionValueType.Boolean => "Flow_Boolean", ActionValueType.Number => "Flow_Number",
        ActionValueType.List => "Flow_List", ActionValueType.Integer => "Flow_Integer", ActionValueType.DateTime => "Flow_DateTime",
        ActionValueType.Dictionary => "Flow_Dictionary", ActionValueType.Image => "Flow_Image", ActionValueType.Table => "Flow_Table",
        ActionValueType.Specified => "Flow_SpecifiedType", _ => "Flow_Any",
    }))).ToArray();
    internal static Action<ActionVariableWindow>? Rehearse;
    private readonly ActionVariable _draft;
    private readonly bool _readOnly;
    private readonly Action<ActionVariable>? _save;
    private readonly Func<IEnumerable<ActionVariable>> _preceding;
    private bool _loading = true;
    public ActionVariableWindow(ActionVariable? variable = null, bool subprogram = false, bool readOnly = false,
        Action<ActionVariable>? save = null, Func<IEnumerable<ActionVariable>>? preceding = null)
    {
        InitializeComponent(); DarkWindow.Apply(this); WindowSizing.FitToWorkArea(this);
        _draft = ConfigStore.DeepClone(variable ?? new()); _readOnly = readOnly; _save = save; _preceding = preceding ?? (() => []);
        NameBox.Text = _draft.Name; TypePicker.ItemsSource = TypeItems; TypePicker.SelectedValue = _draft.Type;
        DefaultBox.Text = _draft.DefaultValue; CSharpBox.Text = _draft.CSharpType; StateCheck.IsChecked = _draft.IsState;
        InputCheck.IsChecked = _draft.IsInput; OutputCheck.IsChecked = _draft.IsOutput;
        PortsPanel.Visibility = subprogram ? Visibility.Visible : Visibility.Collapsed;
        NameBox.IsReadOnly = DefaultBox.IsReadOnly = CSharpBox.IsReadOnly = readOnly; TypePicker.IsEnabled = !readOnly;
        InputCheck.IsEnabled = OutputCheck.IsEnabled = !readOnly;
        if (readOnly) { SaveVariableButton.Visibility = ConfirmHint.Visibility = Visibility.Collapsed; CloseVariableButton.Content = Strings.Get("Btn_Close"); }
        else ActionExpressionCompletion.Attach(DefaultBox, _preceding);
        _loading = false; UpdateType(); SourceInitialized += (_, _) => CapBody(); SizeChanged += (_, _) => CapBody();
        if (Rehearse != null) { ShowActivated = false; WindowStartupLocation = WindowStartupLocation.Manual; Left = -32000; }
        Loaded += (_, _) => { if (Rehearse != null) Dispatcher.BeginInvoke(() => Rehearse?.Invoke(this), DispatcherPriority.ApplicationIdle); };
    }
    private void CapBody() => BodyScroll.MaxHeight = Math.Max(60, MaxHeight - 180);
    private void ChangeType(object sender, SelectionChangedEventArgs e) { if (!_loading) UpdateType(); }
    private void UpdateType()
    {
        var type = TypePicker.SelectedValue is ActionValueType selected ? selected : ActionValueType.Text;
        CSharpPanel.Visibility = type is ActionValueType.Any or ActionValueType.Specified ? Visibility.Visible : Visibility.Collapsed;
        CSharpHint.Text = Strings.Get(type == ActionValueType.Any ? "Flow_CSharpTypeHintPrompt" : "Flow_CSharpTypePrompt");
        TableButton.Visibility = type == ActionValueType.Table ? Visibility.Visible : Visibility.Collapsed;
        bool state = type is not (ActionValueType.Any or ActionValueType.Specified or ActionValueType.Image or ActionValueType.Table);
        StateCheck.IsEnabled = !_readOnly && state;
        if (!_readOnly && !state) StateCheck.IsChecked = false;
    }
    private void EditTable(object sender, RoutedEventArgs e)
    {
        var editor = new ActionTableColumnsWindow(_draft.TableColumns, _readOnly) { Owner = this };
        if (editor.ShowDialog() == true && !_readOnly) _draft.TableColumns = editor.Columns;
    }
    private void SaveVariable(object sender, RoutedEventArgs e)
    {
        if (_readOnly) return;
        try
        {
            var candidate = ConfigStore.DeepClone(_draft); candidate.Name = NameBox.Text;
            candidate.Type = TypePicker.SelectedValue is ActionValueType type ? type : throw ActionModules.Invalid(Strings.Get("Flow_Type"));
            candidate.DefaultValue = DefaultBox.Text; candidate.CSharpType = CSharpBox.Text;
            candidate.IsState = StateCheck.IsChecked == true; candidate.IsInput = InputCheck.IsChecked == true; candidate.IsOutput = OutputCheck.IsChecked == true;
            if (candidate.Type == ActionValueType.Any && string.IsNullOrWhiteSpace(candidate.CSharpType)) candidate.CSharpType = "";
            if (candidate.Type == ActionValueType.Any && candidate.CSharpType.Length > 0)
                ActionSpecifiedType.ValidateSyntax(new() { Name = candidate.Name, Type = ActionValueType.Specified, CSharpType = candidate.CSharpType });
            if (_save != null) _save(candidate);
            else ActionProgramValidator.Validate(new() { Variables = [.. _preceding().Select(ConfigStore.DeepClone), candidate] });
            DialogResult = true;
        }
        catch (Exception error) { ErrorText.Text = StepHelpers.Ellipsis(error.Message, 2000); }
    }
}
