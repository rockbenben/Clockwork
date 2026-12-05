using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
// UseWindowsForms 的全局 using 让 Brush 撞名，显式钉到 WPF（同 GestureTrailWindow 的惯例）。
using Brush = System.Windows.Media.Brush;
using Clockwork.Core;
using Clockwork.I18n;

namespace Clockwork.Views;

public partial class TemplateManagerWindow : Window
{
    private readonly ObservableCollection<Row> _rows = new();
    private ActionLibraryDocument _draft;
    private readonly Func<IReadOnlyList<Reminder>> _reminders;
    private readonly Dictionary<string, ActionDefinition> _editedSources = new();
    private readonly Action<ActionLibraryDocument>? _save;
    private readonly Func<string, string?> _hotkeyError;
    private readonly Func<ActionDefinition, ActionLibraryDocument, ActionDebugSession, ActionTraceSession, Task<ActionFlowResult>>? _debugRunner;
    private readonly Func<ActionLibraryDocument, ActionDefinition, Action<ActionLibraryDocument, ActionLibraryDocument>, ActionLibraryWindow> _createActionEditor;
    private readonly Func<ActionDefinition, ActionLibraryDocument, ActionTraceSession, Task<ActionFlowResult>>? _traceRunner;
    internal string? LastCreatedActionId { get; private set; }

    public TemplateManagerWindow(ActionLibraryDocument document, string? selectedKey = null,
        Action<ActionLibraryDocument>? save = null,
        Func<ActionDefinition, ActionLibraryDocument, ActionDebugSession, ActionTraceSession, Task<ActionFlowResult>>? debugRunner = null,
        Func<ActionLibraryDocument, ActionDefinition, Action<ActionLibraryDocument, ActionLibraryDocument>, ActionLibraryWindow>? createActionEditor = null, Func<string, string?>? hotkeyError = null,
        Func<IReadOnlyList<Reminder>>? reminders = null,
        Func<ActionDefinition, ActionLibraryDocument, ActionTraceSession, Task<ActionFlowResult>>? traceRunner = null)
    {
        _draft = ConfigStore.DeepClone(document);
        _save = save;
        _reminders = reminders ?? (() => []);
        _hotkeyError = hotkeyError ?? (_ => null);
        _debugRunner = debugRunner;
        _traceRunner = traceRunner;
        _createActionEditor = createActionEditor ?? ((draft, seed, stage) => new(draft, stage, _ => { }, _ => null,
            runWithDebug: debugRunner, runWithTrace: traceRunner, seed: seed, staged: true));
        InitializeComponent();
        Native.DarkWindow.Apply(this);
        WindowSizing.FitToWorkArea(this, fitWidth: true);
        CommandBindings.Add(new CommandBinding(ApplicationCommands.Find, (_, _) =>
        {
            SearchBox.Focus();
            SearchBox.SelectAll();
        }));
        InputBindings.Add(new KeyBinding(ApplicationCommands.Find, Key.F, ModifierKeys.Control));

        CommandBindings.Add(new CommandBinding(ApplicationCommands.Save, (_, _) => Save_Click(this, new RoutedEventArgs())));
        InputBindings.Add(new KeyBinding(ApplicationCommands.Save, Key.S, ModifierKeys.Control));

        List.SelectionChanged += (_, _) => SyncButtons();
        RefreshRows(selectedKey);
        Loaded += (_, _) => { if (List.SelectedItem is { } selected) List.ScrollIntoView(selected); };
    }

    private void RefreshRows(string? selectedKey)
    {
        _rows.Clear();
        foreach (var template in ActionTemplates.Presets(_draft)) _rows.Add(new Row(template));
        FilterRows(selectedKey);
        if (selectedKey != null && Selected?.View.Key != selectedKey && SearchBox.Text.Length > 0)
        {
            SearchBox.Clear();
            FilterRows(selectedKey);
        }
    }

    private Row? Selected => List.SelectedItem as Row;

    private void Search_PreviewKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key == Key.Escape && SearchBox.Text.Length > 0)
        {
            SearchBox.Clear();
            e.Handled = true;
        }
    }

    private void Search_Changed(object sender, TextChangedEventArgs e)
    {
        if (List == null || AddBtn == null) return;
        FilterRows(Selected?.View.Key);
    }

    private void PersonalFilter_Changed(object sender, RoutedEventArgs e) => FilterRows(Selected?.View.Key);

    private void List_PreviewKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key != Key.F2 || Selected == null) return;
        e.Handled = true;
        Edit_Click(sender, e);
    }

    private void FilterRows(string? selectedKey)
    {
        var candidates = _rows.Where(row => PersonalOnly.IsChecked != true || row.IsPersonal);
        var rows = ActionSearch.Rank(candidates, SearchBox.Text, row => row.Name, row => row.SearchText);
        List.ItemsSource = rows;
        List.SelectedItem = rows.FirstOrDefault(row => row.View.Key == selectedKey) ?? rows.FirstOrDefault();
        EmptyHint.Text = Strings.Get(string.IsNullOrWhiteSpace(SearchBox.Text) ? "TplMgr_Empty" : "Picker_NoMatch");
        EmptyHint.Visibility = rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        SyncButtons();
    }

    private void SyncButtons()
    {
        var sel = Selected;
        ReferencesBtn.IsEnabled = HotkeyBtn.IsEnabled = AddBtn.IsEnabled = EditBtn.IsEnabled = sel != null;
        // 「恢复默认」只在**确实被改过**时可点：没改过时它什么也不做，
        // 而一颗亮着的「恢复默认」会让用户以为还有什么东西没恢复干净。
        ResetBtn.Visibility = sel is { IsPersonal: false } ? Visibility.Visible : Visibility.Collapsed;
        ResetBtn.IsEnabled = sel is { Customized: true, IsPersonal: false };
    }

    private void CreatePreset(object sender, RoutedEventArgs e)
    {
        void Add(ActionDefinition seed)
        {
            if (TemplateSettingsEditor.EditPreset(this, _draft, seed, _traceRunner) is not { } preset) return;
            _draft.Templates.Add(preset);
            RefreshRows(preset.Key);
            MarkDirty();
        }
        var menu = new ContextMenu { FlowDirection = FlowDirection };
        ActionCreationMenu.FillBuiltins(menu, Add);
        menu.Items.Add(new Separator());
        var workflow = new MenuItem { Header = Strings.Get("Flow_Title") };
        workflow.Click += (_, _) => Add(new() { Name = Strings.Get("Builder_New"), Content = new ActionProgram() });
        menu.Items.Add(workflow);
        EditorUi.OpenMenuAt((FrameworkElement)sender, menu, System.Windows.Controls.Primitives.PlacementMode.Bottom);
    }

    private void Hotkey_Click(object sender, RoutedEventArgs e)
    {
        if (Selected is not { } row) return;
        var editor = new ActionHotkeysWindow(_draft, _hotkeyError) { Owner = this, ShowActivated = ShowActivated };
        editor.BindPrivate(ActionTemplateCall.Create(row.View));
        if (editor.ShowDialog() != true) return;
        _draft = editor.Document;
        RefreshRows(row.View.Key);
        MarkDirty();
    }

    private void Add_Click(object sender, RoutedEventArgs e)
    {
        if (Selected is not { } row) return;
        var seed = ActionTemplateCall.IndependentCopy(ActionTemplateCall.Create(row.View), _draft);
        var editor = _createActionEditor(_draft, seed, (draft, _) =>
        {
            draft.Validate();
            _draft = draft;
        });
        editor.Owner = this;
        editor.ShowActivated = ShowActivated;
        if (editor.ShowDialog() != true) return;
        LastCreatedActionId = editor.ActionId;
        RefreshRows(row.View.Key);
        MarkDirty();
    }

    private void FindReferences(object sender, RoutedEventArgs e)
    {
        if (Selected is not { } row) return;
        var editors = new ActionReferenceEditors(() => _draft, draft => { _draft = draft; MarkDirty(); }, _reminders, _hotkeyError, staged: true);
        new ActionReferencesWindow(row.Name, () => ActionTemplates.DescribeSettings(
            new ActionReferenceIndex(_draft, _reminders()).ForTemplate(row.View.Key), new ActionTemplateCall { Key = row.View.Key }.Source(_draft)), editors)
            { Owner = this, ShowActivated = ShowActivated }.ShowDialog();
        RefreshRows(row.View.Key);
    }

    private bool CheckSettings(Window owner, string key, ActionDefinition before, ActionDefinition after,
        Func<ActionLibraryDocument> draft, Action<ActionLibraryDocument> stage)
    {
        IReadOnlyList<ActionReference> Affected() => ActionTemplates.RemovedSettingReferences(key, before, after, draft(), _reminders());
        if (Affected().Count == 0) return true;
        var editors = new ActionReferenceEditors(draft, stage, _reminders, _hotkeyError, staged: true);
        new ActionReferencesWindow(before.Name, Affected, editors, settings: true)
            { Owner = owner, ShowActivated = owner.ShowActivated }.ShowDialog();
        return Affected().Count == 0;
    }

    private void Edit_Click(object sender, RoutedEventArgs e)
    {
        if (Selected is not { } row) return;
        // Editing the shared workflow must retain step identities used by existing bindings.
        var source = _draft.Templates.FirstOrDefault(template => template.Key == row.View.Key)?.Definition
            ?? new ActionTemplateCall { Key = row.View.Key }.Source(_draft);
        var editing = _draft;
        var editor = new ActionTemplateEditorWindow(source, editing, _debugRunner, _traceRunner)
        {
            Owner = this,
            ShowActivated = ShowActivated,
            Title = Strings.Get("TplMgr_Edit"),
            CheckSettings = (owner, edited) => CheckSettings(owner, row.View.Key, source, edited, () => editing, draft => editing = draft)
        };
        if (editor.ShowDialog() != true) return;
        _draft = editing;
        _editedSources.TryAdd(row.View.Key, source);
        _draft.Templates.RemoveAll(template => template.Key == row.View.Key);
        _draft.Templates.Add(new() { Key = row.View.Key, Definition = editor.Definition });
        RefreshRows(row.View.Key);
        MarkDirty();
    }

    private void List_DoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton == System.Windows.Input.MouseButton.Left && e.OriginalSource is DependencyObject source
            && ItemsControl.ContainerFromElement(List, source) is ListBoxItem)
            Add_Click(sender, e);
    }

    private void Reset_Click(object sender, RoutedEventArgs e)
    {
        var sel = Selected;
        if (sel is not { Customized: true } || ActionTemplates.IsPersonal(sel.View.Key)) return;
        var previous = _draft.Templates.Single(t => t.Key == sel.View.Key).Definition;
        var editing = _draft;
        try { if (!CheckSettings(this, sel.View.Key, previous, ActionTemplates.BuiltIn(sel.View.Key), () => editing, draft => editing = draft)) return; }
        catch (Exception error) { BrandDialog.Warn(this, Title, error.Message); return; }
        if (!BrandDialog.Confirm(this, Strings.Get("TplMgr_Reset"), Strings.Lf("Tpl_ResetConfirm", sel.Name),
                ToastLevel.Warn, Strings.Get("TplMgr_Reset"), Strings.Get("Ed_Cancel"))) return;
        _draft = editing;
        _editedSources.TryAdd(sel.View.Key, previous);
        _draft.Templates.RemoveAll(template => template.Key == sel.View.Key);
        RefreshRows(sel.View.Key);
        MarkDirty();
    }

    private void MarkDirty()
    {
        SaveButton.IsEnabled = _save != null;
        AddBtn.IsDefault = !SaveButton.IsEnabled;
        SaveButton.IsDefault = SaveButton.IsEnabled;
        if (SaveButton.IsEnabled) SaveButton.Focus();
    }

    private void Save_Click(object sender, RoutedEventArgs e)
    {
        if (_save == null || !SaveButton.IsEnabled) return;
        try
        {
            foreach (var (key, original) in _editedSources)
            {
                var current = _draft.Templates.FirstOrDefault(t => t.Key == key)?.Definition ?? ActionTemplates.BuiltIn(key);
                if (!CheckSettings(this, key, original, current, () => _draft, draft => _draft = draft)) return;
            }
            _save(_draft);
            DialogResult = true;
        }
        catch (Exception ex) { BrandDialog.Warn(this, Title, ex.Message); }
    }

    private void Close_Click(object sender, RoutedEventArgs e) => DialogResult = false;

    private sealed class Row
    {
        public Row(ActionTemplates.Template view)
        {
            View = view;
            var definition = view.Definition;
            var steps = definition.Content is ActionProgram program ? ActionReferenceIndex.Steps(program.Steps).ToArray() : [];
            Desc = !string.IsNullOrWhiteSpace(definition.Description) ? definition.Description
                : definition.Content is WindowOperation window ? Strings.Get(window.Operation == "sendkey" ? "Tpl_WindowKeys" : window.LabelKey)
                : string.Join(" · ", steps.Select(step => Strings.Get(ActionModules.Get(step.Module).Label)).Distinct().Take(4));
            if (definition.Content is BuiltinActionCall call)
            {
                Detail = Strings.Get("Builtin_Title") + " · " + BuiltinActions.Definition(call.Key).Name;
                SearchText = Desc + " " + Detail;
            }
            else
            {
                Detail = Strings.Lf(Customized && !IsPersonal ? "TplMgr_DetailCustomized" : "TplMgr_Detail",
                    definition.Content is WindowOperation ? 1 : steps.Length);
                SearchText = Desc;
            }

            // 与面板上那一格是同一个画法（IconVisual → PanelIcon），不是各画一遍再指望它们一致。
            var brush = (Brush)System.Windows.Application.Current.TryFindResource("BrushAccentText");
            Icon = IconVisual.Make(PanelIcon.Resolve(view.Definition), 17, brush);
        }

        public ActionTemplates.Template View { get; }
        public bool Customized => View.Customized;
        public bool IsPersonal => ActionTemplates.IsPersonal(View.Key);
        public string Name => View.Definition.Name;
        public string Desc { get; }
        public string Detail { get; }
        public string SearchText { get; }
        public FrameworkElement Icon { get; }
        public string Badge => IsPersonal ? Strings.Get("Tpl_Personal")
            : Customized && View.Definition.Content is BuiltinActionCall ? Strings.Get("TplMgr_Badge") : "";
    }
}
