using System.Diagnostics;
using System.IO;
using System.Windows;
using Clockwork.Core;
using Clockwork.Engine;
using Clockwork.I18n;
using Clockwork.Native;
using Clockwork.Views;

namespace Clockwork;

public partial class App
{
    private ActionLibrary? _actions;
    private bool _savingPanelOrder;
    private ActionNotificationCenter? _actionNotifications;
    private ActionMonitorOsdCenter? _monitorOsds;
    private readonly ActionInputScriptWork _inputScripts = new();
    private bool InputScriptShutdown() => _runner.IsRetired || _configSuperseded || Dispatcher.HasShutdownStarted || Dispatcher.HasShutdownFinished;
    private Task<ActionModuleResult> RunInputScriptAsync(ActionInputScriptPlan plan, Func<bool> cancelled) => _inputScripts.RunAsync(plan, cancelled, InputScriptShutdown);
    private ActionModuleResult RunInputScript(ActionInputScriptPlan plan, Func<bool> cancelled) => RunInputScriptAsync(plan, cancelled).GetAwaiter().GetResult();
    private void ReportNotificationFailure(Exception error) {
        AppendErrorLog(error.ToString()); if (!InputScriptShutdown()) _diag.WarnToast(error.Message);
    }
    private void ShowMonitorOsd(ActionMonitorOsdRequest request, Func<bool> cancelled) => Dispatcher.Invoke(() => {
        if (cancelled()) throw new OperationCanceledException();
        (_monitorOsds ??= new()).Show(request, (id, value, stopped) => ActionMonitorOsd.Write(id, value, () => ActionMonitorNative.Create(stopped), stopped), _diag.WarnToast);
    });
    private void ShowActionNotification(ActionNotificationRequest request, Func<bool> cancelled) => Dispatcher.Invoke(() => {
        if (cancelled()) throw new OperationCanceledException();
        if (Win32.InTestHost) throw new InvalidOperationException("Production notifications require an explicit test replacement.");
        string placement = ActionNotification.DefaultPlacement(_config.Settings.ActionNotifyPlacement);
        int duration = _config.Settings.ActionNotifyDurationSeconds;
        if (duration is < 0 or > 30) throw ActionModules.Invalid("durationSeconds");
        var window = (_actionNotifications ??= new(reportFailure: ReportNotificationFailure)).ShowAsync(request, placement, duration, ExecuteNotificationCommandAsync);
        if (window != null) _diag.AddNotificationTrace(window.Snapshot().Entry());
    });
    private void ReplayActionNotification(ActionNotificationSnapshot snapshot) => Dispatcher.Invoke(() => {
        if (Win32.InTestHost) throw new InvalidOperationException("Production notification replay requires an explicit test replacement.");
        (_actionNotifications ??= new(reportFailure: ReportNotificationFailure)).ReplayAsync(snapshot, ExecuteNotificationCommandAsync);
    });
    private async Task ExecuteNotificationCommandAsync(ActionNotificationRequest request, ActionNotificationCommand command)
    {
        if (command.Operation != "inputscript") { ExecuteNotificationCommand(request, command); return; }
        var result = await RunInputScriptAsync(command.InputScript ?? ActionInputScript.Parse(command.Data), InputScriptShutdown);
        if (!result.Success) throw new InvalidOperationException(result.Error);
    }
    private void ExecuteNotificationCommand(ActionNotificationRequest request, ActionNotificationCommand command)
    {
        bool Stopped() => Dispatcher.HasShutdownStarted || Dispatcher.HasShutdownFinished;
        switch (command.Operation)
        {
            case "none": return;
            case "copy": _actionClipboardWriter.Write(new("text", Text: command.Data), () => false); return;
            case "open" or "run": ActionNotificationLaunch.Execute(command); return;
            case "paste" or "inputtext" or "sendkeys" or "pastefile" or "pasteimage":
                ActionNotificationInput.Execute(command, () => ActionTextOutputNative.Create(Stopped), _actionClipboardWriter.Write,
                    ActionSendKeysNative.Send, milliseconds => { Thread.Sleep(milliseconds); return !Stopped(); }, Stopped, ActionNotificationFiles.Prepare);
                return;
            case "selectfile": ActionSiteMapHost.Open("reveal", ActionNotification.FilePath(command.Data), Stopped); return;
            case "action":
                var document = SavedActionCatalog;
                ActionNotificationAction.Execute(request, command, document,
                    (id, invocation, input) => RunLibraryAction(id, invocation, inputParameter: input, capturedDocument: document));
                return;
            default: throw ActionModules.Invalid(command.Operation);
        }
    }
    private readonly ActionClipboardReader _actionClipboard = new();
    private ActionSiteMapReply MapSiteSource(ActionSiteMapRequest request, Func<bool> cancelled)
    {
        if (Win32.InTestHost) throw new InvalidOperationException("production site mappings require an explicit test replacement");
        if (cancelled()) throw new OperationCanceledException();
        var sites = Dispatcher.Invoke(() => ConfigStore.DeepClone(_config.Sites));
        if (cancelled()) throw new OperationCanceledException();
        return ActionSiteMapHost.Execute(request, sites, ActionSiteMapHost.Open, cancelled);
    }
    private readonly ActionClipboardWriter _actionClipboardWriter = new();
    private ExplorerPathManager? _explorerPaths;
    private void StartExplorerPaths()
    {
        try { _explorerPaths = ExplorerPathManager.Create(error => AppendErrorLog(error.ToString())); }
        catch (Exception error) { AppendErrorLog(error.ToString()); }
    }
    private ActionExplorerPathResult ExplorerPath(ActionExplorerPathRequest request, Func<bool> cancelled)
        => _explorerPaths?.Execute(request, cancelled) ?? new(false, "", [], "", Strings.Get("Flow_ExplorerFailed"));
    private void DisposeExplorerPaths() => _explorerPaths?.Dispose();
    private readonly object _windowEdgeGate = new();
    private WindowEdgeManager? _windowEdges;
    private bool _windowEdgesClosed;
    private IActionWindowEdgeControl WindowEdges()
    {
        lock (_windowEdgeGate) {
            if (_windowEdgesClosed) throw new ObjectDisposedException(nameof(WindowEdgeManager));
            return _windowEdges ??= WindowEdgeManager.Create(AppendErrorLog);
        }
    }
    private void DisposeWindowEdges()
    {
        WindowEdgeManager? manager;
        lock (_windowEdgeGate) { _windowEdgesClosed = true; manager = _windowEdges; }
        manager?.Dispose();
    }
    internal ActionLibraryDocument ActionDocument => _actions?.Document ?? new();
    private readonly ActionLibraryDocument _emptyActionCatalog = new();
    internal ActionLibraryDocument SavedActionCatalog => _actions?.ObserverSnapshot ?? _emptyActionCatalog;
    internal void SavePersonalTemplate(ActionTemplateOverride preset)
    {
        var store = _actions ?? throw new InvalidOperationException(Strings.Get("ActionLibrary_SaveFailed"));
        var draft = store.Draft();
        draft.Templates.Add(preset);
        store.Save(draft);
    }
    internal IReadOnlyList<Reminder> ActionReminderReferences => _config.Reminders;

    internal void ExportConfiguration(string destination)
    {
        if (_configUnreadable || _configSuperseded || _actions == null)
            throw new InvalidOperationException(Strings.Get("Config_BackupUnavailable"));
        ConfigurationTransfer.Export(ConfigurationBackup.Capture(_config, _actions.Document), destination, _cfgPath);
    }

    internal void ImportConfiguration(string json)
    {
        try { ConfigurationTransfer.Import(ConfigurationBackup.Parse(json), _cfgPath); }
        catch (ConfigurationImportException error) when (error.RollbackFailed)
        {
            MarkConfigSuperseded();
            throw;
        }
        MarkConfigSuperseded();
    }

    private void LoadActionLibrary()
    {
        _diag.ReplayActionNotification = ReplayActionNotification;
        try
        {
            Exception? repairError = null;
            try { V3ConfigurationMigration.RepairGeneratedLibrary(_cfgPath); }
            catch (Exception error) { repairError = error; }
            _actions = new ActionLibrary(Path.Combine(CfgDir, ActionLibrary.FileName));
            if (repairError != null) _diag.WarnToast(Strings.Lf("Mark_Exception", repairError.Message));
            if (!_configUnreadable)
            {
                try
                {
                    _actions.MigrateTemplateEntries(_config.Reminders);
                }
                catch (Exception error) { _diag.WarnToast(Strings.Lf("Mark_Exception", error.Message)); }
            }
            _actions.Changed += () =>
            {
                // A panel reorder updates the open view and rebases the embedded drafts in place.
                if (_savingPanelOrder) return;
                // Persistence has committed. A native observer failure must not masquerade as a
                // failed save (notably while taking over a system startup item).
                foreach (Action update in new Action[] { () => _panelHub.Dismiss(), () => _hotkeys.RebindAfterConfigSave(), ApplyKeyboardAssistant, () => _gesture.ApplyMouseHook(),
                    () => { _main?.RefreshActions(); _main?.RefreshStartupActions(); _main?.RefreshReminderRows(); },
                    () => { if (LivePanelUsageIds() is { } liveIds) _usage.PruneTo(liveIds); } }) {
                    try { update(); } catch (Exception error) { _diag.WarnToast(error.Message); }
                }
            };
        }
        catch (Exception ex) { _diag.WarnToast(Strings.Lf("Mark_Exception", ex.Message)); }
        _hotkeys.ActionCatalog = () => _actions?.ObserverSnapshot;
        if (_actions != null)
        {
            try { _runner.ButtonStates.LoadPersistentState(Path.Combine(CfgDir, ActionButtonStates.FileName)); }
            catch (Exception error) { _diag.WarnToast(Strings.Lf("Mark_Exception", error.Message)); }
        }
        try { _runner.StateValues.Load(Path.Combine(CfgDir, ActionStateValues.FileName)); }
        catch (Exception error) { _diag.WarnToast(Strings.Lf("Mark_Exception", error.Message)); }
        _hotkeys.RunActionHotkeys = RunHotkeySelections;
        _hotkeys.OnQuickOpen = target => {
            var action = new ActionDefinition { Name = Strings.Get("Sys_quickOpen"), Content = ActionModules.SmartOpenSelection() };
            RunLibraryAction(action.Id, new(ActionEntrySource.Hotkey), capturedTarget: target,
                capturedDocument: new() { Actions = [action] });
        };
        _panelHub.ActionPages = BuildActionPages;
        _panelHub.SaveTileOrder = SavePanelTileOrder;
        _panelHub.ShowPanelManager = owner => OpenActionPanel(owner);
        _runner.ActionCatalog = () => _actions?.Document;
        _runner.ScheduleLibraryAction = _reminders.CreateLibraryAppointment;
        _runner.PickAppointmentTiming = (seed, cancelled) => Dispatcher.Invoke(() => ActionAppointmentTimingEditor.Edit(null, seed, cancelled, allowRelative: true));
        _gesture.ActionCatalog = () => _actions?.ObserverSnapshot;
        _gesture.RunLibraryGesture = (selection, target) => RunLibraryAction(selection.Action!.Id,
            new(ActionEntrySource.Gesture, selection.Rule.Id) { MouseOrigin = target.Position }, selection.Rule.InputParameter, target.Window,
            selection.Document, selection.Rule.DelayMs, capturedAction: selection.Action, afterDelayMs: selection.Rule.AfterDelayMs);
        _runner.CreateLibraryHost = (invocation, target) => new()
        {
            ReportTrace = ShowActionTrace,
            ShowActionMenu = (request, cancelled) => ShowActionMenu(request, cancelled, target),
            ReadScriptParameters = (request, cancelled) => Dispatcher.Invoke(() => ActionScriptParametersWindow.Prompt(request, cancelled)),
            ShowMessageBox = (request, cancelled) => Dispatcher.Invoke(() => ActionMessageBoxWindow.Prompt(request, cancelled, request.Owner as Window)),
            ShowNotification = ShowActionNotification,
            ReadSelection = (request, cancelled) => ActionSelectWindow.Read(request, cancelled, Dispatcher, request.Owner as Window),
            ReadUserInput = (request, cancelled) => Dispatcher.Invoke(() => ActionUserInputWindow.Prompt(request, cancelled, request.Owner as Window)),
            PickText = (request, cancelled) => ActionTextToolPicker.Read(request, cancelled, Dispatcher),
            ReadScriptSelectionText = (request, cancelled, cleanup, warn) => ActionSelectionText.Read(target, request, cancelled, cleanup, warn),
            Invocation = ActionOriginCapture.ForHost(invocation, target),
            OpenUrl = OpenActionUrl,
            Launch = ActionLauncher.Create(),
            ReadSelectedText = (request, cancelled) => ActionSelectionReader.Read(target, request, cancelled),
            ReadBrowserUrl = ActionBrowserUrlReader.Read,
            MapSiteSource = MapSiteSource,
            AudioControl = ActionAudioNative.Execute,
            PlaySound = ActionSoundNative.Start,
            CreateMonitorSource = ActionMonitorNative.Create,
            CreateProcessSource = ActionProcessNative.Create,
            CreateScriptProcessSource = ActionScriptProcessNative.Create,
            CreateScriptProcessExecutor = ActionScriptLaunchNative.Create,
            CreateScriptProcessKiller = ActionScriptKillNative.Create,
            CreateSystemOperations = ActionSystemNative.Create,
            SmartOpen = ActionSmartOpenHost.Create(),
            ConfirmSystemOperation = (operation, cancelled) => Dispatcher.Invoke(() => ActionSystemConfirmation.Prompt(operation, cancelled)),
            RunProcess = ActionProcessRunner.Create(_diag.WarnToast),
            ShowMonitorOsd = ShowMonitorOsd,
            SelectFiles = (request, cancelled) => ActionFileSelection.Select(target, request, cancelled),
            ExplorerPath = ExplorerPath,
            ReadClipboard = _actionClipboard.Read,
            ReadClipboardImage = _actionClipboard.ReadImage,
            WriteClipboard = _actionClipboardWriter.Write,
            Notify = message => _diag.ShowToast("Clockwork", message),
            ClipboardSnapshot = _actionClipboard.Snapshot,
            CreateWaitWindow = (cancelled, stop) => new ActionWaitWindowPresenter(Dispatcher, cancelled, stop),
            CreateKeyboardSource = options => new ActionKeyboardSource(options),
            ShowKeyboardPrompt = options => ActionKeyboardPrompt.Display(Dispatcher, options),
            CreateTextOutput = ActionTextOutputNative.Create,
            SendKeys = ActionSendKeysNative.Send,
            RunInputScript = RunInputScript,
            CreateKeyInput = ActionTextOutputNative.CreateKeyInput,
            CreateWindowKeyInput = ActionTextOutputNative.CreateWindowKeyInput,
            CreateKeyOperations = ActionKeyOperationNative.Create,
            CreateMouse = ActionMouseNative.Create,
            CreateWindowProbe = ActionWindowProbe.Create,
            CreateWindowInformation = WindowInformationNative.Create,
            CreateWindowOperations = () => WindowOperationsNative.Create(WindowEdges),
            PickWindow = cancelled => Dispatcher.Invoke(() => ActionWindowPicker.Pick(cancelled)),
        };
    }

    private static void OpenActionUrl(string target)
        => Process.Start(new ProcessStartInfo(target) { UseShellExecute = true });

    private void ShowActionTrace(ActionTraceReport report) => Dispatcher.BeginInvoke(() =>
    {
        try
        {
            new ActionTraceWindow(report.ActionName, report.Trace, report.InvocationId)
                { ShowActivated = false, WindowStartupLocation = WindowStartupLocation.CenterScreen }.Show();
        }
        catch (Exception ex) { _diag.WarnToast(Strings.Lf("Mark_Exception", ex.Message)); }
    });

    private async void RunLibraryAction(string identifier, ActionInvocation invocation,
        string? inputParameter = null, nint? capturedTarget = null, ActionLibraryDocument? capturedDocument = null,
        int delayMs = 0, bool showReceipt = false, ActionDefinition? capturedAction = null, int afterDelayMs = 0)
    {
        try
        {
            var document = capturedDocument ?? _actions?.Document ?? throw new InvalidOperationException(Strings.Get("Input_Invalid"));
            var action = capturedAction ?? ActionRuntime.Resolve(document, identifier);
            var target = capturedTarget ?? Win32.ForegroundWindowOfOthers();
            _panelHub.Dismiss();
            var result = await RunLibraryDefinition(action, document, invocation, inputParameter, target, delayMs, afterDelayMs: afterDelayMs);
            if (!string.IsNullOrEmpty(result.Message)) _diag.ShowToast(action.Name, result.Message);
            if (result.ShouldReportFailure)
                _diag.WarnToast(result.Failure?.Error ?? Strings.Get("Flow_SelectionFailed"));
            else if (showReceipt && ManualRunReceipt(result) is { } receipt)
                _diag.ShowToast(action.Name, receipt);
        }
        catch (Exception ex) { _diag.WarnToast(Strings.Lf("Mark_Exception", ex.Message)); }
    }

    internal static string? ManualRunReceipt(ActionFlowResult result)
    {
        if (!string.IsNullOrEmpty(result.Message)) return null;
        if (result.Cancelled) return Strings.Get("Run_Cancelled");
        return result.Completed ? Strings.Get("Run_Completed") : null;
    }

    private bool ShowActionMenu(ActionMenuRequest request, Func<bool> cancelled, nint target) => Dispatcher.Invoke(() =>
    {
        if (cancelled()) return false;
        bool savedTarget = _actions?.Document.Actions.Any(action => action.Id == request.Action.Id) == true;
        var menu = ActionMenuView.Create(request, (parameter, debug) =>
        {
            if (cancelled()) return;
            var saved = _actions?.Document;
            bool exists = saved?.Actions.Any(action => action.Id == request.Action.Id) == true;
            if (!exists && (savedTarget || parameter.StartsWith(ActionScriptMenus.Prefix, StringComparison.Ordinal)))
                _diag.WarnToast(Strings.Lf("Flow_ActionMissing", request.Action.Id));
            else RunLibraryAction(request.Action.Id,
                new(ActionEntrySource.ContextMenu, request.Action.Id) { RecordParameters = debug }, parameter, target, exists ? saved : request.Document);
        }, savedTarget ? () =>
        {
            if (cancelled()) return;
            if (_actions?.Document.Actions.Any(a => a.Id == request.Action.Id) != true)
                _diag.WarnToast(Strings.Lf("Flow_ActionMissing", request.Action.Id));
            else EditAction(_main, request.Action.Id);
        } : null);
        if (menu.Items.Count == 0) return false;
        var timer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(100) };
        timer.Tick += (_, _) => { if (cancelled()) menu.IsOpen = false; };
        menu.Closed += (_, _) => timer.Stop();
        menu.IsOpen = true;
        if (menu.IsOpen) timer.Start();
        return menu.IsOpen;
    });

    private Task<ActionFlowResult> RunLibraryDefinition(ActionDefinition action, ActionLibraryDocument? document = null)
        => RunLibraryDefinition(action, document, new(ActionEntrySource.Preview, action.Id), null, Win32.ForegroundWindowOfOthers());

    internal Task<ActionFlowResult> RunLibraryWithTrace(ActionDefinition action, ActionLibraryDocument document, ActionTraceSession trace)
        => RunLibraryDefinition(action, document, new(ActionEntrySource.Preview, action.Id), null, Win32.ForegroundWindowOfOthers(), trace: trace);

    private Task<ActionFlowResult> RunLibraryWithDebug(ActionDefinition action, ActionLibraryDocument document, ActionDebugSession debug, ActionTraceSession trace)
        => RunLibraryDefinition(action, document, new(ActionEntrySource.Preview, action.Id), null, Win32.ForegroundWindowOfOthers(), trace: trace, debug: debug);

    internal Task<ActionFlowResult> RunLibraryScriptDraft(ActionDefinition action, ActionLibraryDocument document, ActionScriptRunOptions options)
        => RunLibraryDefinition(action, document, new(ActionEntrySource.Preview, action.Id), null, Win32.ForegroundWindowOfOthers(), scriptOptions: options);

    private Task<ActionFlowResult> RunLibraryDefinition(ActionDefinition action, ActionLibraryDocument? document,
        ActionInvocation invocation, string? inputParameter, nint target, int delayMs = 0, ActionTraceSession? trace = null, ActionDebugSession? debug = null,
        ActionScriptRunOptions? scriptOptions = null, int afterDelayMs = 0)
    {
        invocation = ActionOriginCapture.ForHost(invocation, target);
        return _runner.RunLibraryAsync(action, new ActionFlowHost
        {
            Trace = trace,
            Debug = debug,
            ReportTrace = ShowActionTrace,
            ShowActionMenu = (request, cancelled) => ShowActionMenu(request, cancelled, target),
            ReadScriptParameters = (request, cancelled) => Dispatcher.Invoke(() => ActionScriptParametersWindow.Prompt(request, cancelled)),
            ShowMessageBox = (request, cancelled) => Dispatcher.Invoke(() => ActionMessageBoxWindow.Prompt(request, cancelled, request.Owner as Window)),
            ShowNotification = ShowActionNotification,
            ReadSelection = (request, cancelled) => ActionSelectWindow.Read(request, cancelled, Dispatcher, request.Owner as Window),
            ReadUserInput = (request, cancelled) => Dispatcher.Invoke(() => ActionUserInputWindow.Prompt(request, cancelled, request.Owner as Window)),
            PickText = (request, cancelled) => ActionTextToolPicker.Read(request, cancelled, Dispatcher),
            IsCancelled = scriptOptions?.IsCancelled ?? (() => false),
            PromptScriptParameters = scriptOptions?.PromptParameters == true,
            PreviewScriptMenuMethod = scriptOptions?.EntryMethod,
            ReadScriptSelectionText = (request, cancelled, cleanup, warn) => ActionSelectionText.Read(target, request, cancelled, cleanup, warn),
            ScriptLog = scriptOptions?.Log,
            ScriptDebug = scriptOptions?.Debug,
            BeforeScriptForeground = scriptOptions?.BeforeForeground,
            Invocation = invocation,
            AfterRunDelayMs = afterDelayMs,
            OpenUrl = OpenActionUrl,
            Launch = ActionLauncher.Create(),
            ReadSelectedText = (request, cancelled) => ActionSelectionReader.Read(target, request, cancelled),
            ReadBrowserUrl = ActionBrowserUrlReader.Read,
            MapSiteSource = MapSiteSource,
            AudioControl = ActionAudioNative.Execute,
            PlaySound = ActionSoundNative.Start,
            CreateMonitorSource = ActionMonitorNative.Create,
            CreateProcessSource = ActionProcessNative.Create,
            CreateScriptProcessSource = ActionScriptProcessNative.Create,
            CreateScriptProcessExecutor = ActionScriptLaunchNative.Create,
            CreateScriptProcessKiller = ActionScriptKillNative.Create,
            CreateSystemOperations = ActionSystemNative.Create,
            SmartOpen = ActionSmartOpenHost.Create(),
            ConfirmSystemOperation = (operation, cancelled) => Dispatcher.Invoke(() => ActionSystemConfirmation.Prompt(operation, cancelled)),
            RunProcess = ActionProcessRunner.Create(_diag.WarnToast),
            ShowMonitorOsd = ShowMonitorOsd,
            SelectFiles = (request, cancelled) => ActionFileSelection.Select(target, request, cancelled),
            ExplorerPath = ExplorerPath,
            ReadClipboard = _actionClipboard.Read,
            ReadClipboardImage = _actionClipboard.ReadImage,
            WriteClipboard = _actionClipboardWriter.Write,
            Notify = message => _diag.ShowToast("Clockwork", message),
            ClipboardSnapshot = _actionClipboard.Snapshot,
            CreateWaitWindow = (cancelled, stop) => new ActionWaitWindowPresenter(Dispatcher, cancelled, stop),
            CreateKeyboardSource = options => new ActionKeyboardSource(options),
            ShowKeyboardPrompt = options => ActionKeyboardPrompt.Display(Dispatcher, options),
            CreateTextOutput = ActionTextOutputNative.Create,
            SendKeys = ActionSendKeysNative.Send,
            RunInputScript = RunInputScript,
            CreateKeyInput = ActionTextOutputNative.CreateKeyInput,
            CreateHotkeyTargetInput = cancelled => ActionTextOutputNative.CreateWindowKeyInput(target, cancelled),
            CreateWindowKeyInput = ActionTextOutputNative.CreateWindowKeyInput,
            CreateKeyOperations = ActionKeyOperationNative.Create,
            CreateMouse = ActionMouseNative.Create,
            CreateWindowProbe = ActionWindowProbe.Create,
            CreateWindowInformation = WindowInformationNative.Create,
            CreateWindowOperations = () => WindowOperationsNative.Create(WindowEdges),
            PickWindow = cancelled => Dispatcher.Invoke(() => ActionWindowPicker.Pick(cancelled)),
        }, async cancelled =>
        {
            // Let a dismissed panel or minimized editor relinquish the foreground before copying.
            if (invocation.Source == ActionEntrySource.Gesture) await _gesture.WaitForTrailHiddenAsync(cancelled);
            if (!await ActionDelay.WaitAsync((invocation.Source == ActionEntrySource.Gesture ? 0L : 200L) + delayMs, cancelled)) return;
            if (target == 0 && invocation.Source == ActionEntrySource.Preview)
                target = Win32.ForegroundWindowOfOthers();
        }, document ?? _actions?.Document, inputParameter);
    }

    private void RunPrefixHotkey(ActionHotkeyChord chord, nint target)
    {
        if (_actions == null || _configSuperseded || Win32.ForegroundWindowOfOthers() != target) return;
        var routes = ActionHotkeyRouter.Resolve(_actions.ObserverSnapshot, Win32.ProcessNameForWindow(target));
        if (routes.TryGetValue(chord, out var selections)) RunHotkeySelections(selections, target);
    }

    private ActionHotkeyChoiceWindow? _hotkeyChoice;
    private void RunHotkeySelections(IReadOnlyList<ActionHotkeySelection> selections, nint target)
    {
        if (selections.Count == 0) return;
        Dispatcher.BeginInvoke(() => {
            try {
                var chord = ActionHotkeyChord.Parse(selections[0].Trigger.Hotkey)!.Value;
                if (chord.Prefix != 0 && (_configSuperseded || Win32.ForegroundWindowOfOthers() != target)) return;
                var origin = ActionOriginCapture.ForHost(new(ActionEntrySource.Hotkey), target);
                string? ruleId = selections[0].Trigger.Id;
                if (selections.Count > 1) {
                    if (_hotkeyChoice != null) return;
                    var choice = new ActionHotkeyChoiceWindow(selections);
                    if (_main?.IsVisible == true) choice.Owner = _main;
                    else { choice.WindowStartupLocation = WindowStartupLocation.CenterScreen; choice.Topmost = true; DialogForeground.Arm(choice); }
                    _hotkeyChoice = choice;
                    try { if (choice.ShowDialog() != true) return; ruleId = choice.SelectedRuleId; }
                    finally { _hotkeyChoice = null; }
                }
                if (_actions == null) return;
                var current = ActionHotkeyRouter.Resolve(_actions.Document, Win32.ProcessNameForWindow(target));
                var selected = current.GetValueOrDefault(chord)?.FirstOrDefault(item => item.Trigger.Id == ruleId);
                if (selected != null) RunLibraryAction(selected.Action.Id, origin with { SourceId = selected.Trigger.Id },
                    selected.Trigger.InputParameter, target, selected.Document, capturedAction: selected.Action);
            } catch (Exception error) { _diag.WarnToast(error.Message); }
        });
    }

    private void RunExternalAction(ActionRunRequest request)
    {
        request.Validate();
        RunLibraryAction(request.Identifier, new(ActionEntrySource.CommandLine, Interactive: false) { MouseOrigin = request.MouseOrigin, RecordParameters = request.Debug },
            request.InputParameter, new nint(request.TargetWindow));
    }

    private void DrainRunRequest()
    {
        try
        {
            while (RunRequest.Take() is { } request) RunExternalAction(request);
        }
        catch (Exception ex) { _diag.WarnToast(Strings.Lf("Mark_Exception", ex.Message)); }
    }

    private IEnumerable<PanelTilePage> BuildActionPages(string? process)
    {
        if (_actions == null) return [];
        var target = _panelHub.InvocationTarget;
        var pointer = _panelHub.InvocationPointer;
        var mouseOrigin = _panelHub.InvocationMouseOrigin;
        var scriptOrigin = _panelHub.InvocationScriptOrigin;
        return Services.ActionPanelBuilder.Build(() => SavedActionCatalog, process, target,
            _usage.RecordClick, (selection, window) => RunLibraryAction(selection.Action.Id,
                new(ActionEntrySource.Panel, selection.Location.Id) { Pointer = pointer, MouseOrigin = mouseOrigin, ScriptOrigin = scriptOrigin,
                    RecordParameters = System.Windows.Input.Keyboard.IsKeyDown(System.Windows.Input.Key.RightShift) },
                selection.Location.InputParameter, window, selection.Document, capturedAction: selection.Action, afterDelayMs: selection.Location.AfterDelayMs),
            actionId => { _panelHub.Dismiss(); EditAction(_main, actionId); }, RemoveActionLocation,
            groupId => { _panelHub.Dismiss(); OpenActionPanel(_main?.IsVisible == true ? _main : null, groupId); }, _usage._panelUsage,
            (selection, window, parameter, debug) => RunLibraryAction(selection.Action.Id,
                new(ActionEntrySource.ContextMenu, selection.Location.Id) { RecordParameters = debug, Pointer = pointer, MouseOrigin = mouseOrigin,
                    ScriptOrigin = scriptOrigin }, parameter, window, selection.Document, capturedAction: selection.Action, afterDelayMs: selection.Location.AfterDelayMs),
            SchedulePanelAction, _runner.ButtonStates.For,
            actionId => OpenActionData(_main?.IsVisible == true ? _main : null, actionId),
            locationId => { _panelHub.Dismiss(); OpenActionPanel(_main?.IsVisible == true ? _main : null, locationId: locationId); });
    }

    internal PanelLook PanelAppearance => PanelLook.FromSettings(_config.Settings);

    internal void OpenActionPanel(Window? owner, string? groupId = null, string? locationId = null)
    {
        if (_actions == null) return;
        if (owner is not ActionLibraryWindow && _main != null)
        {
            ShowMain();
            _main.ShowPanelPage(groupId, locationId);
            return;
        }
        var library = _actions; var saved = library.ObserverSnapshot;
        var editor = new ActionPanelWindow(saved, _usage._panelUsage, _usage.ResetPanelUsage, groupId: groupId,
            save: document => library.Save(document, saved), locationId: locationId, look: PanelAppearance,
            onLookChanged: ApplyPanelLook, panelSettings: _config.Settings, savePanelSettings: SaveConfig);
        if (owner?.IsVisible == true) editor.Owner = owner;
        else { editor.WindowStartupLocation = WindowStartupLocation.CenterScreen; editor.Topmost = true; DialogForeground.Arm(editor); }
        editor.ShowDialog();
    }

    internal ActionHotkeysWindow? CreateMainHotkeysPage(ActionLibraryDocument snapshot, string legacyFolder)
        => _actions == null ? null : new ActionHotkeysWindow(snapshot, HotkeyError, () => _hotkeys.ActionHotkeyFailures,
            _hotkeys.RefreshActionHotkeys, legacyFolder: legacyFolder);

    internal ActionPanelWindow? CreateMainPanelPage()
    {
        if (_actions == null) return null;
        return new ActionPanelWindow(_actions.ObserverSnapshot, _usage._panelUsage, _usage.ResetPanelUsage,
            look: PanelAppearance, onLookChanged: ApplyPanelLook, panelSettings: _config.Settings, savePanelSettings: SaveConfig);
    }

    internal ActionGesturesWindow? CreateMainGesturePage()
        => _actions == null ? null : new ActionGesturesWindow(_actions.ObserverSnapshot, GestureEditorEnvironment);

    private void ApplyPanelLook(PanelLook look)
    {
        _config.Settings.PanelColumns = PanelMetrics.ClampColumns(look.Columns);
        _config.Settings.PanelTileSize = PanelMetrics.NormalizeSize(look.TileSize);
        _config.Settings.PanelIconOnly = look.IconOnly;
        _config.Settings.PanelShowOps = look.ShowOps;
        _config.Settings.PanelTopRows = look.TopRows;
        _config.Settings.PanelBottomRows = look.BottomRows;
        _config.Settings.PanelLeftTabs = look.LeftTabs;
        _config.Settings.PanelTopTabs = look.TopTabs;
        SaveConfig();
    }

    private void SchedulePanelAction(ActionPanelSelection selection)
    {
        _panelHub.Dismiss();
        try {
            DateTime due = DateTime.Now.AddMinutes(10);
            var seed = new ActionAppointmentTiming { RecurType = "once", ScheduledAt = due, OnceDate = ReminderEngine.DateKey(due), Time = due.ToString("HH:mm", System.Globalization.CultureInfo.InvariantCulture) };
            var timing = ActionAppointmentTimingEditor.Edit(_main?.IsVisible == true ? _main : null, seed, () => false, allowRelative: true);
            if (timing == null) return;
            bool freeze = selection.Location.DirectLaunch != null || selection.Location.Template != null;
            var action = freeze ? ActionTemplateCall.Snapshot(selection.Action, selection.Document) : selection.Action;
            _reminders.CreateLibraryAppointment(new(action, selection.Location.InputParameter, timing.ScheduledAt ?? DateTime.Now,
                FreezeDefinition: freeze, Timing: timing, AfterDelayMs: selection.Location.AfterDelayMs), () => false);
        } catch (Exception error) { _diag.WarnToast(error.Message); }
    }

    private bool SavePanelTileOrder(ActionPanelMove move)
    {
        if (_actions is not { } library) return false;
        var previous = library.ObserverSnapshot;
        _savingPanelOrder = true;
        try
        {
            if (!library.MovePanelLocation(move))
            {
                _diag.WarnToast(Strings.Get("Flow_EntryChanged"));
                return false;
            }
        }
        catch (Exception error)
        {
            _diag.WarnToast(error.Message);
            return false;
        }
        finally { _savingPanelOrder = false; }

        try { _main?.ApplySavedPanelOrder(previous, library.ObserverSnapshot, move); }
        catch (Exception error) { _diag.WarnToast(error.Message); }
        return true;
    }

    private void RemoveActionLocation(string id)
    {
        if (_actions == null) return;
        _panelHub.Dismiss();
        var saved = _actions.Document;
        var location = saved.PanelLocations.FirstOrDefault(p => p.Id == id);
        if (location == null) return;
        if (!BrandDialog.Confirm(_main, Strings.Get("Confirm_Title"),
                Strings.Lf("Confirm_DeleteItem", ActionPanelLayout.Title(new(location, location.Resolve(saved), saved))))) return;
        try
        {
            var draft = _actions.Draft();
            draft.PanelLocations.RemoveAll(p => p.Id == id);
            _actions.Save(draft);
        }
        catch (Exception ex) { _diag.WarnToast(Strings.Lf("Mark_Exception", ex.Message)); }
    }

    internal void OpenStartupActions(Window? owner, string? entryId = null, bool addEntry = false, ActionDefinition? directAction = null)
    {
        if (_actions == null) return;
        try {
            var library = _actions; var saved = library.ObserverSnapshot;
            var editor = new ActionStartupWindow(saved, entryId, document => library.Save(document, saved), addEntry: addEntry,
                directAction: directAction) { Owner = owner };
            if (editor.ShowDialog() == true && owner is MainWindow main) main.RefreshStartupActions(editor.SelectedEntryId);
        } catch (Exception error) { _diag.WarnToast(error.Message); }
    }
    internal void AddStartupPrograms(IReadOnlyList<(string Name, string Path)> programs)
    {
        if (_actions == null) return;
        try {
            var draft = _actions.Draft();
            foreach (var program in programs) {
                var action = new ActionDefinition { Name = program.Name, Content = new StartProgramOperation { Target = program.Path } };
                draft.StartupTriggers.Add(new() { Snapshot = action, Enabled = false });
            }
            _actions.Save(draft);
        } catch (Exception error) { _diag.WarnToast(error.Message); }
    }
    internal (string? TriggerId, string Error) TakeOverStartup(SystemStartupItem item, bool enabled)
    {
        if (_actions == null || !item.CanToggle) return (null, Strings.Get("Warn_TakeoverUnsupported"));
        try { return ActionStartupImport.TakeOver(_actions.Document, ActionStartupImport.Definition(item), _actions.Save,
            () => enabled ? SystemStartupReader.SetItemEnabled(item, false) : "Ok"); }
        catch (Exception error) { return (null, error.Message); }
    }
    internal async void RunStartupEntry(ActionStartupTrigger entry)
    {
        try {
            var document = _actions?.Document ?? throw new InvalidOperationException(Strings.Get("Input_Invalid"));
            var selected = document.StartupTriggers.FirstOrDefault(saved => saved.Id == entry.Id)
                ?? throw new InvalidOperationException(Strings.Get("Flow_EntryChanged"));
            // Running one entry from the list is an explicit test of its action.
            selected.Enabled = true;
            selected.TimeRule = null;
            document.StartupTriggers = [selected];
            var plan = new ActionStartupPlan(document);
            var target = Win32.ForegroundWindowOfOthers(); _panelHub.Dismiss();
            ActionFlowResult? completed = null;
            var result = await _runner.RunStartupActionsAsync(plan, boot: false, target, onActionCompleted: value => completed = value);
            if (result.Summary.Fail > 0) _diag.WarnToast(string.Join("\n", result.LogLines));
            else if (string.IsNullOrEmpty(completed?.Message)) _diag.ShowToast(selected.Resolve(document).Name, Strings.Get(result.Summary.Stopped ? "Run_Cancelled" : "Run_Completed"));
        }
        catch (Exception error) { _diag.WarnToast(Strings.Lf("Mark_Exception", error.Message)); }
    }

    internal void EditAction(Window? owner, string? actionId, ActionDefinition? seed = null)
    {
        if (_actions == null) return;
        var visibleOwner = owner is { IsVisible: true, WindowState: not WindowState.Minimized } ? owner : null;
        if (seed == null && !_actions.ObserverSnapshot.Actions.Any(action => action.Id == actionId))
        {
            BrandDialog.Warn(visibleOwner, Strings.Get("Tab_ActionLibrary"), Strings.Lf("Flow_ActionMissing", actionId ?? ""));
            return;
        }
        var editor = CreateActionEditor(_actions.ObserverSnapshot, _actions.Save, actionId, seed);
        if (visibleOwner != null) editor.Owner = visibleOwner;
        else { editor.WindowStartupLocation = WindowStartupLocation.CenterScreen; DialogForeground.Arm(editor); }
        if (editor.ShowDialog() == true && seed != null && owner is MainWindow main) main.SelectSavedAction(editor.ActionId);
    }

    internal ActionLibraryWindow CreateActionEditor(ActionLibraryDocument snapshot, Action<ActionLibraryDocument, ActionLibraryDocument> save,
        string? actionId, ActionDefinition? seed, bool staged = false, bool privateBody = false)
        => new(snapshot, save, OpenActionUrl, HotkeyError, actionId, RunLibraryDefinition, () => _config.Reminders,
            _usage._panelUsage, _usage.ResetPanelUsage, runWithTrace: RunLibraryWithTrace, runWithDebug: RunLibraryWithDebug,
            runScript: RunLibraryScriptDraft, hotkeyFailures: () => _hotkeys.ActionHotkeyFailures, refreshHotkeys: _hotkeys.RefreshActionHotkeys,
            seed: seed, gestureHost: GestureEditorEnvironment, showActionData: (id, window) => OpenActionData(window, id),
            staged: staged, privateBody: privateBody);

    internal ActionLibraryWindow CreatePrivateActionEditor(ActionLibraryDocument catalog, string actionId,
        Action<ActionLibraryDocument, ActionLibraryDocument> save)
        => CreateActionEditor(catalog, save, actionId, null, staged: true, privateBody: true);

    internal ActionLibraryWindow CreateStagedActionEditor(ActionLibraryDocument catalog, string? actionId, ActionDefinition? seed,
        Action<ActionLibraryDocument, ActionLibraryDocument> save)
        => CreateActionEditor(catalog, save, actionId, seed, staged: true);

    internal void ManageActionTemplates(Window owner)
    {
        if (_actions is not { } library) return;
        var expected = library.ObserverSnapshot;
        var manager = CreateTemplateManager(expected, draft => library.Save(draft, expected));
        manager.Owner = owner;
        if (manager.ShowDialog() == true && manager.LastCreatedActionId is { } id && owner is MainWindow main) main.SelectSavedAction(id);
    }

    internal TemplateManagerWindow CreateTemplateManager(ActionLibraryDocument doc, Action<ActionLibraryDocument> save, string? selectedKey = null)
        => new(doc, selectedKey, save, debugRunner: RunLibraryWithDebug, traceRunner: RunLibraryWithTrace,
            hotkeyError: HotkeyError, reminders: () => _config.Reminders,
            createActionEditor: (draft, seed, stage) => CreateActionEditor(draft, stage, null, seed, staged: true));

    internal void ManagePublicSubprograms(Window owner)
    {
        if (_actions is not { } library) return;
        var expected = library.ObserverSnapshot;
        new PublicSubprogramsWindow(expected, () => _config.Reminders, save: draft => library.Save(draft, expected))
            { Owner = owner }.ShowDialog();
    }

    internal GestureEditorHost GestureEditorEnvironment => new(_config, SaveConfig,
        () => GestureWatch, () => RehookMouse());
    private void OpenActionData(Window? owner, string actionId)
    {
        var action = _actions?.Document.Actions.FirstOrDefault(item => item.Id == actionId);
        if (action == null) return;
        new ActionDataWindow(action.Name, action.Id, _runner.StateValues, OpenActionUrl) { Owner = owner }.ShowDialog();
    }
    internal void OpenActionGestures(Window? owner)
    {
        if (_actions == null) return;
        if (owner is not ActionLibraryWindow && _main != null)
        {
            ShowMain();
            _main.ShowGesturesPage();
            return;
        }
        ActionGestureEditing.Edit(owner, _actions, GestureEditorEnvironment);
    }

    internal void RunMainAction(string actionId)
    {
        try {
            var document = ActionDocument; var action = ActionDefinitions.ResolveId(document, actionId);
            RunLibraryAction(action.Id, new(ActionEntrySource.Direct), capturedDocument: document, showReceipt: true);
        } catch (Exception error) { _diag.WarnToast(error.Message); }
    }
    internal void RunTrayAction(string actionId)
    {
        try {
            var document = ActionDocument; var action = ActionTray.Resolve(document, actionId);
            RunLibraryAction(action.Id, new(ActionEntrySource.Tray, actionId), capturedDocument: document, showReceipt: true);
        } catch (Exception error) { _diag.WarnToast(error.Message); }
    }

    internal string? HotkeyError(string combo)
    {
        var chord = ActionHotkeyChord.Parse(combo);
        if (chord is not { IsReserved: false }) return Strings.Lf("Hotkey_Reserved", combo);
        foreach (var (key, name) in _config.Settings.FunctionHotkeys()) {
            var other = KeyInput.ToHotkeyParams(key)?.Chord;
            if (other is { } function && chord.Value.ConflictsWith(function))
                return Strings.Lf("Val_HotkeyDup", combo, name);
        }
        return null;
    }
}
