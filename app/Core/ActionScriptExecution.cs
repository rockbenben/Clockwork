using Clockwork.I18n;

namespace Clockwork.Core;

internal sealed class ActionScriptStopped : Exception;
internal sealed class ActionScriptExit : Exception;
public sealed record ActionScriptInputRequest(IReadOnlyList<ActionScriptParameter> Parameters, string? RawInput);

public sealed class ActionScriptApi
{
    private readonly ActionScriptExecution _execution;
    internal ActionScriptApi(ActionScriptExecution execution, Ctx context) { _execution = execution; Context = context; Clipboard = new(execution); Selection = new(execution); Files = new(execution); Actions = new(execution); State = new(execution); Process = new(execution); }
    public Ctx Context { get; }
    public ActionScriptClipboard Clipboard { get; }
    public ActionScriptSelection Selection { get; }
    public ActionScriptFiles Files { get; }
    public ActionScriptActions Actions { get; }
    public ActionScriptState State { get; }
    public ActionScriptProcess Process { get; }
    private void Call(string member, Action call)
    {
        try { call(); }
        catch (ActionScriptException error)
        {
            _execution.BeforeApi(true);
            throw _execution.ApiError(member, error.Code, error.Message, error.Detail, error);
        }
        catch (Exception error) when (error is not ActionScriptStopped and not ActionScriptExit)
        {
            _execution.BeforeApi(true);
            throw _execution.ApiError(member, "HOST_FAILED", error.Message, inner: error);
        }
    }
    public void Log(string message, string level = "info") => Call(nameof(Log), () => _execution.Log(message, level));
    public void Wait(int durationMs) => Call(nameof(Wait), () => _execution.Wait(durationMs));
}

public sealed class ActionScriptExecution
{
    private readonly ActionFlowHost _host;
    private readonly long _started;
    private readonly long _timeout;
    private readonly AsyncLocal<int> _cleanup = new(), _depth = new();
    private readonly List<ActionScriptLog> _logs = [];
    private readonly object _dialogGate = new();
    private int _dialogs;
    private int _stopping, _finished, _cleanupStatements;
    private long _cleanupStarted;
    private int _line = 1, _column = 1;
    private readonly ActionScriptDebugSession? _debug;
    private readonly AsyncLocal<ActionScriptDebugSession.Frame?> _debugFrame = new();
    public ActionScriptApi Api { get; }
    internal ActionScriptImages Images { get; }
    public bool CleanupFailed { get; private set; }
    internal bool IsFinished => Volatile.Read(ref _finished) != 0;
    internal void Finish() { Images.Finish(); Interlocked.Exchange(ref _finished, 1); _debug?.Complete(); }
    internal ActionScriptExecution(ScriptOperation script, ActionFlowHost host)
    {
        _host = host;
        if (host.ScriptDebug != null)
        {
            if (host.RunContext?.Depth is > 0) host.ScriptDebug.Exclude();
            else { host.ScriptDebug.Begin(host.RunContext?.Action.Id ?? "script", script.Source); _debug = host.ScriptDebug; }
        }
        try
        {
            Images = new(this);
            _started = host.RunContext?.StartedMilliseconds ?? host.MonotonicMilliseconds();
            _timeout = (long)script.TimeoutSeconds * 1000;
            var invocation = host.Invocation;
            string trigger = invocation.Source switch {
                ActionEntrySource.Panel => "panel", ActionEntrySource.Preview => "editor", ActionEntrySource.Hotkey => "hotkey",
                ActionEntrySource.Gesture => "gesture", ActionEntrySource.CommandLine => "external", ActionEntrySource.ContextMenu => "contextMenu",
                ActionEntrySource.Startup => "autoRun", _ => "other",
            };
            Api = new(this, Ctx.Create(this, host, trigger));
        }
        catch { _debug?.Complete(); throw; }
    }
    public bool IsStopping
    {
        get
        {
            if (Volatile.Read(ref _stopping) != 0 || Volatile.Read(ref _finished) != 0) return true;
            if (_host.ScriptDebug?.IsStopped == true || _host.IsCancelled() || _timeout > 0 && _host.MonotonicMilliseconds() - _started >= _timeout) Stop();
            return Volatile.Read(ref _stopping) != 0;
        }
    }
    private void Stop()
    {
        if (Interlocked.CompareExchange(ref _stopping, 1, 0) == 0) _cleanupStarted = _host.MonotonicMilliseconds();
    }
    public void Checkpoint(int line, int column)
    {
        _line = line; _column = column;
        if (!IsStopping) return;
        if (_cleanup.Value == 0 || Volatile.Read(ref _finished) != 0) throw new ActionScriptStopped();
        // The target requires bounded cleanup but does not prescribe a local instruction/time budget.
        if (Interlocked.Increment(ref _cleanupStatements) > 256 || _host.MonotonicMilliseconds() - _cleanupStarted >= 500)
        { CleanupFailed = true; throw new ActionScriptStopped(); }
    }
    private sealed class Scope(Action leave) : IDisposable { public void Dispose() => leave(); }
    public IDisposable EnterMethod(int line, int column, string? method = null)
    {
        Checkpoint(line, column);
        if (_depth.Value >= 128) throw Error("LIMIT_EXCEEDED", "Script helper call depth exceeded the local limit of 128.");
        var parent = _debugFrame.Value;
        if (_debug != null) _debugFrame.Value = new(parent, method ?? "", line, column);
        _depth.Value++; return new Scope(() => { _depth.Value--; _debugFrame.Value = parent; });
    }
    public void DebugCheckpoint(string point, object?[] values)
    {
        if (_debug == null || IsStopping || _debugFrame.Value is not { } frame || !_debug.Wants(point, frame)) return;
        int line = _line, column = _column;
        bool pause = _debug.ShouldPause(point, values, frame, message => { Checkpoint(line, column); Log(message, "info"); });
        Checkpoint(line, column);
        if (!pause) return;
        if (!_debug.Before(point, values, frame, () => IsStopping)) Checkpoint(_line, _column);
    }
    public bool ExpressionCheckpoint(int line, int column, string? point = null, object?[]? values = null)
    {
        Checkpoint(line, column);
        if (point != null) DebugCheckpoint(point, values ?? []);
        return true;
    }
    public IDisposable EnterCleanup() { _cleanup.Value++; return new Scope(() => _cleanup.Value--); }
    public void CleanupFault(Exception error) { if (IsStopping && error is not ActionScriptStopped) CleanupFailed = true; }
    internal void Log(string message, string level)
    {
        Checkpoint(_line, _column);
        if (message == null || level is not "debug" and not "info" and not "warn" and not "error") throw Error("INVALID_ARGUMENT", "Invalid log message or level.");
        if (message.Length > 4096) throw Error("LIMIT_EXCEEDED", "Log messages allow at most 4096 characters.");
        var entry = new ActionScriptLog(message, level);
        lock (_logs)
        {
            if (_logs.Count >= 1024) throw Error("LIMIT_EXCEEDED", "The local run log is limited to 1024 entries.");
            _logs.Add(entry);
        }
        if (_host.ScriptLog is { } publish)
        {
            if (_host.Trace is { } trace) trace.Report(() => publish(entry));
            else { try { publish(entry); } catch { } }
        }
    }
    internal void Wait(int durationMs)
    {
        if (IsStopping)
        {
            if (_cleanup.Value == 0) throw new ActionScriptStopped();
            CleanupFailed = true;
            throw Error("CAPABILITY_DENIED", "Wait is not available during stopped cleanup.");
        }
        if (durationMs < 0) throw Error("INVALID_ARGUMENT", "Wait duration must be nonnegative.");
        while (durationMs > 0)
        {
            Checkpoint(_line, _column); int slice = Math.Min(20, durationMs);
            if (_host.Wait is { } wait) { if (!wait(slice)) { Stop(); throw new ActionScriptStopped(); } }
            else Thread.Sleep(slice);
            durationMs -= slice;
        }
        Checkpoint(_line, _column);
    }
    internal ActionScriptException Error(string code, string detail, Exception? inner = null) => new(ActionScriptStage.Runtime, _line, _column, code, ActionScriptCompiler.Description(code, detail), inner);
    internal ActionApiException ApiError(string operation, string code, string message, string? detail = null, Exception? inner = null)
        => new(code, operation, message, detail, inner);
    public void LocateApiError(ActionApiException error, string operation, int line, int column)
    {
        if (error.OperationId == operation) error.SourcePosition ??= (line, column);
    }
    internal void CancelCall()
    {
        _host.StopCurrentInstance?.Invoke(); Stop(); throw new ActionScriptStopped();
    }
    internal void ExitCall() => throw new ActionScriptExit();
    internal ActionFlowHost Host => _host;
    internal void AdmitDialog(string operation)
    {
        lock (_dialogGate)
        {
            if (_dialogs >= 100) throw ApiError(operation, "DIALOG_LIMIT_EXCEEDED", Strings.Get("Script_LimitExceeded"));
            _dialogs++;
        }
    }
    internal void BeforeApi(bool cleanupAllowed)
    {
        Checkpoint(_line, _column);
        if (!IsStopping || cleanupAllowed) return;
        if (_cleanup.Value == 0) throw new ActionScriptStopped();
        CleanupFailed = true; throw Error("CAPABILITY_DENIED", "");
    }
    internal bool ApiCancelled()
    {
        try { Checkpoint(_line, _column); return false; }
        catch (ActionScriptStopped) { return true; }
    }
    internal bool CleanupCancelled() { using var cleanup = EnterCleanup(); return ApiCancelled(); }
    internal void Warn(string message)
    {
        using var cleanup = EnterCleanup();
        try { Log(message, "warn"); } catch (ActionScriptException) { }
    }
    internal void ApiPause(int milliseconds)
    {
        BeforeApi(true);
        if (IsStopping) Thread.Sleep(milliseconds);
        else if (_host.Wait is { } wait) { if (!wait(milliseconds)) { Stop(); throw new ActionScriptStopped(); } }
        else Thread.Sleep(milliseconds);
        BeforeApi(true);
    }

    internal static ActionScriptException PreparationError(Exception error)
    {
        if (error is ActionScriptException { OperationId: "run" } prepared) return prepared;
        var script = error as ActionScriptException; var api = error as ActionApiException;
        return new(script?.Stage ?? ActionScriptStage.Runtime, script?.Line ?? 1, script?.Column ?? 1,
            script?.Code ?? api?.Code.Value ?? "HOST_FAILED", error.Message, error) { Detail = script?.Detail ?? api?.Detail, OperationId = "run" };
    }

    internal static ActionFlowResult Run(ScriptOperation script, ActionFlowHost host, Func<ActionFlowResult, ActionFlowResult> complete)
    {
        if (script.TimeoutSeconds < 0) throw ActionModules.Invalid(nameof(script.TimeoutSeconds));
        ActionScriptExecution execution;
        try { execution = new(script, host); }
        catch (Exception error) when (error is not ActionScriptStopped and not ActionScriptExit and not OperationCanceledException)
        { throw PreparationError(error); }
        string id = host.RunContext?.Action.Id ?? "script";
        var variables = new Dictionary<string, object>();
        bool deferredFinish = false;
        ActionFlowEvent Event(bool success, string? error = null, ActionScriptException? diagnostic = null, Exception? cause = null)
            => new(id, "script", success, error, ActionId: host.RunContext?.Action.Id) { ScriptError = diagnostic, CleanupFailed = execution.CleanupFailed, Cause = cause };
        using var trace = host.Trace?.Step(host.RunContext?.Action.Id ?? "", host.TraceInvocationId, Event(true));
        ActionFlowResult Result(bool completed, bool cancelled, object? output, ActionFlowEvent item, bool forceStopped = false)
        {
            if (cancelled && host.ForceStop?.Value == null) host.StopCurrentInstance?.Invoke();
            ActionScriptLog[] logs; lock (execution._logs) logs = execution._logs.ToArray();
            var result = new ActionFlowResult(completed, cancelled, variables, [item], Stopped: forceStopped, ReturnValue: output, ForceStopped: forceStopped) {
                Trace = host.Trace, ScriptLogs = logs,
                Control = forceStopped ? ActionFlowControl.Stop : cancelled ? ActionFlowControl.Cancelled : completed ? ActionFlowControl.Next : ActionFlowControl.Failed,
            };
            if (execution.CleanupFailed && host.ForceStop?.Value != null) result = result with { Control = ActionFlowControl.Failed };
            return result;
        }
        ActionScriptException Diagnostic(Exception error, bool completion = false)
        {
            var detail = error as ActionScriptException;
            if (error is ActionApiException api)
            {
                var (line, column) = api.SourcePosition ?? (execution._line, execution._column);
                detail = new(ActionScriptStage.Runtime, line, column, api.Code.Value, api.Message, api) { Detail = api.Detail, OperationId = api.OperationId };
            }
            detail ??= execution.Error(completion ? "HOST_FAILED" : "RUNTIME_ERROR", error.Message, error);
            return detail.Stage == ActionScriptStage.Output
                ? new(detail.Stage, execution._line, execution._column, detail.Code, detail.Message, detail) { Detail = detail.Detail, OperationId = detail.OperationId } : detail;
        }
        ActionFlowResult FailFinal(ActionFlowResult value, Exception error, bool completion)
        {
            var detail = Diagnostic(error, completion);
            var failure = Event(false, Strings.Lf("Script_Error", detail.Line, detail.Column, detail.Code, detail.Message), detail, error);
            return value with { Completed = false, Cancelled = false, ReturnValue = null, Events = value.Events.Append(failure).ToArray(), TerminalFailure = failure, Control = ActionFlowControl.Failed };
        }
        ActionFlowResult EncodeFinal(ActionFlowResult value)
        {
            if (!value.ForceStopped) return value;
            try { return value with { ReturnValue = ActionScriptOutput.Encode(value.ReturnValue) }; }
            catch (Exception error) when (error is not ActionScriptStopped and not ActionScriptExit and not OperationCanceledException)
            { return FailFinal(value, error, false); }
        }
        ActionFlowResult Execute()
        {
            bool running = false;
            try
            {
                execution.Checkpoint(1, 1);
                var compiled = ActionScriptCompiler.Get(script.Source, execution._debug != null);
                execution._debug?.Bind(compiled.DebugPoints, compiled.DebugExcluded);
                execution.Checkpoint(1, 1);
                var entry = host.RunContext?.ScriptEntry;
                if (entry?.SourceHash is { } expected) ActionScriptMenus.VerifySource(id, script.Source, host, expected);
                var values = entry == null ? Bind(compiled.Parameters, host) : [];
                if (values == null) return Result(false, true, null, Event(false));
                execution.Checkpoint(1, 1);
                running = true;
                var returned = entry == null ? compiled.Run(execution, values) : compiled.RunMenu(execution, entry.Method);
                execution.Checkpoint(execution._line, execution._column);
                object? output = ActionScriptOutput.Encode(returned);
                execution.Checkpoint(execution._line, execution._column);
                host.Trace?.Value(id, ActionTraceKind.Output, "return", output, ActionValueType.Any, Event(true), null);
                return Result(true, false, output, Event(true));
            }
            catch (ActionScriptExit)
            {
                if (host.ForceStop?.Value is not { } forced) return FailFinal(Result(false, false, null, Event(false)), new InvalidOperationException(Strings.Get("Input_Invalid")), true);
                return Result(!forced.IsError, false, forced.Value, Event(!forced.IsError, forced.Receipt.Error, forced.Receipt.ScriptError, forced.Receipt.Cause), forceStopped: true);
            }
            catch (ActionScriptStopped) { return Result(false, true, null, Event(false)); }
            catch (Exception ex)
            {
                if (!running && ex is not ActionScriptException { OperationId: "input" } and not OperationCanceledException) ex = PreparationError(ex);
                var detail = ex is ActionScriptException or ActionApiException ? Diagnostic(ex) : null;
                if (execution.IsStopping) return Result(false, true, null, Event(false, ex.Message, detail, ex));
                detail ??= Diagnostic(ex);
                return Result(false, false, null, Event(false, Strings.Lf("Script_Error", detail.Line, detail.Column, detail.Code, detail.Message), detail, ex));
            }
        }
        try
        {
            var result = Execute();
            // Completion owns admitted branches and must never be replayed after a host failure.
            try { result = complete(result); }
            catch (Exception error) { result = FailFinal(result, error, true); }
            result = EncodeFinal(result);
            trace?.Finish(ActionTraceSession.Outcome(result), result.Failure ?? result.Events.LastOrDefault() ?? Event(result.Completed));
            if (result.BackgroundCompletion is { } pending)
            {
                deferredFinish = true;
                async Task<ActionFlowResult> ReleaseAfterCompletion()
                {
                    try
                    {
                        ActionFlowResult final;
                        try { final = await pending.ConfigureAwait(false); }
                        catch (Exception error) { return FailFinal(result, error, true) with { BackgroundCompletion = null }; }
                        return EncodeFinal(final);
                    }
                    finally { execution.Finish(); }
                }
                result = result with { BackgroundCompletion = ReleaseAfterCompletion() };
            }
            return result;
        }
        finally { if (!deferredFinish) execution.Finish(); }
    }

    private static object?[]? Bind(IReadOnlyList<ActionScriptParameter> parameters, ActionFlowHost host)
    {
        bool interactive = (host.RunContext?.Depth ?? 0) == 0 && host.Invocation.Interactive
            && host.Invocation.Source is ActionEntrySource.Panel or ActionEntrySource.Preview;
        var missing = parameters.Where(p => p.Name != ActionModules.InputParameterName && (!p.HasDefault || p.Ask)).ToArray();
        IReadOnlyDictionary<string, object?>? supplied = null;
        if (interactive && (missing.Length > 0 || host.PromptScriptParameters && parameters.Any(p => p.Name != ActionModules.InputParameterName)))
        {
            var read = host.ReadScriptParameters ?? throw new ActionScriptException(ActionScriptStage.Parameters,
                parameters[0].Line, parameters[0].Column, "HOST_UNAVAILABLE", Strings.Get("Flow_OpUnavailable")) { OperationId = "input" };
            try { supplied = read(new(parameters, host.RunContext?.InputParameter), host.IsCancelled); }
            catch (ActionScriptException error)
            {
                throw new ActionScriptException(ActionScriptStage.Parameters, error.Line, error.Column, error.Code, error.Message, error) { Detail = error.Detail, OperationId = "input" };
            }
            catch (ActionApiException error)
            {
                throw new ActionScriptException(ActionScriptStage.Parameters, parameters[0].Line, parameters[0].Column, error.Code.Value, error.Message, error) { Detail = error.Detail, OperationId = "input" };
            }
            catch (Exception error) when (error is not ActionScriptStopped and not ActionScriptExit and not OperationCanceledException)
            {
                throw new ActionScriptException(ActionScriptStage.Parameters, parameters[0].Line, parameters[0].Column, "HOST_FAILED", error.Message, error) { OperationId = "input" };
            }
            if (supplied == null) return null;
            if (supplied.Keys.Any(k => !parameters.Any(p => p.Name == k && k != ActionModules.InputParameterName)))
                throw new ActionScriptException(ActionScriptStage.Parameters, 1, 1, "INVALID_ARGUMENT", Strings.Get("Script_InvalidParameter")) { OperationId = "input" };
        }
        return parameters.Select(p =>
        {
            if (!interactive && p.Name != ActionModules.InputParameterName && p.Required && !p.HasDefault)
                throw new ActionScriptException(ActionScriptStage.Parameters, p.Line, p.Column, "INPUT_MISSING", Strings.Lf("Script_Required", p.Title)) { OperationId = "input" };
            object? value = p.Name == ActionModules.InputParameterName ? host.RunContext?.InputParameter ?? ""
                : supplied != null && supplied.TryGetValue(p.Name, out var input) ? input : p.DefaultValue;
            ActionScriptInputs.Validate(p, value);
            return value;
        }).ToArray();
    }
}
