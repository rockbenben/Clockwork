using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Clockwork.Core;
using Clockwork.Engine;
using Clockwork.I18n;
using Clockwork.Native;

namespace Clockwork.Views;

public partial class ActionHotkeysWindow : Window
{
    private sealed record Option(string Id, string Label) { public override string ToString() => Label; }
    private sealed record PrefixOption(int Prefix, string Name, int Count) {
        public override string ToString() => $"{Name} · {Count:N0}";
    }
    private sealed class Row(ActionHotkeyTrigger rule, IReadOnlyDictionary<string, string> labels) : INotifyPropertyChanged {
        public ActionHotkeyTrigger Rule { get; } = rule;
        public int Prefix => (int)ActionHotkeyChord.HeldPrefix(Rule.Hotkey);
        public string Keys => Rule.Hotkey.Length == 0 ? Strings.Get("Hotkey_PressPrompt") : HotkeyCapture.PrettyCombo(Rule.Hotkey);
        public string Target => (Rule.Enabled ? "" : Strings.Get("Trigger_Disabled") + " · ") + labels[Rule.Snapshot?.Id ?? Rule.ActionId];
        public string Label => Keys + " · " + Target + " · "
            + (Rule.Snapshot is { } body ? ViewModels.ActionRow.KindName(body.Content) : Strings.Get("Tab_ActionLibrary"));
        public override string ToString() => Label;
        public event PropertyChangedEventHandler? PropertyChanged;
        internal void RefreshLabel() => PropertyChanged?.Invoke(this, new(null));
    }
    private readonly Func<string, string?> _hotkeyError;
    private readonly Func<IReadOnlyDictionary<ActionHotkeyChord, bool>> _failures;
    private readonly Action? _refreshStatus;
    private Action<ActionLibraryDocument>? _save;
    private Window? _hostWindow;
    private Window DialogOwner => _hostWindow ?? this;
    private Dictionary<string, string> _actionLabels = [];
    private Row? _selected;
    private bool _refreshing = true;
    private readonly string? _actionId;
    private IEnumerable<ActionHotkeyTrigger> EditableRules =>
        Document.HotkeyTriggers.Where(rule => _actionId == null || rule.ActionId == _actionId);
    public ActionLibraryDocument Document { get; private set; }

    public ActionHotkeysWindow(ActionLibraryDocument document, Func<string, string?> hotkeyError,
        Func<IReadOnlyDictionary<ActionHotkeyChord, bool>>? failures = null, Action? refreshStatus = null, string? actionId = null, Action<ActionLibraryDocument>? save = null, string? legacyFolder = null, string? selectedId = null)
    {
        InitializeComponent(); DarkWindow.Apply(this); WindowSizing.FitToWorkArea(this, fitWidth: true);
        Document = ConfigStore.DeepClone(document); _hotkeyError = hotkeyError; _actionId = actionId; _save = save;
        if (legacyFolder != null && actionId == null) ImportLegacyBindings(legacyFolder);
        _failures = failures ?? (() => new Dictionary<ActionHotkeyChord, bool>()); _refreshStatus = refreshStatus;
        if (actionId != null) {
            string name = ActionDefinitions.ResolveId(Document, actionId).Name;
            Title += " · " + name;
            AddButton.Content = Strings.Get("Btn_Add");
            AddButton.SetResourceReference(StyleProperty, "PrimaryButton");
            BuiltinButton.Visibility = TemplateButton.Visibility = OtherButton.Visibility = Visibility.Collapsed;
            ActionField.Visibility = Visibility.Collapsed;
        }
        if (save != null) SaveButton.Content = Strings.Get("Script_SaveClose");
        KeyCaptureBox.Attach(HotkeyBox, HotkeyCapture.KeyCaptureMode.Hotkey,
            value => ActionHotkeyChord.Parse(value) is { IsReserved: false }, () => _selected?.Rule.Hotkey ?? "", SetHotkey,
            allowTyping: true, allowPrefix: true);
        LoadOptions(); SceneFilter.SelectedValue = ""; _refreshing = false; RefreshRows();
        var initial = selectedId != null ? Document.HotkeyTriggers.FirstOrDefault(rule => rule.Id == selectedId)
            : Document.HotkeyTriggers.FirstOrDefault(rule => rule.ActionId == actionId);
        if (initial != null) RevealBinding(initial);
        Loaded += (_, _) => ActionReferencesWindow.SetDraftHint(this, DraftHint);
        CommandBindings.Add(new CommandBinding(ApplicationCommands.Find, (_, _) => FocusRuleSearch()));
        CommandBindings.Add(new CommandBinding(ApplicationCommands.Save, (_, _) => SaveRules(this, new RoutedEventArgs())));
        InputBindings.Add(new KeyBinding(ApplicationCommands.Save, Key.S, ModifierKeys.Control));
    }

    internal void FocusRuleSearch()
    {
        RuleSearch.Focus();
        RuleSearch.SelectAll();
    }

    internal UIElement DetachForMainHost(Window hostWindow, Action<ActionLibraryDocument> save)
    {
        _hostWindow = hostWindow;
        _save = save;
        Content = null;
        RootContent.Margin = new Thickness(2, 6, 2, 2);
        CancelButton.Visibility = Visibility.Collapsed;
        SaveButton.Content = Strings.Get("Autostart_Apply");
        // Routed commands follow the content into the main window.
        RootContent.CommandBindings.AddRange(CommandBindings);
        RootContent.InputBindings.AddRange(InputBindings);
        return RootContent;
    }

    private void ImportLegacyBindings(string folder)
    {
        var errors = new List<string>();
        try { HotkeyShortcutTargets.Import(Document, folder, errors.Add); }
        catch (Exception error) { errors.Add(error.Message); }
        ImportErrors.Text = string.Join(Environment.NewLine, errors);
        EditorUi.Vis(ImportErrors, errors.Count > 0);
    }

    internal bool HasPendingEdits(ActionLibraryDocument original)
    {
        // A held prefix or partially typed chord has not reached the rule yet.
        if (HotkeyBox.IsKeyboardFocused) return true;
        Capture();
        return !ActionLibrary.DraftMatches(Document, original);
    }

    internal void ReloadDocument(ActionLibraryDocument fresh, string? legacyFolder = null)
    {
        var scene = SceneFilter.SelectedValue as string ?? "";
        var selectedId = _selected?.Rule.Id;
        Document = ConfigStore.DeepClone(fresh);
        if (legacyFolder != null) ImportLegacyBindings(legacyFolder);
        else { ImportErrors.Text = ""; ImportErrors.Visibility = Visibility.Collapsed; }
        ReloadRuleList(scene, selectedId);
    }

    private void ReloadRuleList(string scene, string? selectedId)
    {
        _refreshing = true;
        _selected = null;
        LoadOptions();
        SceneFilter.SelectedValue = Document.Scenes.Any(s => s.Id == scene) ? scene : "";
        RefreshRows(selectedId);
    }

    private void LoadOptions()
    {
        var options = new[] { new Option("", Strings.Get("Flow_GestureGlobal")) }
            .Concat(Document.Scenes.Select(s => new Option(s.Id, s.Name + " (" + s.Process + ")"))).ToArray();
        SceneFilter.ItemsSource = options; ScenePicker.ItemsSource = options;
        LoadActionOptions();
    }

    private void LoadActionOptions()
    {
        _actionLabels = ActionDefinitions.ShortcutLabels(Document.Actions.Concat(Document.HotkeyTriggers.Select(rule => rule.Snapshot).OfType<ActionDefinition>()));
        ActionPicker.ItemsSource = Document.Actions.Select(action => new Option(action.Id, _actionLabels[action.Id])).ToArray();
        AddButton.IsEnabled = Document.Actions.Count > 0;
    }
    private void SetHotkey(string key)
    {
        if (_selected == null || key == _selected.Rule.Hotkey) return;
        HotkeyError.Text = "";
        int previous = _selected.Prefix;
        _selected.Rule.Hotkey = key;
        EditorUi.Vis(CaptureHint, ActionHotkeyChord.Parse(key) == null);
        _selected.RefreshLabel();
        if (_selected.Prefix != previous) {
            Capture();
            RefreshRows(_selected.Rule.Id, reveal: true);
        } else RevealIfFiltered(_selected);
    }
    private void Capture()
    {
        if (_selected == null) return;
        var rule = _selected.Rule;
        rule.Enabled = EnabledBox.IsChecked == true;
        if (_actionId == null && rule.Snapshot == null && ActionPicker.SelectedValue is string id) rule.ActionId = id;
        if (rule.Snapshot is { Content: ActionTemplateCall } template)
        {
            if (template.Name != TemplateName.Text.Trim())
            {
                template.Name = TemplateName.Text.Trim();
                foreach (var (actionId, label) in ActionDefinitions.ShortcutLabels(Document.Actions.Concat(
                    Document.HotkeyTriggers.Select(binding => binding.Snapshot).OfType<ActionDefinition>())))
                    _actionLabels[actionId] = label;
            }
            TemplateSettings.Capture();
        }
        _selected.RefreshLabel();
        rule.SceneId = ScenePicker.SelectedValue as string ?? rule.SceneId; rule.InputParameter = ParameterBox.Text;
    }
    private bool MatchesSearch(Row row) => row.Label.Contains(RuleSearch.Text.Trim(), StringComparison.CurrentCultureIgnoreCase);
    private void RevealIfFiltered(Row row)
    {
        if (!MatchesSearch(row)) RuleSearch.Clear();
    }
    private void FilterRules(object sender, TextChangedEventArgs e)
    {
        if (_refreshing) return;
        Capture();
        RefreshRows(_selected?.Rule.Id);
    }
    private void SearchKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key != Key.Escape || RuleSearch.Text.Length == 0) return;
        RuleSearch.Clear();
        e.Handled = true;
    }
    private void RefreshRows(string? selected = null, bool reveal = false)
    {
        _refreshing = true;
        var rows = EditableRules.Where(t => t.SceneId == (SceneFilter.SelectedValue as string ?? "")).Select(t => new Row(t, _actionLabels)).ToArray();
        int prefix = PrefixFilter.SelectedValue is int value ? value : -1;
        if (reveal && rows.FirstOrDefault(r => r.Rule.Id == selected) is { } target) {
            RevealIfFiltered(target);
            if (prefix >= 0) prefix = target.Prefix;
        }
        var groups = rows.GroupBy(row => row.Prefix).OrderBy(group => group.Key)
            .Select(group => new PrefixOption(group.Key, group.Key == 0 ? Strings.Get("Trigger_NoPrefix")
                : HotkeyCapture.KeyToken(KeyInterop.KeyFromVirtualKey(group.Key))!, group.Count()))
            .Prepend(new(-1, Strings.Get("Trigger_AllPrefixes"), rows.Length)).ToArray();
        if (!groups.Any(group => group.Prefix == prefix)) prefix = -1;
        if (!groups.SequenceEqual(PrefixFilter.Items.Cast<PrefixOption>())) PrefixFilter.ItemsSource = groups;
        PrefixFilter.SelectedValue = prefix;
        PrefixFilter.Visibility = groups.Any(group => group.Prefix > 0) ? Visibility.Visible : Visibility.Collapsed;
        RuleList.ItemsSource = rows.Where(r => (prefix < 0 || r.Prefix == prefix) && MatchesSearch(r)).ToArray();
        RuleList.SelectedItem = RuleList.Items.Cast<Row>().FirstOrDefault(r => r.Rule.Id == selected) ?? RuleList.Items.Cast<Row>().FirstOrDefault();
        ShowRow(); _refreshing = false;
        if (RuleList.SelectedItem != null) RuleList.ScrollIntoView(RuleList.SelectedItem);
    }
    private void ShowRow()
    {
        HotkeyError.Text = "";
        if ((RuleList.SelectedItem as Row)?.Rule.Id != _selected?.Rule.Id)
        {
            if (HotkeyBox.IsKeyboardFocused) Keyboard.ClearFocus();
            EditorScroll.ScrollToTop();
        }
        _selected = RuleList.SelectedItem as Row; Editor.IsEnabled = _selected != null;
        EnabledBox.IsChecked = _selected?.Rule.Enabled ?? false; ActionPicker.SelectedValue = _selected?.Rule.ActionId;
        var body = _selected?.Rule.Snapshot;
        ActionPicker.Visibility = body == null ? Visibility.Visible : Visibility.Collapsed;
        CopyBodyButton.Visibility = body == null ? Visibility.Visible : Visibility.Collapsed;
        PrivateFields.Visibility = body == null ? Visibility.Collapsed : Visibility.Visible;
        AdvancedButton.Visibility = body != null && HotkeyStepsWindow.CanEdit(body.Content) ? Visibility.Visible : Visibility.Collapsed;
        PrivateSummary.Text = body == null ? "" : _actionLabels[body.Id];
        bool template = body?.Content is ActionTemplateCall;
        TemplateFields.Visibility = template ? Visibility.Visible : Visibility.Collapsed;
        TemplateName.Text = template ? body!.Name : "";
        TemplateSettings.Show(body?.Content, Document, () => { Capture(); return body!; }, call => body!.Content = call);
        EditBodyButton.Visibility = PrivateSummary.Visibility = template ? Visibility.Collapsed : Visibility.Visible;
        ShowTemplateMatch();
        ReplaceButton.IsEnabled = Document.Actions.Count > 0;
        ScenePicker.SelectedValue = _selected?.Rule.SceneId;
        HotkeyBox.Text = HotkeyCapture.PrettyCombo(_selected?.Rule.Hotkey); ParameterBox.Text = _selected?.Rule.InputParameter ?? ""; ShowStatus();
        EditorUi.Vis(CaptureHint, _selected != null && ActionHotkeyChord.Parse(_selected.Rule.Hotkey) == null);
        EmptyHint.Visibility = _selected == null ? Visibility.Visible : Visibility.Collapsed;
        Editor.Visibility = _selected == null ? Visibility.Collapsed : Visibility.Visible;
        DeleteButton.IsEnabled = _selected != null;
        EmptyHint.Text = !string.IsNullOrWhiteSpace(RuleSearch.Text) ? Strings.Get("Picker_NoMatch")
            : _actionId == null ? Strings.Get("Trigger_BindHint") : Strings.Lf("Trigger_AddForAction", _actionLabels[_actionId]);
        bool canReorder = string.IsNullOrWhiteSpace(RuleSearch.Text);
        UpButton.IsEnabled = canReorder && RuleList.SelectedIndex > 0;
        DownButton.IsEnabled = canReorder && _selected != null && RuleList.SelectedIndex < RuleList.Items.Count - 1;
    }
    private void ShowTemplateMatch()
    {
        var target = _selected?.Rule.Snapshot ?? Document.Actions.FirstOrDefault(action => action.Id == ActionPicker.SelectedValue as string);
        var match = _actionId == null && target != null ? ActionTemplateCall.Match(target, Document) : null;
        LinkTemplateButton.Visibility = match == null ? Visibility.Collapsed : Visibility.Visible;
        if (match != null) LinkTemplateButton.Content = Strings.Get(match is BuiltinActionCall ? "Builtin_Invoke" : "Template_Link") + " · " + match.Source(Document).Name;
    }

    private void SelectTarget(object sender, SelectionChangedEventArgs e)
    {
        if (!_refreshing) ShowTemplateMatch();
    }

    private void ShowStatus()
    {
        var failures = _failures();
        var ownKeys = _actionId == null || failures.Count == 0 ? null
            : EditableRules.Select(rule => ActionHotkeyChord.Parse(rule.Hotkey)).ToHashSet();
        StatusText.Text = string.Join("\n", failures.Where(pair => ownKeys == null || ownKeys.Contains(pair.Key)).Select(pair => pair.Value
            ? Strings.Lf("Flow_HotkeyRegisterFailed", pair.Key.ToString())
            : Strings.Lf("Flow_HotkeyReleaseFailed", pair.Key.ToString())));
        EditorUi.Vis(StatusText, StatusText.Text.Length != 0);
    }
    private void SelectRule(object sender, SelectionChangedEventArgs e) { if (_refreshing) return; Capture(); ShowRow(); }
    private void FilterScene(object sender, SelectionChangedEventArgs e) { if (_refreshing) return; Capture(); RefreshRows(); }
    private void FilterPrefix(object sender, SelectionChangedEventArgs e) { if (_refreshing) return; Capture(); RefreshRows(_selected?.Rule.Id); }
    private void RefreshLabels(object sender, RoutedEventArgs e)
    {
        if (_refreshing || _selected == null) return;
        Capture();
        var rule = _selected.Rule;
        if (Equals(SceneFilter.SelectedValue, rule.SceneId)) { RevealIfFiltered(_selected); return; }
        _refreshing = true;
        SceneFilter.SelectedValue = rule.SceneId;
        RefreshRows(rule.Id, reveal: true);
    }
    private void ShowRuleMenu(object sender, RoutedEventArgs e) => EditorUi.OpenMenuAt(MoreButton, MoreButton.ContextMenu,
        System.Windows.Controls.Primitives.PlacementMode.Bottom);

    private void ChangeEnabled(object sender, RoutedEventArgs e) => Capture();

    private void RefreshStatus(object sender, RoutedEventArgs e) { Capture(); _refreshStatus?.Invoke(); ShowStatus(); }
    private void AddRule(object sender, RoutedEventArgs e)
    {
        Capture(); if (Document.Actions.Count == 0) return;
        if (_actionId != null) BindAction(new() { ActionId = _actionId });
        else if (PickShared() is { } id) BindAction(new() { ActionId = id });
    }

    private string? PickShared() => ActionTextToolPicker.PickAction(DialogOwner, "SelectActionId",
        ActionTextTools.ActionItems(Document), () => false, manageForeground: DialogOwner.ShowActivated);

    private void ChooseShared(object sender, RoutedEventArgs e)
    {
        Capture();
        if (_selected == null || PickShared() is not { } id) return;
        _selected.Rule.Snapshot = null;
        _selected.Rule.ActionId = id;
        ReloadTargets(_selected.Rule);
    }

    private void ChooseAction(object sender, RoutedEventArgs e)
    {
        Capture();
        var button = (System.Windows.Controls.Button)sender;
        var menu = new ContextMenu { FlowDirection = button.FlowDirection };
        if (button == BuiltinButton) ActionCreationMenu.FillBuiltins(menu, BindPrivate);
        else if (button == TemplateButton) ActionCreationMenu.FillTemplates(menu, Document, BindPrivate);
        else ActionCreationMenu.Fill(menu, CreateDirect, Document, includeTemplates: false);
        EditorUi.OpenMenuAt(button, menu, System.Windows.Controls.Primitives.PlacementMode.Bottom);
    }

    private void CreateDirect(ActionDefinition seed)
    {
        if (seed.Content is LaunchOperation or UrlOperation)
        {
            var editor = new HotkeyStepsWindow(new() { Content = seed.Content }) { Owner = DialogOwner };
            if (editor.ShowDialog() == true) BindPrivate(editor.Definition);
        }
        else if (EditDefinition(ActionDefinitions.Fresh(seed), creating: true) is { } edited)
            BindPrivate(edited);
    }

    private ActionDefinition? EditDefinition(ActionDefinition body, bool creating = false)
    {
        var catalog = ConfigStore.DeepClone(Document);
        // Other bindings may still be recording their key. They do not take part in editing a private body.
        catalog.HotkeyTriggers.Clear();
        catalog.Actions.Add(body);
        ActionDefinition? result = null;
        void Save(ActionLibraryDocument draft, ActionLibraryDocument _)
        {
            var edited = draft.Resolve(body.Id);
            HotkeyShortcutTargets.Normalize(edited);
            ActionDefinitions.ValidateMetadata(edited);
            ActionLibraryDocument.ValidateContent(edited.Content, draft.PublicSubprograms, draft);
            ActionMenu.Parse(edited.MenuDefinition);
            result = edited;
            Document.Templates = draft.Templates;
        }
        var editor = System.Windows.Application.Current is App app ? app.CreatePrivateActionEditor(catalog, body.Id, Save)
            : new ActionLibraryWindow(catalog, Save, _ => { }, _ => null, body.Id, staged: true, privateBody: true);
        editor.Owner = DialogOwner;
        editor.LaunchEditor.PreserveShortcut = true;
        if (creating && body.Content is ActionProgram) editor.OpenNewProgramOnLoad();
        return editor.ShowDialog() == true ? result : null;
    }

    private void EditBody(object sender, RoutedEventArgs e)
    {
        Capture();
        if (_selected?.Rule.Snapshot is not { } body) return;
        ActionDefinition? edited;
        if (sender != AdvancedButton && HotkeyStepsWindow.CanEdit(body.Content)) {
            var editor = new HotkeyStepsWindow(body) { Owner = DialogOwner };
            edited = editor.ShowDialog() == true ? editor.Definition : null;
        } else edited = EditDefinition(body);
        if (edited == null) return;
        _selected.Rule.Snapshot = edited;
        ReloadTargets(_selected.Rule);
    }

    private void LinkTemplate(object sender, RoutedEventArgs e)
    {
        Capture();
        if (_selected == null) return;
        var rule = _selected.Rule;
        var previous = rule.Resolve(Document);
        if (ActionTemplateCall.Match(previous, Document) is not { } call) return;
        call.Link(rule, previous);
        ReloadTargets(rule);
    }

    private void CopyBody(object sender, RoutedEventArgs e)
    {
        Capture();
        if (_selected == null) return;
        var rule = _selected.Rule;
        rule.Snapshot = ActionTemplateCall.IndependentCopy(rule.Resolve(Document), Document);
        rule.ActionId = "";
        ReloadTargets(rule);
    }

    private void Promote(object sender, RoutedEventArgs e)
    {
        Capture();
        if (_selected?.Rule.Snapshot is not { } body) return;
        Document.Actions.Add(body);
        _selected.Rule.Snapshot = null;
        _selected.Rule.ActionId = body.Id;
        ReloadTargets(_selected.Rule);
    }

    private void ReloadTargets(ActionHotkeyTrigger rule)
    {
        _refreshing = true;
        LoadActionOptions();
        RefreshRows(rule.Id, reveal: true);
    }

    internal void BindPrivate(ActionDefinition definition)
    {
        Capture();
        BindAction(new() { Snapshot = definition });
    }

    private void BindAction(ActionHotkeyTrigger rule)
    {
        rule.SceneId = SceneFilter.SelectedValue as string ?? "";
        if (PrefixFilter.SelectedValue is int prefix && prefix > 0)
            rule.Hotkey = HotkeyCapture.KeyToken(KeyInterop.KeyFromVirtualKey(prefix)) + "+";
        Document.HotkeyTriggers.Add(rule); ReloadTargets(rule);
        HotkeyBox.Focus();
    }
    private void PickKeys(object sender, RoutedEventArgs e)
    {
        if (_selected == null) return;
        var picker = new ActionHotkeyPickerWindow(_selected.Rule.Hotkey) { Owner = DialogOwner };
        if (picker.ShowDialog() != true) return;
        SetHotkey(picker.Shortcut);
        HotkeyBox.Text = HotkeyCapture.PrettyCombo(picker.Shortcut);
    }
    private void DeleteRule(object sender, RoutedEventArgs e)
    {
        Capture(); if (_selected == null || !BrandDialog.Confirm(DialogOwner, Strings.Get("Confirm_Title"), Strings.Lf("Confirm_DeleteItem", _selected.ToString()))) return;
        Document.HotkeyTriggers.Remove(_selected.Rule); RefreshRows();
    }
    private void Move(int delta)
    {
        Capture(); if (_selected == null) return;
        var local = RuleList.Items.Cast<Row>().Select(row => row.Rule).ToArray();
        int index = Array.IndexOf(local, _selected.Rule), destination = index + delta;
        if (destination < 0 || destination >= local.Length) return;
        int from = Document.HotkeyTriggers.IndexOf(_selected.Rule), to = Document.HotkeyTriggers.IndexOf(local[destination]);
        var rules = Document.HotkeyTriggers;
        (rules[from], rules[to]) = (rules[to], rules[from]);
        RefreshRows(_selected.Rule.Id);
    }
    private void MoveUp(object sender, RoutedEventArgs e) => Move(-1);
    private void MoveDown(object sender, RoutedEventArgs e) => Move(1);
    private void ManageScenes(object sender, RoutedEventArgs e)
    {
        Capture(); string scene = SceneFilter.SelectedValue as string ?? "";
        var editor = new ActionPanelWindow(Document, look: (System.Windows.Application.Current as App)?.PanelAppearance)
        { Owner = DialogOwner };
        if (editor.EditScenes(scene) != true) return;
        Document.Scenes = editor.Document.Scenes;
        ReloadRuleList(scene, _selected?.Rule.Id);
    }
    private void RevealBinding(ActionHotkeyTrigger rule)
    {
        _refreshing = true;
        SceneFilter.SelectedValue = rule.SceneId;
        RefreshRows(rule.Id, reveal: true);
    }

    private void SaveRules(object sender, RoutedEventArgs e)
    {
        Capture();
        try {
            if (!HotkeyBox.IsReadOnly && HotkeyBox.IsKeyboardFocused && _selected != null)
                SetHotkey(HotkeyBox.Text.Trim());
            foreach (var rule in EditableRules) {
                string? error = ActionHotkeyChord.BindingError(rule.Hotkey) ?? (rule.Enabled ? _hotkeyError(rule.Hotkey) : null);
                if (error != null)
                {
                    RevealBinding(rule);
                    HotkeyError.Text = error;
                    HotkeyBox.Focus();
                    HotkeyError.BringIntoView();
                    return;
                }
                if (rule.Snapshot?.Content is ActionTemplateCall call)
                {
                    try { ActionLibraryDocument.ValidateContent(call, Document.PublicSubprograms, Document); }
                    catch
                    {
                        RevealBinding(rule);
                        TemplateSettings.RevealSettings();
                        throw;
                    }
                }
            }
            Document.Validate();
            _save?.Invoke(Document);
            if (_hostWindow == null) DialogResult = true;
            else EditorUi.ShowSavedFeedback(SavedBadge);
        } catch (Exception error) { BrandDialog.Warn(DialogOwner, Title, error.Message); }
    }
}
