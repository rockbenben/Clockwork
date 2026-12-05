using System.Collections.ObjectModel;
using System.IO;
using Clockwork.I18n;

namespace Clockwork.Core;

public sealed record ActionInfo(string Id, string Title, string Icon, string Description, string? SharedId, int? SharedRevision);

public sealed class ActionScriptActions
{
    private readonly ActionScriptExecution _execution;
    internal ActionScriptActions(ActionScriptExecution execution) => _execution = execution;
    private ActionRunContext Context(string operation, bool cleanupAllowed = false)
    {
        try { _execution.BeforeApi(cleanupAllowed); }
        catch (ActionScriptException error) { throw _execution.ApiError(operation, error.Code, error.Message, inner: error); }
        return _execution.Host.RunContext ?? throw _execution.ApiError(operation, "HOST_UNAVAILABLE", Strings.Get("Flow_OpUnavailable"));
    }
    private ActionDefinition? Find(ActionRunContext context, string action, string operation)
    {
        if (action == null) throw _execution.ApiError(operation, "INVALID_ARGUMENT", Strings.Get("Input_Invalid"));
        try { return ActionRuntime.Find(context.Document, action); }
        catch (InvalidOperationException error) { throw _execution.ApiError(operation, "INVALID_ARGUMENT", error.Message, inner: error); }
    }
    public ActionInfo? Info(string action)
    {
        var context = Context("Actions.Info"); var definition = Find(context, action, "Actions.Info");
        return definition == null ? null : new(definition.Id, definition.Name, definition.Icon, definition.Description, null, null);
    }
    public int GetRunningCount(string? action = null)
    {
        var context = Context("Actions.GetRunningCount"); var definition = action == null ? context.Action : Find(context, action, "Actions.GetRunningCount");
        return definition == null ? 0 : context.Runtime.RunningCount(definition.Id);
    }
    public int Stop(string action)
    {
        var context = Context("Actions.Stop"); var definition = Find(context, action, "Actions.Stop");
        return definition == null ? 0 : context.Runtime.RequestStop(definition.Id, context.InstanceId);
    }

    public void StopOthers()
    {
        const string operation = "Actions.StopOthers";
        var context = Context(operation);
        if (context.Host.SavedActionIds?.Contains(context.Action.Id) != true)
            throw _execution.ApiError(operation, "INVALID_ARGUMENT", Strings.Get("Input_Invalid"));
        context.Runtime.RequestStop(context.Action.Id, context.InstanceId);
    }

    public void SetBadge(string? text, string? color = null, string? textColor = null)
    {
        const string operation = "Actions.SetBadge";
        var context = Context(operation, cleanupAllowed: text == null);
        if (context.Host.SavedActionIds?.Contains(context.Action.Id) != true)
            throw _execution.ApiError(operation, "INVALID_ARGUMENT", Strings.Get("Input_Invalid"));
        ActionBadge? badge;
        try { badge = ActionBadge.Parse(text, color, textColor); }
        catch (ArgumentOutOfRangeException error) { throw _execution.ApiError(operation, "LIMIT_EXCEEDED", Strings.Get("Input_Invalid"), inner: error); }
        catch (ArgumentException error) { throw _execution.ApiError(operation, "INVALID_ARGUMENT", Strings.Get("Input_Invalid"), inner: error); }
        var set = context.Host.SetActionBadge ?? throw _execution.ApiError(operation, "HOST_UNAVAILABLE", Strings.Get("Flow_OpUnavailable"));
        try { set(context.Action.Id, badge); }
        catch (Exception error) { throw _execution.ApiError(operation, "HOST_FAILED", error.Message, inner: error); }
        _execution.BeforeApi(text == null);
    }

    public void SetOverlay(string? icon, string? tooltip = null)
    {
        const string operation = "Actions.SetOverlay";
        var context = Context(operation, cleanupAllowed: icon == null);
        if (context.Host.SavedActionIds?.Contains(context.Action.Id) != true)
            throw _execution.ApiError(operation, "INVALID_ARGUMENT", Strings.Get("Input_Invalid"));
        ActionOverlay? overlay;
        try { overlay = ActionOverlay.Parse(icon, tooltip); }
        catch (ArgumentOutOfRangeException error) { throw _execution.ApiError(operation, "LIMIT_EXCEEDED", Strings.Get("Input_Invalid"), inner: error); }
        catch (ArgumentException error) { throw _execution.ApiError(operation, "INVALID_ARGUMENT", Strings.Get("Input_Invalid"), inner: error); }
        var set = context.Host.SetActionOverlay ?? throw _execution.ApiError(operation, "HOST_UNAVAILABLE", Strings.Get("Flow_OpUnavailable"));
        try { set(context.Action.Id, overlay); }
        catch (Exception error) { throw _execution.ApiError(operation, "HOST_FAILED", error.Message, inner: error); }
        _execution.BeforeApi(icon == null);
    }

    public void SetContextMenu(string? menu)
    {
        const string operation = "Actions.SetContextMenu";
        var context = Context(operation);
        if (context.Host.SavedActionIds?.Contains(context.Action.Id) != true)
            throw _execution.ApiError(operation, "INVALID_ARGUMENT", Strings.Get("Input_Invalid"));
        ActionScriptMenu? parsed;
        try { parsed = ActionScriptMenu.Parse(menu); }
        catch (ArgumentOutOfRangeException error) { throw _execution.ApiError(operation, "LIMIT_EXCEEDED", Strings.Get("Input_Invalid"), inner: error); }
        catch (ArgumentException error) { throw _execution.ApiError(operation, "INVALID_ARGUMENT", error.Message, inner: error); }
        var set = context.Host.SetActionContextMenu ?? throw _execution.ApiError(operation, "HOST_UNAVAILABLE", Strings.Get("Flow_OpUnavailable"));
        try { set(context.Action.Id, parsed); }
        catch (Exception error) { throw _execution.ApiError(operation, "HOST_FAILED", error.Message, inner: error); }
        _execution.BeforeApi(false);
    }

    public void ShowContextMenu(string? action = null, bool customOnly = true)
    {
        const string operation = "Actions.ShowContextMenu";
        var context = Context(operation);
        var target = action == null ? context.Action : Find(context, action, operation)
            ?? throw _execution.ApiError(operation, "INVALID_ARGUMENT", Strings.Lf("Flow_ActionMissing", action));
        ActionScriptMenu? additional; string? source;
        try
        {
            additional = context.Host.ReadActionContextMenu?.Invoke(target.Id);
            source = context.Host.ReadSavedScriptSource?.Invoke(target.Id);
        }
        catch (Exception error) when (error is not ActionScriptStopped)
        { _execution.BeforeApi(false); throw _execution.ApiError(operation, "HOST_FAILED", error.Message, inner: error); }
        IReadOnlyList<ActionMenuItem> items;
        try { items = ActionMenu.Compose(target, additional, source); }
        catch (Exception error) when (error is InvalidDataException or ActionScriptException)
        { throw _execution.ApiError(operation, "INVALID_ARGUMENT", error.Message, inner: error); }
        if (customOnly && !ActionMenu.HasCommands(items))
            throw _execution.ApiError(operation, "INVALID_ARGUMENT", Strings.Get("ActionMenu_Empty"));
        var show = context.Host.ShowActionMenu ?? throw _execution.ApiError(operation, "HOST_UNAVAILABLE", Strings.Get("Flow_OpUnavailable"));
        _execution.BeforeApi(false);
        _execution.AdmitDialog(operation);
        bool shown;
        // A nonmodal menu outlives normal script return; execution.ApiCancelled would close it on Finish.
        try { shown = show(new(target, context.Document, items, customOnly), context.IsCancelled); }
        catch (Exception error) when (error is not ActionScriptStopped)
        { _execution.BeforeApi(false); throw _execution.ApiError(operation, "HOST_FAILED", error.Message, inner: error); }
        _execution.BeforeApi(false);
        if (!shown) throw _execution.ApiError(operation, "HOST_FAILED", Strings.Get("Flow_OpUnavailable"));
    }

    public object? Call(string action, string? input = null)
    {
        const string operation = "Actions.Call";
        var context = Context(operation); var target = Find(context, action, operation)
            ?? throw _execution.ApiError(operation, "INVALID_ARGUMENT", Strings.Lf("Flow_ActionMissing", action));
        if (context.Depth >= 15) throw _execution.ApiError(operation, "CALL_DEPTH_LIMIT_EXCEEDED", Strings.Get("Flow_ActionCallDepth"));
        ActionFlowResult result;
        try { result = context.Runtime.Call(context, target, input); }
        catch (Exception error)
        {
            throw _execution.ApiError(operation, "CALL_FAILED", Strings.Lf("Mark_Exception", error.Message),
                (error as ActionScriptException)?.Code, error);
        }
        if (result.Cancelled) _execution.CancelCall();
        if (!result.Completed)
        {
            var failure = result.Failure;
            var cause = failure?.Cause ?? (Exception?)failure?.ScriptError ?? (Exception?)failure?.ExpressionError
                ?? new InvalidOperationException(failure?.Error ?? Strings.Get("Input_Invalid"));
            throw _execution.ApiError(operation, "CALL_FAILED", Strings.Lf("Mark_Exception", failure?.Error ?? cause.Message), failure?.ScriptError?.Code, cause);
        }
        _execution.BeforeApi(false);
        return result.ReturnValue;
    }

    public IReadOnlyDictionary<string, object?> CallSubprogram(string name, IDictionary<string, object?>? inputs = null)
    {
        const string operation = "Actions.CallSubprogram";
        var context = Context(operation);
        if (name == null) throw _execution.ApiError(operation, "INVALID_ARGUMENT", Strings.Get("Input_Invalid"));
        var target = context.Document.PublicSubprograms.FirstOrDefault(sub => sub.Id == name);
        if (target == null)
        {
            var matches = context.Document.PublicSubprograms.Where(sub => sub.Name == name).Take(2).ToArray();
            if (matches.Length > 1) throw _execution.ApiError(operation, "INVALID_ARGUMENT", Strings.Get("Input_Invalid"));
            target = matches.FirstOrDefault() ?? throw _execution.ApiError(operation, "SUBPROGRAM_NOT_FOUND", Strings.Get("Flow_InfoNotFound"));
        }
        if (context.Depth >= 15) throw _execution.ApiError(operation, "CALL_DEPTH_LIMIT_EXCEEDED", Strings.Get("Flow_CallDepth"));
        var arguments = new Dictionary<string, object>(StringComparer.Ordinal);
        try
        {
            foreach (var (key, value) in inputs ?? new Dictionary<string, object?>())
            {
                var variable = target.Variables.SingleOrDefault(v => v.Name == key && v.IsInput) ?? throw ActionModules.Invalid(key);
                object? input = variable.Type == ActionValueType.Image && value is Img image ? _execution.Images.Source(image) : value;
                arguments.Add(key, variable.Type == ActionValueType.Specified ? ActionSpecifiedType.Assign(variable, input) : ActionParameters.ConvertValue(input, variable.Type));
            }
        }
        catch (Exception error) when (error is not ActionScriptStopped)
        { throw _execution.ApiError(operation, "INVALID_ARGUMENT", error.Message, inner: error); }
        ActionFlowResult result;
        try { result = ActionFlowRunner.CallPublicSubprogram(target, arguments, _execution.Host, context.Budget); }
        catch (Exception error)
        { throw _execution.ApiError(operation, "CALL_FAILED", Strings.Lf("Mark_Exception", error.Message), (error as ActionScriptException)?.Code, error); }
        if (result.ForceStopped || _execution.Host.ForceStop?.Value != null) _execution.ExitCall();
        if (result.Cancelled) _execution.CancelCall();
        if (!result.Completed)
        {
            var failure = result.Failure;
            var cause = failure?.Cause ?? (Exception?)failure?.ScriptError ?? (Exception?)failure?.ExpressionError
                ?? new InvalidOperationException(failure?.Error ?? Strings.Get("Input_Invalid"));
            throw _execution.ApiError(operation, "CALL_FAILED", Strings.Lf("Mark_Exception", failure?.Error ?? cause.Message), failure?.ScriptError?.Code, cause);
        }
        _execution.BeforeApi(false);
        var outputs = new Dictionary<string, object?>(StringComparer.Ordinal);
        try
        {
            foreach (var variable in target.Variables.Where(v => v.IsOutput))
            {
                var value = result.Variables[variable.Name];
                outputs.Add(variable.Name, variable.Type == ActionValueType.Image && value is System.Windows.Media.Imaging.BitmapSource bitmap
                    ? _execution.Images.Capture(bitmap) : value);
            }
        }
        catch (ActionScriptException error) { throw _execution.ApiError(operation, error.Code, error.Message, inner: error); }
        return new ReadOnlyDictionary<string, object?>(outputs);
    }
}
