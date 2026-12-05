using System.IO;
using System.Text.Json.Serialization;
using Clockwork.I18n;

namespace Clockwork.Core;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed class BuiltinActionCall : ActionTemplateCall
{
    // Older built-in launch calls used workflow expressions in their text fields.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool LiteralLaunchFields { get; set; }
}

internal static class BuiltinActions
{
    internal static readonly string[] Keys = ["launchOrSwitch", "launch", "keys", "system", "mute", "search", "windowKeys", "qqGroup"];

    internal static ActionDefinition Definition(string key, bool literalLaunchFields = false)
    {
        ActionDefinition definition = key switch
        {
            "launchOrSwitch" or "windowKeys" or "qqGroup" => ActionTemplates.BuiltIn(key),
            "search" => new() { Name = Strings.Get("Tpl_Search"), Icon = "E721", Content = ActionTemplates.Search(includeLegacyModes: true) },
            "launch" => Launch(literalLaunchFields),
            "system" => SystemCommand(),
            "mute" => Mute(),
            "keys" => KeysAndDelay(),
            _ => throw new InvalidDataException(Strings.Get("Input_Invalid"))
        };
        definition.BuiltinKey = key;
        return definition;
    }

    private static ActionVariable Setting(string name, string label, string value = "", ActionValueType type = ActionValueType.Text)
        => new() { Name = name, SettingLabel = Strings.Get(label), DefaultValue = value, Type = type };

    private static ActionDefinition Program(string label, List<ActionVariable> settings, params ActionProgramStep[] steps)
        => new() { Name = Strings.Get(label), Content = new ActionProgram { Variables = settings, Steps = steps.ToList() } };

    private static ActionProgramStep Step(string module, params (string Input, string Variable)[] bindings)
    {
        var step = ActionModules.Create(module);
        foreach (var (input, variable) in bindings) step.Inputs[input] = new() { Variable = variable };
        return step;
    }

    private static ActionDefinition Launch(bool literalFields)
    {
        ActionVariable Text(string name, string label, string value = "")
        {
            var variable = Setting(name, label, value);
            variable.LiteralText = literalFields;
            return variable;
        }
        var style = Setting("style", "Ed_WindowStyle", "0");
        style.SettingChoices = ActionRun.Choices("windowStyle").ToDictionary(p => p.Key, p => Strings.Get(p.Label));
        return Program("Kind_app", [
            Text("target", "Ed_Target", "explorer.exe"), Text("arguments", "Ed_Args"), Text("directory", "Ed_WorkDir"),
            style, Setting("elevated", "Ed_Elevated", "false", ActionValueType.Boolean),
            Setting("activate", "Ed_ActivateIfRunning", "false", ActionValueType.Boolean), Text("alternative", "Ed_AltTargets")],
            Step(ActionLaunch.ProgramKey, ("path", "target"), ("arg", "arguments"), ("setWorkingDir", "directory"),
                ("windowStyle", "style"), ("runas", "elevated"), ("activateWindowIfRunning", "activate"), ("alternativePath", "alternative")));
    }

    private static ActionDefinition SystemCommand()
    {
        var operation = Setting("operation", "Flow_Type", "lockScreen");
        operation.SettingChoices = ActionSystem.Choices("operation").ToDictionary(p => p.Key, p => Strings.Get(p.Label));
        return Program("Kind_system", [operation, Setting("unattended", "Ed_AllowUnattended", "false", ActionValueType.Boolean)],
            Step(ActionSystem.Key, ("operation", "operation"), ("allowUnattended", "unattended")));
    }

    private static ActionDefinition KeysAndDelay()
    {
        var action = Program("Flow_KeyInput", [Setting("chord", "Flow_KeyInputKeys", "Ctrl+C"),
            Setting("delay", "Flow_StartupAfterDelay", "0", ActionValueType.Integer)],
            Step(ActionKeyInput.Key), Step("sys:delay", ("delayMs", "delay")));
        ApplyChord((ActionProgram)action.Content);
        return action;
    }

    // Bind a configured chord before validation so the key-input module still consumes a checked literal.
    internal static void ApplyChord(ActionProgram program) => program.Steps[0].Inputs["keys"] =
        new() { Value = KeysOperation.ParseCombo(program.Variables.Single(v => v.Name == "chord").DefaultValue).Serialize() };

    private static ActionDefinition Mute()
    {
        var input = Setting("inputDevice", "Flow_Type", "false");
        input.SettingChoices = new() { ["false"] = Strings.Get("Flow_Audio_GetOutputDefaultDevice"), ["true"] = Strings.Get("Flow_Audio_GetInputDefaultDevice") };
        var select = Step("sys:if");
        select.Inputs["condition"].Value = "$= {inputDevice} == \"true\"";
        var get = Step(ActionAudio.Key);
        get.Inputs["operation"].Value = "GetInputDefaultDevice";
        get.Outputs["deviceId"] = "device";
        select.Then.Add(get);
        var mute = Step(ActionAudio.Key, ("id", "device"));
        mute.Inputs["operation"].Value = "SetDeviceMute";
        mute.Inputs["mute"].Value = "true";
        return Program("Flow_Audio_SetDeviceMute", [input, new() { Name = "device" }], select, mute);
    }

}
