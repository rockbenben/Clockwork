using System.Text.Json;
using Clockwork.I18n;

namespace Clockwork.Core;

public sealed class ActionScriptState
{
    private readonly ActionScriptExecution _execution;
    internal ActionScriptState(ActionScriptExecution execution) => _execution = execution;
    private T Call<T>(string member, Func<ActionRunContext, T> body)
    {
        string operation = "State." + member;
        try
        {
            _execution.BeforeApi(true);
            var context = _execution.Host.RunContext ?? throw _execution.ApiError(operation, "HOST_UNAVAILABLE", Strings.Get("Flow_OpUnavailable"));
            if (!context.Runtime.StateValues.Available) throw _execution.ApiError(operation, "HOST_UNAVAILABLE", Strings.Get("Flow_OpUnavailable"), inner: context.Runtime.StateValues.LastFailure);
            return body(context);
        }
        catch (ActionApiException) { throw; }
        catch (ActionScriptException error) { throw _execution.ApiError(operation, error.Code, error.Code == "LIMIT_EXCEEDED" ? Strings.Get("Script_LimitExceeded") : Strings.Get("Input_Invalid"), inner: error); }
        catch (ActionStateRetiredException error) { throw _execution.ApiError(operation, "CAPABILITY_DENIED", Strings.Get("Flow_OpUnavailable"), inner: error); }
        catch (ArgumentOutOfRangeException error) { throw _execution.ApiError(operation, "LIMIT_EXCEEDED", Strings.Get("Script_LimitExceeded"), inner: error); }
        catch (ArgumentException error) { throw _execution.ApiError(operation, "INVALID_ARGUMENT", Strings.Get("Input_Invalid"), inner: error); }
        catch (Exception error) when (error is JsonException or NotSupportedException or FormatException or InvalidOperationException)
        { throw _execution.ApiError(operation, error is JsonException or NotSupportedException or FormatException ? "CODEC_UNSUPPORTED" : "HOST_FAILED", Strings.Get("Input_Invalid"), inner: error); }
    }
    private T? GetCore<T>(string member, string key, T? fallback, bool global) => Call(member, context => {
        ActionStateValues.Key(key);
        if (!ActionStateData.Supports(typeof(T))) throw new NotSupportedException();
        string? value = ActionStateAccess.Read(context, key, global);
        if (value == null) return fallback;
        try { return ActionStateData.Decode<T>(value); }
        catch (ActionScriptException error) when (error.Code != "LIMIT_EXCEEDED") { throw _execution.ApiError("State." + member, "CODEC_VALUE_INVALID", Strings.Get("Input_Invalid"), inner: error); }
        catch (Exception error) when (error is JsonException or NotSupportedException or FormatException)
        { throw _execution.ApiError("State." + member, "CODEC_VALUE_INVALID", Strings.Get("Input_Invalid"), inner: error); }
    });
    private void SetCore(string member, string key, object? value, bool global) => Call(member, context => { ActionStateValues.Key(key); return ActionStateAccess.Write(context, key, ActionStateData.Encode(value), global); });
    private void TextCore(string member, string key, string value, bool global) => Call(member, context => {
        ActionStateValues.Key(key); ActionStateData.Text(value); if (value == "*NULL*") throw new ArgumentException(nameof(value));
        return ActionStateAccess.Write(context, key, value, global);
    });
    public T? Get<T>(string key, T? defaultValue = default) => GetCore(nameof(Get), key, defaultValue, false);
    public void Set(string key, object? value) => SetCore(nameof(Set), key, value, false);
    public string? GetText(string key) => Call(nameof(GetText), context => ActionStateAccess.Read(context, key, false));
    public void SetText(string key, string value) => TextCore(nameof(SetText), key, value, false);
    public void Remove(string key) => Call(nameof(Remove), context => ActionStateAccess.Write(context, key, null, false));
    public T? GetGlobal<T>(string key, T? defaultValue = default) => GetCore(nameof(GetGlobal), key, defaultValue, true);
    public void SetGlobal(string key, object? value) => SetCore(nameof(SetGlobal), key, value, true);
    public string? GetGlobalText(string key) => Call(nameof(GetGlobalText), context => ActionStateAccess.Read(context, key, true));
    public void SetGlobalText(string key, string value) => TextCore(nameof(SetGlobalText), key, value, true);
    public void RemoveGlobal(string key) => Call(nameof(RemoveGlobal), context => ActionStateAccess.Write(context, key, null, true));
}
