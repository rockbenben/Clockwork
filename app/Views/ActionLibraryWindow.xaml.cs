using System.Windows;
using System.Windows.Controls;
using Clockwork.Core;
using Clockwork.I18n;
using Clockwork.Native;

namespace Clockwork.Views;

public partial class ActionLibraryWindow : Window
{
    private readonly Action<ActionLibraryDocument, ActionLibraryDocument> _save;
    private readonly ActionLibraryDocument _savedSnapshot;
    private readonly Func<string, string?> _hotkeyError;
    private readonly Func<IReadOnlyList<Reminder>> _reminders;
    private readonly IReadOnlyDictionary<string, PanelUsageStore.TileUsage>? _usage;
    private readonly Action? _resetUsage;
    private readonly Func<ActionDefinition, ActionLibraryDocument, Task<ActionFlowResult>> _runDefinition;
    private readonly Func<ActionDefinition, ActionLibraryDocument, ActionTraceSession, Task<ActionFlowResult>>? _runWithTrace;
    private readonly Func<ActionDefinition, ActionLibraryDocument, ActionDebugSession, ActionTraceSession, Task<ActionFlowResult>>? _runWithDebug;
    private readonly ActionScriptRunner _runScript;
    private readonly ActionEditorTrial _trial;
    private ActionLibraryDocument _draft;
    private ActionDefinition _selected;
    internal string ActionId => _selected.Id;
    private readonly Func<IReadOnlyDictionary<ActionHotkeyChord, bool>>? _hotkeyFailures;
    private readonly Action? _refreshHotkeys;
    private readonly GestureEditorHost? _gestureHost;
    private readonly Action<string, Window>? _showActionData;
    private readonly bool _privateBody;
    private bool _loadingOperation;
    private sealed record OperationOption(string Key, string Label)
    {
        public string Glyph => PanelGlyph.ForKind(Key);
        public override string ToString() => Label;
    }

    public ActionLibraryWindow(ActionLibrary library, Action<string> open, Func<string, string?> hotkeyError,
                               string? actionId = null, Func<ActionDefinition, ActionLibraryDocument, Task<ActionFlowResult>>? runDefinition = null,
                               Func<IReadOnlyList<Reminder>>? reminders = null,
                               IReadOnlyDictionary<string, PanelUsageStore.TileUsage>? usage = null, Action? resetUsage = null,
                               Func<ActionDefinition, ActionLibraryDocument, ActionTraceSession, Task<ActionFlowResult>>? runWithTrace = null,
                               Func<ActionDefinition, ActionLibraryDocument, ActionDebugSession, ActionTraceSession, Task<ActionFlowResult>>? runWithDebug = null,
                               ActionScriptRunner? runScript = null, Func<IReadOnlyDictionary<ActionHotkeyChord, bool>>? hotkeyFailures = null, Action? refreshHotkeys = null,
                               ActionDefinition? seed = null, GestureEditorHost? gestureHost = null, Action<string, Window>? showActionData = null)
        : this(library.ObserverSnapshot, library.Save, open, hotkeyError, actionId, runDefinition, reminders, usage, resetUsage,
            runWithTrace, runWithDebug, runScript, hotkeyFailures, refreshHotkeys, seed, gestureHost, showActionData)
    {
    }

    internal ActionLibraryWindow(ActionLibraryDocument snapshot, Action<ActionLibraryDocument, ActionLibraryDocument> save,
        Action<string> open, Func<string, string?> hotkeyError, string? actionId = null,
        Func<ActionDefinition, ActionLibraryDocument, Task<ActionFlowResult>>? runDefinition = null,
        Func<IReadOnlyList<Reminder>>? reminders = null, IReadOnlyDictionary<string, PanelUsageStore.TileUsage>? usage = null,
        Action? resetUsage = null, Func<ActionDefinition, ActionLibraryDocument, ActionTraceSession, Task<ActionFlowResult>>? runWithTrace = null,
        Func<ActionDefinition, ActionLibraryDocument, ActionDebugSession, ActionTraceSession, Task<ActionFlowResult>>? runWithDebug = null,
        ActionScriptRunner? runScript = null, Func<IReadOnlyDictionary<ActionHotkeyChord, bool>>? hotkeyFailures = null, Action? refreshHotkeys = null,
        ActionDefinition? seed = null, GestureEditorHost? gestureHost = null, Action<string, Window>? showActionData = null,
        bool staged = false, bool privateBody = false)
    {
        InitializeComponent();
        WindowSizing.FitToWorkArea(this, fitWidth: true, initialSizeOnly: true);
        // Native creation can shrink the requested height to the fallback before monitor sizing runs.
        SourceInitialized += (_, _) => Height = Math.Min(760, MaxHeight);
        DarkWindow.Apply(this);
        _save = save; _gestureHost = gestureHost; _privateBody = privateBody;
        _showActionData = showActionData;
        _hotkeyError = hotkeyError; _hotkeyFailures = hotkeyFailures; _refreshHotkeys = refreshHotkeys;
        _reminders = reminders ?? (() => []);
        _usage = usage; _resetUsage = resetUsage;
        ActionFlowHost Host(ActionDefinition action) => new() { OpenUrl = open, Invocation = new(ActionEntrySource.Preview, action.Id),
            ReadScriptParameters = (request, cancelled) => Dispatcher.Invoke(() => ActionScriptParametersWindow.Prompt(request, cancelled)) };
        _runDefinition = runDefinition ?? ((action, document) => action.Content is ScriptOperation
            ? new ActionRuntime().RunAsync(action, Host(action), document) : Task.FromResult(ActionLibrary.Run(action, Host(action), document)));
        _runScript = runScript ?? (runDefinition == null ? (action, document, options) => new ActionRuntime().RunAsync(action,
            Host(action) with { IsCancelled = options.IsCancelled, PromptScriptParameters = options.PromptParameters, ScriptLog = options.Log, ScriptDebug = options.Debug, BeforeScriptForeground = options.BeforeForeground }, document)
            : (_, _, _) => throw new InvalidOperationException(Strings.Get("Flow_OpUnavailable")));
        _runWithTrace = runWithTrace ?? (runDefinition == null ? (action, document, trace) => new ActionRuntime().RunAsync(action,
            Host(action) with { Trace = trace }, document) : null);
        TraceRunButton.IsEnabled = _runWithTrace != null;
        _runWithDebug = runWithDebug ?? (runDefinition == null ? (action, document, debug, trace) => new ActionRuntime().RunAsync(action,
            new() { OpenUrl = open, Invocation = new(ActionEntrySource.Preview, action.Id), Debug = debug, Trace = trace }, document) : null);
        _trial = new(this, TrialStatus, TraceLastButton);
        _savedSnapshot = snapshot;
        _draft = ConfigStore.DeepClone(snapshot);
        if (seed != null) { seed = ActionDefinitions.Fresh(seed); _draft.Actions.Add(seed); actionId = seed.Id; }
        OperationType.ItemsSource = new[] { new OperationOption("openUrl", Strings.Get("Ed_Url")),
            new OperationOption("startProgram", Strings.Get("Kind_app")), new OperationOption("openFile", Strings.Get("Action_OpenFile")),
            new OperationOption("openFolder", Strings.Get("Action_OpenFolder")) }
            .Concat(BasicOperation.Types.Select(type => new OperationOption(type.Kind, Strings.Get(type.Label)))).ToArray();
        _selected = actionId == null ? _draft.Actions.First() : _draft.Resolve(actionId);
        LaunchEditor.TargetBox.LostFocus += (_, _) => RefreshIconPreview();
        LoadAction();
        CommandBindings.Add(new System.Windows.Input.CommandBinding(System.Windows.Input.ApplicationCommands.Save,
            (_, _) => SaveAction(this, new RoutedEventArgs())));
        InputBindings.Add(new System.Windows.Input.KeyBinding(System.Windows.Input.ApplicationCommands.Save,
            System.Windows.Input.Key.S, System.Windows.Input.ModifierKeys.Control));
        if (staged) SaveLibraryButton.Content = Strings.Get("Builder_FinishEditing");
        else if (seed?.Content is ScriptOperation)
            Loaded += (_, _) => Dispatcher.BeginInvoke(() =>
            {
                if (IsLoaded) EditScript(this, new RoutedEventArgs());
            });
        else if (seed?.Content is ActionTemplateCall)
            Loaded += (_, _) => TemplateSettings.RevealSettings(focusFirst: true);
        else if (seed != null) OpenNewProgramOnLoad();
        if (privateBody)
        {
            EntryPointsTab.Visibility = ActionDataButton.Visibility = Visibility.Collapsed;
            PrivateReferencesButton.Visibility = Visibility.Visible;
            ActionAdvancedOptions.IsExpanded = false;
        }
    }

    internal void OpenNewProgramOnLoad()
    {
        if (_selected.Content is not ActionProgram workflow || workflow.Variables.Any(v => !string.IsNullOrWhiteSpace(v.SettingLabel))) return;
        Loaded += (_, _) => Dispatcher.BeginInvoke(() =>
        {
            if (IsLoaded && !EditSelectedProgram()) Close();
        });
    }

    private void Capture()
    {
        _selected.Name = NameBox.Text.Trim();
        _selected.Icon = IconBox.Text.Trim();
        _selected.Description = DescriptionBox.Text;
        if (_selected.Content is not ActionTemplateCall)
        {
            _selected.RunOptions.SingleInstance = SingleInstanceBox.IsChecked == true;
            _selected.RunOptions.IgnoreGlobalStop = IgnoreGlobalStopBox.IsChecked == true;
            _selected.MenuDefinition = MenuDefinitionBox.Text;
        }
        if (_selected.Content is UrlOperation url) url.Url = UrlBox.Text.Trim();
        LaunchEditor.Capture(); BasicEditor.Capture(); TemplateSettings.Capture();

    }

    private void LoadAction()
    {
        bool saved = _savedSnapshot.Actions.Any(action => action.Id == _selected.Id);
        ActionDataButton.IsEnabled = _showActionData != null && saved;
        RefreshTriggerSummaries();
        NameBox.Text = _selected.Name;
        IconBox.Text = _selected.Icon;
        DescriptionBox.Text = _selected.Description;
        ShowRunOptions();
        ShowOperation();
    }

    private void ShowRunOptions()
    {
        var template = _selected.Content is ActionTemplateCall call ? call.Source(_draft) : null;
        SingleInstanceBox.IsEnabled = IgnoreGlobalStopBox.IsEnabled = MenuDefinitionBox.IsEnabled = template == null;
        SingleInstanceBox.IsChecked = (template ?? _selected).RunOptions.SingleInstance;
        IgnoreGlobalStopBox.IsChecked = (template ?? _selected).RunOptions.IgnoreGlobalStop;
        MenuDefinitionBox.Text = (template ?? _selected).MenuDefinition;
        ActionAdvancedOptions.IsExpanded = !_privateBody
            && (SingleInstanceBox.IsChecked == true || IgnoreGlobalStopBox.IsChecked == true
                || !string.IsNullOrWhiteSpace(MenuDefinitionBox.Text));
    }

    private void PickActionIcon(object sender, RoutedEventArgs e)
    {
        if (IconPickerWindow.Pick(this, IconBox.Text) is { } icon) IconBox.Text = icon;
    }

    private void IconBox_TextChanged(object sender, TextChangedEventArgs e) => RefreshIconPreview();

    private void RefreshIconPreview()
    {
        if (ActionIconPreviewBtn == null) return;
        var brush = (TryFindResource("BrushPaper") as System.Windows.Media.Brush) ?? System.Windows.Media.Brushes.Gray;
        var iconText = IconBox.Text.Trim();
        var kind = ActionLaunch.Kind(_selected.Content);
        string? target = _selected.Content is LaunchOperation
            ? LaunchEditor.TargetBox.Text.Trim()
            : (_selected.Content as UrlOperation)?.Url;
        var spec = PanelIcon.Resolve(iconText, kind, target);
        ActionIconPreviewBtn.Content = IconVisual.Make(spec, 22, brush);
    }

    private void ShowOperation()
    {
        _loadingOperation = true;
        try {
            OperationTypePanel.Visibility = _selected.Content is ActionProgram or ScriptOperation or ActionTemplateCall ? Visibility.Collapsed : Visibility.Visible;
            OperationType.SelectedValue = ActionLaunch.Kind(_selected.Content);
            UrlBox.Text = (_selected.Content as UrlOperation)?.Url ?? "";
            UrlPanel.Visibility = _selected.Content is UrlOperation ? Visibility.Visible : Visibility.Collapsed;
            LaunchEditor.SetOperation(_selected.Content as LaunchOperation);
            WorkflowSettings.ShowSettings(_selected.Content as ActionProgram);
            TemplateSettings.Show(_selected.Content, _draft, () => { Capture(); return _selected; },
                call => { _selected.Content = call; ShowRunOptions(); }, traceRunner: _runWithTrace);
            SavePresetButton.Visibility = _selected.Content is ActionProgram or BasicOperation or StartProgramOperation ? Visibility.Visible : Visibility.Collapsed;
            BasicEditor.SetOperation(_selected.Content as BasicOperation);
            ProgramButton.Visibility = _selected.Content is ActionProgram ? Visibility.Visible : Visibility.Collapsed;
            ScriptButton.Visibility = _selected.Content is ScriptOperation ? Visibility.Visible : Visibility.Collapsed;
            ProgramSummary.Visibility = _selected.Content is ActionProgram ? Visibility.Visible : Visibility.Collapsed;
            ProgramSummary.Text = _selected.Content is ActionProgram program
                ? Strings.Lf("Builder_StepCount", program.Steps.Count) : "";
            var previewLines = _selected.Content is ActionProgram workflow ? ActionModules.PreviewLines(workflow, 8) : [];
            ProgramStepsList.ItemsSource = previewLines;
            ProgramStepsCard.Visibility = previewLines.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            RefreshIconPreview();
        } finally { _loadingOperation = false; }
    }

    private void SavePreset(object sender, RoutedEventArgs e)
    {
        try
        {
            Capture();
            if (TemplateSettingsEditor.EditPreset(this, _draft, _selected, _runWithTrace) is not { } preset) return;
            _draft.Templates.Add(preset);
            _selected.Content = new ActionTemplateCall { Key = preset.Key };
            LoadAction();
        }
        catch (Exception error) { BrandDialog.Warn(this, Strings.Get("Tpl_SaveAs"), error.Message); }
    }

    private void RefreshTriggerSummaries()
    {
        TrayToggleChk.IsChecked = _draft.TrayActions.Contains(_selected.Id);
        HotkeySummary.Text = Strings.Lf("Trigger_HotkeyHint", _draft.HotkeyTriggers.Count(rule => rule.ActionId == _selected.Id));
        StartupSummary.Text = Strings.Lf("Trigger_StartupHint", _draft.StartupTriggers.Count(rule => rule.ActionId == _selected.Id));
        PanelSummary.Text = Strings.Lf("Trigger_PanelHint", _draft.PanelLocations.Count(rule => rule.ActionId == _selected.Id));
        GestureSummary.Text = Strings.Lf("Trigger_GestureHint", _draft.GestureRules.Count(rule => rule.ActionId == _selected.Id));
    }

    private void TrayToggle_Click(object sender, RoutedEventArgs e)
    {
        _draft.TrayActions.RemoveAll(id => id == _selected.Id);
        if (TrayToggleChk.IsChecked == true) _draft.TrayActions.Add(_selected.Id);
    }
    private void OperationTypeChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loadingOperation || OperationType.SelectedValue is not string key || key == ActionLaunch.Kind(_selected.Content)) return;
        Capture();
        _selected.Content = (ActionContent?)BasicOperation.Create(key) ?? (key switch { "startProgram" => new StartProgramOperation(), "openFile" => new OpenFileOperation(),
            "openFolder" => new OpenFolderOperation(), _ => new UrlOperation() });
        ShowOperation();
    }

    private void EditProgram(object sender, RoutedEventArgs e) => EditSelectedProgram();
    private bool EditSelectedProgram()
    {
        Capture();
        if (_selected.Content is not ActionProgram program) return false;
        var editor = new ActionProgramWindow(program, new(_draft, _selected.Id, Reminders: _reminders,
            CanEditPublicSubprograms: !_privateBody, DebugRunner: _runWithDebug,
            TrialRunner: _runDefinition, TraceRunner: _runWithTrace)) { Owner = this, ShowActivated = ShowActivated };
        if (editor.ShowDialog() == true)
        {
            editor.CallRepairs.CopyTo(_draft);
            _selected.Content = editor.Program;
            editor.CopyActionSettingsTo(_selected);
            NameBox.Text = _selected.Name; DescriptionBox.Text = _selected.Description; IconBox.Text = _selected.Icon;
            SingleInstanceBox.IsChecked = _selected.RunOptions.SingleInstance;
            IgnoreGlobalStopBox.IsChecked = _selected.RunOptions.IgnoreGlobalStop; MenuDefinitionBox.Text = _selected.MenuDefinition;
            _draft.PublicSubprograms = editor.LibraryDraft.PublicSubprograms;
            ShowOperation();
            return true;
        }
        return false;
    }

    private void EditScript(object sender, RoutedEventArgs e)
    {
        Capture(); if (_selected.Content is not ScriptOperation) return;
        var editor = new ActionScriptWindow(_selected, _draft, _runScript) { Owner = this, ShowActivated = ShowActivated };
        if (editor.ShowDialog() == true)
        {
            _selected.Name = editor.Definition.Name; _selected.Description = editor.Definition.Description;
            _selected.RunOptions = editor.Definition.RunOptions; _selected.Content = editor.Definition.Content;
            NameBox.Text = _selected.Name; DescriptionBox.Text = _selected.Description;
            SingleInstanceBox.IsChecked = _selected.RunOptions.SingleInstance;
            IgnoreGlobalStopBox.IsChecked = _selected.RunOptions.IgnoreGlobalStop;
        }
    }

    private async void TryAction(object sender, RoutedEventArgs e)
    {
        ActionLibraryDocument preview;
        try
        {
            Capture();
            ActionLibraryDocument.ValidateContent(_selected.Content, _draft.PublicSubprograms, _draft);
            preview = ConfigStore.DeepClone(_draft);
        }
        catch (Exception ex) { ShowError(ex); return; }
        bool showReport = ReferenceEquals(sender, TraceRunButton);
        await _trial.RunAsync(preview.Resolve(_selected.Id), preview, _runDefinition, showReport ? _runWithTrace : null, showReport);
    }

    private void ShowTrace(object sender, RoutedEventArgs e) => _trial.ShowReport();

    private void SaveAction(object sender, RoutedEventArgs e)
    {
        Capture();
        try
        {
            ActionHotkeyRouter.ValidateEnabledBindings(_draft, _hotkeyError);
            _save(_draft, _savedSnapshot);
            DialogResult = true;
        }
        catch (Exception ex) { ShowError(ex); }
    }

    private void ShowError(Exception ex) => BrandDialog.Warn(this, Title,
        Strings.Get("Input_Invalid") + "\n" + ex.Message);

    private void FindActionReferences(object sender, RoutedEventArgs e)
    {
        Capture();
        var editors = new ActionReferenceEditors(() => _draft, AcceptEntryChanges, _reminders, _hotkeyError, staged: true);
        new ActionReferencesWindow(_selected.Name, () => new ActionReferenceIndex(_draft, _reminders()).ForAction(_selected.Id), editors)
            { Owner = this, ShowActivated = ShowActivated }.ShowDialog();
    }

    private void ManageStartup(object sender, RoutedEventArgs e)
    {
        Capture();
        var editor = new ActionStartupWindow(_draft, actionId: _selected.Id) { Owner = this };
        if (editor.ShowDialog() == true) AcceptEntryChanges(editor.Document);
    }

    private void ManageGestures(object sender, RoutedEventArgs e)
    {
        Capture();
        var editor = new ActionGesturesWindow(_draft, _gestureHost, actionId: _selected.Id) { Owner = this };
        if (editor.ShowDialog() == true) AcceptEntryChanges(editor.Document);
    }

    private void ManageHotkeys(object sender, RoutedEventArgs e)
    {
        Capture();
        var editor = new ActionHotkeysWindow(_draft, _hotkeyError, _hotkeyFailures, _refreshHotkeys, actionId: _selected.Id) { Owner = this };
        if (editor.ShowDialog() == true) AcceptEntryChanges(editor.Document);
    }

    private void ManagePanel(object sender, RoutedEventArgs e)
    {
        Capture();
        var editor = new ActionPanelWindow(_draft, _usage, _resetUsage, actionId: _selected.Id,
            look: (System.Windows.Application.Current as App)?.PanelAppearance) { Owner = this, ShowActivated = ShowActivated };
        if (editor.ShowDialog() == true) AcceptEntryChanges(editor.Document);
    }

    private void AcceptEntryChanges(ActionLibraryDocument document)
    {
        _draft = document;
        _selected = _draft.Resolve(_selected.Id);
        LoadAction();
    }

    private void ShowActionData(object sender, RoutedEventArgs e)
    {
        if (_savedSnapshot.Actions.Any(action => action.Id == _selected.Id))
            _showActionData?.Invoke(_selected.Id, this);
    }
}
