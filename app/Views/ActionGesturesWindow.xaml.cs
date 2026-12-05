using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using Clockwork.Core;
using Clockwork.I18n;
using Clockwork.Native;
using Brush = System.Windows.Media.Brush;

namespace Clockwork.Views;

public partial class ActionGesturesWindow : Window
{
    private sealed record Option(string Key, string Label)
    {
        public override string ToString() => Label;
    }
    private sealed class Row(ActionGestureRule rule, ActionLibraryDocument document, Brush accent)
    {
        public ActionGestureRule Rule { get; } = rule;
        public string Delay { get; set; } = rule.DelayMs.ToString(CultureInfo.InvariantCulture);
        public string AfterDelay { get; set; } = rule.AfterDelayMs.ToString(CultureInfo.InvariantCulture);
        // Keep inactive settings in the draft so unchecking Block restores the configured action.
        public ActionGestureRule ForSave() => Rule.Blocked
            ? new() { Id = Rule.Id, SceneId = Rule.SceneId, ShapeId = Rule.ShapeId, Blocked = true }
            : Rule;
        private ActionGestureShape? Shape => document.GestureShapes.FirstOrDefault(shape => shape.Id == Rule.ShapeId);
        private ActionScene? Scene => document.Scenes.FirstOrDefault(scene => scene.Id == Rule.SceneId);
        public string Scope => Scene?.Name ?? Strings.Get("Flow_GestureGlobal");
        public string ActionName => Rule.Blocked ? Strings.Get("Flow_GestureBlocked")
            : Rule.Snapshot?.Name ?? document.Actions.FirstOrDefault(action => action.Id == Rule.ActionId)?.Name ?? Strings.Get("Flow_StartupTarget");
        public FrameworkElement? Thumbnail => GestureGlyph.Make(Shape?.Path, 40, 36, accent, 1.6);
        public override string ToString() => Scope + " · " + Shape + " · " + ActionName;
        public bool Matches(string search) => ToString().Contains(search, StringComparison.CurrentCultureIgnoreCase)
            || Scene?.Process.Contains(search, StringComparison.OrdinalIgnoreCase) == true;
    }
    private readonly List<Row> _rows;
    private Row? _rule;
    private ActionGestureShape? _shape;
    private ActionScene? _scene;
    private bool _refreshing = true;
    private bool _embedded;
    private bool _saving;
    private Window? _hostWindow;
    private Window DialogOwner => _hostWindow ?? this;
    private Action<ActionLibraryDocument>? _commit;
    private readonly string? _initialAction;
    public ActionLibraryDocument Document { get; private set; }

    public ActionGesturesWindow(ActionLibraryDocument document, GestureEditorHost? host = null, Action<ActionLibraryDocument>? commit = null, string? actionId = null, string? selectedId = null)
    {
        InitializeComponent(); DarkWindow.Apply(this); WindowSizing.FitToWorkArea(this, fitWidth: true);
        Document = ConfigStore.DeepClone(document); _commit = commit; _initialAction = actionId;
        _rows = Document.GestureRules.Select(MakeRow).ToList();
        CommandBindings.Add(new System.Windows.Input.CommandBinding(System.Windows.Input.ApplicationCommands.Find, (_, _) => FocusRuleSearch()));
        var saveBinding = new System.Windows.Input.CommandBinding(System.Windows.Input.ApplicationCommands.Save,
            (_, _) => SaveGestures(this, new RoutedEventArgs()));
        var saveKey = new System.Windows.Input.KeyBinding(System.Windows.Input.ApplicationCommands.Save,
            System.Windows.Input.Key.S, System.Windows.Input.ModifierKeys.Control);
        RootContent.CommandBindings.Add(saveBinding);
        RootContent.InputBindings.Add(saveKey);
        CommandBindings.Add(saveBinding);
        InputBindings.Add(saveKey);
        InitializeDrawing(host); RefreshAll(rule: selectedId != null ? _rows.FirstOrDefault(row => row.Rule.Id == selectedId)
            : _rows.FirstOrDefault(row => row.Rule.ActionId == actionId));
        Loaded += (_, _) => ActionReferencesWindow.SetDraftHint(this, DraftHint);
    }

    internal void FocusRuleSearch()
    {
        Tabs.SelectedIndex = 0;
        Tabs.UpdateLayout();
        SearchBox.Focus();
        SearchBox.SelectAll();
    }

    private void Search_KeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key != System.Windows.Input.Key.Escape || SearchBox.Text.Length == 0) return;
        SearchBox.Clear();
        e.Handled = true;
    }

    internal UIElement DetachForMainHost(Window hostWindow, Action<ActionLibraryDocument> commit)
    {
        _embedded = true;
        _hostWindow = hostWindow;
        _commit = commit;
        Content = null;
        RootContent.Margin = new Thickness(2, 6, 2, 2);
        CancelButton.Visibility = Visibility.Collapsed;
        SaveButton.Content = Strings.Get("Autostart_Apply");
        SaveButton.Margin = new Thickness(0);
        DraftHint.Visibility = Visibility.Collapsed;
        return RootContent;
    }

    internal bool HasDraftChanges(ActionLibraryDocument original)
    {
        Capture();
        Document.GestureRules = _rows.Select(row => row.ForSave()).ToList();
        // Invalid or unfinished numeric input belongs to the draft until Apply validates it.
        return _rows.Any(row => !row.Rule.Blocked && (row.Delay != row.Rule.DelayMs.ToString(CultureInfo.InvariantCulture)
                || row.AfterDelay != row.Rule.AfterDelayMs.ToString(CultureInfo.InvariantCulture)))
            || !ActionLibrary.DraftMatches(Document, original);
    }

    internal void ReloadDocument(ActionLibraryDocument fresh)
    {
        Document = ConfigStore.DeepClone(fresh);
        _rows.Clear();
        _rows.AddRange(Document.GestureRules.Select(MakeRow));
        RefreshAll(_rows.FirstOrDefault(row => row.Rule.Id == _rule?.Rule.Id),
            Document.GestureShapes.FirstOrDefault(shape => shape.Id == _shape?.Id),
            Document.Scenes.FirstOrDefault(scene => scene.Id == _scene?.Id));
    }

    private Row MakeRow(ActionGestureRule rule) => new(rule, Document, (Brush)FindResource("BrushAccentText"));

    private void Capture()
    {
        // Closing can move focus after validation; do not overwrite normalized values with form text.
        if (DialogResult == true || _saving) return;
        if (_rule != null)
        {
            var rule = _rule.Rule;
            rule.SceneId = ScenePicker.SelectedValue as string ?? rule.SceneId;
            rule.ShapeId = ShapePicker.SelectedValue as string ?? rule.ShapeId;
            rule.Blocked = BlockBox.IsChecked == true;
            TemplateSettings.Capture();
            rule.InputParameter = ParameterBox.Text;
            _rule.Delay = DelayBox.Text;
            _rule.AfterDelay = AfterDelayBox.Text;
        }
        if (_shape != null) _shape.Path = PathBox.Text;
        if (_scene != null) { _scene.Name = SceneNameBox.Text; _scene.Process = ProcessBox.Text; }
    }

    private void RefreshAll(Row? rule = null, ActionGestureShape? shape = null, ActionScene? scene = null)
    {
        rule ??= _rule; shape ??= _shape; scene ??= _scene;
        _refreshing = true;
        string search = SearchBox.Text.Trim();
        var shown = _rows.Where(row => row.Matches(search)).ToList();
        RuleList.ItemsSource = shown; ShapeList.ItemsSource = Document.GestureShapes.ToList(); SceneList.ItemsSource = Document.Scenes.ToList();
        ScenePicker.ItemsSource = new[] { new Option("", Strings.Get("Flow_GestureGlobal")) }.Concat(Document.Scenes.Select(s => new Option(s.Id, s.Name))).ToList();
        ShapePicker.ItemsSource = Document.GestureShapes.ToList();
        RuleList.SelectedItem = shown.Contains(rule!) ? rule : shown.FirstOrDefault();
        ShapeList.SelectedItem = Document.GestureShapes.Contains(shape!) ? shape : Document.GestureShapes.FirstOrDefault();
        SceneList.SelectedItem = Document.Scenes.Contains(scene!) ? scene : Document.Scenes.FirstOrDefault();
        ShowRule(); ShowShape(); ShowScene();
        _refreshing = false;
    }

    private void ShowRule()
    {
        var previous = _rule;
        _rule = RuleList.SelectedItem as Row; var rule = _rule?.Rule;
        RuleEditor.IsEnabled = rule != null;
        RuleEditor.Visibility = rule == null ? Visibility.Collapsed : Visibility.Visible;
        RuleEmptyHint.Visibility = rule == null ? Visibility.Visible : Visibility.Collapsed;
        RuleEmptyHint.Text = Strings.Get(_rows.Count == 0 ? "Gesture_RuleGuide" : "Gesture_NoRules");
        DeleteRuleButton.IsEnabled = rule != null;
        ScenePicker.SelectedValue = rule?.SceneId ?? ""; ShapePicker.SelectedValue = rule?.ShapeId;
        BlockBox.IsChecked = rule?.Blocked ?? false;
        var body = rule?.Snapshot;
        TemplateSettings.Show(body?.Content, Document, () => { Capture(); return body!; }, call => body!.Content = call);
        UpdateActionAvailability();
        ParameterBox.Text = rule?.InputParameter ?? ""; DelayBox.Text = _rule?.Delay ?? "0";
        AfterDelayBox.Text = _rule?.AfterDelay ?? "0";
        if (previous != _rule)
        {
            RuleScroll.ScrollToTop();
            RuleFeedback.Text = "";
            RuleShapeOptions.IsExpanded = false;
            RuleAdvanced.IsExpanded = ParameterBox.Text.Length > 0 || DelayBox.Text != "0" || AfterDelayBox.Text != "0";
        }
        ChooseActionButton.Content = _rule?.ActionName ?? "";
        EditorUi.Vis(EditActionButton, rule?.Snapshot != null);
        PaintRule();
    }
    private void ShowShape()
    {
        CancelStroke(); _shape = ShapeList.SelectedItem as ActionGestureShape; ShapeEditor.IsEnabled = _shape != null;
        ShapeEditor.Visibility = _shape == null ? Visibility.Collapsed : Visibility.Visible;
        ShapeEmptyHint.Visibility = _shape == null ? Visibility.Visible : Visibility.Collapsed;
        ShapeReferencesButton.IsEnabled = DeleteShapeButton.IsEnabled = _shape != null;
        PathBox.Text = _shape?.Path ?? ""; PaintShape();
    }
    private void ShowScene()
    {
        _scene = SceneList.SelectedItem as ActionScene; SceneEditor.IsEnabled = _scene != null;
        SceneEditor.Visibility = _scene == null ? Visibility.Collapsed : Visibility.Visible;
        SceneEmptyHint.Visibility = _scene == null ? Visibility.Visible : Visibility.Collapsed;
        SceneReferencesButton.IsEnabled = DeleteSceneButton.IsEnabled = _scene != null;
        SceneNameBox.Text = _scene?.Name ?? ""; ProcessBox.Text = _scene?.Process ?? "";
    }
    private void SelectRule(object sender, SelectionChangedEventArgs e) { if (!_refreshing) { Capture(); ShowRule(); } }
    private void SelectShape(object sender, SelectionChangedEventArgs e) { if (!_refreshing) { Capture(); ShowShape(); } }
    private void SelectScene(object sender, SelectionChangedEventArgs e) { if (!_refreshing) { Capture(); ShowScene(); } }
    private void SearchChanged(object sender, TextChangedEventArgs e) { if (!_refreshing) { Capture(); RefreshAll(); } }
    private void RefreshLabels(object sender, RoutedEventArgs e) { if (!_refreshing) { Capture(); RefreshAll(); } }
    private void ChooseShape(object sender, SelectionChangedEventArgs e)
    {
        if (_refreshing) return;
        RuleFeedback.Text = "";
        UpdateActionAvailability();
        PaintRule();
    }
    private void BlockChanged(object sender, RoutedEventArgs e) { if (!_refreshing) UpdateActionAvailability(); }

    private void UpdateActionAvailability()
    {
        bool canRun = BlockBox.IsChecked != true;
        ChooseActionButton.IsEnabled = EditActionButton.IsEnabled = canRun && ShapePicker.SelectedItem != null;
        RuleAdvanced.IsEnabled = canRun;
        TemplateSettings.IsEnabled = canRun;
    }

    private void ChooseRuleAction(object sender, RoutedEventArgs e)
    {
        if (MakeRuleActionMenu() is { } menu)
            EditorUi.OpenMenuAt(ChooseActionButton, menu, System.Windows.Controls.Primitives.PlacementMode.Bottom);
    }

    internal ContextMenu? MakeRuleActionMenu()
    {
        Capture();
        if (_rule is not { } row || row.Rule.Blocked || row.Rule.ShapeId.Length == 0) return null;
        var menu = new ContextMenu { FlowDirection = ChooseActionButton.FlowDirection };
        void Add(ItemsControl parent, string label, Action select, bool isCurrent = false)
        {
            var item = new MenuItem { Header = label, IsChecked = isCurrent };
            item.Click += (_, _) => select();
            parent.Items.Add(item);
        }
        void Preset(string key, BasicOperation operation)
        {
            string name = Strings.Get(key);
            Add(menu, name, () => SetRuleAction(row, snapshot: new() { Name = name, Content = operation }));
        }
        Preset("Gesture_Copy", new KeysOperation { Combo = "Ctrl+C" });
        Preset("Flow_OutputPaste", new KeysOperation { Combo = "Ctrl+V" });
        Preset("Win_minimize", new WindowOperation { Operation = "minimize" });
        Preset("Win_maximize", new WindowOperation { Operation = "maximize" });
        menu.Items.Add(new Separator());
        ActionCreationMenu.AddCalls(menu, Document, definition => SetRuleAction(row, snapshot: definition));
        var direct = new MenuItem { Header = Strings.Get("Startup_Direct") };
        ActionCreationMenu.Fill(direct, definition => EditRuleBody(ActionDefinitions.Fresh(definition), creating: true), Document, includeTemplates: false);
        menu.Items.Add(direct);
        if (Document.Actions.Count > 0)
        {
            var shared = new MenuItem { Header = Strings.Get("Startup_Add") };
            foreach (var action in Document.Actions)
                Add(shared, action.Name, () => SetRuleAction(row, actionId: action.Id), row.Rule.ActionId == action.Id);
            menu.Items.Add(shared);
        }
        return menu;
    }

    private void SetRuleAction(Row row, string actionId = "", ActionDefinition? snapshot = null)
    {
        row.Rule.Snapshot = snapshot;
        row.Rule.ActionId = actionId;
        RevealRule(row);
        if (snapshot?.Content is ActionTemplateCall) TemplateSettings.RevealSettings();
    }

    private void EditDirectAction(object sender, RoutedEventArgs e)
    {
        if (_rule?.Rule.Snapshot is { } body) EditRuleBody(body);
    }

    private void EditRuleBody(ActionDefinition body, bool creating = false)
    {
        Capture();
        if (_rule is not { } row || row.Rule.Blocked) return;
        var catalog = ConfigStore.DeepClone(Document);
        catalog.GestureRules.RemoveAll(rule => rule.Snapshot?.Id == body.Id);
        catalog.Actions.Add(body);
        void Save(ActionLibraryDocument draft, ActionLibraryDocument _)
        {
            var edited = draft.Resolve(body.Id);
            ActionDefinitions.ValidateMetadata(edited);
            ActionMenu.Parse(edited.MenuDefinition);
            ActionLibraryDocument.ValidateContent(edited.Content, draft.PublicSubprograms, draft);
            row.Rule.Snapshot = edited;
            Document.Templates = draft.Templates;
            row.Rule.ActionId = "";
        }
        var editor = System.Windows.Application.Current is App app ? app.CreatePrivateActionEditor(catalog, body.Id, Save)
            : new ActionLibraryWindow(catalog, Save, _ => { }, _ => null, body.Id, staged: true, privateBody: true);
        editor.Owner = DialogOwner;
        editor.ShowActivated = DialogOwner.ShowActivated;
        if (creating) editor.OpenNewProgramOnLoad();
        if (editor.ShowDialog() == true) RevealRule(row);
    }

    private void AddRule(object sender, RoutedEventArgs e)
    {
        Capture();
        string scene = (Tabs.SelectedIndex == 2 ? _scene?.Id : _rule?.Rule.SceneId) ?? "";
        var action = Document.Actions.FirstOrDefault(action => action.Id == _initialAction);
        var row = _rows.FirstOrDefault(other => other.Rule.SceneId == scene && other.Rule.ShapeId.Length == 0);
        if (row == null)
        {
            row = MakeRow(new() { SceneId = scene, ActionId = action?.Id ?? "" });
            _rows.Add(row);
        }
        RevealRule(row); Tabs.SelectedIndex = 0;
        RuleCanvas.Focus();
    }

    private Row? FindRuleConflict(Row row, string shapeId) =>
        _rows.FirstOrDefault(other => other != row && other.Rule.ShapeId == shapeId && other.Rule.SceneId == row.Rule.SceneId);
    private void AddRuleProgram(object sender, RoutedEventArgs e)
    {
        Capture();
        if (_rule is not { } row) return;
        var menu = new System.Windows.Controls.ContextMenu();
        var pickItem = new System.Windows.Controls.MenuItem { Header = Strings.Get("Panel_PickProcess") };
        pickItem.Click += (_, _) =>
        {
            if (Pickers.PickProcess(DialogOwner) is { } picked)
                ApplyRuleProcess(row, picked);
        };
        var manualItem = new System.Windows.Controls.MenuItem { Header = Strings.Get("Flow_GestureProcess") };
        manualItem.Click += (_, _) =>
        {
            string? input = BrandDialog.Ask(DialogOwner, Strings.Get("Flow_GestureScenes"), Strings.Get("Flow_GestureProcess"), "", System.Windows.FlowDirection.LeftToRight);
            if (input != null) ApplyRuleProcess(row, input);
        };
        menu.Items.Add(pickItem);
        menu.Items.Add(manualItem);
        EditorUi.OpenMenuAt(sender as FrameworkElement ?? AddRuleProgramButton, menu, System.Windows.Controls.Primitives.PlacementMode.Bottom);
    }

    private void ApplyRuleProcess(Row row, string input)
    {
        string process = StepHelpers.ToProcessName(input);
        if (process.Length == 0) { BrandDialog.Warn(DialogOwner, Title, Strings.Get("Flow_GestureProcess")); return; }
        var scene = Document.Scenes.FirstOrDefault(scene => string.Equals(StepHelpers.ToProcessName(scene.Process), process, StringComparison.OrdinalIgnoreCase));
        if (scene == null)
        {
            scene = new() { Name = process, Process = process };
            Document.Scenes.Add(scene);
        }
        row.Rule.SceneId = scene.Id;
        RevealRule(row);
    }

    private void PickSceneProcess(object sender, RoutedEventArgs e)
    {
        if (Pickers.PickProcess(DialogOwner) is not { } picked) return;
        string process = StepHelpers.ToProcessName(picked);
        if (process.Length == 0) return;
        ProcessBox.Text = process;
        if (string.IsNullOrWhiteSpace(SceneNameBox.Text))
            SceneNameBox.Text = process;
    }
    private void RevealRule(Row row)
    {
        _refreshing = true; SearchBox.Clear(); _refreshing = false;
        RefreshAll(rule: row);
    }
    private void AddShape(object sender, RoutedEventArgs e)
    {
        Capture(); var shape = new ActionGestureShape { Path = new[] { "R", "L", "U", "D", "7", "9", "1", "3", "RD" }
            .FirstOrDefault(path => Document.GestureShapes.All(s => s.Path != path)) ?? "" };
        Document.GestureShapes.Add(shape); RefreshAll(shape: shape); Tabs.SelectedIndex = 1; GestureCanvas.Focus();
    }
    private void AddScene(object sender, RoutedEventArgs e)
    {
        Capture(); var scene = new ActionScene { Name = Strings.Get("Flow_GestureScenes") + " " + (Document.Scenes.Count + 1) };
        Document.Scenes.Add(scene); RefreshAll(scene: scene); Tabs.SelectedIndex = 2; SceneNameBox.Focus(); SceneNameBox.SelectAll();
    }
    private void DeleteRule(object sender, RoutedEventArgs e)
    {
        Capture(); if (_rule == null || !BrandDialog.ConfirmDelete(DialogOwner, _rule.ToString())) return;
        _rows.Remove(_rule); RefreshAll();
    }
    private ActionReferenceIndex References() { Document.GestureRules = _rows.Select(row => row.ForSave()).ToList(); return new(Document); }
    private void ShapeReferences(object sender, RoutedEventArgs e)
    { Capture(); if (_shape != null) new ActionReferencesWindow(_shape.ToString(), References().ForGestureShape(_shape.Id)) { Owner = DialogOwner }.ShowDialog(); }
    private void SceneReferences(object sender, RoutedEventArgs e)
    { Capture(); if (_scene != null) new ActionReferencesWindow(_scene.Name, References().ForScene(_scene.Id)) { Owner = DialogOwner }.ShowDialog(); }
    private void DeleteShape(object sender, RoutedEventArgs e)
    {
        Capture(); if (_shape == null || ActionReferencesWindow.BlockDeletion(DialogOwner, _shape.ToString(), References().ForGestureShape(_shape.Id), _ => false)) return;
        if (!BrandDialog.ConfirmDelete(DialogOwner, _shape.ToString())) return;
        Document.GestureShapes.Remove(_shape); RefreshAll();
    }
    private void DeleteScene(object sender, RoutedEventArgs e)
    {
        Capture(); if (_scene == null || ActionReferencesWindow.BlockDeletion(DialogOwner, _scene.Name, References().ForScene(_scene.Id), _ => false)) return;
        if (!BrandDialog.ConfirmDelete(DialogOwner, _scene.Name)) return;
        Document.Scenes.Remove(_scene); RefreshAll();
    }
    private void SaveGestures(object sender, RoutedEventArgs e)
    {
        Capture();
        _saving = true;
        try
        {
            var paths = new HashSet<string>(StringComparer.Ordinal);
            foreach (var shape in Document.GestureShapes)
            {
                var path = GestureGate.Normalize(shape.Path);
                bool duplicate = !paths.Add(path);
                if (path.Length == 0 || duplicate)
                { RefreshAll(shape: shape); Tabs.SelectedIndex = 1;
                    throw new InvalidDataException(duplicate ? Strings.Lf("Val_GestureDup", GestureGate.Arrows(path), shape.ToString()) : Strings.Get("Flow_GesturePath")); }
                shape.Path = path;
            }
            var processes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var scene in Document.Scenes)
            {
                var process = StepHelpers.ToProcessName(scene.Process);
                if (process.Length == 0 || string.IsNullOrWhiteSpace(scene.Name) || !processes.Add(process))
                { RefreshAll(scene: scene); Tabs.SelectedIndex = 2; throw new InvalidDataException(Strings.Get("Flow_GestureProcess")); }
                scene.Name = scene.Name.Trim(); scene.Process = process;
            }
            foreach (var row in _rows)
            {
                var shape = Document.GestureShapes.FirstOrDefault(item => item.Id == row.Rule.ShapeId);
                var conflict = shape == null ? null : FindRuleConflict(row, shape.Id);
                int delay = 0, afterDelay = 0;
                bool invalidSettings = !row.Rule.Blocked && (!int.TryParse(row.Delay, NumberStyles.Integer, CultureInfo.InvariantCulture, out delay) || delay < 0
                    || !int.TryParse(row.AfterDelay, NumberStyles.Integer, CultureInfo.InvariantCulture, out afterDelay) || afterDelay < 0
                    || row.Rule.InputParameter.IndexOfAny(['\r', '\n']) >= 0);
                if (invalidSettings || conflict != null || shape == null
                    || !row.Rule.Blocked && row.Rule.Snapshot == null && row.Rule.ActionId.Length == 0)
                {
                    RevealRule(row); Tabs.SelectedIndex = 0;
                    throw new InvalidDataException(shape == null ? Strings.Get("Ed_GestureDrawHere")
                        : conflict != null ? Strings.Lf("Val_GestureDup", GestureGate.Arrows(shape.Path), conflict.ActionName)
                        : !row.Rule.Blocked && row.Rule.Snapshot == null && row.Rule.ActionId.Length == 0 ? Strings.Get("Flow_StartupTarget")
                        : Strings.Get("Flow_GestureRules"));
                }
                if (!row.Rule.Blocked && row.Rule.Snapshot?.Content is ActionTemplateCall call)
                {
                    try { ActionLibraryDocument.ValidateContent(call, Document.PublicSubprograms, Document); }
                    catch
                    {
                        RevealRule(row);
                        Tabs.SelectedIndex = 0;
                        TemplateSettings.RevealSettings();
                        throw;
                    }
                }
                row.Rule.DelayMs = delay;
                row.Rule.AfterDelayMs = afterDelay;
            }
            Document.GestureRules = _rows.Select(row => row.ForSave()).ToList();
            Document.Validate(validateContent: false);
            _commit?.Invoke(Document);
            if (_embedded) EditorUi.ShowSavedFeedback(SavedBadge);
            else DialogResult = true;
        }
        catch (Exception ex) { BrandDialog.Warn(DialogOwner, Title, ex is InvalidDataException ? Strings.Get("Input_Invalid") + "\n" + ex.Message : ex.Message); }
        finally { _saving = false; }
    }
}
