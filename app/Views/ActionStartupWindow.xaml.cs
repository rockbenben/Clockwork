using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using Clockwork.Core;
using Clockwork.I18n;
using Clockwork.Native;
using Clockwork.ViewModels;
using CheckBox = System.Windows.Controls.CheckBox;

namespace Clockwork.Views;

public partial class ActionStartupWindow : Window
{
    private sealed class Row(ActionStartupTrigger entry, ActionLibraryDocument document) : ObservableObject
    {
        public ActionStartupTrigger Entry { get; } = entry;
        public string Delay { get; set; } = entry.DelayMs.ToString(CultureInfo.InvariantCulture);
        public string AfterDelay { get; set; } = entry.AfterDelayMs.ToString(CultureInfo.InvariantCulture);
        public string Before { get; set; } = entry.TimeRule?.Before?.ToString("HH:mm", CultureInfo.InvariantCulture) ?? "";
        public string After { get; set; } = entry.TimeRule?.After?.ToString("HH:mm", CultureInfo.InvariantCulture) ?? "";
        public List<int> Days { get; set; } = entry.TimeRule?.Days.ToList() ?? [];
        public string Summary => string.Join(" · ", new[] {
            Entry.Snapshot?.Name ?? document.Actions.FirstOrDefault(a => a.Id == Entry.ActionId)?.Name ?? Strings.Get("Flow_StartupTarget"),
            Entry.InputParameter, Delay == "0" ? "" : Strings.Lf("Startup_BeforeDelayValue", Delay, Strings.Get("Unit_Ms")),
            AfterDelay == "0" ? "" : Strings.Lf("Startup_AfterDelayValue", AfterDelay, Strings.Get("Unit_Ms"))
        }.Where(value => !string.IsNullOrWhiteSpace(value)));
        public void RefreshSummary() => OnPropertyChanged(nameof(Summary));
    }

    private readonly List<Row> _rows;
    private readonly List<CheckBox> _weekdays = [];
    private Row? _selected;
    private bool _refreshing = true;
    public ActionLibraryDocument Document { get; }
    internal string? SelectedEntryId => _selected?.Entry.Id;
    private readonly Action<ActionLibraryDocument>? _save;
    private readonly string? _initialAction;

    public ActionStartupWindow(ActionLibraryDocument document, string? selectedId = null, Action<ActionLibraryDocument>? save = null,
        string? actionId = null, bool addEntry = false, ActionDefinition? directAction = null)
    {
        InitializeComponent(); DarkWindow.Apply(this); WindowSizing.FitToWorkArea(this, fitWidth: true);
        for (int day = 1; day <= 7; day++)
        {
            var check = new CheckBox { Content = Strings.Get("Day_" + day), Style = (Style)FindResource("WeekdayPillCheckBox") };
            _weekdays.Add(check);
            Weekdays.Children.Add(check);
        }
        Document = ConfigStore.DeepClone(document); _save = save; _initialAction = actionId;
        _rows = Document.StartupTriggers.Select(entry => new Row(entry, Document)).ToList();
        ActionPicker.ItemsSource = Document.Actions;
        AddButton.IsEnabled = Document.Actions.Count > 0;
        CommandBindings.Add(new System.Windows.Input.CommandBinding(System.Windows.Input.ApplicationCommands.Save,
            (_, _) => SaveStartup(this, new RoutedEventArgs())));
        InputBindings.Add(new System.Windows.Input.KeyBinding(System.Windows.Input.ApplicationCommands.Save,
            System.Windows.Input.Key.S, System.Windows.Input.ModifierKeys.Control));
        var selected = _rows.FirstOrDefault(row => row.Entry.Id == selectedId)
            ?? _rows.FirstOrDefault(row => row.Entry.ActionId == actionId);
        if (directAction != null && directAction.Content is not ActionProgram)
        {
            selected = MakeDirectDraft(directAction);
            _rows.Add(selected);
        }
        else if (directAction == null && addEntry && Document.Actions.Count > 0) selected = AppendDraft();
        RefreshRows(selected);
        Loaded += (_, _) => {
            ActionReferencesWindow.SetDraftHint(this, DraftHint);
            if (_save != null) SaveButton.Content = Strings.Get("Script_SaveClose");
            if (directAction?.Content is ActionProgram)
                Dispatcher.BeginInvoke(() => { if (IsLoaded && !AddDirectDraft(directAction)) Close(); });
            else if (directAction != null) FocusDirect();
            else if (addEntry && _selected != null) ActionPicker.Focus();
        };
    }

    private void Capture()
    {
        if (_selected == null || DialogResult == true) return;
        _selected.Entry.Enabled = EnabledBox.IsChecked == true;
        if (_selected.Entry.Snapshot is { } snapshot)
        {
            snapshot.Name = DirectNameBox.Text.Trim();
            if (snapshot.Content is UrlOperation url) url.Url = DirectUrlBox.Text.Trim();
            DirectLaunchEditor.Capture();
            DirectBasicEditor.Capture(); TemplateSettings.Capture();
        }
        else _selected.Entry.ActionId = ActionPicker.SelectedValue as string ?? "";
        _selected.Entry.InputParameter = ParameterBox.Text;
        _selected.Delay = DelayBox.Text;
        _selected.AfterDelay = AfterDelayBox.Text;
        _selected.Before = BeforeBox.Text;
        _selected.After = AfterBox.Text;
        _selected.Days = Enumerable.Range(1, 7).Where(day => _weekdays[day - 1].IsChecked == true).ToList();
        _selected.RefreshSummary();
    }

    private void RefreshRows(Row? selected = null)
    {
        _refreshing = true;
        StartupList.ItemsSource = _rows.ToList();
        StartupList.SelectedItem = selected ?? _rows.FirstOrDefault();
        ShowRow();
        _refreshing = false;
        if (StartupList.SelectedItem != null) StartupList.ScrollIntoView(StartupList.SelectedItem);
    }

    private void ShowRow()
    {
        var previous = _selected;
        _selected = StartupList.SelectedItem as Row;
        if (_selected != previous)
        {
            EditorScroll.ScrollToTop();
            Conditions.IsExpanded = _selected is { } row && (row.Days.Count > 0 || row.Before.Length > 0 || row.After.Length > 0);
            CommandParameter.IsExpanded = !string.IsNullOrEmpty(_selected?.Entry.InputParameter);
        }
        Editor.IsEnabled = _selected != null;
        EnabledBox.IsChecked = _selected?.Entry.Enabled ?? false;
        ActionPicker.SelectedValue = _selected?.Entry.ActionId;
        var snapshot = _selected?.Entry.Snapshot;
        SharedBody.Visibility = snapshot == null ? Visibility.Visible : Visibility.Collapsed;
        DirectBody.Visibility = snapshot == null ? Visibility.Collapsed : Visibility.Visible;
        DirectNameBox.Text = snapshot?.Name ?? "";
        DirectUrl.Visibility = snapshot?.Content is UrlOperation ? Visibility.Visible : Visibility.Collapsed;
        DirectUrlBox.Text = (snapshot?.Content as UrlOperation)?.Url ?? "";
        DirectLaunchEditor.SetOperation(snapshot?.Content as LaunchOperation);
        TemplateSettings.Show(snapshot?.Content, Document, () => { Capture(); return snapshot!; }, call => snapshot!.Content = call);
        DirectBasicEditor.SetOperation(snapshot?.Content as BasicOperation);
        EditDirectBodyButton.Visibility = snapshot?.Content is ActionProgram or ScriptOperation ? Visibility.Visible : Visibility.Collapsed;
        EditDirectBodyButton.Content = Strings.Get(snapshot?.Content is ScriptOperation ? "Script_Edit" : "Builder_EditSteps");
        ParameterBox.Text = _selected?.Entry.InputParameter ?? "";
        DelayBox.Text = _selected?.Delay ?? "0";
        AfterDelayBox.Text = _selected?.AfterDelay ?? "0";
        BeforeBox.Text = _selected?.Before ?? "";
        AfterBox.Text = _selected?.After ?? "";
        for (int day = 1; day <= 7; day++) _weekdays[day - 1].IsChecked = _selected?.Days.Contains(day) == true;
        EmptyHint.Visibility = _selected == null ? Visibility.Visible : Visibility.Collapsed;
        Editor.Visibility = _selected == null ? Visibility.Collapsed : Visibility.Visible;
        DeleteButton.IsEnabled = _selected != null;
        UpButton.IsEnabled = StartupList.SelectedIndex > 0;
        DownButton.IsEnabled = _selected != null && StartupList.SelectedIndex < _rows.Count - 1;
    }

    private void SelectStartup(object sender, SelectionChangedEventArgs e)
    {
        if (_refreshing) return;
        Capture();
        _refreshing = true;
        ShowRow();
        _refreshing = false;
    }

    private void RefreshNames(object sender, RoutedEventArgs e)
    {
        if (!_refreshing) Capture();
    }

    private void AddStartup(object sender, RoutedEventArgs e)
    {
        Capture();
        if (Document.Actions.Count == 0) return;
        RefreshRows(AppendDraft());
        ActionPicker.Focus();
    }

    private Row AppendDraft()
    {
        var action = Document.Actions.FirstOrDefault(a => a.Id == _initialAction);
        if (action == null && Document.Actions.Count == 1) action = Document.Actions[0];
        var row = new Row(new() { ActionId = action?.Id ?? "", Enabled = true }, Document);
        _rows.Add(row);
        return row;
    }

    private void AddDirect(object sender, RoutedEventArgs e)
    {
        var menu = new ContextMenu { FlowDirection = FlowDirection };
        void Create(ActionDefinition definition) => AddDirectDraft(definition);
        if (sender == BuiltinButton) ActionCreationMenu.FillBuiltins(menu, Create);
        else if (sender == TemplateButton) ActionCreationMenu.FillTemplates(menu, Document, Create);
        else ActionCreationMenu.Fill(menu, Create, Document, includeTemplates: false);
        EditorUi.OpenMenuAt((FrameworkElement)sender, menu, System.Windows.Controls.Primitives.PlacementMode.Bottom);
    }

    private Row MakeDirectDraft(ActionDefinition definition)
        => new(new() { Snapshot = ActionDefinitions.Fresh(definition), Enabled = true }, Document);

    private bool AddDirectDraft(ActionDefinition definition)
    {
        Capture();
        var row = MakeDirectDraft(definition);
        if (row.Entry.Snapshot is { Content: ActionProgram } snapshot && EditDirectDefinition(snapshot) == null)
            return false;
        _rows.Add(row);
        RefreshRows(row);
        FocusDirect();
        return true;
    }

    private void FocusDirect()
    {
        EditorScroll.ScrollToTop();
        if (DirectLaunchEditor.Operation != null) DirectLaunchEditor.TargetBox.Focus();
        else if (_selected?.Entry.Snapshot?.Content is UrlOperation) DirectUrlBox.Focus();
        else if (EditDirectBodyButton.Visibility == Visibility.Visible) EditDirectBodyButton.Focus();
        else if (_selected?.Entry.Snapshot?.Content is ActionTemplateCall) TemplateSettings.RevealSettings(focusFirst: true);
        else DirectNameBox.Focus();
    }

    private void EditDirectBody(object sender, RoutedEventArgs e)
    {
        Capture();
        if (_selected?.Entry.Snapshot is not { } snapshot) return;
        if (EditDirectDefinition(snapshot) is not { } edited) return;
        _selected.Entry.Snapshot = edited;
        RefreshRows(_selected);
    }

    private ActionDefinition? EditDirectDefinition(ActionDefinition snapshot)
    {
        var document = ConfigStore.DeepClone(Document);
        document.StartupTriggers.RemoveAll(entry => entry.Snapshot?.Id == snapshot.Id);
        document.Actions.Add(snapshot);
        if (snapshot.Content is ActionProgram program)
        {
            var editor = new ActionProgramWindow(program, new(document, snapshot.Id, CanEditPublicSubprograms: false))
                { Owner = this, ShowActivated = ShowActivated };
            if (editor.ShowDialog() != true) return null;
            snapshot.Content = editor.Program;
            editor.CopyActionSettingsTo(snapshot);
        }
        else if (snapshot.Content is ScriptOperation)
        {
            ActionScriptRunner? runner = System.Windows.Application.Current is App app ? app.RunLibraryScriptDraft : null;
            var editor = new ActionScriptWindow(snapshot, document, runner) { Owner = this };
            return editor.ShowDialog() == true ? editor.Definition : null;
        }
        return snapshot;
    }

    private void DeleteStartup(object sender, RoutedEventArgs e)
    {
        Capture();
        if (_selected == null || !BrandDialog.ConfirmDelete(this, _selected.Summary)) return;
        _rows.Remove(_selected); RefreshRows();
    }

    private void Move(int offset)
    {
        Capture();
        if (_selected == null) return;
        int index = _rows.IndexOf(_selected), next = index + offset;
        if (next < 0 || next >= _rows.Count) return;
        (_rows[index], _rows[next]) = (_rows[next], _rows[index]); RefreshRows(_selected);
    }
    private void MoveUp(object sender, RoutedEventArgs e) => Move(-1);
    private void MoveDown(object sender, RoutedEventArgs e) => Move(1);

    private void SaveStartup(object sender, RoutedEventArgs e)
    {
        Capture();
        try
        {
            foreach (var row in _rows)
            {
                if (row.Entry.Snapshot is { } snapshot)
                {
                    try
                    {
                        ActionDefinitions.ValidateMetadata(snapshot);
                        ActionMenu.Parse(snapshot.MenuDefinition);
                        ActionLibraryDocument.ValidateContent(snapshot.Content, Document.PublicSubprograms, Document);
                    }
                    catch
                    {
                        RefreshRows(row);
                        if (string.IsNullOrWhiteSpace(snapshot.Name)) DirectNameBox.Focus();
                        else FocusDirect();
                        throw;
                    }
                }
                else if (string.IsNullOrEmpty(row.Entry.ActionId))
                {
                    RefreshRows(row);
                    ActionPicker.Focus();
                    throw new InvalidDataException(Strings.Get("Flow_StartupTarget"));
                }
                if (!int.TryParse(row.Delay, NumberStyles.Integer, CultureInfo.InvariantCulture, out int delay) || delay < 0)
                {
                    RefreshRows(row);
                    DelayBox.Focus(); DelayBox.SelectAll();
                    throw new InvalidDataException(Strings.Get("Flow_StartupDelay"));
                }
                row.Entry.DelayMs = delay;
                if (!int.TryParse(row.AfterDelay, NumberStyles.Integer, CultureInfo.InvariantCulture, out int afterDelay) || afterDelay < 0)
                {
                    RefreshRows(row);
                    AfterDelayBox.Focus(); AfterDelayBox.SelectAll();
                    throw new InvalidDataException(Strings.Get("Flow_StartupAfterDelay"));
                }
                row.Entry.AfterDelayMs = afterDelay;
                TimeOnly? ParseTime(string text, string label, System.Windows.Controls.TextBox box)
                {
                    if (string.IsNullOrWhiteSpace(text)) return null;
                    if (TimeOnly.TryParseExact(text.Trim(), ["H:mm", "HH:mm"], CultureInfo.InvariantCulture, DateTimeStyles.None, out var time)) return time;
                    RefreshRows(row);
                    Conditions.IsExpanded = true; box.Focus(); box.SelectAll();
                    throw new InvalidDataException(Strings.Get(label));
                }
                var before = ParseTime(row.Before, "Startup_TimeUntil", BeforeBox);
                var after = ParseTime(row.After, "Startup_TimeFrom", AfterBox);
                if (before.HasValue && after >= before)
                {
                    RefreshRows(row);
                    Conditions.IsExpanded = true; BeforeBox.Focus(); BeforeBox.SelectAll();
                    throw new InvalidDataException(Strings.Get("Startup_TimeOrder"));
                }
                row.Entry.TimeRule = row.Days.Count == 0 && before == null && after == null ? null
                    : new() { Days = row.Days.ToList(), Before = before, After = after };
                if (row.Entry.InputParameter.IndexOfAny(['\r', '\n']) >= 0)
                {
                    RefreshRows(row);
                    CommandParameter.IsExpanded = true; ParameterBox.Focus(); ParameterBox.SelectAll();
                    throw new InvalidDataException(Strings.Get("Flow_ActionParameter"));
                }
            }
            Document.StartupTriggers = _rows.Select(row => row.Entry).ToList();
            Document.Validate(validateContent: false);
            _save?.Invoke(Document);
            DialogResult = true;
        }
        catch (Exception ex) { BrandDialog.Warn(this, Title, Strings.Get("Input_Invalid") + "\n" + ex.Message); }
    }
}
