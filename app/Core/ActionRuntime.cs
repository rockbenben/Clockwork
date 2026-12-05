using System.Collections.Frozen;
using Clockwork.I18n;

namespace Clockwork.Core;

internal sealed record ActionRunContext
{
    public required ActionRuntime Runtime { get; init; }
    public required ActionDefinition Action { get; init; }
    public required ActionLibraryDocument Document { get; init; }
    public required ActionFlowHost Host { get; init; }
    public required RunBudget Budget { get; init; }
    public required Func<bool> IsCancelled { get; init; }
    public Guid InstanceId { get; init; }
    public int Depth { get; init; }
    public bool ScriptChain { get; init; }
    public ActionScriptMenuCall? ScriptEntry { get; init; }
    public string? InputParameter { get; init; }
    public long StartedMilliseconds { get; init; }
    public DateTimeOffset StartedAt { get; init; }
    public IReadOnlyDictionary<string, object>? InitialVariables { get; init; }
}

internal sealed record ActionDispatchResult(Dictionary<string, object> Outputs, ActionFlowResult? Execution = null);

public sealed class ActionRuntime
{
    internal ActionStateValues StateValues { get; } = new();
    private sealed class Instance(ActionDefinition action)
    {
        private int _stopped, _finished;
        public Guid Id { get; } = Guid.NewGuid();
        public ActionDefinition Action { get; } = action;
        public bool IsStopped => Volatile.Read(ref _stopped) != 0;
        public bool IsFinished => Volatile.Read(ref _finished) != 0;
        public void Stop() => Interlocked.Exchange(ref _stopped, 1);
        public void Finish() => Interlocked.Exchange(ref _finished, 1);
        public TaskCompletionSource<ActionFlowResult> Completion { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    private readonly object _gate = new();
    private readonly Dictionary<Guid, Instance> _instances = new();
    public event Action? ActiveChanged;
    internal event Action? InstanceStarted;
    internal event Action? InstanceFinished;
    public event Action<ActionDefinition, ActionFlowResult>? DetachedCompleted;
    public event Action<ActionDefinition>? StopRequested;
    public bool IsRunning { get { lock (_gate) return _instances.Count > 0; } }
    public int RunningCount(string actionId) { lock (_gate) return _instances.Values.Count(i => i.Action.Id == actionId); }

    public static ActionDefinition Resolve(ActionLibraryDocument document, string identifier)
        => Find(document, identifier) ?? throw new InvalidOperationException(Strings.Lf("Flow_ActionMissing", identifier));

    internal static ActionDefinition? Find(ActionLibraryDocument document, string identifier)
    {
        var byId = document.Actions.FirstOrDefault(a => a.Id == identifier);
        if (byId != null) return byId;
        var byName = document.Actions.Where(a => a.Name == identifier).Take(2).ToArray();
        if (byName.Length > 1) throw new InvalidOperationException(Strings.Lf("Flow_ActionAmbiguous", identifier));
        return byName.FirstOrDefault();
    }

    public void CancelAll()
    {
        lock (_gate) foreach (var instance in _instances.Values) instance.Stop();
    }

    public void RequestGlobalStop()
    {
        lock (_gate) foreach (var instance in _instances.Values)
            if (!instance.Action.RunOptions.IgnoreGlobalStop) instance.Stop();
    }

    public int RequestStop(string actionId, Guid? except = null)
    {
        lock (_gate)
        {
            var targets = _instances.Values.Where(i => i.Action.Id == actionId && i.Id != except).ToArray();
            foreach (var target in targets) target.Stop();
            return targets.Length;
        }
    }

    public Task<ActionFlowResult> RunAsync(ActionDefinition action, ActionFlowHost host,
        ActionLibraryDocument? document = null, string? inputParameter = null, Func<Func<bool>, Task>? prepare = null, RunBudget? budget = null)
        => StartRoot(action, host, document, inputParameter, queued: true, prepare, budget);

    public ActionFlowResult Run(ActionDefinition action, ActionFlowHost host,
        ActionLibraryDocument? document = null, string? inputParameter = null)
        => StartRoot(action, host, document, inputParameter, queued: false).GetAwaiter().GetResult();

    private Task<ActionFlowResult> StartRoot(ActionDefinition action, ActionFlowHost host,
        ActionLibraryDocument? document, string? inputParameter, bool queued, Func<Func<bool>, Task>? prepare = null, RunBudget? budget = null)
    {
        var snapshot = ConfigStore.DeepClone(document ?? new ActionLibraryDocument());
        var definition = ActionTemplateCall.Expand(ConfigStore.DeepClone(action), snapshot);
        // Bind a direct remap after resolving the template, before waiting for key release.
        if (host.Invocation.Source == ActionEntrySource.Hotkey && host.CreateHotkeyTargetInput is { } targetInput
            && (definition.Content is KeysOperation || definition.BuiltinKey == "keys"))
            host = host with { CreateKeyInput = targetInput };
        host = ActionScriptForegroundHosts.Wrap(host);
        snapshot.Actions.RemoveAll(a => a.Id == definition.Id);
        // Private entry bodies are exposed only inside their execution catalog.
        snapshot.StartupTriggers.RemoveAll(entry => entry.Snapshot?.Id == definition.Id);
        snapshot.HotkeyTriggers.RemoveAll(rule => rule.Snapshot?.Id == definition.Id);
        snapshot.GestureRules.RemoveAll(rule => rule.Snapshot?.Id == definition.Id);
        snapshot.PanelLocations.RemoveAll(entry => entry.DirectLaunch?.Id == definition.Id
            || entry.Template != null && (entry.TemplateActionId ?? entry.Id) == definition.Id);
        snapshot.Actions.Add(definition);
        // A trial may contain an unfinished, unrelated draft. Validate each body when it is invoked.
        snapshot.Validate(validateContent: false);
        // The execution catalog can contain drafts; only the saved-state host can attest identity.
        host = host with { SavedActionIds = host.SavedActionIds?.ToFrozenSet(StringComparer.Ordinal), StateOverlay = new() };
        var scriptEntry = ActionScriptMenus.Resolve(definition, host, inputParameter);
        if (scriptEntry?.SourceHash != null) inputParameter = null;
        object FreezeInput(string name, object value)
        {
            var variable = (definition.Content as ActionProgram)?.Variables.FirstOrDefault(v => v.Name == name);
            if (variable?.Type == ActionValueType.Image) return ActionParameters.ConvertValue(value, variable.Type);
            return variable == null ? ActionCapturedValues.Read(ActionCapturedValues.Freeze(value))
                : ActionCapturedValues.ReadVariable(variable, ActionCapturedValues.FreezeVariable(variable, value));
        }
        var initial = host.InitialVariables?.ToDictionary(p => p.Key, p => FreezeInput(p.Key, p.Value), StringComparer.Ordinal);
        return Start(definition, snapshot, host, budget ?? new RunBudget(), 0, inputParameter, null, queued, detached: false, prepare: prepare, initialVariables: initial,
            captureTrace: host.Invocation.RecordParameters, scriptEntry: scriptEntry);
    }

    private Task<ActionFlowResult> Start(ActionDefinition action, ActionLibraryDocument document, ActionFlowHost host,
        RunBudget budget, int depth, string? inputParameter, Func<bool>? parentCancelled, bool queued, bool detached,
        Func<bool>? admissionCancelled = null, Func<Func<bool>, Task>? prepare = null, IReadOnlyDictionary<string, object>? initialVariables = null, bool captureTrace = false, bool scriptChain = false,
        ActionScriptMenuCall? scriptEntry = null)
    {
        action = ActionTemplateCall.Expand(action, document);
        if (depth == 0 && host.ScriptDebug != null && action.Content is not ScriptOperation)
        {
            var error = ActionScriptCompiler.Failure(ActionScriptStage.Runtime, 1, 1, "INVALID_ARGUMENT", "Source debugging requires a script action.");
            return Task.FromResult(new ActionFlowResult(false, false, new Dictionary<string, object>(),
                [new(action.Id, "script", false, error.Message, ActionId: action.Id) { ScriptError = error, Cause = error }]) { Invocation = host.Invocation });
        }
        if (detached) { host.Debug?.Exclude(); host = host with { Debug = null }; }
        if (captureTrace && !host.Invocation.RecordParameters) host = host with { Invocation = host.Invocation with { RecordParameters = true } };
        host = host with { Trace = host.Trace ?? new() };
        var instance = new Instance(action);
        bool script = action.Content is ScriptOperation;
        scriptChain |= script;
        long started = 0; DateTimeOffset startedAt = default;
        try { if (script) { started = host.MonotonicMilliseconds(); startedAt = new(host.Now()); } }
        catch (Exception error)
        {
            var diagnostic = ActionScriptExecution.PreparationError(error);
            return Task.FromResult(new ActionFlowResult(false, false, new Dictionary<string, object>(),
                [new(action.Id, "script", false, Strings.Lf("Script_Error", diagnostic.Line, diagnostic.Column, diagnostic.Code, diagnostic.Message), ActionId: action.Id) { ScriptError = diagnostic, Cause = error }]) { Invocation = host.Invocation, Trace = host.Trace });
        }
        // Child branches can retain this scope after return; a finished caller's deadline is no longer active.
        bool IsCancelled() => instance.IsStopped || host.Debug?.IsStopped == true || host.ScriptDebug?.IsStopped == true || host.IsCancelled() || parentCancelled?.Invoke() == true
            || !instance.IsFinished && action.Content is ScriptOperation { TimeoutSeconds: > 0 } timed && host.MonotonicMilliseconds() - started >= (long)timed.TimeoutSeconds * 1000;
        var context = new ActionRunContext { Runtime = this, Action = action, Document = document, Host = host,
            Budget = budget, InstanceId = instance.Id, Depth = depth, InputParameter = inputParameter, IsCancelled = IsCancelled, InitialVariables = initialVariables,
            StartedMilliseconds = started, StartedAt = startedAt, ScriptChain = scriptChain, ScriptEntry = scriptEntry };
        Exception? admissionError = null;
        bool admissionWasCancelled = false;
        lock (_gate)
        {
            if (admissionCancelled?.Invoke() == true)
                return Task.FromResult(new ActionFlowResult(false, true, new Dictionary<string, object>(), []));
            if (action.RunOptions.SingleInstance && _instances.Values.Any(i => i.Action.Id == action.Id))
                admissionError = new InvalidOperationException(Strings.Lf("Flow_ActionAlreadyRunning", action.Name));
            else _instances.Add(instance.Id, instance);
        }
        if (admissionError != null)
        {
            try
            {
                if (IsCancelled()) { admissionWasCancelled = true; admissionError = new OperationCanceledException(); }
            }
            catch (Exception error) { admissionError = error; }
        }
        // A detached call must report rejected admission rather than a successful dispatch.
        if (admissionError != null && depth > 0) throw admissionError;
        if (admissionError == null) { InstanceStarted?.Invoke(); ActiveChanged?.Invoke(); }
        Task preparation;
        try { preparation = admissionError != null ? Task.FromException(admissionError) : prepare?.Invoke(IsCancelled) ?? Task.CompletedTask; }
        catch (Exception ex) { preparation = Task.FromException(ex); }
        async Task Execute()
        {
            using var trace = host.Trace.Action(action.Id, instance.Id, detached, captureTrace);
            void Report()
            {
                if (captureTrace && host.ReportTrace is { } callback)
                    host.Trace.Report(() => callback(new(action.Id, action.Name, instance.Id, host.Trace)));
            }
            ActionFlowResult Decorate(ActionFlowResult value)
            {
                ActionFlowEvent Event(ActionFlowEvent item)
                {
                    item.ExpressionError?.InAction(action.Id, action.Name);
                    return item with { ActionId = item.ActionId ?? action.Id };
                }
                return value with { Invocation = host.Invocation, Trace = host.Trace, Events = value.Events.Select(Event).ToArray(),
                    TerminalFailure = value.TerminalFailure == null ? null : Event(value.TerminalFailure) };
            }
            ActionFlowResult result; bool executing = false;
            try
            {
                await preparation;
                if (depth > 32) throw new InvalidOperationException(Strings.Get("Flow_ActionCallDepth"));
                if (scriptChain && depth >= 16)
                    throw ActionScriptCompiler.Failure(ActionScriptStage.Runtime, 1, 1, "CALL_DEPTH_LIMIT_EXCEEDED", Strings.Get("Flow_ActionCallDepth"));
                executing = true;
                result = ActionFlowRunner.Run(action.Content, host with
                {
                    IsCancelled = IsCancelled, RunContext = context, StopCurrentInstance = instance.Stop,
                }, budget);
                if (depth == 0 && host.AfterRunDelayMs > 0 && !result.Cancelled
                    && !await ActionDelay.WaitAsync(host.AfterRunDelayMs, IsCancelled).ConfigureAwait(false))
                    result = result with { Completed = false, Cancelled = true };
                result = Decorate(result);
            }
            catch (Exception ex)
            {
                if (script && !executing && !admissionWasCancelled) ex = ActionScriptExecution.PreparationError(ex);
                if (admissionWasCancelled && ReferenceEquals(ex, admissionError) && ex is OperationCanceledException)
                    result = new(false, true, new Dictionary<string, object>(), []);
                else
                {
                    if (ex is ActionExpressionException expression) expression.InAction(action.Id, action.Name);
                    // The cancellation callback itself may have failed. Do not invoke it again while completing the instance.
                    result = new(false, instance.IsStopped, new Dictionary<string, object>(),
                        [new(action.Id, "action", false, ex is ActionScriptException scriptError
                            ? Strings.Lf("Script_Error", scriptError.Line, scriptError.Column, scriptError.Code, scriptError.Message) : ex.Message,
                            ex as ActionExpressionException, ActionId: action.Id) { ScriptError = ex as ActionScriptException, Cause = ex }]);
                }
            }
            result = result with { Invocation = host.Invocation, Trace = host.Trace };
            trace.Linear(result);
            if (depth == 0 && result.Cancelled && host.Debug is { IsStopped: false } debug) debug.Stop();
            if (result.BackgroundCompletion is { } pending)
            {
                var final = new TaskCompletionSource<ActionFlowResult>(TaskCreationOptions.RunContinuationsAsynchronously);
                var linear = result with { BackgroundCompletion = final.Task };
                instance.Completion.TrySetResult(linear);
                try { result = Decorate(await pending.ConfigureAwait(false)); }
                catch (Exception ex)
                {
                    var failure = new ActionFlowEvent(action.Id, "action", false, ex.Message, ex as ActionExpressionException, ActionId: action.Id);
                    result = Decorate(linear with { Completed = false, Cancelled = false, Events = linear.Events.Append(failure).ToArray(), TerminalFailure = failure, BackgroundCompletion = null });
                }
                instance.Finish();
                if (admissionError == null) lock (_gate) _instances.Remove(instance.Id);
                try
                {
                    if (admissionError == null) { InstanceFinished?.Invoke(); ActiveChanged?.Invoke(); }
                    bool lateFailure = result.ShouldReportFailure && (!linear.ShouldReportFailure || result.Failure != linear.Failure);
                    bool lateMessage = !string.IsNullOrEmpty(result.Message) && result.Message != linear.Message;
                    if (detached) DetachedCompleted?.Invoke(action, result);
                    else if (lateFailure || lateMessage)
                    {
                        // The caller already presented the linear outcome; notify only the new parts.
                        var notice = result with { Message = lateMessage ? result.Message : null,
                            TerminalFailure = !lateFailure && result.Failure != null ? result.Failure with { SuppressNotice = true } : result.TerminalFailure };
                        DetachedCompleted?.Invoke(action, notice);
                    }
                }
                finally { trace.Finish(ActionTraceSession.Outcome(result), result.Failure); Report(); if (depth == 0) host.Debug?.Complete(); final.TrySetResult(result); }
                return;
            }
            instance.Finish();
            if (admissionError == null) { lock (_gate) _instances.Remove(instance.Id); InstanceFinished?.Invoke(); }
            trace.Finish(ActionTraceSession.Outcome(result), result.Failure);
            Report();
            if (depth == 0) host.Debug?.Complete();
            instance.Completion.TrySetResult(result);
            if (admissionError == null) ActiveChanged?.Invoke();
            if (detached) DetachedCompleted?.Invoke(action, result);
        }
        if (queued) _ = Task.Run(Execute); else _ = Execute();
        return instance.Completion.Task;
    }

    internal ActionFlowResult Call(ActionRunContext caller, ActionDefinition target, string? input)
        => Start(target, caller.Document, caller.Host, caller.Budget, caller.Depth + 1, input, caller.IsCancelled,
            queued: false, detached: false, admissionCancelled: caller.IsCancelled, scriptChain: true).GetAwaiter().GetResult();

    internal ActionDispatchResult Dispatch(ActionRunContext caller, string operation, string identifier,
        string inputParameter, bool wait, bool hideMessage, int localDepth, bool debug = false, bool onlyCustom = false)
    {
        var target = operation is "StartCurrentAction" or "StopOtherInstance"
            ? caller.Action : Resolve(caller.Document, identifier);
        var outputs = new Dictionary<string, object> { ["isSuccess"] = true };
        switch (operation)
        {
            case "ShowActionContextMenu":
                if (caller.IsCancelled()) return new(new() { ["isSuccess"] = false });
                var items = ActionMenu.Compose(target, caller.Host.ReadActionContextMenu?.Invoke(target.Id), caller.Host.ReadSavedScriptSource?.Invoke(target.Id));
                if (onlyCustom && !ActionMenu.HasCommands(items)) throw new InvalidOperationException(Strings.Get("ActionMenu_Empty"));
                var show = caller.Host.ShowActionMenu ?? throw new InvalidOperationException(Strings.Get("Flow_OpUnavailable"));
                outputs["isSuccess"] = show(new(target, caller.Document, items, onlyCustom), caller.IsCancelled);
                return new(outputs);
            case "StartAction":
            case "StartCurrentAction":
                if (caller.Depth + localDepth >= 32) throw new InvalidOperationException(Strings.Get("Flow_ActionCallDepth"));
                if ((caller.ScriptChain || target.Content is ScriptOperation) && caller.Depth + localDepth >= 15)
                    throw ActionScriptCompiler.Failure(ActionScriptStage.Runtime, 1, 1, "CALL_DEPTH_LIMIT_EXCEEDED", Strings.Get("Flow_ActionCallDepth"));
                if (caller.IsCancelled()) return new(new() { ["isSuccess"] = false });
                var task = Start(target, caller.Document, caller.Host, caller.Budget, caller.Depth + localDepth + 1,
                    inputParameter, wait ? caller.IsCancelled : null, queued: !wait, detached: !wait, admissionCancelled: caller.IsCancelled, captureTrace: debug, scriptChain: caller.ScriptChain);
                outputs["actionTitle"] = target.Name;
                if (!wait) return new(outputs);
                var result = task.GetAwaiter().GetResult();
                outputs["isSuccess"] = result.Completed;
                outputs["output"] = ActionParameters.ConvertValue(result.ReturnValue, ActionValueType.Text);
                return new(outputs, result);
            case "StopAction":
            case "StopOtherInstance":
                RequestStop(target.Id, operation == "StopOtherInstance" ? caller.InstanceId : null);
                if (operation == "StopAction" && !hideMessage) StopRequested?.Invoke(target);
                return new(outputs);
            case "GetRunningActionCount":
                outputs["count"] = (double)RunningCount(target.Id);
                return new(outputs);
            default: throw ActionModules.Invalid(operation);
        }
    }

}
