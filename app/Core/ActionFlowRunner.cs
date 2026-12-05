using System.Globalization;
using Clockwork.I18n;
using Flow = Clockwork.Core.ActionFlowControl;

namespace Clockwork.Core;

public sealed record ActionLoopFrame(string StepId, long Index);

public sealed record ActionFlowHost
{
    public required Action<string> OpenUrl { get; init; }
    public Action<ActionLaunchRequest, Func<bool>> Launch { get; init; } = (_, _) => throw new InvalidOperationException(Strings.Get("Flow_OpUnavailable"));
    public ActionInvocation Invocation { get; init; } = new();
    public Func<ActionSelectedTextRequest, Func<bool>, SelectedTextResult> ReadSelectedText { get; init; } = (_, _) => new(false, "");
    public Func<Func<bool>, ActionBrowserUrlReply>? ReadBrowserUrl { get; init; }
    public Func<ActionSiteMapRequest, Func<bool>, ActionSiteMapReply>? MapSiteSource { get; init; }
    public Func<ActionAudioRequest, Func<bool>, ActionAudioReply>? AudioControl { get; init; }
    public Func<ActionSoundRequest, Func<bool>, Task>? PlaySound { get; init; }
    public Func<Func<bool>, IActionMonitorSource>? CreateMonitorSource { get; init; }
    public Func<Func<bool>, IActionProcessSource>? CreateProcessSource { get; init; }
    public Func<Func<bool>, IActionScriptProcessSource>? CreateScriptProcessSource { get; init; }
    public Func<IActionScriptProcessExecutor>? CreateScriptProcessExecutor { get; init; }
    public Func<Func<bool>, IActionScriptProcessKiller>? CreateScriptProcessKiller { get; init; }
    public Func<Func<bool>, IActionSystemOperations>? CreateSystemOperations { get; init; }
    public Func<string, Func<bool>, bool>? ConfirmSystemOperation { get; init; }
    public Action<ActionSmartOpenRequest, Func<bool>>? SmartOpen { get; init; }
    public Func<ActionRunProcessRequest, Func<bool>, Task<ActionModuleResult>>? RunProcess { get; init; }
    public Action<ActionMonitorOsdRequest, Func<bool>>? ShowMonitorOsd { get; init; }
    public ActionSelectionTextReader? ReadScriptSelectionText { get; init; }
    public Func<ActionSelectedFilesRequest, Func<bool>, ActionSelectedFilesResult>? SelectFiles { get; init; }
    public Func<ActionExplorerPathRequest, Func<bool>, ActionExplorerPathResult>? ExplorerPath { get; init; }
    public Func<ActionMessageBoxRequest, Func<bool>, string>? ShowMessageBox { get; init; }
    public Func<ActionUserInputRequest, Func<bool>, ActionUserInputReply>? ReadUserInput { get; init; }
    public Func<ActionTextSelectRequest, Func<bool>, string?>? PickText { get; init; }
    public Func<ActionSelectRequest, Func<bool>, ActionSelectReply>? ReadSelection { get; init; }
    internal ActionSelectMemory? SelectionMemory { get; init; }
    public Action<ActionNotificationRequest, Func<bool>>? ShowNotification { get; init; }
    public Func<ActionClipboardRequest, Func<bool>, ActionClipboardBuffer?> ReadClipboard { get; init; }
        = (_, _) => throw new InvalidOperationException(Strings.Get("Flow_ClipboardUnavailable"));
    public Func<Func<bool>, ActionClipboardImageData?> ReadClipboardImage { get; init; } = _ => throw new InvalidOperationException(Strings.Get("Flow_ClipboardUnavailable"));
    public Func<bool> IsCancelled { get; init; } = () => false;
    public Func<int, bool>? Wait { get; init; }
    public Func<DateTime> Now { get; init; } = () => DateTime.Now;
    public Func<ActionAppointmentRequest, Func<bool>, string>? ScheduleAction { get; init; }
    public IReadOnlyDictionary<string, object>? InitialVariables { get; init; }
    public Func<ActionAppointmentTiming, Func<bool>, ActionAppointmentTiming?>? PickAppointmentTiming { get; init; }
    public Action<ActionClipboardWriteRequest, Func<bool>> WriteClipboard { get; init; } = (_, _) => throw new InvalidOperationException(Strings.Get("Flow_ClipboardWriteUnavailable"));
    public Action<string> Notify { get; init; } = _ => throw new InvalidOperationException(Strings.Get("Flow_ClipboardNotifyUnavailable"));
    public Func<ActionClipboardSnapshot> ClipboardSnapshot { get; init; } = () => throw new InvalidOperationException(Strings.Get("Flow_ClipboardUnavailable"));
    public Func<Func<bool>, Action, IActionWaitWindow>? CreateWaitWindow { get; init; }
    public Func<ActionKeyboardOptions, IActionKeyboardSource>? CreateKeyboardSource { get; init; }
    public Func<ActionKeyboardOptions, IDisposable>? ShowKeyboardPrompt { get; init; }
    public Func<ActionWindowRequest, IActionWindowProbe>? CreateWindowProbe { get; init; }
    public Func<IActionWindowInformationSource>? CreateWindowInformation { get; init; }
    public Func<IActionWindowOperations>? CreateWindowOperations { get; init; }
    public Func<Func<bool>, IActionTextOutputSession>? CreateTextOutput { get; init; }
    public Action<string, Func<bool>>? SendKeys { get; init; }
    public Func<ActionInputScriptPlan, Func<bool>, ActionModuleResult>? RunInputScript { get; init; }
    public Func<Func<bool>, IActionKeyInputSession>? CreateKeyInput { get; init; }
    internal Func<Func<bool>, IActionKeyInputSession>? CreateHotkeyTargetInput { get; init; }
    public Func<long, Func<bool>, IActionWindowKeySession>? CreateWindowKeyInput { get; init; }
    public Func<Func<bool>, IActionKeyOperations>? CreateKeyOperations { get; init; }
    public Func<Func<bool>, IActionMouse>? CreateMouse { get; init; }
    public Func<Func<bool>, long>? PickWindow { get; init; }
    public Func<long> MonotonicMilliseconds { get; init; } = () => Environment.TickCount64;
    public ActionTraceSession? Trace { get; init; }
    public ActionDebugSession? Debug { get; init; }
    public ActionScriptDebugSession? ScriptDebug { get; init; }
    public Action<Func<bool>>? BeforeScriptForeground { get; init; }
    public Action<ActionTraceReport>? ReportTrace { get; init; }
    public Func<ActionMenuRequest, Func<bool>, bool>? ShowActionMenu { get; init; }
    public Func<ActionScriptInputRequest, Func<bool>, IReadOnlyDictionary<string, object?>?>? ReadScriptParameters { get; init; }
    public bool PromptScriptParameters { get; init; }
    public Action<ActionScriptLog>? ScriptLog { get; init; }
    internal int AfterRunDelayMs { get; init; }
    internal IReadOnlySet<string>? SavedActionIds { get; init; }
    internal ActionStateOverlay? StateOverlay { get; init; }
    internal Action<string, ActionBadge?>? SetActionBadge { get; init; }
    internal Action<string, ActionOverlay?>? SetActionOverlay { get; init; }
    internal Action<string, ActionScriptMenu?>? SetActionContextMenu { get; init; }
    internal Func<string, ActionScriptMenu?>? ReadActionContextMenu { get; init; }
    internal Func<string, string?>? ReadSavedScriptSource { get; init; }
    internal string? PreviewScriptMenuMethod { get; init; }
    internal Guid TraceInvocationId { get; init; }
    internal Action? StopCurrentInstance { get; init; }
    internal ActionWaitSession? WaitSession { get; init; }
    internal ActionRunContext? RunContext { get; init; }
    internal ActionForceStop? ForceStop { get; init; }
    internal ActionBranchLifetime? Branches { get; init; }
    internal object? DialogOwner { get; init; }
}

public sealed record ActionFlowEvent(string StepId, string Module, bool Success, string? Error,
    ActionExpressionException? ExpressionError = null, string? SubprogramId = null, string? ActionId = null,
    ActionSubprogramScope? SubprogramScope = null)
{
    public bool SuppressNotice { get; init; }
    public bool SuppressDebug { get; init; }
    public IReadOnlyList<string> GroupPath { get; init; } = Array.Empty<string>();
    public bool Concurrent { get; init; }
    public bool CleanupFailed { get; init; }
    public ActionScriptException? ScriptError { get; init; }
    internal Exception? Cause { get; init; }
    public bool BudgetExhausted { get; init; }
    public IReadOnlyList<ActionLoopFrame> LoopPath { get; init; } = Array.Empty<ActionLoopFrame>();
}
public sealed record ActionFlowResult(bool Completed, bool Cancelled,
    IReadOnlyDictionary<string, object> Variables, IReadOnlyList<ActionFlowEvent> Events,
    bool Stopped = false, object? ReturnValue = null, string? Message = null, bool ForceStopped = false,
    ActionInvocation? Invocation = null)
{
    internal ActionFlowControl Control { get; init; }
    internal bool CancelBackgroundOnReturn { get; init; }
    internal ActionFlowEvent? TerminalFailure { get; init; }
    public Task<ActionFlowResult>? BackgroundCompletion { get; init; }
    public ActionTraceSession? Trace { get; init; }
    public IReadOnlyList<ActionScriptLog> ScriptLogs { get; init; } = [];
    public ActionFlowEvent? Failure => TerminalFailure ?? Events.LastOrDefault(e => !e.Success);
    public bool ShouldReportFailure => !Completed && !Cancelled && Failure?.SuppressNotice != true;
}

public static class ActionFlowRunner
{
    private static void Launch(LaunchOperation operation, ActionFlowHost host)
    {
        if (host.IsCancelled()) throw new OperationCanceledException();
        var request = ActionLaunch.Request(operation) with {
            Interactive = host.Invocation?.Interactive ?? true, UseStartupToken = host.Invocation?.IsUnattendedStartup == true
        };
        host.Launch(request, host.IsCancelled);
    }

    public static ActionFlowResult Run(ActionContent content, ActionFlowHost host)
    {
        bool ownsDebug = host.Debug != null && host.RunContext == null;
        try
        {
            var result = Run(content, host, new RunBudget());
            if (!ownsDebug) return result;
            if (result.Cancelled) host.Debug!.Stop();
            async Task<ActionFlowResult> FinishDebug(Task<ActionFlowResult> pending)
            { try { return await pending.ConfigureAwait(false); } finally { host.Debug!.Complete(); } }
            if (result.BackgroundCompletion is { } background) return result with { BackgroundCompletion = FinishDebug(background) };
            host.Debug!.Complete(); return result;
        }
        catch { if (ownsDebug) host.Debug!.Complete(); throw; }
    }

    internal static ActionFlowResult Run(ActionContent content, ActionFlowHost host, RunBudget budget)
    {
        var supplied = host;
        host = host with { Trace = host.Trace ?? new(), TraceInvocationId = host.RunContext?.InstanceId ?? Guid.NewGuid(),
            IsCancelled = () => supplied.IsCancelled() || supplied.Debug?.IsStopped == true };
        var variables = new Dictionary<string, object>(StringComparer.Ordinal);
        var events = new List<ActionFlowEvent>();
        if (content is UrlOperation url)
        {
            if (host.IsCancelled()) return new(false, true, variables, events) { Trace = host.Trace };
            ActionLibrary.RunOperation(url, target => { if (!host.IsCancelled()) host.OpenUrl(target); });
            bool cancelled = host.IsCancelled();
            return new(!cancelled, cancelled, variables, events) { Trace = host.Trace };
        }
        if (content is LaunchOperation launch)
        {
            try { Launch(launch, host); }
            catch (OperationCanceledException) when (host.IsCancelled()) { return new(false, true, variables, events) { Trace = host.Trace }; }
            bool cancelled = host.IsCancelled();
            return new(!cancelled, cancelled, variables, events) { Trace = host.Trace };
        }
        var script = content as ScriptOperation;
        var program = script == null ? content is BasicOperation basic ? basic.Build() : (ActionProgram)content : null;
        var shared = host.RunContext?.Document.PublicSubprograms ?? [];
        if (program != null) ActionProgramValidator.Validate(program, shared: shared);
        var forceStop = new ActionForceStop();
        var admitted = host;
        var session = new ActionWaitSession(host.CreateWaitWindow,
            () => admitted.IsCancelled() || forceStop.Value != null, host.StopCurrentInstance);
        var branches = new ActionBranchLifetime(session, forceStop, () => admitted.IsCancelled() || session.StopRequested);
        host = host with { WaitSession = session, ForceStop = forceStop, Branches = branches, SelectionMemory = new(),
            IsCancelled = () => admitted.IsCancelled() || session.StopRequested || forceStop.Value != null || branches.IsCancelled };
        if (host.RunContext != null) host = host with { RunContext = host.RunContext with { IsCancelled = host.IsCancelled } };
        try
        {
            if (script != null) return ActionScriptExecution.Run(script, host, branches.Complete);
            var result = Execute(program!, host, budget, program!.Subprograms, shared, 0);
            if (result.Stopped && result.CancelBackgroundOnReturn) branches.Abort();
            return branches.Complete(result);
        }
        catch { session.Dispose(); throw; }
    }

    internal static ActionFlowResult CallPublicSubprogram(ActionSubprogram target, IReadOnlyDictionary<string, object> arguments,
        ActionFlowHost host, RunBudget budget)
        => ExecuteSubprogram(target, ActionSubprogramScope.Public, arguments, host, budget, [],
            host.RunContext?.Document.PublicSubprograms ?? [], 1, new());

    private static ActionFlowResult ExecuteSubprogram(ActionSubprogram target, ActionSubprogramScope targetScope,
        IReadOnlyDictionary<string, object> arguments, ActionFlowHost host, RunBudget budget,
        IReadOnlyList<ActionSubprogram> local, IReadOnlyList<ActionSubprogram> shared, int depth, ActionFlowJournal journal, HashSet<string>? writes = null)
    {
        var body = new ActionProgram { Variables = target.Variables, Steps = target.Steps };
        if (targetScope == ActionSubprogramScope.Public) ActionProgramValidator.Validate(body, local, shared);
        using var scope = journal.Enter(item => {
            item.ExpressionError?.InSubprogram(target.Id, target.Name, targetScope);
            return item with { SubprogramId = item.SubprogramId ?? target.Id, SubprogramScope = item.SubprogramScope ?? targetScope };
        });
        try { return Execute(body, host, budget, local, shared, depth, arguments, journal, writtenVariables: writes); }
        catch (ActionExpressionException error)
        {
            if (host.RunContext is { } context) error.InAction(context.Action.Id, context.Action.Name);
            throw error.InSubprogram(target.Id, target.Name, targetScope);
        }
    }

    private static ActionFlowResult Execute(ActionProgram program, ActionFlowHost host, RunBudget budget,
        IReadOnlyList<ActionSubprogram> subprograms, IReadOnlyList<ActionSubprogram> shared, int depth,
        IReadOnlyDictionary<string, object>? passedInputs = null, ActionFlowJournal? journal = null,
        Dictionary<string, object>? sharedVariables = null, bool ownsLoopFrame = false, HashSet<string>? writtenVariables = null, bool isolatedVariables = false)
    {
        var variables = sharedVariables ?? new Dictionary<string, object>(StringComparer.Ordinal);
        var events = journal ?? new ActionFlowJournal();
        using var frame = events.Enter();
        if (depth + (host.RunContext?.Depth ?? 0) > 32) throw new InvalidOperationException(Strings.Get("Flow_CallDepth"));
        if (host.RunContext is { ScriptChain: true } scriptChainContext && depth + scriptChainContext.Depth >= 16)
            throw ActionScriptCompiler.Failure(ActionScriptStage.Runtime, 1, 1, "CALL_DEPTH_LIMIT_EXCEEDED", Strings.Get("Flow_CallDepth"));
        if (sharedVariables == null) variables.Add(ActionModules.InputParameterName, host.RunContext?.InputParameter ?? "");
        var types = new ActionVariableTypes(program.Variables);
        types.Add(ActionModules.InputParameterName, ActionValueType.Text);
        var initial = depth == 0 ? host.RunContext?.InitialVariables ?? (host.RunContext == null ? host.InitialVariables : null) : null;
        if (sharedVariables == null && initial?.Keys.Any(name => !program.Variables.Any(v => v.Name == name)) == true)
            throw ActionModules.Invalid(Strings.Get("Flow_CaptureVariables"));
        foreach (var variable in sharedVariables == null ? program.Variables : [])
        {
            if (host.IsCancelled()) return new(false, true, variables, frame.Snapshot()) { Trace = host.Trace };
            variables.Add(variable.Name, passedInputs != null && passedInputs.TryGetValue(variable.Name, out var suppliedInput)
                ? types.ConvertValue(variable.Name, suppliedInput)
                : initial != null && initial.TryGetValue(variable.Name, out var value)
                    ? types.ConvertValue(variable.Name, value)
                    : ActionVariableState.TryLoad(variable, host, out var restored) ? restored : ActionParameters.InitialValue(variable, variables, types));
        }
        bool stopped = false, stopIsError = false, forceStopped = false;
        bool cancelBackgroundOnReturn = false;
        int localLoopDepth = ownsLoopFrame ? 1 : 0;
        object? returnValue = null;
        string? message = null;

        object Input(ActionProgramStep step, string key, Func<object, object>? present = null)
        {
            var port = ActionModules.Get(step, subprograms, shared).Inputs.Single(p => p.Key == key);
            var binding = step.Inputs.GetValueOrDefault(key) ?? new() { Value = port.DefaultValue };
            try
            {
                object value;
                if (port.LiteralOnly) value = ActionParameters.ConvertValue(binding.Value, port.Type);
                else lock (variables)
                    value = ActionModules.IsOptional(step, port, binding) ? step.Module == ActionSound.Key && key == "volumeGain" ? 1d : port.Type == ActionValueType.Integer ? 0L : (object)false
                        : ActionParameters.Resolve(binding, present == null ? port.Type : ActionValueType.Any, variables, types);
                if (present != null) value = present(value);
                host.Trace?.Value(step.Id, ActionTraceKind.Input, key, value, port.Type, events.Context(new(step.Id, step.Module, true, null)),
                    binding.Variable.Length > 0 ? "{" + binding.Variable + "}" : binding.Value);
                return value;
            }
            catch (ActionExpressionException ex) { throw ex.AtStep(step, key); }
            catch (Exception error) when (error is not OperationCanceledException)
            {
                string source = binding.Variable.Length > 0 ? binding.Variable : binding.Value;
                int prefix = binding.Variable.Length == 0 && (source.StartsWith("$=", StringComparison.Ordinal) || source.StartsWith("$$", StringComparison.Ordinal)) ? 2 : 0;
                throw new ActionExpressionException(ActionExpressionStage.Conversion, source, prefix, source.Length - prefix, error.Message, error).AtStep(step, key);
            }
        }

        T ConvertedInput<T>(ActionProgramStep step, string key, Func<object, T> convert, object? resolved = null)
        {
            try { return convert(resolved ?? Input(step, key)); }
            catch (ActionExpressionException) { throw; }
            catch (Exception ex)
            {
                var binding = step.Inputs.GetValueOrDefault(key);
                bool bound = binding?.Variable.Length > 0;
                var source = bound ? binding!.Variable : binding?.Value ?? "";
                if (bound || !ActionModules.IsNumeric(ActionModules.Get(step, subprograms, shared).Inputs.Single(p => p.Key == key).Type)
                    || !double.TryParse(source, NumberStyles.Float, CultureInfo.InvariantCulture, out _))
                {
                    int prefix = !bound && (source.StartsWith("$=", StringComparison.Ordinal) || source.StartsWith("$$", StringComparison.Ordinal)) ? 2 : 0;
                    throw new ActionExpressionException(ActionExpressionStage.Conversion, source, prefix, source.Length - prefix, ex.Message, ex).AtStep(step, key);
                }
                throw;
            }
        }

        int IntegerInput(ActionProgramStep step, string key, int minimum, object? resolved = null)
            => ConvertedInput(step, key, value => Integer(value, key, minimum), resolved);

        long NonNegativeIntegerInput(ActionProgramStep step, string key) => ConvertedInput(step, key, value =>
        {
            long number = (long)ActionParameters.ConvertValue(value, ActionValueType.Integer);
            return number >= 0 ? number : throw ActionModules.Invalid(key);
        });

        void Write(ActionProgramStep step, Dictionary<string, object> outputs, Dictionary<string, object>? target = null)
        {
            // Convert every bound slot before committing any of them.
            var pending = new List<(string Name, object Value)>();
            foreach (var (key, receiver) in step.Outputs.Where(p => p.Value.Length > 0 && outputs.ContainsKey(p.Key)))
            {
                var type = types[receiver];
                object value;
                try { value = types.ConvertValue(receiver, outputs[key]); }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    var label = ActionModules.Get(step, subprograms, shared).Outputs.FirstOrDefault(port => port.Key == key)?.DisplayLabel;
                    throw new ActionExpressionException(ActionExpressionStage.Conversion, receiver, 0, receiver.Length, ex.Message, ex)
                        .AtOutput(step, key, receiver, label);
                }
                pending.Add((receiver, value));
            }
            var frameVariables = target ?? variables;
            lock (frameVariables)
            {
                if (!isolatedVariables && program.Variables.Any(variable => variable.IsState))
                {
                    var changed = new Dictionary<string, object>(StringComparer.Ordinal);
                    foreach (var (name, value) in pending) changed[name] = value;
                    ActionVariableState.Commit(host, ActionVariableState.Encode(program.Variables, changed));
                }
                foreach (var (name, value) in pending) { frameVariables[name] = value; writtenVariables?.Add(name); }
            }
            foreach (var (key, value) in outputs)
            {
                var type = ActionModules.Get(step, subprograms, shared).Outputs.FirstOrDefault(port => port.Key == key)?.Type ?? ActionValueType.Any;
                host.Trace?.Value(step.Id, ActionTraceKind.Output, key, value, type, events.Context(new(step.Id, step.Module, true, null)), step.Outputs.GetValueOrDefault(key));
            }
        }

        ActionFlowResult ExecuteSubprogram(ActionSubprogram target, ActionSubprogramScope targetScope,
            IReadOnlyDictionary<string, object> arguments, ActionFlowHost childHost, HashSet<string>? writes = null)
            => ActionFlowRunner.ExecuteSubprogram(target, targetScope, arguments, childHost, budget,
                targetScope == ActionSubprogramScope.Public ? [] : subprograms, shared, depth + 1, events, writes);

        ActionTextToolResult RunTextTool(ActionTextToolCall call, Func<bool> cancelled)
        {
            var (targets, targetScope) = ActionTextTools.Candidates(call.Tool.Subprogram, subprograms, shared);
            if (targets.Length != 1) throw ActionModules.Invalid(call.Tool.Subprogram);
            var target = targets[0]; var arguments = new Dictionary<string, object>(StringComparer.Ordinal);
            foreach (var variable in target.Variables.Where(v => v.Name is "text" or "selected" or "parent"))
            {
                if (variable.Type != (variable.Name == "parent" ? ActionValueType.Any : ActionValueType.Text)) throw ActionModules.Invalid(variable.Name);
                arguments.Add(variable.Name, variable.Name == "parent" ? call.Parent : variable.Name == "text" ? call.Text : call.Selected);
            }
            foreach (var (name, value) in call.Tool.Arguments ?? new Dictionary<string, string>())
            {
                var variable = target.Variables.SingleOrDefault(v => v.Name == name && v.IsInput) ?? throw ActionModules.Invalid(name);
                arguments.Add(name, variable.Type == ActionValueType.Specified ? ActionSpecifiedType.Assign(variable, value) : ActionParameters.ConvertValue(value, variable.Type));
            }
            var output = target.Variables.SingleOrDefault(v => v.Name == "output");
            if (output != null && (output.Type != ActionValueType.Text || !output.IsOutput)) throw ActionModules.Invalid("output");
            bool Cancelled() => host.IsCancelled() || cancelled();
            var wait = new ActionWaitSession(host.CreateWaitWindow, Cancelled, host.StopCurrentInstance);
            var branches = new ActionBranchLifetime(wait, host.ForceStop!, Cancelled);
            var childHost = host with { IsCancelled = () => Cancelled() || wait.StopRequested || branches.IsCancelled,
                WaitSession = wait, Branches = branches, DialogOwner = call.Parent };
            if (childHost.RunContext != null) childHost = childHost with { RunContext = childHost.RunContext with {
                IsCancelled = childHost.IsCancelled, Host = childHost.RunContext.Host with { DialogOwner = call.Parent } } };
            using var scope = events.Enter(item => item with { SuppressDebug = true });
            var writes = new HashSet<string>(StringComparer.Ordinal);
            ActionFlowResult result;
            try { result = ExecuteSubprogram(target, targetScope, arguments, childHost, writes); }
            catch
            {
                branches.Abort();
                var cleanup = branches.Complete(new(false, true, new Dictionary<string, object>(), []));
                cleanup.BackgroundCompletion?.GetAwaiter().GetResult();
                throw;
            }
            if (result.Stopped || result.Cancelled || !result.Completed) branches.Abort();
            result = branches.Complete(result);
            if (result.BackgroundCompletion != null) result = result.BackgroundCompletion.GetAwaiter().GetResult();
            if (Cancelled() || wait.StopRequested || result.Cancelled) throw new OperationCanceledException();
            return new(result.Completed && output != null && writes.Contains("output") ? (string)result.Variables["output"] : null,
                result.Completed ? null : result.Failure);
        }

        ActionWaitAppearance WaitAppearance(ActionProgramStep step) => ActionWaitWindow.Appearance(key => key == "progress"
            ? ConvertedInput(step, key, value => { ActionWaitWindow.ProgressValue((string)value); return value; }) : Input(step, key));

        bool Consume(ActionProgramStep step)
        {
            if (budget.TryConsume()) return true;
            events.Add(new(step.Id, step.Module, false, Strings.Get("Warn_RunBudget")) { BudgetExhausted = true });
            return false;
        }

        bool Wait(int milliseconds)
        {
            if (host.IsCancelled()) return false;
            if (host.Wait != null) return host.Wait(milliseconds) && !host.IsCancelled();
            while (milliseconds > 0 && !host.IsCancelled())
            {
                int slice = Math.Min(20, milliseconds);
                Thread.Sleep(slice);
                milliseconds -= slice;
            }
            return !host.IsCancelled();
        }

        Flow Parallel(ActionProgramStep step, bool waitAny, bool cancelRemaining, out ActionFlowEvent? observedFailure)
        {
            var cancellation = new ActionBranchCancellation();
            var branchHost = host with { IsCancelled = () => cancellation.IsCancelled || host.IsCancelled() };
            if (branchHost.RunContext != null) branchHost = branchHost with { RunContext = branchHost.RunContext with { IsCancelled = branchHost.IsCancelled } };
            var tasks = step.Then.Where(child => child.Enabled).Select(child =>
            {
                var task = Task.Run(() =>
                {
                    using var branch = events.Enter();
                    try
                    {
                        var body = new ActionProgram { Variables = program.Variables, Steps = [child] };
                        return Execute(body, branchHost, budget, subprograms, shared, depth, journal: events, sharedVariables: variables, writtenVariables: writtenVariables, isolatedVariables: isolatedVariables);
                    }
                    catch (Exception ex)
                    {
                        events.Add(new(child.Id, child.Module, false, ex.Message, ex as ActionExpressionException) { CleanupFailed = ex is ActionKeyInputCleanupException });
                        return new ActionFlowResult(false, false, SnapshotVariables(), branch.Snapshot()) { Control = Flow.Failed };
                    }
                });
                host.Branches!.Register(task);
                return task;
            }).ToArray();
            ActionFlowResult[] results;
            if (waitAny && tasks.Length > 0)
            {
                var winner = Task.WhenAny(tasks).GetAwaiter().GetResult();
                if (cancelRemaining) cancellation.Cancel();
                host.Branches!.LeaveUnwaited(tasks.Where(task => task != winner), events.IgnoresBackgroundErrors);
                results = [winner.GetAwaiter().GetResult()];
            }
            else results = Task.WhenAll(tasks).GetAwaiter().GetResult();
            observedFailure = results.SelectMany(result => result.Events).LastOrDefault(item => !item.Success);
            if (results.Any(result => result.Control == Flow.Failed)) return Flow.Failed;
            var returned = results.FirstOrDefault(result => result.ForceStopped) ?? results.FirstOrDefault(result => result.Stopped);
            if (returned != null)
            {
                stopped = true; forceStopped = returned.ForceStopped; stopIsError = !returned.Completed;
                cancelBackgroundOnReturn = false;
                returnValue = returned.ReturnValue; message = returned.Message;
                return Flow.Stop;
            }
            return results.Any(result => result.Cancelled) || host.IsCancelled() ? Flow.Cancelled : Flow.Next;
        }

        Dictionary<string, object> SnapshotVariables() { lock (variables) return new(variables, StringComparer.Ordinal); }

        Flow ParallelEach(ActionProgramStep step, object[] items, bool stopOnFailure)
        {
            long timeout = ConvertedInput(step, "timeoutMs", value => {
                long number = (long)ActionParameters.ConvertValue(value, ActionValueType.Integer);
                return number >= -1 ? number : throw ActionModules.Invalid("timeoutMs");
            });
            var options = new ActionEachOptions(NonNegativeIntegerInput(step, "threadDelay"), IntegerInput(step, "concurrentThreadNum", 1),
                timeout, (bool)Input(step, "waitAny"), (bool)Input(step, "cancelRemainingOnWaitAny"), stopOnFailure);
            bool local = (bool)Input(step, "useLocalContext");
            if (items.Length == 0) { Write(step, new() { ["isSuccess"] = true }); return Flow.Next; }
            using var scope = events.Enter(item => item with { Concurrent = true, SuppressDebug = true });
            ActionFlowResult Failure(Exception ex)
            {
                var error = events.Add(new(step.Id, step.Module, false, ex.Message, ex as ActionExpressionException) { CleanupFailed = ex is ActionKeyInputCleanupException });
                return new(false, false, SnapshotVariables(), [error]) { Control = Flow.Failed };
            }
            var scheduler = new ActionEachScheduler(items.Length, options, (owner, index) =>
            {
                var iteration = new ActionLoopFrame(step.Id, index);
                using var trace = events.Enter(item => item with { LoopPath = new[] { iteration }.Concat(item.LoopPath).ToArray() });
                try
                {
                    Dictionary<string, object> values;
                    if (!Consume(step)) return Task.FromResult(new ActionFlowResult(false, false, SnapshotVariables(), trace.Snapshot()) { Control = Flow.Failed });
                    // These are module outputs in the parent. Only body writes are isolated in local mode.
                    lock (variables)
                    {
                        Write(step, new() { ["item"] = items[index], ["count"] = (long)index, ["isSuccess"] = true });
                        values = local ? SnapshotVariables() : variables;
                    }
                    var branchHost = host with { IsCancelled = () => owner.IsCancelled };
                    if (branchHost.RunContext != null) branchHost = branchHost with { RunContext = branchHost.RunContext with { IsCancelled = branchHost.IsCancelled } };
                    return Task.Run(() =>
                    {
                        try
                        {
                            var body = new ActionProgram { Variables = program.Variables, Steps = step.Then };
                            return Execute(body, branchHost, budget, subprograms, shared, depth, journal: events, sharedVariables: values, ownsLoopFrame: true, writtenVariables: local ? null : writtenVariables, isolatedVariables: isolatedVariables || local);
                        }
                        catch (Exception ex) { return Failure(ex); }
                    });
                }
                catch (Exception ex) { return Task.FromResult(Failure(ex)); }
            }, host.IsCancelled, Wait, host.MonotonicMilliseconds, host.Branches!.Register, Failure);
            var outcome = scheduler.Wait(host.Branches.LeaveUnwaited, events.IgnoresBackgroundErrors || !stopOnFailure);
            var failed = outcome.Observed.FirstOrDefault(result => !result.Completed && !result.Cancelled);
            var critical = outcome.Observed.SelectMany(result => result.Events).LastOrDefault(item => item.CleanupFailed || item.BudgetExhausted);
            if (critical != null) { Write(step, new() { ["isSuccess"] = false }); return Flow.Failed; }
            if (host.IsCancelled() && host.ForceStop?.Value == null) return Flow.Cancelled;
            var returned = outcome.Observed.FirstOrDefault(result => result.ForceStopped) ?? outcome.Observed.FirstOrDefault(result => result.Stopped);
            if (returned != null)
            {
                stopped = true; forceStopped = returned.ForceStopped; stopIsError = !returned.Completed;
                cancelBackgroundOnReturn = false; returnValue = returned.ReturnValue; message = returned.Message;
                Write(step, new() { ["isSuccess"] = returned.Completed && failed == null }); return Flow.Stop;
            }
            bool success = failed == null && !outcome.TimedOut;
            Write(step, new() { ["isSuccess"] = success });
            if (outcome.TimedOut) events.Add(new(step.Id, step.Module, false, Strings.Lf("Flow_EachTimedOut", timeout)));
            return success ? Flow.Next : stopOnFailure ? Flow.Failed : Flow.HandledFailure;
        }

        Flow Loop(ActionProgramStep step)
        {
            bool each = step.Module == ActionEach.Key;
            if (!each) return SerialLoop(step, null);
            string mode = ConvertedInput(step, "useMultiThread", value => ActionEach.Mode((string)value));
            var items = ((IReadOnlyList<object>)Input(step, "input")).ToArray();
            bool stopOnFailure = (bool)Input(step, "stopIfFail");
            if (mode == "1") return ParallelEach(step, items, stopOnFailure);
            string title = (string)Input(step, "progressBarTitle");
            ActionWaitSession? progress = null;
            bool cleanupFailed = false;
            Flow result;
            try
            {
                if (title.Length > 0 && items.Length > 0)
                {
                    progress = new(host.CreateWaitWindow, host.IsCancelled, host.StopCurrentInstance);
                    progress.Show(new(new(title, "", "", "0/" + items.Length, ""), "BottomRight", 16, 12, false, 0, "NotActivatable", ""));
                }
                result = SerialLoop(step, progress, items, stopOnFailure, title);
            }
            catch (Exception ex) { events.Add(new(step.Id, step.Module, false, ex.Message, ex as ActionExpressionException)); result = Flow.Failed; }
            finally
            {
                try { progress?.Dispose(); }
                catch (Exception ex) { cleanupFailed = true; events.Add(new(step.Id, step.Module, false, ex.Message) { CleanupFailed = true }); }
            }
            return cleanupFailed ? Flow.Failed : result;
        }

        Flow SerialLoop(ActionProgramStep step, ActionWaitSession? progress, object[]? eachItems = null, bool eachStopsOnFailure = false, string title = "")
        {
            bool each = step.Module == "sys:each";
            var items = eachItems;
            int count = each ? items!.Length : IntegerInput(step, "count", -1);
            int start = each ? 0 : IntegerInput(step, "startIndex", int.MinValue);
            bool stopOnFailure = each && eachStopsOnFailure;
            bool success = true;
            for (long iteration = 0; count == -1 || iteration < count; iteration++)
            {
                var position = new ActionLoopFrame(step.Id, (long)start + iteration);
                using var trace = events.Enter(item => item with { LoopPath = new[] { position }.Concat(item.LoopPath).ToArray() });
                if (host.IsCancelled()) return Flow.Cancelled;
                // Even an empty infinite body consumes the shared run budget.
                if (!Consume(step)) return Flow.Failed;
                var outputs = new Dictionary<string, object> { ["count"] = (long)start + iteration };
                if (each)
                {
                    outputs["item"] = items![(int)iteration];
                    outputs["isSuccess"] = true;
                }
                Flow flow;
                try
                {
                    Write(step, outputs);
                    if (!each && (bool)Input(step, "stopCondition")) break;
                    localLoopDepth++;
                    try { flow = RunSteps(step.Then); }
                    finally { localLoopDepth--; }
                }
                catch (Exception ex)
                {
                    events.Add(new(step.Id, step.Module, false, ex.Message, ex as ActionExpressionException));
                    flow = Flow.Failed;
                }
                progress?.Update(new(title, "", "", (iteration + 1) + "/" + count, ""));
                if (flow == Flow.Cancelled) return flow;
                if (flow == Flow.Stop)
                {
                    if (each) Write(step, new() { ["isSuccess"] = !stopIsError && success });
                    return flow;
                }
                if (flow == Flow.Failed)
                {
                    success = false;
                    if (!each || stopOnFailure || budget.Exhausted)
                    {
                        if (each) Write(step, new() { ["isSuccess"] = false });
                        return flow;
                    }
                }
                if (flow == Flow.Break) break;
                int delay = each ? 0 : IntegerInput(step, "repeatDelayMs", 0);
                if (delay > 0 && (count == -1 || iteration + 1 < count) && !Wait(delay))
                    return Flow.Cancelled;
            }
            if (each) Write(step, new() { ["isSuccess"] = success });
            return success ? Flow.Next : Flow.HandledFailure;
        }

        Flow RunSteps(List<ActionProgramStep> steps)
        {
            for (int index = 0; index < steps.Count; index++)
            {
                var step = steps[index];
                if (host.IsCancelled())
                {
                    foreach (var skipped in steps.Skip(index))
                        host.Trace?.Skip(host.RunContext?.Action.Id ?? "", host.TraceInvocationId, events.Context(new(skipped.Id, skipped.Module, true, null)), ActionTraceOutcome.Cancelled);
                    return Flow.Cancelled;
                }
                var context = events.Context(new(step.Id, step.Module, true, null));
                if (!step.Enabled) { host.Trace?.Skip(host.RunContext?.Action.Id ?? "", host.TraceInvocationId, context, ActionTraceOutcome.Skipped); continue; }
                using var debugFrame = host.Debug?.Enter(host.RunContext?.Action.Id ?? "", host.TraceInvocationId, host.Trace?.ExecutionContext(context) ?? context);
                IReadOnlyList<ActionDebugVariable> DebugVariables()
                {
                    lock (variables) return Array.AsReadOnly(variables.Select(p => new ActionDebugVariable(p.Key,
                        ActionTraceSession.Summarize(p.Value, types.GetValueOrDefault(p.Key, ActionValueType.Any), true))).ToArray());
                }
                if (debugFrame != null && !host.Debug!.Before(debugFrame, DebugVariables, host.IsCancelled))
                {
                    foreach (var skipped in steps.Skip(index))
                        host.Trace?.Skip(host.RunContext?.Action.Id ?? "", host.TraceInvocationId, events.Context(new(skipped.Id, skipped.Module, true, null)), ActionTraceOutcome.Cancelled);
                    return Flow.Cancelled;
                }
                using var receipts = events.Enter();
                using var span = host.Trace?.Step(host.RunContext?.Action.Id ?? "", host.TraceInvocationId, context);
                Flow flow;
                try { flow = RunStep(step); }
                catch (Exception ex) { span?.Finish(ActionTraceOutcome.Failed, context with { Success = false, Error = ex.Message, ExpressionError = ex as ActionExpressionException }); throw; }
                var own = receipts.Snapshot().LastOrDefault(item => item.StepId == step.Id && item.Module == step.Module);
                var outcome = ActionTraceSession.Outcome(flow, own?.Success == false, stopIsError);
                var failure = receipts.Snapshot().LastOrDefault(item => !item.Success && item.StepId != step.Id) ?? own;
                span?.Finish(outcome, outcome is ActionTraceOutcome.Failed or ActionTraceOutcome.HandledFailure ? failure ?? context : context);
                if (flow != Flow.Next)
                {
                    foreach (var skipped in steps.Skip(index + 1))
                        host.Trace?.Skip(host.RunContext?.Action.Id ?? "", host.TraceInvocationId, events.Context(new(skipped.Id, skipped.Module, true, null)),
                            flow == Flow.Cancelled ? ActionTraceOutcome.Cancelled : ActionTraceOutcome.Skipped, sibling: true);
                    return flow;
                }
            }
            return host.IsCancelled() ? Flow.Cancelled : Flow.Next;
        }

        Flow RunSubprogramCall(ActionProgramStep step)
        {
            bool stopOnCallFailure = (bool)Input(step, "stopIfFail");
            var target = ActionModules.ResolveSubprogram(step, subprograms, shared);
            ActionFlowResult? result = null;
            Exception? callError = null;
            try
            {
                var arguments = target.Variables.Where(v => v.IsInput && step.Inputs.ContainsKey("input:" + v.Name))
                    .ToDictionary(v => v.Name, v => Input(step, "input:" + v.Name), StringComparer.Ordinal);
                result = ExecuteSubprogram(target, step.SubprogramScope, arguments, host);
            }
            catch (Exception ex)
            {
                // Argument diagnostics belong to the caller; initialization diagnostics belong to the callee.
                if (ex is ActionExpressionException expression && expression.StepId != step.Id)
                    expression.InSubprogram(target.Id, target.Name, step.SubprogramScope);
                callError = ex;
            }
            if (result?.Cancelled == true || host.IsCancelled())
                return result?.Control == Flow.Failed ? Flow.Failed : Flow.Cancelled;
            if (result?.ForceStopped == true)
            {
                stopped = true; forceStopped = true; stopIsError = !result.Completed;
                returnValue = result.ReturnValue; message = result.Message;
                return Flow.Stop;
            }
            bool callSuccess = result?.Completed == true;
            var callOutputs = new Dictionary<string, object> { ["isSuccess"] = callSuccess };
            if (result != null)
                foreach (var variable in target.Variables.Where(v => v.IsOutput))
                    callOutputs["output:" + variable.Name] = result.Variables[variable.Name];
            Write(step, callOutputs);
            var callFailure = result?.Failure;
            events.Add(new(step.Id, step.Module, callSuccess, callError?.Message ?? callFailure?.Error,
                callError as ActionExpressionException ?? callFailure?.ExpressionError) { SuppressNotice = callError == null && callFailure?.SuppressNotice == true,
                ScriptError = callError as ActionScriptException ?? callFailure?.ScriptError, Cause = callError ?? callFailure?.Cause });
            if (!string.IsNullOrEmpty(result?.Message)) message = result.Message;
            if (!callSuccess && stopOnCallFailure) return Flow.Failed;
            return Flow.Next;
        }

        Flow RunActionCall(ActionProgramStep step)
        {
            bool stopOnCallFailure = (bool)Input(step, "stopIfFail");
            ActionDispatchResult? dispatch = null;
            Exception? callError = null;
            try
            {
                var operation = (string)Input(step, "type");
                if (!ActionModules.ActionOperations.Any(o => o.Key == operation)) throw ActionModules.Invalid(operation);
                var context = host.RunContext ?? throw new InvalidOperationException(Strings.Get("Flow_ActionHostMissing"));
                string identifier = ActionModules.UsesActionInput(operation, "actionId") ? (string)Input(step, "actionId") : "";
                string argument = ActionModules.UsesActionInput(operation, "inputParam") ? (string)Input(step, "inputParam") : "";
                bool wait = ActionModules.UsesActionInput(operation, "wait") && (bool)Input(step, "wait");
                bool hide = ActionModules.UsesActionInput(operation, "hideMessage") && (bool)Input(step, "hideMessage");
                bool debug = ActionModules.UsesActionInput(operation, "debug") && (bool)Input(step, "debug");
                bool onlyCustom = ActionModules.UsesActionInput(operation, "onlyCustomMenu") && (bool)Input(step, "onlyCustomMenu");
                dispatch = context.Runtime.Dispatch(context, operation, identifier, argument, wait, hide, depth, debug, onlyCustom);
                if (dispatch.Execution != null) events.AddRange(dispatch.Execution.Events);
            }
            catch (Exception ex) { callError = ex; }
            if (host.IsCancelled())
                return dispatch?.Execution is { Completed: false, Cancelled: false } ? Flow.Failed : Flow.Cancelled;
            var callOutputs = dispatch?.Outputs ?? new() { ["isSuccess"] = false };
            Write(step, callOutputs);
            bool callSuccess = (bool)callOutputs["isSuccess"];
            var failure = dispatch?.Execution?.Failure;
            events.Add(new(step.Id, step.Module, callSuccess, callError?.Message ?? failure?.Error,
                callError as ActionExpressionException ?? failure?.ExpressionError) { SuppressNotice = callError == null && failure?.SuppressNotice == true,
                ScriptError = callError as ActionScriptException ?? failure?.ScriptError, Cause = callError ?? failure?.Cause });
            if (!string.IsNullOrEmpty(dispatch?.Execution?.Message)) message = dispatch.Execution.Message;
            if (!callSuccess && stopOnCallFailure) return Flow.Failed;
            return Flow.Next;
        }

        Flow StepFailure(ActionProgramStep step, Exception error)
        {
            events.Add(new(step.Id, step.Module, false, error.Message, error as ActionExpressionException) {
                CleanupFailed = error is ActionKeyInputCleanupException, ScriptError = error as ActionScriptException, Cause = error });
            return Flow.Failed;
        }

        Flow RunControl(ActionProgramStep step)
        {
            if (step.Module == ActionStepGroup.Key)
            {
                bool ignore = (bool)Input(step, "skipErr"), suppressDebug = (bool)Input(step, "skipWhenDebugging"),
                    parallel = (bool)Input(step, "useMultiThread");
                bool waitAny = parallel && (bool)Input(step, "waitAny");
                bool cancelRemaining = waitAny && (bool)Input(step, "cancelRemainingOnWaitAny");
                var previousStop = (stopped, stopIsError, forceStopped, returnValue, message, cancelBackgroundOnReturn);
                Flow flow;
                ActionFlowEvent? failure;
                using (var group = events.Enter(item => item with {
                    GroupPath = new[] { step.Id }.Concat(item.GroupPath).ToArray(),
                    SuppressDebug = parallel || suppressDebug || item.SuppressDebug,
                    Concurrent = parallel || item.Concurrent,
                }, ignoreBackgroundErrors: ignore))
                {
                    if (parallel) flow = Parallel(step, waitAny, cancelRemaining, out failure);
                    else { flow = RunSteps(step.Then); failure = group.Snapshot().LastOrDefault(item => !item.Success); }
                }
                if (flow == Flow.Cancelled || flow == Flow.Next && host.IsCancelled())
                {
                    events.Add(new(step.Id, step.Module, false, null)); return Flow.Cancelled;
                }
                bool groupSuccess = failure == null && flow != Flow.Failed && (flow != Flow.Stop || !stopIsError);
                string groupError = groupSuccess ? "" : failure?.Error ?? Strings.Get("Flow_IsError");
                Write(step, new() { ["isSuccess"] = groupSuccess, ["errorMessage"] = groupError });
                events.Add(new(step.Id, step.Module, groupSuccess, groupSuccess ? null : groupError, failure?.ExpressionError)
                    { SuppressNotice = failure?.SuppressNotice == true, Concurrent = parallel, ScriptError = failure?.ScriptError, Cause = failure?.Cause });
                if (flow == Flow.Stop && forceStopped) return flow;
                if (ignore && host.ForceStop?.Value == null && !host.IsCancelled()
                    && (flow == Flow.Stop || flow == Flow.Failed && !budget.Exhausted))
                {
                    // A caught default Stop leaves this group; its return state must not escape into the caller.
                    (stopped, stopIsError, forceStopped, returnValue, message, cancelBackgroundOnReturn) = previousStop;
                    return Flow.Next;
                }
                if (flow != Flow.Next) return flow;
                return Flow.Next;
            }
            if (step.Module == "sys:if")
            {
                bool condition = (bool)Input(step, "condition");
                events.Add(new(step.Id, step.Module, true, null));
                var flow = RunSteps(condition ? step.Then : step.Else);
                foreach (var skipped in condition ? step.Else : step.Then)
                    host.Trace?.Skip(host.RunContext?.Action.Id ?? "", host.TraceInvocationId, events.Context(new(skipped.Id, skipped.Module, true, null)), ActionTraceOutcome.Skipped);
                if (flow != Flow.Next) return flow;
                return Flow.Next;
            }
            if (ActionModules.IsLoop(step.Module))
            {
                Flow flow;
                ActionFlowEvent? failure;
                using (var loop = events.Enter())
                {
                    flow = Loop(step);
                    failure = loop.Snapshot().LastOrDefault(item => !item.Success);
                }
                bool loopSucceeded = flow == Flow.Next || (flow == Flow.Stop && !stopIsError);
                if (loopSucceeded) failure = null;
                events.Add(new(step.Id, step.Module, loopSucceeded,
                    failure?.Error, failure?.ExpressionError) { SuppressNotice = failure?.SuppressNotice == true, ScriptError = failure?.ScriptError, Cause = failure?.Cause });
                if (flow is not (Flow.Next or Flow.HandledFailure)) return flow;
                return Flow.Next;
            }
            throw ActionModules.Invalid(step.Module);
        }

        // Recursive calls and control flow must not retain the large native-module dispatch frame.
        Flow RunStep(ActionProgramStep step)
        {
            bool call = step.Module is "sys:runAction" or "sys:subprogram";
            bool control = step.Module == ActionStepGroup.Key || step.Module == "sys:if" || ActionModules.IsLoop(step.Module);
            if (!call && !control) return RunModule(step);
            if (!Consume(step)) return Flow.Failed;
            try { return control ? RunControl(step) : step.Module == "sys:runAction" ? RunActionCall(step) : RunSubprogramCall(step); }
            catch (OperationCanceledException) when (host.IsCancelled()) { return Flow.Cancelled; }
            catch (Exception error) { return StepFailure(step, error); }
        }

        Flow RunModule(ActionProgramStep step)
        {
            if (!Consume(step)) return Flow.Failed;
            try
            {
                if (step.Module is "sys:break" or "sys:continue")
                {
                    if (sharedVariables != null && localLoopDepth == 0)
                    {
                        // A parallel child cannot jump through a different thread's loop frame.
                        events.Add(new(step.Id, step.Module, false, Strings.Get("Flow_GroupLoopControl")));
                        return Flow.Failed;
                    }
                    events.Add(new(step.Id, step.Module, true, null));
                    return step.Module == "sys:break" ? Flow.Break : Flow.Continue;
                }
                if (step.Module == "sys:delay")
                {
                    long milliseconds = NonNegativeIntegerInput(step, "delayMs");
                    bool monitor = (bool)Input(step, "monitorWaitWin") && milliseconds > 1000;
                    while (milliseconds > 0 && !(monitor && host.WaitSession is { HasBeenShown: true, IsClosed: true }))
                    {
                        int slice = (int)Math.Min(milliseconds, monitor ? 20 : int.MaxValue);
                        if (!Wait(slice)) return Flow.Cancelled;
                        milliseconds -= slice;
                    }
                    events.Add(new(step.Id, step.Module, true, null));
                    return Flow.Next;
                }
                if (step.Module == ActionWaitWindow.Key)
                {
                    var session = host.WaitSession!;
                    string mode = (string)Input(step, "mode");
                    if (!ActionWaitWindow.Modes.Contains(mode)) throw ActionModules.Invalid("mode");
                    if (mode is "show" or "showAndWaitClose")
                    {
                        if (!host.Invocation.Interactive) throw new InvalidOperationException(Strings.Get("Flow_WaitNoInteraction"));
                        var appearance = WaitAppearance(step);
                        string location = (string)Input(step, "winLocation"), activation = (string)Input(step, "activateMode");
                        if (!ActionWaitWindow.Locations.Contains(location)) throw ActionModules.Invalid("winLocation");
                        if (!ActionWaitWindow.ActivationModes.Contains(activation)) throw ActionModules.Invalid("activateMode");
                        double Size(string key) => ConvertedInput(step, key, value => {
                            double number = (double)value;
                            return double.IsFinite(number) && number > 0 && number <= 35791 ? number : throw ActionModules.Invalid(key);
                        });
                        double seconds = ConvertedInput(step, "autoCloseSeconds", value => {
                            double number = (double)value; ActionClipboardWait.Duration(number); return number;
                        });
                        var options = new ActionWaitOptions(appearance, location, Size("iconSize"), Size("fontsize"),
                            (bool)Input(step, "stopActionIfClose"), seconds, activation, (string)Input(step, "help"));
                        if (host.IsCancelled()) return Flow.Cancelled;
                        session.Show(options);
                    }
                    if (mode == "update") session.Update(WaitAppearance(step));
                    if (mode == "close") session.Close();
                    if (mode is "waitClose" or "showAndWaitClose")
                        while (!session.IsClosed) if (!Wait(20)) return Flow.Cancelled;
                    if (host.IsCancelled()) return Flow.Cancelled;
                    var values = new Dictionary<string, object>();
                    if (mode == "check") values["isClosed"] = session.IsClosed;
                    if (mode is "check" or "waitClose" or "showAndWaitClose") values["selectedOperation"] = session.SelectedOperation;
                    Write(step, values); events.Add(new(step.Id, step.Module, true, null)); return Flow.Next;
                }
                if (step.Module == ActionMouse.Key)
                {
                    bool stop = (bool)Input(step, "stopIfFail");
                    string mode = ConvertedInput(step, "type", value => ActionMouse.Mode((string)value));
                    string xy = mode == "moveToXy" ? ConvertedInput(step, "xy", value => { ActionMouse.Coordinates((string)value); return (string)value; }) : "";
                    var request = new ActionMouseRequest(mode,
                        ActionMouse.Uses(mode, "x") ? ConvertedInput(step, "x", value => mode == "scroll" ? (long)value : checked((int)(long)value)) : 0,
                        ActionMouse.Uses(mode, "y") ? ConvertedInput(step, "y", value => mode == "scroll" ? (long)value : checked((int)(long)value)) : 0,
                        xy, ActionMouse.Uses(mode, "slowMove") && (bool)Input(step, "slowMove"),
                        ActionMouse.Uses(mode, "extAction") ? ConvertedInput(step, "extAction", value => ActionMouse.After((string)value)) : "none",
                        ActionMouse.Uses(mode, "restoreMousePos") && (bool)Input(step, "restoreMousePos"),
                        ActionMouse.Uses(mode, "btn") ? ConvertedInput(step, "btn", value => ActionMouse.Button((string)value)) : "left",
                        ActionMouse.WindowMode(mode) ? (long)Input(step, "hWnd") : 0,
                        mode == "moveToWinXy" ? ConvertedInput(step, "xyForWin", value => { ActionMouse.Coordinates((string)value); return (string)value; }) : "");
                    var result = ActionMouse.Execute(request, host.Invocation.MouseOrigin, host.CreateMouse == null ? null : () => host.CreateMouse(host.IsCancelled), Wait, host.IsCancelled);
                    if (host.IsCancelled()) return Flow.Cancelled;
                    Write(step, result.Outputs); events.Add(new(step.Id, step.Module, result.Success, result.Error));
                    if (!result.Success && stop) return Flow.Failed;
                    return Flow.Next;
                }
                if (step.Module == ActionKeyOperation.Key)
                {
                    string mode = ConvertedInput(step, "type", value => ActionKeyOperation.Mode((string)value));
                    var request = new ActionKeyOperationRequest(mode, ActionKeyOperation.Uses(mode, "key")
                        ? ConvertedInput(step, "key", value => ActionKeyOperation.SingleKey((string)value, mode == "get_key_state")) : (ushort)0,
                        mode == "get_key_state" && (bool)Input(step, "getRealMouseState"), mode == "key_keydown_v1" ? NonNegativeIntegerInput(step, "keepMs") : 0);
                    var result = ActionKeyOperation.Execute(request, host.CreateKeyOperations == null ? null : () => host.CreateKeyOperations(host.IsCancelled), host.IsCancelled);
                    if (host.IsCancelled()) return Flow.Cancelled;
                    Write(step, result.Outputs); events.Add(new(step.Id, step.Module, result.Success, result.Error));
                    if (!result.Success) return Flow.Failed;
                    return Flow.Next;
                }
                if (step.Module == ActionKeyInput.Key)
                {
                    var request = new ActionKeyInputRequest(ConvertedInput(step, "keys", value => ActionKeyInput.Parse((string)value)),
                        ConvertedInput(step, "repeat", value => ActionKeyInput.Duration((long)value, "repeat")),
                        ConvertedInput(step, "interval", value => ActionKeyInput.Duration((long)value, "interval")),
                        ConvertedInput(step, "holdMs", value => ActionKeyInput.Duration((long)value, "holdMs")));
                    var result = ActionKeyInput.Execute(request, host.CreateKeyInput == null ? null : () => host.CreateKeyInput(host.IsCancelled), Wait, host.IsCancelled);
                    if (host.IsCancelled()) return Flow.Cancelled;
                    events.Add(new(step.Id, step.Module, result.Success, result.Error));
                    if (!result.Success) return Flow.Failed;
                    return Flow.Next;
                }
                if (step.Module == ActionAppWindow.Key)
                {
                    var window = ActionAppWindow.Find((string)Input(step, "processName"), (string)Input(step, "titleContains"), host);
                    if (host.IsCancelled()) return Flow.Cancelled;
                    Write(step, new() { ["hWnd"] = window?.Handle ?? 0L, ["isForeground"] = window?.Foreground ?? false });
                    events.Add(new(step.Id, step.Module, true, null));
                    return Flow.Next;
                }
                if (step.Module == ActionWindowKeys.Key)
                {
                    string combo = (string)Input(step, "combo");
                    string process = (string)Input(step, "process"), keys = combo.Length == 0 ? (string)Input(step, "keys") : "";
                    long timeout = (long)Input(step, "timeoutSeconds");
                    string delayInput = ActionWindowKeys.DelayInput(step);
                    long delayMs = ConvertedInput(step, delayInput, value =>
                    {
                        long delay = (long)value;
                        if (delay < 0 || delayInput == ActionWindowKeys.LegacyDelay && delay > long.MaxValue / 1000)
                            throw ActionModules.Invalid(delayInput);
                        return delayInput == ActionWindowKeys.LegacyDelay ? delay * 1000 : delay;
                    });
                    ActionModuleResult result;
                    try { result = ActionWindowKeys.Execute(process, (string)Input(step, "titleContains"), timeout, delayMs, combo, keys, host, Wait); }
                    catch (OperationCanceledException) { return Flow.Cancelled; }
                    if (host.IsCancelled()) return Flow.Cancelled;
                    events.Add(new(step.Id, step.Module, result.Success, result.Error));
                    return result.Success ? Flow.Next : Flow.Failed;
                }
                if (step.Module == ActionSendKeys.Key)
                {
                    string keys = ConvertedInput(step, "keys", value => ActionSendKeys.Validate((string)value));
                    var result = ActionSendKeys.Execute(keys, host.SendKeys, host.IsCancelled);
                    if (host.IsCancelled()) return Flow.Cancelled;
                    events.Add(new(step.Id, step.Module, result.Success, result.Error));
                    if (!result.Success) return Flow.Failed;
                    return Flow.Next;
                }
                if (step.Module == ActionInputScript.Key)
                {
                    bool stop = (bool)Input(step, "stopIfFail");
                    var plan = ActionInputScript.ParseInput(step, (string)Input(step, "data"));
                    var result = host.RunInputScript == null ? ActionInputScript.Execute(plan, null, host.IsCancelled) : host.RunInputScript(plan, host.IsCancelled);
                    if (host.IsCancelled()) return Flow.Cancelled;
                    var diagnostic = result.ExpressionError?.AtStep(step, "data");
                    Write(step, result.Outputs); events.Add(new(step.Id, step.Module, result.Success, diagnostic?.Message ?? result.Error, diagnostic));
                    if (!result.Success && stop) return Flow.Failed;
                    return Flow.Next;
                }
                if (step.Module == ActionOutputText.Key)
                {
                    bool stop = (bool)Input(step, "stopIfFail");
                    string method = ConvertedInput(step, "method", value => ActionOutputText.Method((string)value));
                    var request = new ActionOutputTextRequest(ConvertedInput(step, "content", value => ActionOutputText.Content((string)value)), method,
                        method == "paste" ? NonNegativeIntegerInput(step, "delayBeforePaste") : 0,
                        method == "paste" ? NonNegativeIntegerInput(step, "delayAfterPaste") : 0,
                        method == "input" ? NonNegativeIntegerInput(step, "delayBetweenChar") : 0,
                        (bool)Input(step, "appendReturn"), method == "paste" && (bool)Input(step, "hideInHistory"));
                    var result = ActionOutputText.Execute(request, host.CreateTextOutput == null ? null : () => host.CreateTextOutput(host.IsCancelled), host.WriteClipboard, Wait, host.IsCancelled);
                    if (host.IsCancelled()) return Flow.Cancelled;
                    Write(step, result.Outputs); events.Add(new(step.Id, step.Module, result.Success, result.Error));
                    if (!result.Success && stop) return Flow.Failed;
                    return Flow.Next;
                }
                if (step.Module == ActionWindowOperations.Key)
                {
                    bool stopOnOperationFailure = (bool)Input(step, "stopIfFail");
                    string operation = ConvertedInput(step, "type", value => ActionWindowOperations.Mode((string)value));
                    var command = new ActionWindowOperationCommand(operation, (long)Input(step, "hWnd"));
                    if (operation == "move") command = command with {
                        X = ConvertedInput(step, "x", value => ActionWindowOperations.Position((long)value)), Y = ConvertedInput(step, "y", value => ActionWindowOperations.Position((long)value)),
                        Width = ConvertedInput(step, "width", value => ActionWindowOperations.Dimension((long)value)), Height = ConvertedInput(step, "height", value => ActionWindowOperations.Dimension((long)value)) };
                    if (operation == "move_ex") command = command with { Area = ConvertedInput(step, "area", value => ActionWindowOperations.ParseArea((string)value)) };
                    if (operation == "show") command = command with { ShowCommand = ConvertedInput(step, "showCmd", value => ActionWindowOperations.Show((string)value)) };
                    if (operation == "set_trans") command = command with { Alpha = ConvertedInput(step, "alpha", value => ActionWindowOperations.ParseAlpha((string)value)) };
                    if (operation == "setBorderColor") command = command with { Border = ConvertedInput(step, "borderColor", value => ActionWindowOperations.ParseBorder((string)value)) };
                    if (operation == "closeSimilar") command = command with { KeepCurrent = (bool)Input(step, "closeSimilarKeepCurrent") };
                    if (operation == "switchSimilar") command = command with { Direction = ConvertedInput(step, "switchSimilarDirection", value => ActionWindowOperations.Direction((string)value)) };
                    if (operation == "edgeAutoHide") command = command with { EdgeOptions = new(
                        ConvertedInput(step, "edgeAutoHideAction", value => ActionWindowEdge.Action((string)value)), ConvertedInput(step, "edgeAutoHideEdge", value => ActionWindowEdge.Edge((string)value)),
                        ConvertedInput(step, "edgeAutoHideRevealDip", value => ActionWindowEdge.Reveal((long)value)), ConvertedInput(step, "edgeAutoHideDelayMs", value => ActionWindowEdge.Delay((long)value)),
                        ConvertedInput(step, "borderColor", value => ActionWindowEdge.Border((string)value))) };
                    var result = ActionWindowOperations.Execute(command, host.CreateWindowOperations, host.IsCancelled);
                    if (host.IsCancelled()) return Flow.Cancelled;
                    Write(step, result.Outputs); events.Add(new(step.Id, step.Module, result.Success, result.Error));
                    if (!result.Success && stopOnOperationFailure) return Flow.Failed;
                    return Flow.Next;
                }
                if (step.Module == ActionWindowInformation.Key)
                {
                    bool stopOnInfoFailure = (bool)Input(step, "stopIfFail");
                    string which = (string)Input(step, "which");
                    bool Uses(string key) => ActionWindowInformation.Uses(which, key);
                    var request = new ActionWindowInformationRequest(which, Uses("hWnd") ? (long)Input(step, "hWnd") : 0,
                        Uses("className") ? (string)Input(step, "className") : "", Uses("windowName") ? (string)Input(step, "windowName") : "",
                        Uses("procIdOrName") ? (string)Input(step, "procIdOrName") : "", Uses("onlyVisible") ? (string)Input(step, "onlyVisible") : "default",
                        Uses("requireTitle") && (bool)Input(step, "requireTitle"), Uses("useRegex") && (bool)Input(step, "useRegex"),
                        Uses("winRectIncludeInvisibleBorder") && (bool)Input(step, "winRectIncludeInvisibleBorder"));
                    var result = ActionWindowInformation.Execute(request, host.CreateWindowInformation, host.PickWindow, host.Invocation.Pointer,
                        host.Invocation.Interactive, host.IsCancelled, step.Outputs.Where(p => p.Value.Length > 0).Select(p => p.Key).ToHashSet());
                    if (host.IsCancelled()) return Flow.Cancelled;
                    Write(step, result.Outputs); events.Add(new(step.Id, step.Module, result.Success, result.Error));
                    if (!result.Success && stopOnInfoFailure) return Flow.Failed;
                    return Flow.Next;
                }
                if (step.Module == ActionWindowWait.Key)
                {
                    bool stopOnWindowFailure = (bool)Input(step, "stopIfFail");
                    string target = (string)Input(step, "targetType");
                    var request = new ActionWindowRequest((string)Input(step, "waitFor"), target,
                        target == "handle" ? (long)Input(step, "hWnd") : 0,
                        target == "query" ? (string)Input(step, "titleContains") : "", target == "query" ? (string)Input(step, "processName") : "",
                        target == "query" ? (string)Input(step, "className") : "", target == "query" && (bool)Input(step, "includeHidden"),
                        (double)Input(step, "timeoutSeconds"));
                    bool waitWindowCanceled = false;
                    var result = ActionWindowWait.Execute(request, host.CreateWindowProbe, host.IsCancelled,
                        () => waitWindowCanceled |= host.WaitSession is { HasBeenShown: true, IsClosed: true }, Wait, host.MonotonicMilliseconds);
                    // This module explicitly declares cancellation as a structured output, including on instance stop.
                    Write(step, result.Outputs); events.Add(new(step.Id, step.Module, result.Success, result.Error));
                    if (host.IsCancelled() || Equals(result.Outputs["outcome"], "canceled") && !waitWindowCanceled) return Flow.Cancelled;
                    if (!result.Success && stopOnWindowFailure) return Flow.Failed;
                    return Flow.Next;
                }
                if (step.Module == ActionKeyboardWait.Key)
                {
                    bool stopOnKeyFailure = (bool)Input(step, "stopIfFail");
                    string operation = ConvertedInput(step, "operation", value => ActionKeyboardWait.Operation((string)value));
                    long duration = ConvertedInput(step, "maxWaitSeconds", value => ActionClipboardWait.Duration((double)value));
                    bool down = operation == "waitKeyDown";
                    var options = new ActionKeyboardOptions(operation,
                        down ? ConvertedInput(step, "waitingKeys", value => ActionKeyboardWait.ParseKeys((string)value)) : new HashSet<int>(),
                        down ? ConvertedInput(step, "modifierKeys", value => ActionKeyboardWait.ParseModifiers((string)value)) : 0, duration,
                        down && (bool)Input(step, "filterEvent"), down && (bool)Input(step, "waitKeyUp"), down && (bool)Input(step, "ignoreSimulated"),
                        down ? (string)Input(step, "help") : "", down ? ConvertedInput(step, "fontfamily", value => ActionKeyboardWait.FontFamilyNames((string)value)) : "",
                        down ? ConvertedInput(step, "winLocation", value => ActionKeyboardWait.Location((string)value)) : "TopCenter",
                        !down || (bool)Input(step, "mouseThrough"));
                    ActionModuleResult result;
                    if (!host.Invocation.Interactive && down && options.Help.Length > 0) result = new(false, new() { ["isSuccess"] = false }, Strings.Get("Flow_KeyNoInteraction"));
                    else result = ActionKeyboardWait.Execute(options, host.CreateKeyboardSource, host.ShowKeyboardPrompt,
                        host.IsCancelled, Wait, host.MonotonicMilliseconds);
                    if (host.IsCancelled()) return Flow.Cancelled;
                    Write(step, result.Outputs); events.Add(new(step.Id, step.Module, result.Success, result.Error));
                    if (!result.Success && stopOnKeyFailure) return Flow.Failed;
                    return Flow.Next;
                }
                if (step.Module == ActionClipboardWait.Key)
                {
                    bool stopOnWaitFailure = (bool)Input(step, "stopIfFail");
                    long duration = ConvertedInput(step, "maxWaitSeconds", value => ActionClipboardWait.Duration((double)value));
                    long recent = NonNegativeIntegerInput(step, "recentChangeMs");
                    bool monitor = (bool)Input(step, "monitorWaitWin");
                    var result = ActionClipboardWait.Execute(duration, recent, host.ClipboardSnapshot, host.IsCancelled,
                        () => monitor && host.WaitSession is { HasBeenShown: true, IsClosed: true }, Wait, host.MonotonicMilliseconds);
                    if (host.IsCancelled()) return Flow.Cancelled;
                    Write(step, result.Outputs); events.Add(new(step.Id, step.Module, result.Success, result.Error));
                    if (!result.Success && stopOnWaitFailure) return Flow.Failed;
                    return Flow.Next;
                }
                if (ActionAppointment.IsModule(step.Module))
                {
                    bool stopOnScheduleFailure = (bool)Input(step, "stopIfFail");
                    string appointment = ""; Exception? failure = null;
                    try
                    {
                        var mode = (string)Input(step, "mode");
                        if (mode is not ("after" or "at" or "rule" or "ask")) throw ActionModules.Invalid(Strings.Get("Flow_ScheduleMode"));
                        if (mode == "ask" && !host.Invocation.Interactive) throw new InvalidOperationException(Strings.Get("Flow_ScheduleNoInteraction"));
                        var due = mode is "after" or "at" ? ActionAppointment.DueAt(mode, mode == "after" ? IntegerInput(step, "afterMinutes", 1) : 0,
                            mode == "at" ? (string)Input(step, "at") : "", host.Now()) : host.Now();
                        ActionAppointmentRequest request;
                        if (step.Module == ActionAppointment.StepsModule)
                            request = ActionAppointment.Steps(program, subprograms, step, SnapshotVariables(), (IReadOnlyList<object>)Input(step, "capture"),
                                (string)Input(step, "inputParam"), due, (string)Input(step, "taskName"));
                        else
                        {
                            var context = host.RunContext ?? throw new InvalidOperationException(Strings.Get("Flow_ActionHostMissing"));
                            var identifier = (string)Input(step, "actionId");
                            var target = context.Document.Actions.FirstOrDefault(action => action.Id == identifier)
                                ?? throw new InvalidOperationException(Strings.Lf("Flow_ActionMissing", identifier));
                            var parameter = (string)Input(step, "inputParam");
                            bool freeze = (bool)Input(step, "freezeDefinition");
                            target = freeze ? ActionTemplateCall.Snapshot(target, context.Document) : ConfigStore.DeepClone(target);
                            request = new(target, parameter, due, freeze);
                        }
                        if (mode == "rule") request = request with { Timing = ConfigStore.DeepClone(step.Timing ?? throw ActionModules.Invalid(Strings.Get("Flow_ScheduleRule"))) };
                        if (mode == "ask")
                        {
                            if (host.IsCancelled()) return Flow.Cancelled;
                            var pick = host.PickAppointmentTiming ?? throw new InvalidOperationException(Strings.Get("Flow_ScheduleUnavailable"));
                            var timing = pick(ConfigStore.DeepClone(step.Timing ?? ActionAppointmentTiming.NewSeed(host.Now())), host.IsCancelled);
                            if (timing == null || host.IsCancelled()) return Flow.Cancelled;
                            request = request with { Timing = ConfigStore.DeepClone(timing) };
                        }
                        request.Timing?.Validate(host.Now());
                        if (host.IsCancelled()) return Flow.Cancelled;
                        appointment = (host.ScheduleAction ?? throw new InvalidOperationException(Strings.Get("Flow_ScheduleUnavailable")))(request, host.IsCancelled);
                        if (string.IsNullOrWhiteSpace(appointment) && !host.IsCancelled()) throw ActionModules.Invalid(Strings.Get("Flow_AppointmentId"));
                    }
                    catch (Exception ex) { failure = ex; }
                    if (host.IsCancelled()) return Flow.Cancelled;
                    bool scheduled = failure == null;
                    Write(step, new() { ["isSuccess"] = scheduled, ["appointmentId"] = scheduled ? appointment : "" });
                    events.Add(new(step.Id, step.Module, scheduled, failure?.Message, failure as ActionExpressionException));
                    if (!scheduled && stopOnScheduleFailure) return Flow.Failed;
                    return Flow.Next;
                }
                if (step.Module == "sys:stop")
                {
                    var method = (string)Input(step, "method");
                    if (method is not ("default" or "forcestop")) throw ActionModules.Invalid("method");
                    var errorFlag = (bool)Input(step, "isError");
                    var returned = Input(step, "return");
                    var shown = (string)Input(step, "showMessage");
                    stopped = true;
                    forceStopped = method == "forcestop";
                    stopIsError = errorFlag;
                    returnValue = returned;
                    message = shown;
                    cancelBackgroundOnReturn = true;
                    string? stopError = stopIsError ? Convert.ToString(returnValue, CultureInfo.InvariantCulture) : null;
                    if (stopError == "") stopError = Strings.Get("Flow_IsError");
                    var receipt = events.Add(new(step.Id, step.Module, !stopIsError, stopError));
                    if (forceStopped) host.ForceStop?.Request(stopIsError, returnValue, message, receipt);
                    return Flow.Stop;
                }
                if (step.Module == ActionClipboardImage.Key)
                {
                    bool stopOnImageFailure = (bool)Input(step, "stopIfFail");
                    var result = ActionClipboardImage.Execute(host.ReadClipboardImage, host.IsCancelled);
                    if (host.IsCancelled()) return Flow.Cancelled;
                    Write(step, result.Outputs);
                    events.Add(new(step.Id, step.Module, result.Success, result.Error) {
                        SuppressNotice = !result.Success && step.Outputs.GetValueOrDefault("isSuccess", "").Length > 0 });
                    if (!result.Success && stopOnImageFailure) return Flow.Failed;
                    return Flow.Next;
                }
                if (step.Module == ActionClipboardWrite.Key)
                {
                    bool stopOnWriteFailure = (bool)Input(step, "stopIfFail");
                    string notice = (string)Input(step, "successMsg");
                    var result = ActionClipboardWrite.Execute(key => Input(step, key), host.WriteClipboard, host.IsCancelled);
                    if (host.IsCancelled()) return Flow.Cancelled;
                    Write(step, result.Outputs); events.Add(new(step.Id, step.Module, result.Success, result.Error));
                    if (!result.Success && stopOnWriteFailure) return Flow.Failed;
                    if (result.Success && notice.Length > 0 && !host.IsCancelled()) host.Notify(notice);
                    return Flow.Next;
                }
                if (step.Module == ActionClipboardText.Key)
                {
                    bool stopOnClipboardFailure = (bool)Input(step, "stopIfFail");
                    var result = ActionClipboardText.Execute(key => key == "waitMs" ? NonNegativeIntegerInput(step, key) : Input(step, key),
                        host.ReadClipboard, host.IsCancelled, Wait);
                    if (host.IsCancelled()) return Flow.Cancelled;
                    Write(step, result.Outputs);
                    events.Add(new(step.Id, step.Module, result.Success, result.Error));
                    if (!result.Success && stopOnClipboardFailure) return Flow.Failed;
                    return Flow.Next;
                }
                if (step.Module == ActionStateStorage.Key)
                {
                    bool stop = (bool)Input(step, "stopIfFail");
                    string operation = ConvertedInput(step, "type", value => ActionStateStorage.Operation((string)value));
                    object StateInput(string key) => key is "key" or "value" or "defaultValue" or "badgeText" or "badgeColor" or "badgeTextColor" or "overlayIcon" or "actionContextMenu" or "prompt"
                        ? ConvertedInput(step, key, value => {
                            string text = (string)value;
                            if (key == "key") ActionStateValues.Key(text);
                            else if (key is "value" or "defaultValue") ActionStateData.Text(text);
                            else if (key == "prompt") ActionUserInput.Text(text, key);
                            else if (key == "badgeText") ActionBadge.Parse(text, null, null);
                            else if (key is "badgeColor" or "badgeTextColor" && text.Length > 0 && !ActionButtonColor.IsValid(text)) throw ActionModules.Invalid(key);
                            else if (key == "overlayIcon") ActionOverlay.Parse(text, null);
                            else if (key == "actionContextMenu") ActionScriptMenu.Parse(text);
                            return value;
                        }) : Input(step, key);
                    var result = ActionStateStorage.Execute(operation, StateInput, host);
                    if (host.IsCancelled()) return Flow.Cancelled;
                    Write(step, result.Outputs); events.Add(new(step.Id, step.Module, result.Success, result.Error));
                    if (!result.Success && stop) return Flow.Failed;
                    return Flow.Next;
                }
                if (step.Module == ActionCompute.Key)
                {
                    bool stopOnComputeFailure = (bool)Input(step, "stopIfFail");
                    object Evaluate(string code)
                    {
                        lock (variables) return ActionExpression.Evaluate(code, variables, types);
                    }
                    var result = ActionCompute.Execute(key => Input(step, key), Evaluate, host.IsCancelled);
                    if (host.IsCancelled()) return Flow.Cancelled;
                    var diagnostic = result.ExpressionError?.AtStep(step, "expression");
                    Write(step, result.Outputs);
                    events.Add(new(step.Id, step.Module, result.Success, diagnostic?.Message ?? result.Error, diagnostic));
                    if (!result.Success && stopOnComputeFailure) return Flow.Failed;
                    return Flow.Next;
                }
                if (ActionModules.HasValueExecutor(step.Module))
                {
                    bool stopOnModuleFailure = !ActionModules.Get(step.Module).Inputs.Any(p => p.Key == "stopIfFail") || (bool)Input(step, "stopIfFail");
                    var result = ActionModules.Execute(step.Module, key => step.Module == ActionStringProcess.Key && key is "start" or "length" or "totalWidth"
                        ? IntegerInput(step, key, int.MinValue) : Input(step, key), host.IsCancelled,
                        step.Module == ActionAssignment.Key && step.Outputs.TryGetValue("output", out var receiver) && receiver.Length > 0 ? types[receiver] : ActionValueType.Any);
                    if (host.IsCancelled()) return Flow.Cancelled;
                    Write(step, result.Outputs);
                    events.Add(new(step.Id, step.Module, result.Success, result.Error));
                    if (!result.Success && stopOnModuleFailure) return Flow.Failed;
                    return Flow.Next;
                }
                if (step.Module == ActionNotification.Key)
                {
                    string type = ConvertedInput(step, "type", value => ActionNotification.Type((string)value));
                    string text = ConvertedInput(step, "msg", value => ActionNotification.Text((string)value, "msg"));
                    string title = ConvertedInput(step, "title", value => ActionNotification.Text((string)value, "title"));
                    var request = new ActionNotificationRequest(type, text, title == "-" ? "" : title.Length > 0 ? title : host.RunContext?.Action.Name ?? "Clockwork",
                        ConvertedInput(step, "placement", value => ActionNotification.Placement((string)value)),
                        ConvertedInput(step, "maxLines", value => ActionNotification.Lines((long)value)),
                        ConvertedInput(step, "durationSeconds", value => ActionNotification.Duration((long)value)),
                        (bool)Input(step, "showTime"), ConvertedInput(step, "duplicate", value => { ActionNotification.Duplicate((string)value); return (string)value; }),
                        ConvertedInput(step, "clickAction", value => ActionNotification.Click((string)value, text)), host.RunContext?.Action.Id ?? "");
                    if (host.IsCancelled()) return Flow.Cancelled;
                    (host.ShowNotification ?? throw new InvalidOperationException(Strings.Get("Flow_OpUnavailable")))(request, host.IsCancelled);
                    if (host.IsCancelled()) return Flow.Cancelled;
                    events.Add(new(step.Id, step.Module, true, null)); return Flow.Next;
                }
                if (step.Module == ActionSelect.Key)
                {
                    bool stop = (bool)Input(step,"stopIfCancel");
                    string type = ConvertedInput(step,"type",value=>ActionSelect.Type((string)value));
                    bool noKeyboard = (bool)Input(step,"noKeyboard");
                    var rawItems = Input(step,"items",value=>value);
                    var items = ConvertedInput(step,"items",_=>ActionSelect.Items(rawItems),rawItems??"");
                    string defaultField = type=="single"?"defaultValue":"defaultValueMulti";
                    var rawDefault = Input(step,defaultField,value=>value);
                    var defaults = ConvertedInput(step,defaultField,_=>ActionSelect.Defaults(items,type,rawDefault),rawDefault??"");
                    string Text(string field)=>ConvertedInput(step,field,value=>ActionSelect.Text((string)value,field));
                    var operations = ConvertedInput(step,"operations",value=>ActionSelect.Operations((string)value));
                    string windowKey=ConvertedInput(step,"windowKey",value=>ActionSelect.WindowKey((string)value));
                    string location=ConvertedInput(step,"winLocation",value=>ActionSelect.Location((string)value));
                    var selectionContext=events.Context(new(step.Id,step.Module,true,null));
                    var request = new ActionSelectRequest(type,Text("prompt"),Text("note"),items,defaults,
                        location,ConvertedInput(step,"maxWinSize",value=>ActionSelect.Size((string)value,location=="Manual")),
                        ConvertedInput(step,"keepLastPos",value=>ActionSelect.Keep((string)value)),
                        ConvertedInput(step,"autoCloseSeconds",value=>ActionSelect.Timeout((double)value)),noKeyboard,
                        !noKeyboard&&(bool)Input(step,"closeOnDeactivated"),
                        noKeyboard?"0":ConvertedInput(step,"showFilter",value=>ActionSelect.FilterMode((string)value)),
                        noKeyboard?"":ConvertedInput(step,"filterContent",value=>ActionSelect.Query((string)value)),noKeyboard?"NO_CONTROL":ConvertedInput(step,"imeState",value=>ActionUserInput.Ime((string)value)),
                        (bool)Input(step,"restoreForeground"),(bool)Input(step,"allowOkWhenEmpty"),type=="single"&&(bool)Input(step,"enableQuickConfirm"),
                        (bool)Input(step,"topMost"),operations,ConvertedInput(step,"fontsize",value=>ActionUserInput.FontSize((double)value)),
                        ConvertedInput(step,"fontfamily",value=>ActionSelect.Font((string)value)),ConvertedInput(step,"iconsize",value=>ActionSelect.IconSize((double)value)),Text("help"))
                        { Owner=host.DialogOwner,Memory=host.SelectionMemory??new(),MemoryKey=ActionSelectPositionState.Identity(selectionContext.SubprogramId,step.Id,selectionContext.SubprogramScope),WindowKey=windowKey };
                    if(host.IsCancelled())return Flow.Cancelled;
                    var reply=ActionSelectPositionState.Read(request,step,host,prepared=>(host.ReadSelection??throw new InvalidOperationException(Strings.Get("Flow_OpUnavailable")))(prepared,host.IsCancelled));
                    if(host.IsCancelled())return Flow.Cancelled;
                    Write(step,ActionSelect.Outputs(request,reply));var receipt=events.Add(new(step.Id,step.Module,true,null));
                    if(!reply.Accepted&&stop)
                    {
                        stopped=true;forceStopped=true;stopIsError=false;returnValue=null;message=null;cancelBackgroundOnReturn=true;
                        host.ForceStop?.Request(false,null,null,receipt);return Flow.Stop;
                    }
                    return Flow.Next;
                }
                if (step.Module == ActionTextSelect.Key)
                {
                    bool stop = (bool)Input(step, "stopIfFail");
                    string operation = ConvertedInput(step, "operation", value => ActionTextSelect.Operation((string)value));
                    string current = ActionTextSelect.UsesCurrentValue(operation)
                        ? ConvertedInput(step, "currValue", value => ActionUserInput.Text((string)value, "currValue")) : "";
                    var request = new ActionTextSelectRequest(operation, current) { Owner = host.DialogOwner,
                        SelectableActions = () => ActionTextTools.ActionItems(host.RunContext?.Document
                            ?? throw new InvalidOperationException(Strings.Get("Flow_ActionHostMissing"))) };
                    var result = ActionTextSelect.Execute(request, host.PickText, host.IsCancelled);
                    if (host.IsCancelled()) return Flow.Cancelled;
                    Write(step, result.Outputs);
                    var receipt = events.Add(new(step.Id, step.Module, result.Success || result.Error == null, result.Error));
                    if (!result.Success && stop)
                    {
                        if (result.Error != null) return Flow.Failed;
                        stopped = true; forceStopped = true; stopIsError = false; returnValue = null; message = null; cancelBackgroundOnReturn = true;
                        host.ForceStop?.Request(false, null, null, receipt); return Flow.Stop;
                    }
                    return Flow.Next;
                }
                if (step.Module == ActionUserInput.Key)
                {
                    bool stop = (bool)Input(step, "stopIfFail");
                    string type = ConvertedInput(step, "type", value => ActionUserInput.Type((string)value));
                    bool text = type is "text" or "multiline";
                    var culture = CultureInfo.ReadOnly((CultureInfo)CultureInfo.CurrentCulture.Clone());
                    string Limited(string field) => ConvertedInput(step, field, value => ActionUserInput.Text((string)value, field));
                    string family = type == "date_time" ? "" : ConvertedInput(step, "fontfamily", value => {
                        string name = (string)value;
                        return name.Length <= 1024 && name.IndexOfAny([':', '/', '\\', '#']) < 0 ? name : throw ActionModules.Invalid("fontfamily");
                    });
                    string initial = ConvertedInput(step, "defaultValue", value => ActionUserInput.Text((string)value, "defaultValue"),
                        Input(step, "defaultValue", value => ActionUserInput.DefaultValue(type, value, culture)));
                    var request = new ActionUserInputRequest(type, Limited("prompt"), initial,
                        text ? ConvertedInput(step, "texttools", value => ActionTextTools.Names((string)value)) : "", text ? ConvertedInput(step, "extraSettings", value => ActionTextTools.Extra((string)value)) : "",
                        type == "date_time" ? "" : ConvertedInput(step, "pattern", value => ActionUserInput.Pattern((string)value)),
                        (bool)Input(step, "isRequired"), ConvertedInput(step, "winLocation", value => ActionUserInput.Location((string)value)),
                        (bool)Input(step, "restoreFocus"), (bool)Input(step, "closeOnDeactivated"), type == "multiline" && (bool)Input(step, "submitWithReturn"),
                        family, type == "date_time" ? 14 : ConvertedInput(step, "fontsize", value => ActionUserInput.FontSize((double)value)),
                        text ? ConvertedInput(step, "imeState", value => ActionUserInput.Ime((string)value)) : "NO_CONTROL",
                        Limited("help"), (bool)Input(step, "topMost"), host.RunContext?.Action.Name ?? Strings.Get("Flow_UserInput"),
                        culture) { Owner = host.DialogOwner,
                            SelectableActions = () => ActionTextTools.ActionItems(host.RunContext?.Document
                                ?? throw new InvalidOperationException(Strings.Get("Flow_ActionHostMissing"))) };
                    // UI events have their own ExecutionContext; restore the caller's journal and trace ancestry.
                    var toolContext = ExecutionContext.Capture();
                    request = request with { RunTool = (call, cancelled) => {
                        try
                        {
                            ActionTextToolResult? result = null;
                            if (toolContext == null) return RunTextTool(call, cancelled);
                            ExecutionContext.Run(toolContext.CreateCopy(), _ => result = RunTextTool(call, cancelled), null);
                            return result!;
                        }
                        catch (Exception error) when (error is not (ActionExpressionException or OperationCanceledException))
                        {
                            throw new ActionExpressionException(ActionExpressionStage.Conversion, request.ExtraSettings, 0,
                                request.ExtraSettings.Length, error.Message, error).AtStep(step, "extraSettings");
                        }
                    } };
                    if (host.IsCancelled()) return Flow.Cancelled;
                    var reply = (host.ReadUserInput ?? throw new InvalidOperationException(Strings.Get("Flow_OpUnavailable")))(request, host.IsCancelled);
                    if (host.IsCancelled()) return Flow.Cancelled;
                    Write(step, ActionUserInput.Outputs(request, reply));
                    var receipt = events.Add(new(step.Id, step.Module, true, null));
                    if (!reply.Accepted && stop)
                    {
                        stopped = true; forceStopped = true; stopIsError = false; returnValue = null; message = null; cancelBackgroundOnReturn = true;
                        host.ForceStop?.Request(false, null, null, receipt); return Flow.Stop;
                    }
                    return Flow.Next;
                }
                if (step.Module == ActionMessageBox.Key)
                {
                    string operation = ConvertedInput(step, "operation", value => ActionMessageBox.Operation((string)value));
                    string message = ConvertedInput(step, "message", value => ActionMessageBox.Message((string)value));
                    string title = (string)Input(step, "title");
                    string icon = operation == "default" ? ConvertedInput(step, "icon", value => ActionMessageBox.Icon((string)value)) : (string)Input(step, "customIcon");
                    string set = operation == "default" ? ConvertedInput(step, "buttons", value => ActionMessageBox.ButtonSet((string)value)) : "";
                    var buttons = operation == "default" ? ActionMessageBox.StandardButtons(set)
                        : ConvertedInput(step, "customButtons", value => ActionMessageBox.ParseButtons((string)value));
                    string defaultButton = operation == "default" ? buttons[0].Value : (string)Input(step, "defaultButton");
                    var request = new ActionMessageBoxRequest(operation, message, title.Length > 0 ? title : host.RunContext?.Action.Name ?? "Clockwork",
                        icon, buttons, defaultButton, (bool)Input(step, "restoreFocus"), operation == "default" ? set == "OKCancel" ? "Cancel" : set == "OK" ? "OK" : "" : "" ) { Owner = host.DialogOwner };
                    if (host.IsCancelled()) return Flow.Cancelled;
                    string value = (host.ShowMessageBox ?? throw new InvalidOperationException(Strings.Get("Flow_OpUnavailable")))(request, host.IsCancelled);
                    if (host.IsCancelled()) return Flow.Cancelled;
                    Write(step, ActionMessageBox.Outputs(request, value)); events.Add(new(step.Id, step.Module, true, null));
                    return Flow.Next;
                }
                if (step.Module == ActionExplorerPath.Key)
                {
                    bool stop = (bool)Input(step, "stopIfFail");
                    string operation = ConvertedInput(step, "operation", value => ActionExplorerPath.Operation((string)value));
                    string path = operation == "setPath" ? ConvertedInput(step, "path", value => ActionExplorerPath.DirectoryPath((string)value)) : "";
                    ActionExplorerPathResult selected;
                    try { selected = host.ExplorerPath?.Invoke(new(operation, path), host.IsCancelled) ?? new(false, "", [], ""); }
                    catch (OperationCanceledException) { return Flow.Cancelled; }
                    catch (Exception failure) { selected = new(false, "", [], "", failure.Message); }
                    if (host.IsCancelled()) return Flow.Cancelled;
                    var result = ActionExplorerPath.Result(operation, selected);
                    Write(step, result.Outputs); events.Add(new(step.Id, step.Module, result.Success, result.Error));
                    return !result.Success && stop ? Flow.Failed : Flow.Next;
                }
                if (step.Module == ActionSelectedFiles.Key)
                {
                    bool stop = (bool)Input(step, "stopIfFail");
                    string operation = ConvertedInput(step, "operation", value => ActionSelectedFiles.Operation((string)value));
                    var request = new ActionSelectedFilesRequest(operation,
                        operation == "getSelection" ? IntegerInput(step, "waitMs", 0) : 0,
                        operation == "getSelection" ? ConvertedInput(step, "sortType", value => ActionSelectedFiles.SortType((string)value)) : "Origin",
                        operation == "setSelection" ? ConvertedInput(step, "pathList", value => { ActionSelectedFiles.Rules((string)value); return (string)value; }) : "",
                        operation == "setSelection" ? (long)Input(step, "winHandle") : 0);
                    ActionSelectedFilesResult selected;
                    try { selected = host.SelectFiles?.Invoke(request, host.IsCancelled) ?? new(false, [], Error: Strings.Get("Flow_FileSelectionFailed")); }
                    catch (OperationCanceledException) { return Flow.Cancelled; }
                    catch (Exception failure) { selected = new(false, [], Error: failure.Message); }
                    if (host.IsCancelled()) return Flow.Cancelled;
                    var result = ActionSelectedFiles.Result(operation, selected);
                    Write(step, result.Outputs); events.Add(new(step.Id, step.Module, result.Success, result.Error));
                    return !result.Success && stop ? Flow.Failed : Flow.Next;
                }
                if (step.Module == ActionSmartOpen.Key)
                {
                    bool stop = (bool)Input(step, "stopIfFail");
                    string text = ConvertedInput(step, "text", value => ActionSmartOpen.Text((string)value));
                    var result = ActionSmartOpen.Execute(text, host.Invocation.Interactive, host.SmartOpen, host.IsCancelled);
                    if (host.IsCancelled()) return Flow.Cancelled;
                    Write(step, result.Outputs); events.Add(new(step.Id, step.Module, result.Success, result.Error));
                    return !result.Success && stop ? Flow.Failed : Flow.Next;
                }
                if (step.Module == ActionSystem.Key)
                {
                    bool stop = (bool)Input(step, "stopIfFail");
                    string operation = ConvertedInput(step, "operation", value => ActionSystem.Operation((string)value));
                    bool unattended = ActionSystem.RequiresUnattendedPermission(operation) && (bool)Input(step, "allowUnattended");
                    var result = ActionSystem.Execute(new(operation, unattended, host.Invocation.Interactive),
                        host.CreateSystemOperations == null ? null : () => host.CreateSystemOperations(host.IsCancelled),
                        host.ConfirmSystemOperation == null ? null : value => host.ConfirmSystemOperation(value, host.IsCancelled), host.IsCancelled);
                    if (host.IsCancelled()) return Flow.Cancelled;
                    Write(step, result.Outputs); events.Add(new(step.Id, step.Module, result.Success, result.Error));
                    return !result.Success && stop ? Flow.Failed : Flow.Next;
                }
                if (step.Module == ActionRun.Key)
                {
                    bool stop = (bool)Input(step, "stopIfFail");
                    string Text(string field, bool multiline = false) => ConvertedInput(step, field, value => ActionRun.Text((string)value, field, multiline));
                    var request = new ActionRunProcessRequest(ConvertedInput(step, "path", value => ActionRun.Target((string)value)), Text("arg", true), Text("setWorkingDir"),
                        ConvertedInput(step, "windowStyle", value => ActionRun.Style((string)value)), (bool)Input(step, "runas"), (bool)Input(step, "waitInputIdle"), (bool)Input(step, "waitExit"),
                        (bool)Input(step, "activateWindowIfRunning"), ConvertedInput(step, "activateWindowHotkey", value => ActionRun.Hotkey((string)value)), Text("alternativePath", true), Text("username"), Text("password", true),
                        ConvertedInput(step, "outputEncoding", value => ActionRun.Encoding((string)value)), ConvertedInput(step, "envVariables", value => { ActionRun.EnvironmentVariables((string)value); return (string)value; })) {
                        Outputs = step.Outputs.Where(pair => pair.Value.Length > 0).Select(pair => pair.Key).ToHashSet(StringComparer.Ordinal),
                        Interactive = host.Invocation.Interactive, UseStartupToken = host.Invocation.IsUnattendedStartup,
                    };
                    var result = ActionRun.Execute(request, host.RunProcess, host.IsCancelled).GetAwaiter().GetResult();
                    if (host.IsCancelled()) return Flow.Cancelled;
                    Write(step, result.Outputs); events.Add(new(step.Id, step.Module, result.Success, result.Error));
                    return !result.Success && stop ? Flow.Failed : Flow.Next;
                }
                if (ActionProcessInformation.IsModule(step.Module))
                {
                    bool stop = (bool)Input(step, "stopIfFail"); bool active = step.Module == ActionProcessInformation.ActiveKey;
                    var query = active ? null : ConvertedInput(step, "process", value => ActionProcessInformation.Query((string)value));
                    var result = ActionProcessInformation.Execute(active, query,
                        host.CreateProcessSource == null ? null : () => host.CreateProcessSource(host.IsCancelled), host.IsCancelled);
                    if (host.IsCancelled()) return Flow.Cancelled;
                    Write(step, result.Outputs); events.Add(new(step.Id, step.Module, result.Success, result.Error));
                    return !result.Success && stop ? Flow.Failed : Flow.Next;
                }
                if (step.Module == ActionMonitor.Key)
                {
                    bool stop = (bool)Input(step, "stopIfFail");
                    string operation = ConvertedInput(step, "operation", value => ActionMonitor.Operation((string)value));
                    string target = operation == "listMonitors" ? "all" : ConvertedInput(step, "target", value => ActionMonitor.Target((string)value));
                    string id = target == "specified" ? ConvertedInput(step, "screenId", value => ActionMonitor.Id((string)value)) : "";
                    double brightness = operation == "set" ? ConvertedInput(step, "targetBrightness", value => ActionMonitor.Percentage((double)value)) : 0;
                    long amount = operation is "increase" or "decrease" ? ConvertedInput(step, "step", value => ActionMonitor.Amount((long)value)) : 5;
                    bool osd = ActionMonitor.Modifies(operation) && (bool)Input(step, "showOsd");
                    var result = ActionMonitor.Execute(new(operation, target, id, brightness, amount, osd),
                        host.CreateMonitorSource == null ? null : () => host.CreateMonitorSource(host.IsCancelled), host.IsCancelled,
                        host.ShowMonitorOsd == null ? null : request => host.ShowMonitorOsd(request, host.IsCancelled));
                    if (host.IsCancelled()) return Flow.Cancelled;
                    Write(step, result.Outputs); events.Add(new(step.Id, step.Module, result.Success, result.Error));
                    return !result.Success && stop ? Flow.Failed : Flow.Next;
                }
                if (step.Module == ActionSound.Key)
                {
                    bool stop = (bool)Input(step, "stopIfFail");
                    string type = ConvertedInput(step, "type", value => ActionSound.Type((string)value));
                    string field = type == "LOCAL" ? "localSound" : type == "EXTERN" ? "uri" : "text";
                    string source = ConvertedInput(step, field, value => ActionSound.Source(type, (string)value));
                    double gain = type == "TTS" ? 1 : ConvertedInput(step, "volumeGain", value => (double)ActionSound.Gain(value), Input(step, "volumeGain", value => value));
                    bool wait = (bool)Input(step, "wait");
                    ActionModuleResult result; bool cleanupFailed = false;
                    try
                    {
                        var pending = host.PlaySound?.Invoke(new(type, source, gain, wait), host.IsCancelled) ?? throw new InvalidOperationException(Strings.Get("Flow_OpUnavailable"));
                        if (wait) pending.GetAwaiter().GetResult();
                        else
                        {
                            async Task<ActionFlowResult> Observe()
                            {
                                using var branch = events.Enter();
                                try { await pending.ConfigureAwait(false); return new(true, false, SnapshotVariables(), branch.Snapshot()); }
                                catch (OperationCanceledException) when (host.IsCancelled()) { return new(false, true, SnapshotVariables(), branch.Snapshot()) { Control = Flow.Cancelled }; }
                                catch (Exception soundFailure)
                                {
                                    events.Add(new(step.Id, step.Module, false, soundFailure.Message) { CleanupFailed = soundFailure is ActionSoundCleanupException });
                                    return new(false, false, SnapshotVariables(), branch.Snapshot()) { Control = Flow.Failed };
                                }
                            }
                            var task = Observe(); host.Branches!.Register(task);
                            host.Branches.LeaveUnwaited([task], !stop || events.IgnoresBackgroundErrors);
                        }
                        result = ActionSound.Result(true);
                    }
                    catch (OperationCanceledException) when (host.IsCancelled()) { return Flow.Cancelled; }
                    catch (Exception soundFailure) { cleanupFailed = soundFailure is ActionSoundCleanupException; result = ActionSound.Result(false, soundFailure.Message); }
                    if (host.IsCancelled() && !cleanupFailed) return Flow.Cancelled;
                    Write(step, result.Outputs); events.Add(new(step.Id, step.Module, result.Success, result.Error) { CleanupFailed = cleanupFailed });
                    return cleanupFailed || !result.Success && stop ? Flow.Failed : Flow.Next;
                }
                if (step.Module == ActionAudio.Key)
                {
                    bool stop = (bool)Input(step, "stopIfFail");
                    string operation = ConvertedInput(step, "operation", value => ActionAudio.Operation((string)value));
                    string id = ActionAudio.UsesInput(operation, "id") ? ConvertedInput(step, "id", value => ActionAudio.Id((string)value, operation)) : "";
                    string mute = operation == "SetDeviceMute" ? ConvertedInput(step, "mute", value => ActionAudio.Mute((string)value)) : "true";
                    double volume = operation == "SetDeviceVolume" ? ConvertedInput(step, "volume", value => ActionAudio.Volume((double)value)) : 0;
                    bool all = ActionAudio.IsList(operation) && (bool)Input(step, "returnAll");
                    var wanted = step.Outputs.Where(pair => pair.Value.Length > 0 && ActionAudio.UsesOutput(operation, pair.Key)).Select(pair => pair.Key).ToHashSet(StringComparer.Ordinal);
                    var request = new ActionAudioRequest(operation, id, mute, volume, all, wanted);
                    ActionAudioReply reply;
                    try { reply = host.AudioControl?.Invoke(request, host.IsCancelled) ?? new(false, [], Strings.Get("Flow_OpUnavailable")); }
                    catch (OperationCanceledException) when (host.IsCancelled()) { return Flow.Cancelled; }
                    catch (Exception audioFailure) { reply = new(false, [], audioFailure.Message); }
                    using (reply)
                    {
                        if (host.IsCancelled()) return Flow.Cancelled;
                        var result = ActionAudio.Result(request, reply);
                        Write(step, result.Outputs);
                        string rawField = ActionAudio.IsList(operation) ? "deviceObjectList" : "deviceObject";
                        if (result.Success && step.Outputs.TryGetValue(rawField, out string? receiver) && types.TryGetValue(receiver, out var targetType)
                            && targetType is ActionValueType.Any or ActionValueType.List) reply.Raw?.Transfer();
                        events.Add(new(step.Id, step.Module, result.Success, result.Error));
                        return !result.Success && stop ? Flow.Failed : Flow.Next;
                    }
                }
                if (step.Module == ActionSiteMap.Key)
                {
                    bool stop = (bool)Input(step, "stopIfFail");
                    var request = new ActionSiteMapRequest(ConvertedInput(step, "url", value => ActionSiteMap.Url((string)value)),
                        ConvertedInput(step, "mode", value => ActionSiteMap.Mode((string)value)));
                    var result = ActionSiteMap.Execute(request, host.MapSiteSource, host.IsCancelled);
                    if (host.IsCancelled()) return Flow.Cancelled;
                    Write(step, result.Outputs); events.Add(new(step.Id, step.Module, result.Success, result.Error));
                    return !result.Success && stop ? Flow.Failed : Flow.Next;
                }
                if (step.Module == ActionBrowserUrl.Key)
                {
                    bool stop = (bool)Input(step, "stopIfFail");
                    var result = ActionBrowserUrl.Execute(host.ReadBrowserUrl, host.IsCancelled);
                    if (host.IsCancelled()) return Flow.Cancelled;
                    Write(step, result.Outputs); events.Add(new(step.Id, step.Module, result.Success, result.Error));
                    return !result.Success && stop ? Flow.Failed : Flow.Next;
                }
                if (step.Module == ActionSelectedText.Key)
                {
                    bool stopOnModuleFailure = (bool)Input(step, "stopIfFail");
                    var result = ActionSelectedText.Execute(key => key == "waitMs" ? (long)IntegerInput(step, key, 0)
                        : key == "format" ? ConvertedInput(step, key, value => ActionSelectedText.Format((string)value)) : Input(step, key),
                        host.ReadSelectedText, host.RunContext?.InputParameter ?? "", host.IsCancelled);
                    if (host.IsCancelled()) return Flow.Cancelled;
                    Write(step, result.Outputs); events.Add(new(step.Id, step.Module, result.Success, result.Error));
                    return !result.Success && stopOnModuleFailure ? Flow.Failed : Flow.Next;
                }
                var outputs = new Dictionary<string, object>();
                var inputs = ActionModules.Get(step.Module).Inputs.ToDictionary(p => p.Key, p => Input(step, p.Key));
                bool success;
                string? error = null;
                Exception? cause = null;
                if (step.Module is "sys:openUrl" or ActionLaunch.ProgramKey or ActionLaunch.FileKey or ActionLaunch.FolderKey)
                {
                    try
                    {
                        if (step.Module == "sys:openUrl")
                            ActionLibrary.RunOperation(new() { Url = (string)inputs["url"] }, target =>
                                { if (!host.IsCancelled()) host.OpenUrl(target); });
                        else
                        {
                            LaunchOperation operation = step.Module switch {
                                ActionLaunch.FileKey => new OpenFileOperation(),
                                ActionLaunch.FolderKey => new OpenFolderOperation(),
                                _ => new StartProgramOperation { Arguments = (string)inputs["arg"],
                                    WorkingDirectory = (string)inputs["setWorkingDir"], WindowStyle = (string)inputs["windowStyle"],
                                    RunAs = (bool)inputs["runas"], ActivateIfRunning = (bool)inputs["activateWindowIfRunning"],
                                    AlternativePath = (string)inputs["alternativePath"] }
                            };
                            operation.Target = (string)inputs["path"];
                            Launch(operation, host);
                        }
                        success = true;
                    }
                    catch (Exception ex) { success = false; error = ex.Message; cause = ex; }
                    if (host.IsCancelled()) return Flow.Cancelled;
                }
                else throw ActionModules.Invalid(step.Module);
                outputs["isSuccess"] = success;
                // Resolve this policy before outputs can overwrite one of its source variables.
                bool stopOnFailure = (bool)inputs["stopIfFail"];
                Write(step, outputs);
                events.Add(new(step.Id, step.Module, success, error) { Cause = cause });
                if (!success && stopOnFailure) return Flow.Failed;
                return Flow.Next;
            }
            catch (OperationCanceledException) when (host.IsCancelled()) { return Flow.Cancelled; }
            catch (Exception error) { return StepFailure(step, error); }
        }

        Flow outcome;
        try { outcome = RunSteps(program.Steps); }
        catch (Exception ex) when (host.Branches?.HasBranches == true)
        {
            host.Branches.Abort();
            events.Add(new(host.RunContext?.Action.Id ?? "", "action", false, ex.Message, ex as ActionExpressionException) { ScriptError = ex as ActionScriptException, Cause = ex });
            outcome = Flow.Failed;
        }
        ActionFlowResult Capture()
        {
            var forced = host.ForceStop?.Value;
            var control = forced != null && outcome != Flow.Failed ? Flow.Stop : outcome;
            var receipts = frame.Snapshot();
            var critical = control == Flow.Failed ? receipts.LastOrDefault(item => item.CleanupFailed)
                ?? receipts.LastOrDefault(item => item.BudgetExhausted) : null;
            return new(control == Flow.Next || ownsLoopFrame && control is Flow.Break or Flow.Continue || control == Flow.Stop && !(forced?.IsError ?? stopIsError),
                control == Flow.Cancelled, SnapshotVariables(), receipts, stopped || forced != null,
                forced?.Value ?? returnValue, forced?.Message ?? message, forceStopped || forced != null) {
                    Control = control, CancelBackgroundOnReturn = cancelBackgroundOnReturn,
                    Trace = host.Trace,
                    TerminalFailure = critical ?? (forced?.IsError == true && control != Flow.Failed ? forced.Receipt : null),
                };
        }
        if (sharedVariables == null && (depth == 0 || writtenVariables != null)) host.Branches?.Capture(Capture);
        if (sharedVariables == null && program.Variables.Any(variable => variable.IsState))
        {
            var metadata = events.Context(new("", "action", false, null));
            host.Branches?.OnNormalCompletion(() =>
            {
                try
                {
                    if (Capture().Completed)
                        lock (variables) ActionVariableState.Commit(host, ActionVariableState.Encode(program.Variables, variables));
                }
                catch (ActionExpressionException error)
                {
                    if (metadata.SubprogramId is { } id && metadata.SubprogramScope is { } scope)
                        error.InSubprogram(id, (scope == ActionSubprogramScope.Public ? shared : subprograms).FirstOrDefault(item => item.Id == id)?.Name ?? id, scope);
                    throw;
                }
            }, metadata, depth);
        }
        return Capture();
    }

    private static int Integer(object value, string key, int minimum)
    {
        long number;
        try { number = (long)ActionParameters.ConvertValue(value, ActionValueType.Integer); }
        catch (System.IO.InvalidDataException) { throw ActionModules.Invalid(key); }
        if (number < minimum || number > int.MaxValue)
            throw ActionModules.Invalid(key);
        return (int)number;
    }
}

