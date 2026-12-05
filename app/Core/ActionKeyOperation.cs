using Clockwork.I18n;

namespace Clockwork.Core;

public sealed record ActionKeyState(bool IsDown, bool IsToggled);
public sealed record ActionKeyOperationRequest(string Type, ushort Key, bool ActualState, long KeepMs);
public interface IActionKeyOperations
{
    ActionKeyState State(ushort key, bool actual);
    void SetKey(ushort key, bool down);
    void SetVirtual(bool down, long keepMs);
}

public static class ActionKeyOperation
{
    public const string Key = "sys:keyoperation";
    public static readonly string[] Modes = ["get_key_state", "key_down", "key_up", "key_keydown_v1", "key_keyup_v1"];
    public static readonly ActionModule Module = new(Key, "Flow_KeyControl", [
        new("type", ActionValueType.Text, "Flow_Type", "get_key_state"), new("key", ActionValueType.Text, "Flow_KeyInputKeys"),
        new("getRealMouseState", ActionValueType.Boolean, "Flow_KeyActualState", "false"), new("keepMs", ActionValueType.Integer, "Flow_KeyKeepMs", "1000")
    ], [new("isDown", ActionValueType.Boolean, "Flow_KeyIsDown"), new("isToggled", ActionValueType.Boolean, "Flow_KeyIsToggled")]);
    public static string Mode(string value) => Modes.Contains(value) ? value : throw ActionModules.Invalid("type");
    private static string? FixedMode(ActionProgramStep step)
    {
        var binding = step.Inputs.GetValueOrDefault("type"); string value = binding?.Value ?? "get_key_state";
        return (binding == null || binding.Variable.Length == 0) && Modes.Contains(value) ? value : null;
    }
    public static bool Uses(string mode, string key) => key switch {
        "key" => mode is "get_key_state" or "key_down" or "key_up", "getRealMouseState" => mode == "get_key_state", "keepMs" => mode == "key_keydown_v1", _ => true,
    };
    public static bool UsesInput(ActionProgramStep step, string key) => step.Module != Key || FixedMode(step) is not { } mode || Uses(mode, key);
    public static bool UsesOutput(ActionProgramStep step, string key) => step.Module != Key || FixedMode(step) is not { } mode || mode == "get_key_state";
    public static (string Key, string Label)[] Choices(string key) => key == "type" ? Modes.Select(mode => (mode, "Flow_KeyControl_" + mode)).ToArray() : [];
    public static ushort SingleKey(string value, bool query)
    {
        if (value.Contains(',')) throw ActionModules.Invalid("key");
        if (int.TryParse(value.Trim(), System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out int code) && code is < 1 or > 254) throw ActionModules.Invalid("key");
        var keys = ActionKeyboardWait.ParseKeys(value);
        if (keys.Count != 1 || keys.Single() is < 1 or > 254 || !query && !ActionKeyInput.KeyboardKey(keys.Single())) throw ActionModules.Invalid("key");
        return (ushort)keys.Single();
    }
    public static ActionModuleResult Execute(ActionKeyOperationRequest request, Func<IActionKeyOperations>? create, Func<bool> cancelled)
    {
        void Check() { if (cancelled()) throw new OperationCanceledException(); }
        Check();
        try {
            Mode(request.Type);
            if (Uses(request.Type, "key") && (request.Key is < 1 or > 254 || request.Type != "get_key_state" && !ActionKeyInput.KeyboardKey(request.Key))) throw ActionModules.Invalid("key");
            if (request.Type == "key_keydown_v1" && request.KeepMs < 0) throw ActionModules.Invalid("keepMs");
            if (create == null) throw new InvalidOperationException(Strings.Get("Flow_OpUnavailable"));
            var api = create(); Check(); var outputs = new Dictionary<string, object>();
            if (request.Type == "get_key_state") { var state = api.State(request.Key, request.ActualState); Check(); outputs["isDown"] = state.IsDown; outputs["isToggled"] = state.IsToggled; }
            else if (request.Type is "key_down" or "key_up") api.SetKey(request.Key, request.Type == "key_down");
            else api.SetVirtual(request.Type == "key_keydown_v1", request.KeepMs);
            Check(); return new(true, outputs);
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex) { return new(false, new(), Strings.Get("Flow_KeyControl") + ": " + ex.Message); }
    }
}
