using Clockwork.I18n;

namespace Clockwork.Core;

public sealed record ActionTextSelectRequest(string Operation, string CurrentValue)
{
    public object? Owner { get; init; }
    public Func<IReadOnlyList<ActionSelectItem>>? SelectableActions { get; init; }
}

public static class ActionTextSelect
{
    public const string Key = "sys:textSelectTools";
    public static readonly string[] Operations = ["SelectSingleFile", "SelectMultiFile", "SelectSingleFolder", "SelectSavePath",
        "SelectProcessPath", "SelectProcessName", "SelectProfileExe", "SelectWindowHandle", "SelectKeyName", "SelectSendKeysData",
        "SelectKeyCode", "SelectLocationArea", "SelectLocationPoint", "SelectRelativePoint", "CaptureToFile", "SelectIcon",
        "SelectActionId", "SelectActionName", "SelectControlXPath", "OperationItemEditor", "SelectBluetoothDevice",
        "SelectBluetoothLEDevice", "SelectNetworkProfile", "SelectWebElementSelector", "SelectFontFamily", "SelectMonitor", "SelectVirtualDesktop"];
    public static readonly ActionModule Module = new(Key, "Flow_TextSelectTools", [
        new("operation", ActionValueType.Text, "Flow_ToolSelector"),
        new("currValue", ActionValueType.Text, "Flow_ToolCurrentValue"),
        new("stopIfFail", ActionValueType.Boolean, "Flow_StopIfFail", "true")
    ], [new("isSuccess", ActionValueType.Boolean, "Flow_Success"), new("output", ActionValueType.Text, "Flow_TextResult")]);

    public static bool Supported(string operation) => operation is "SelectSingleFile" or "SelectMultiFile" or "SelectSingleFolder"
        or "SelectSavePath" or "SelectActionId" or "SelectActionName";
    public static string Operation(string value)
    {
        if (!Operations.Contains(value)) throw ActionModules.Invalid("operation");
        if (!Supported(value)) throw new NotSupportedException(Strings.Lf("Flow_ToolUnavailable", value));
        return value;
    }
    public static bool UsesCurrentValue(string operation) => operation is "SelectSingleFile" or "SelectMultiFile" or "SelectSingleFolder"
        or "SelectSavePath" or "SelectProfileExe" or "OperationItemEditor" or "SelectFontFamily" or "SelectMonitor" or "SelectVirtualDesktop";
    public static bool UsesInput(ActionProgramStep step, string key)
    {
        if (step.Module != Key || key != "currValue") return true;
        var binding = step.Inputs.GetValueOrDefault("operation");
        return binding == null || binding.Variable.Length > 0 || !Operations.Contains(binding.Value) || UsesCurrentValue(binding.Value);
    }
    public static (string Key, string Label)[] Choices(string key) => key == "operation"
        ? ActionTextTools.Supported.Where(t => Supported(t.Key)).Select(t => (t.Key, t.Label)).ToArray() : [];

    public static ActionModuleResult Execute(ActionTextSelectRequest request,
        Func<ActionTextSelectRequest, Func<bool>, string?>? pick, Func<bool> cancelled)
    {
        void Check() { if (cancelled()) throw new OperationCanceledException(); }
        Check();
        try
        {
            string? output = (pick ?? throw new InvalidOperationException(Strings.Get("Flow_OpUnavailable")))(request, cancelled);
            Check();
            if (output != null) ActionUserInput.Text(output, "output");
            return new(output != null, new() { ["isSuccess"] = output != null, ["output"] = output ?? "" });
        }
        catch (OperationCanceledException) when (cancelled()) { throw; }
        catch (Exception error)
        {
            Check();
            return new(false, new() { ["isSuccess"] = false, ["output"] = "" }, error.Message);
        }
    }
}
