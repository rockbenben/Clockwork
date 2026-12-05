using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Clockwork.Core;

public abstract class BasicOperation : ActionContent
{
    public static IReadOnlyList<(string Kind, string Label)> Types { get; } =
        [("volume", "Flow_Audio"), ("keys", "Kind_keys"), ("window", "Flow_WindowOperations"), ("system", "Kind_system")];

    public abstract string Kind { get; }
    [JsonIgnore] public string LabelKey => Types.Single(type => type.Kind == Kind).Label;

    public static BasicOperation? Create(string kind) => kind switch {
        "volume" => new VolumeOperation(), "keys" => new KeysOperation(),
        "window" => new WindowOperation { KeyCombo = "Enter" }, "system" => new SystemOperation(), _ => null
    };

    // Reuse the module executor and its cancellation, foreground and permission checks.
    // This program is transient. Saved actions only contain the operation's own parameters.
    internal ActionProgram Build()
    {
        var program = new ActionProgram();
        Configure(program);
        for (int i = 0; i < program.Steps.Count; i++) program.Steps[i].Id = Kind + "-" + i;
        return program;
    }

    protected abstract void Configure(ActionProgram program);
    protected static ActionProgramStep Step(string module, params (string Key, string Value)[] inputs)
    {
        var step = ActionModules.Create(module);
        foreach (var (key, value) in inputs) step.Inputs[key] = new() { Value = value };
        return step;
    }
    protected static string Literal(string value) => "$= " + JsonSerializer.Serialize(value);
    protected static string Number(double value) => value.ToString(CultureInfo.InvariantCulture);
}

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed class VolumeOperation : BasicOperation
{
    [JsonIgnore] public override string Kind => "volume";
    public string Operation { get; set; } = "set";
    public double Level { get; set; } = 0.5;
    protected override void Configure(ActionProgram program)
    {
        if (Operation == "set")
        {
            ActionAudio.Volume(Level);
            program.Steps.Add(Step(ActionAudio.Key, ("operation", "SetDeviceMute"), ("mute", "false")));
            program.Steps.Add(Step(ActionAudio.Key, ("operation", "SetDeviceVolume"), ("volume", Number(Level))));
            return;
        }
        string mute = Operation switch {
            "mute" or "micMute" => "true", "unmute" or "micUnmute" => "false", "toggle" => "toggle",
            _ => throw ActionModules.Invalid("operation")
        };
        var set = Step(ActionAudio.Key, ("operation", "SetDeviceMute"), ("mute", mute));
        if (Operation is "micMute" or "micUnmute")
        {
            program.Variables.Add(new() { Name = "device", Type = ActionValueType.Text });
            var get = Step(ActionAudio.Key, ("operation", "GetInputDefaultDevice"));
            get.Outputs["deviceId"] = "device";
            program.Steps.Add(get);
            set.Inputs["id"] = new() { Variable = "device" };
        }
        program.Steps.Add(set);
    }
}

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed class KeysOperation : BasicOperation
{
    [JsonIgnore] public override string Kind => "keys";
    public string Combo { get; set; } = "";
    protected override void Configure(ActionProgram program)
        => program.Steps.Add(Step(ActionKeyInput.Key, ("keys", ParseCombo(Combo).Serialize())));

    internal static ActionKeyboardChord ParseCombo(string combo)
    {
        if (combo == null || KeyCombo.HasUnknownModifier(combo)) throw ActionModules.Invalid("keys");
        var chord = Native.KeyInput.ToHotkeyParams(combo) ?? throw ActionModules.Invalid("keys");
        List<ushort> modifiers = [];
        if ((chord.Modifiers & 8) != 0) modifiers.Add(0x5b);
        if ((chord.Modifiers & 2) != 0) modifiers.Add(0x11);
        if ((chord.Modifiers & 4) != 0) modifiers.Add(0x10);
        if ((chord.Modifiers & 1) != 0) modifiers.Add(0x12);
        var keys = new ActionKeyboardChord(modifiers.ToArray(), [checked((ushort)chord.Vk)]);
        ActionKeyInput.Validate(keys);
        return keys;
    }
}

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed class WindowOperation : BasicOperation
{
    [JsonIgnore] public override string Kind => "window";
    public string Operation { get; set; } = "activate";
    public string Process { get; set; } = "*";
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? TitleContains { get; set; }
    public int WaitSeconds { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public int ReadyDelaySeconds { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public long? ReadyDelayMs { get; set; }
    internal long EffectiveReadyDelayMs => ReadyDelayMs ?? 1000L * ReadyDelaySeconds;
    public string SendKeys { get; set; } = "{ENTER}";
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? KeyCombo { get; set; }

    internal static WindowOperation SendKeysPreset() => new() { Operation = "sendkey", KeyCombo = "Enter" };

    protected override void Configure(ActionProgram program)
    {
        long readyDelayMs = EffectiveReadyDelayMs;
        bool hasTitle = Operation == "sendkey" && !string.IsNullOrWhiteSpace(TitleContains);
        if ((!hasTitle && string.IsNullOrWhiteSpace(Process)) || WaitSeconds < 0 || readyDelayMs < 0)
            throw ActionModules.Invalid("process / timeout");
        if (Operation == "sendkey")
        {
            if (KeyCombo != null) KeysOperation.ParseCombo(KeyCombo);
            else ActionSendKeys.Validate(SendKeys);
            program.Steps.Add(Step(ActionWindowKeys.Key, ("process", Literal(Process?.Trim() ?? "")), ("titleContains", Literal(TitleContains?.Trim() ?? "")),
                ("timeoutSeconds", Number(WaitSeconds > 0 ? WaitSeconds : 8)),
                (ActionWindowKeys.DelayMs, readyDelayMs.ToString(CultureInfo.InvariantCulture)), ("combo", Literal(KeyCombo ?? "")),
                ("keys", Literal(SendKeys))));
            return;
        }
        program.Variables.Add(new() { Name = "window", Type = ActionValueType.Integer });
        program.Variables.Add(new() { Name = "found", Type = ActionValueType.Boolean });
        ActionProgramStep find;
        if (Process == "*")
            find = Step(ActionWindowInformation.Key);
        else if (WaitSeconds == 0)
            find = Step(ActionWindowInformation.Key, ("which", "findWindow"), ("procIdOrName", Literal(Process)), ("requireTitle", "false"));
        else
            find = Step(ActionWindowWait.Key, ("processName", Literal(Process)), ("timeoutSeconds", Number(WaitSeconds)));
        find.Outputs[find.Module == ActionWindowWait.Key ? "hWnd" : "handle"] = "window";
        find.Outputs["isSuccess"] = "found";
        // A missing window is already the desired outcome for Close.
        find.Inputs["stopIfFail"] = new() { Value = Operation == "close" ? "false" : "true" };
        program.Steps.Add(find);

        var guard = Step("sys:if", ("condition", "$= {found} && {window} != 0"));
        string mode = Operation switch {
            "activate" => "SET_FOREGROUND", "close" => "close", "kill" => "kill", "topmost" => "toggleTopMost",
            "minimize" or "maximize" => "show", _ => throw ActionModules.Invalid("operation")
        };
        var apply = Step(ActionWindowOperations.Key, ("type", mode));
        apply.Inputs["hWnd"] = new() { Variable = "window" };
        if (Operation is "minimize" or "maximize") apply.Inputs["showCmd"] = new() { Value = Operation == "minimize" ? "6" : "3" };
        if (readyDelayMs > 0) guard.Then.Add(Step("sys:delay", ("delayMs", readyDelayMs.ToString(CultureInfo.InvariantCulture))));
        guard.Then.Add(apply);
        program.Steps.Add(guard);
    }
}

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed class SystemOperation : BasicOperation
{
    [JsonIgnore] public override string Kind => "system";
    public string Operation { get; set; } = "lockScreen";
    public bool AllowUnattended { get; set; }
    protected override void Configure(ActionProgram program)
        => program.Steps.Add(Step(ActionSystem.Key, ("operation", ActionSystem.Operation(Operation)), ("allowUnattended", AllowUnattended ? "true" : "false")));
}
