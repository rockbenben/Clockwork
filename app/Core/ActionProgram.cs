using System.Globalization;
using System.IO;
using System.Text.Json.Serialization;
using System.Text.Json;
using System.Text.RegularExpressions;
using Clockwork.I18n;

namespace Clockwork.Core;

[JsonPolymorphic(TypeDiscriminatorPropertyName = "type")]
[JsonDerivedType(typeof(VolumeOperation), "volume")]
[JsonDerivedType(typeof(KeysOperation), "keys")]
[JsonDerivedType(typeof(WindowOperation), "window")]
[JsonDerivedType(typeof(SystemOperation), "system")]
[JsonDerivedType(typeof(UrlOperation), "openUrl")]
[JsonDerivedType(typeof(StartProgramOperation), "startProgram")]
[JsonDerivedType(typeof(OpenFileOperation), "openFile")]
[JsonDerivedType(typeof(OpenFolderOperation), "openFolder")]
[JsonDerivedType(typeof(ActionTemplateCall), "template")]
[JsonDerivedType(typeof(BuiltinActionCall), "builtin")]
[JsonDerivedType(typeof(ActionProgram), "composite")]
[JsonDerivedType(typeof(ScriptOperation), "script")]
public abstract class ActionContent;

[JsonConverter(typeof(JsonStringEnumConverter<ActionValueType>))]
public enum ActionValueType { Text, Boolean, Number, List, Any, Integer, DateTime, Dictionary, Image, Table, Specified }

[JsonConverter(typeof(JsonStringEnumConverter<ActionSubprogramScope>))]
public enum ActionSubprogramScope { Local, Public }

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed class ActionVariable : System.ComponentModel.INotifyPropertyChanged
{
    private string _name = "";
    private string _defaultValue = "";
    public event System.ComponentModel.PropertyChangedEventHandler? PropertyChanged;
    public string Name
    {
        get => _name;
        set { if (_name == value) return; _name = value; PropertyChanged?.Invoke(this, new(nameof(Name))); }
    }
    public ActionValueType Type { get; set; }
    public string CSharpType { get; set; } = "";
    public string DefaultValue
    {
        get => _defaultValue;
        set { if (_defaultValue == value) return; _defaultValue = value; PropertyChanged?.Invoke(this, new(nameof(DefaultValue))); }
    }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<ActionTableColumn>? TableColumns { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? SettingLabel { get; set; }
    // An entry binds to this key even after the workflow variable is renamed.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? SettingKey { get; set; }
    internal string BindingKey => SettingKey ?? Name;
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool LiteralText { get; set; }
    internal bool HasDefaultExpression => !(LiteralText && Type == ActionValueType.Text)
        && DefaultValue.StartsWith("$=", StringComparison.Ordinal);
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Dictionary<string, string>? SettingChoices { get; set; }
    public bool IsInput { get; set; }
    public bool IsOutput { get; set; }
    public bool IsState { get; set; }
}

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed class ActionParameter
{
    public string Variable { get; set; } = "";
    public string Value { get; set; } = "";
}

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed class ActionProgram : ActionContent
{
    public List<ActionVariable> Variables { get; set; } = new();
    public List<ActionProgramStep> Steps { get; set; } = new();
    public List<ActionSubprogram> Subprograms { get; set; } = new();
}

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed class ActionSubprogram
{
    public string Id { get; set; } = Guid.NewGuid().ToString();
    public string Name { get; set; } = "";
    public List<ActionVariable> Variables { get; set; } = new();
    public List<ActionProgramStep> Steps { get; set; } = new();
    public override string ToString() => Name;
}

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed class ActionProgramStep
{
    public string Id { get; set; } = Guid.NewGuid().ToString();
    public string Module { get; set; } = "sys:openUrl";
    public string SubprogramId { get; set; } = "";
    public ActionSubprogramScope SubprogramScope { get; set; }
    public bool Enabled { get; set; } = true;
    public Dictionary<string, ActionParameter> Inputs { get; set; } = new();
    public Dictionary<string, string> Outputs { get; set; } = new();
    public List<ActionProgramStep> Then { get; set; } = new();
    public List<ActionProgramStep> Else { get; set; } = new();
    public ActionAppointmentTiming? Timing { get; set; }
}

public sealed record ActionPort(string Key, ActionValueType Type, string Label, string DefaultValue = "", bool IsVariable = false, int? Position = null, bool RequireVariable = false, bool LiteralOnly = false, bool Required = false, bool AllowEmpty = false)
{
    public string DisplayLabel => IsVariable ? Label : Position is { } index ? Strings.Lf(Label, index) : Strings.Get(Label);
}
public sealed record ActionModule(string Key, string Label, ActionPort[] Inputs, ActionPort[] Outputs);
public sealed record ActionModuleResult(bool Success, Dictionary<string, object> Outputs, string? Error = null,
    ActionExpressionException? ExpressionError = null);

public static class ActionModules
{
    public static bool HasValueExecutor(string key) => ActionTextModules.IsModule(key) || ActionDataModules.IsModule(key);
    public static bool CanBindInput(ActionPort port, ActionValueType source) => !port.LiteralOnly && (source == ActionValueType.Specified || !port.RequireVariable || port.Type switch { ActionValueType.Dictionary => source == ActionValueType.Dictionary, ActionValueType.Image => source == ActionValueType.Image, ActionValueType.Table => source == ActionValueType.Table, _ => true });
    public static bool UsesInput(ActionProgramStep step, string key) => ActionSystem.UsesInput(step, key) && ActionMonitor.UsesInput(step, key) && ActionSound.UsesInput(step, key) && ActionAudio.UsesInput(step, key) && ActionSelect.UsesInput(step, key) && ActionNotification.UsesInput(step, key) && ActionUserInput.UsesInput(step, key) && ActionTextSelect.UsesInput(step, key) && ActionMessageBox.UsesInput(step, key) && ActionExplorerPath.UsesInput(step, key) && ActionSelectedFiles.UsesInput(step, key) && ActionEach.UsesInput(step, key) && ActionTextModules.UsesInput(step, key) && ActionDataModules.UsesInput(step, key) && ActionClipboardText.UsesInput(step, key) && ActionWaitWindow.UsesInput(step, key) && ActionClipboardWrite.UsesInput(step, key) && ActionKeyboardWait.UsesInput(step, key) && ActionWindowWait.UsesInput(step, key) && ActionWindowInformation.UsesInput(step, key) && ActionWindowOperations.UsesInput(step, key) && ActionOutputText.UsesInput(step, key) && ActionKeyOperation.UsesInput(step, key) && ActionMouse.UsesInput(step, key) && ActionStateStorage.UsesInput(step, key);
    public static bool UsesOutput(ActionProgramStep step, string key) => ActionMonitor.UsesOutput(step, key) && ActionAudio.UsesOutput(step, key) && ActionSelect.UsesOutput(step, key) && ActionUserInput.UsesOutput(step, key) && ActionMessageBox.UsesOutput(step, key) && ActionExplorerPath.UsesOutput(step, key) && ActionSelectedFiles.UsesOutput(step, key) && ActionSelectedText.UsesOutput(step, key) && ActionTextModules.UsesOutput(step, key) && ActionDataModules.UsesOutput(step, key) && ActionClipboardText.UsesOutput(step, key) && ActionWaitWindow.UsesOutput(step, key) && ActionKeyboardWait.UsesOutput(step, key) && ActionWindowInformation.UsesOutput(step, key) && ActionWindowOperations.UsesOutput(step, key) && ActionKeyOperation.UsesOutput(step, key) && ActionMouse.UsesOutput(step, key) && ActionStateStorage.UsesOutput(step, key);
    public static (string Key, string Label)[] Choices(string module, string key) => module == ActionStateStorage.Key ? ActionStateStorage.Choices(key) : module == ActionSystem.Key ? ActionSystem.Choices(key) : module is ActionRun.Key or ActionLaunch.ProgramKey ? ActionRun.Choices(key) : module == ActionMonitor.Key ? ActionMonitor.Choices(key) : module == ActionSound.Key ? ActionSound.Choices(key) : module == ActionAudio.Key ? ActionAudio.Choices(key) : module == ActionSiteMap.Key ? ActionSiteMap.Choices(key) : module == ActionSelect.Key ? ActionSelect.Choices(key) : module == ActionNotification.Key ? ActionNotification.Choices(key) : module == ActionTextSelect.Key ? ActionTextSelect.Choices(key) : module == ActionUserInput.Key ? ActionUserInput.Choices(key) : module == ActionMessageBox.Key ? ActionMessageBox.Choices(key) : module == ActionExplorerPath.Key ? ActionExplorerPath.Choices(key) : module == ActionSelectedFiles.Key ? ActionSelectedFiles.Choices(key) : module == ActionSelectedText.Key ? ActionSelectedText.Choices(key) : module == ActionEach.Key ? ActionEach.Choices(key) : module == ActionMouse.Key ? ActionMouse.Choices(key) : module == ActionKeyOperation.Key ? ActionKeyOperation.Choices(key) : module == ActionOutputText.Key ? ActionOutputText.Choices(key) : module == ActionWindowOperations.Key ? ActionWindowOperations.Choices(key) : module == ActionWindowInformation.Key ? ActionWindowInformation.Choices(key) : module == ActionWindowWait.Key ? ActionWindowWait.Choices(key) : module == ActionKeyboardWait.Key ? ActionKeyboardWait.Choices(key) : module == ActionClipboardWrite.Key ? ActionClipboardWrite.Choices(key) : module == ActionWaitWindow.Key ? ActionWaitWindow.Choices(key) : module == ActionClipboardText.Key ? ActionClipboardText.Choices(key) : ActionDataModules.IsModule(module)
        ? ActionDataModules.Choices(module, key) : ActionTextModules.Choices(module, key);
    public static bool IsControl(string module, string key) => module == ActionStateStorage.Key && key is "type" or "inputIfEmpty" || module == ActionSystem.Key && key == "operation" || module == ActionRun.Key && key is "windowStyle" or "outputEncoding" || module == ActionLaunch.ProgramKey && key == "windowStyle" || module == ActionMonitor.Key && key is "operation" or "target" || module == ActionSound.Key && key == "type" || module == ActionAudio.Key && key == "operation" || module == ActionSelect.Key && key is "type" or "noKeyboard" || module == ActionNotification.Key && key == "type" || module == ActionTextSelect.Key && key == "operation" || module == ActionUserInput.Key && key == "type" || module == ActionMessageBox.Key && key == "operation" || module == ActionExplorerPath.Key && key == "operation" || module == ActionSelectedFiles.Key && key == "operation" || module == ActionSelectedText.Key && key == "format" || module == ActionEach.Key && key == "useMultiThread" || module == "sys:runAction" && key == "type" || ActionAppointment.IsModule(module) && key == "mode" || module == ActionMouse.Key && key == "type" || module == ActionKeyOperation.Key && key == "type" || module == ActionOutputText.Key && key == "method" || ActionTextModules.IsControl(module, key) || ActionDataModules.Choices(module, key).Length > 0 || module == ActionClipboardText.Key && key == "format" || module == ActionWaitWindow.Key && key == "mode" || module == ActionClipboardWrite.Key && key == "type" || module == ActionKeyboardWait.Key && key == "operation" || module == ActionWindowWait.Key && key == "targetType" || module == ActionWindowInformation.Key && key == "which" || module == ActionWindowOperations.Key && key == "type";
    public static ActionModule Describe(ActionProgramStep step, ActionModule module) => ActionDataModules.Describe(step, ActionTextModules.Describe(step, module));
    public static ActionModuleResult Execute(string module, Func<string, object> input, Func<bool> cancelled, ActionValueType assignmentTarget = ActionValueType.Any) => ActionDataModules.IsModule(module)
        ? ActionDataModules.Execute(module, input, cancelled, assignmentTarget) : ActionTextModules.Execute(module, input, cancelled);
    public static bool CanReceive(ActionValueType output, ActionValueType target) => target == ActionValueType.Specified || output == ActionValueType.Specified || (target == ActionValueType.Table ? output == ActionValueType.Table
        : output == ActionValueType.Any || target == ActionValueType.Any || output == target || IsNumeric(output) && IsNumeric(target));
    public static bool IsNumeric(ActionValueType type) => type is ActionValueType.Number or ActionValueType.Integer;
    public const string InputParameterName = "quicker_in_param";
    public static readonly (string Key, string Label)[] ActionOperations =
    [
        ("StartAction", "Flow_StartAction"), ("StopAction", "Flow_StopAction"),
        ("ShowActionContextMenu", "ActionMenu_Show"), ("StartCurrentAction", "Flow_StartCurrentAction"),
        ("StopOtherInstance", "Flow_StopOtherInstances"),
        ("GetRunningActionCount", "Flow_CountActionRuns"),
    ];
    public static readonly ActionModule[] All = new ActionModule[]
    {
        ActionSelectedText.Module,
        ActionBrowserUrl.Module,
        ActionProcessInformation.CheckModule,
        ActionProcessInformation.ActiveModule,
        ActionRun.Module,
        ActionLaunch.ProgramModule,
        ActionLaunch.PathModule(ActionLaunch.FileKey, "Action_OpenFile"), ActionLaunch.PathModule(ActionLaunch.FolderKey, "Action_OpenFolder"),
        ActionSystem.Module,
        ActionSmartOpen.Module,
        ActionSiteMap.Module,
        ActionMonitor.Module,
        ActionSound.Module,
        ActionAudio.Module,
        ActionSelectedFiles.Module,
        ActionExplorerPath.Module,
        ActionMessageBox.Module,
        ActionNotification.Module,
        ActionUserInput.Module,
        ActionTextSelect.Module,
        ActionSelect.Module,
        ActionCompute.Module,
        ActionStateStorage.Module,
        new("sys:openUrl", "Kind_url",
            [new("url", ActionValueType.Text, "Ed_Url", "https://"),
             new("stopIfFail", ActionValueType.Boolean, "Flow_StopIfFail", "true")],
            [new("isSuccess", ActionValueType.Boolean, "Flow_Success")]),
        new("sys:if", "Flow_IfElse", [new("condition", ActionValueType.Boolean, "Flow_Condition", "false")], []),
        ActionStepGroup.Module,
        new("sys:repeat", "Flow_Repeat",
            [new("count", ActionValueType.Integer, "Flow_Count", "1"),
             new("startIndex", ActionValueType.Integer, "Flow_StartIndex", "0"),
             new("stopCondition", ActionValueType.Boolean, "Flow_StopCondition"),
             new("repeatDelayMs", ActionValueType.Integer, "Flow_Interval", "1")],
            [new("count", ActionValueType.Integer, "Flow_Index")]),
        ActionEach.Module,
        new("sys:break", "Flow_Break", [], []),
        new("sys:delay", "Flow_Delay", [new("delayMs", ActionValueType.Integer, "Flow_DelayMs", "100"), new("monitorWaitWin", ActionValueType.Boolean, "Flow_MonitorWait", "false")], []),
        new(ActionAppointment.Module, "Flow_ScheduleAction",
            [new("actionId", ActionValueType.Text, "Flow_StartupTarget"), new("inputParam", ActionValueType.Text, "Flow_ActionParameter"),
             new("mode", ActionValueType.Text, "Flow_ScheduleMode", "after"),
             new("afterMinutes", ActionValueType.Number, "Flow_ScheduleAfter", "1"), new("at", ActionValueType.Text, "Flow_ScheduleAt"),
             new("freezeDefinition", ActionValueType.Boolean, "Flow_FreezeAction", "false"),
             new("stopIfFail", ActionValueType.Boolean, "Flow_StopIfFail", "true")],
            [new("isSuccess", ActionValueType.Boolean, "Flow_Success"), new("appointmentId", ActionValueType.Text, "Flow_AppointmentId")]),
        new(ActionAppointment.StepsModule, "Flow_ScheduleSteps",
            [new("taskName", ActionValueType.Text, "Col_Name"), new("inputParam", ActionValueType.Text, "Flow_ActionParameter"), new("capture", ActionValueType.List, "Flow_CaptureVariables", "[]"),
             new("mode", ActionValueType.Text, "Flow_ScheduleMode", "after"),
             new("afterMinutes", ActionValueType.Number, "Flow_ScheduleAfter", "1"), new("at", ActionValueType.Text, "Flow_ScheduleAt"),
             new("stopIfFail", ActionValueType.Boolean, "Flow_StopIfFail", "true")],
            [new("isSuccess", ActionValueType.Boolean, "Flow_Success"), new("appointmentId", ActionValueType.Text, "Flow_AppointmentId")]),
        new("sys:continue", "Flow_Continue", [], []),
        new("sys:subprogram", "Flow_Subprogram",
            [new("stopIfFail", ActionValueType.Boolean, "Flow_StopIfFail", "true")],
            [new("isSuccess", ActionValueType.Boolean, "Flow_Success")]),
        new("sys:runAction", "Flow_RunAction",
            [new("type", ActionValueType.Text, "Flow_Type", "StartAction"),
             new("actionId", ActionValueType.Text, "Flow_ActionTarget"),
             new("inputParam", ActionValueType.Text, "Flow_ActionParameter"),
             new("debug", ActionValueType.Boolean, "Flow_DebugAction", "false"),
             new("wait", ActionValueType.Boolean, "Flow_WaitForAction", "true"),
             new("hideMessage", ActionValueType.Boolean, "Flow_HideStopMessage", "false"),
             new("onlyCustomMenu", ActionValueType.Boolean, "ActionMenu_OnlyCustom", "false"),
             new("stopIfFail", ActionValueType.Boolean, "Flow_StopIfFail", "true")],
            [new("isSuccess", ActionValueType.Boolean, "Flow_Success"), new("actionTitle", ActionValueType.Text, "Col_Name"),
             new("output", ActionValueType.Text, "Flow_ActionOutput"), new("count", ActionValueType.Number, "Flow_RunningCount")]),
        new("sys:stop", "Flow_Stop",
            [new("method", ActionValueType.Text, "Flow_StopMethod", "default"),
             new("isError", ActionValueType.Boolean, "Flow_IsError", "false"),
             new("return", ActionValueType.Any, "Flow_Return"),
             new("showMessage", ActionValueType.Text, "Flow_Message")], []),
    }.Concat(ActionTextModules.All).Concat(ActionDataModules.All).Concat([ActionClipboardText.Module, ActionWaitWindow.Module, ActionClipboardWait.Module, ActionClipboardWrite.Module, ActionClipboardImage.Module, ActionKeyboardWait.Module, ActionWindowWait.Module, ActionWindowInformation.Module, ActionWindowOperations.Module, ActionWindowKeys.Module, ActionAppWindow.Module, ActionOutputText.Module, ActionSendKeys.Module, ActionKeyInput.Module, ActionKeyOperation.Module, ActionMouse.Module, ActionInputScript.Module]).ToArray();

    public static bool IsLoop(string key) => key is "sys:repeat" or "sys:each";
    public static string? FixedScheduleMode(ActionProgramStep step)
    {
        if (!ActionAppointment.IsModule(step.Module)) return null;
        var binding = step.Inputs.GetValueOrDefault("mode");
        return binding == null ? "after" : binding.Variable.Length == 0 && binding.Value is "after" or "at" or "rule" or "ask" ? binding.Value : null;
    }
    public static bool UsesScheduleInput(string mode, string key) => key switch { "afterMinutes" => mode == "after", "at" => mode == "at", _ => true };
    public static bool HasBody(string key) => key is "sys:if" or ActionAppointment.StepsModule or ActionStepGroup.Key || IsLoop(key);

    public static bool IsOptional(ActionProgramStep step, ActionPort port, ActionParameter binding)
        => (step.Module == ActionSound.Key && port.Key is "volumeGain" or "wait" || step.Module == "sys:repeat" && port.Key == "stopCondition" || (step.Module == ActionWindowInformation.Key || step.Module == ActionWindowOperations.Key || step.Module == ActionMouse.Key) && port.Key == "hWnd" || step.Module == ActionSelectedFiles.Key && port.Key == "winHandle")
            && binding.Variable.Length == 0 && binding.Value.Length == 0;

    public static bool UsesActionInput(string operation, string key) => key is "type" or "stopIfFail" || operation switch
    {
        "StartAction" => key is "actionId" or "inputParam" or "wait" or "debug",
        "StartCurrentAction" => key is "inputParam" or "wait" or "debug",
        "StopAction" => key is "actionId" or "hideMessage",
        "ShowActionContextMenu" => key is "actionId" or "onlyCustomMenu",
        "StopOtherInstance" => false,
        "GetRunningActionCount" => key == "actionId",
        _ => true,
    };

    public static bool UsesActionOutput(string operation, string key) => key == "isSuccess" || operation switch
    {
        "StartAction" or "StartCurrentAction" => key is "actionTitle" or "output",
        "GetRunningActionCount" => key == "count",
        "StopAction" or "StopOtherInstance" or "ShowActionContextMenu" => false,
        _ => true,
    };

    public static string? FixedActionOperation(ActionProgramStep step)
    {
        if (step.Module != "sys:runAction") return null;
        var binding = step.Inputs.GetValueOrDefault("type");
        var text = binding?.Value ?? "StartAction";
        return (binding == null || binding.Variable.Length == 0) && ActionOperations.Any(o => o.Key == text) ? text : null;
    }

    public static ActionModule Get(string key) => All.FirstOrDefault(m => m.Key == key)
        ?? throw Invalid(key);

    /// <summary>Summarizes a step's main stored parameter binding or output for UI previews.</summary>
    public static string SummarizeStep(ActionProgramStep step)
    {
        // Preview stored bindings only; never evaluate expressions or expose run credentials.
        string? key = step.Module switch
        {
            "sys:openUrl" => "url",
            "sys:delay" => "delayMs",
            "sys:if" => "condition",
            "sys:repeat" => "count",
            ActionRun.Key or ActionLaunch.ProgramKey or ActionLaunch.FileKey or ActionLaunch.FolderKey => "path",
            _ => null,
        };
        if (key != null && step.Inputs.TryGetValue(key, out var input))
        {
            string value = input.Variable.Length > 0 ? "{" + input.Variable + "}" : input.Value;
            value = value.Replace('\r', ' ').Replace('\n', ' ').Trim();
            return value.Length > 72 ? value[..72] + "…" : value;
        }
        return string.Join(" · ", step.Outputs.Values.Where(value => value.Length > 0).Take(2).Select(value => "→ " + value));
    }

    /// <summary>Builds up to <paramref name="maxCount"/> numbered preview lines for top-level workflow steps.</summary>
    public static IReadOnlyList<string> PreviewLines(ActionProgram program, int maxCount = 6)
    {
        int count = Math.Min(maxCount, program.Steps.Count);
        var lines = new List<string>(count);
        for (int i = 0; i < count; i++)
        {
            var step = program.Steps[i];
            var module = All.FirstOrDefault(m => m.Key == step.Module);
            if (module != null) module = Describe(step, module);
            string label = module == null ? step.Module : Strings.Get(module.Label);
            string detail = SummarizeStep(step);
            lines.Add(detail.Length > 0 ? $"{i + 1}. {label} — {detail}" : $"{i + 1}. {label}");
        }
        return lines;
    }

    public static ActionSubprogram ResolveSubprogram(ActionProgramStep step, IReadOnlyList<ActionSubprogram> local,
        IReadOnlyList<ActionSubprogram>? shared = null)
        => (step.SubprogramScope == ActionSubprogramScope.Public ? shared ?? [] : local)
            .FirstOrDefault(s => s.Id == step.SubprogramId) ?? throw Invalid(step.SubprogramId);

    public static ActionModule Get(ActionProgramStep step, IReadOnlyList<ActionSubprogram> subprograms,
        IReadOnlyList<ActionSubprogram>? shared = null)
    {
        var module = Get(step.Module);
        if (step.Module != "sys:subprogram") return Describe(step, module);
        var target = ResolveSubprogram(step, subprograms, shared);
        return module with
        {
            Inputs = module.Inputs.Concat(target.Variables.Where(v => v.IsInput)
                .Select(v => new ActionPort("input:" + v.Name, v.Type, v.Name, IsVariable: true))).ToArray(),
            Outputs = module.Outputs.Concat(target.Variables.Where(v => v.IsOutput)
                .Select(v => new ActionPort("output:" + v.Name, v.Type, v.Name, IsVariable: true))).ToArray(),
        };
    }

    public static InvalidDataException Invalid(string detail) => new(Strings.Get("Input_Invalid") + " " + detail);

    public static ActionProgramStep Create(string key)
    {
        var step = new ActionProgramStep { Module = key, Inputs = Get(key).Inputs.ToDictionary(p => p.Key, p => new ActionParameter { Value = p.DefaultValue }) };
        if (key == ActionWindowKeys.Key) step.Inputs.Remove(ActionWindowKeys.LegacyDelay);
        // The catalog explicitly distinguishes a new replacement step from an omitted runtime parameter.
        if (key == ActionMonitor.Key) step.Inputs["operation"].Value = "listMonitors";
        if (key == "sys:strReplace") step.Inputs["replaceEscapes"].Value = "false";
        if (key == ActionUserInput.Key) step.Inputs["prompt"].Value = Strings.Get("Flow_InputSeed");
        if (key == ActionSelect.Key) step.Inputs["prompt"].Value = Strings.Get("Flow_SelectSeed");
        return step;
    }

    public static ActionProgram SearchSelection()
    {
        var read = Create("sys:getSelectedText");
        read.Inputs["stopIfFail"].Value = "false";
        read.Outputs = new() { ["output"] = "selectedText", ["outputEncoded"] = "encodedText", ["isSuccess"] = "selected" };
        var branch = Create("sys:if");
        branch.Inputs["condition"] = new() { Variable = "selected" };
        var search = Create("sys:openUrl");
        search.Inputs["url"].Value = "$$https://www.google.com/search?q={encodedText}";
        var home = Create("sys:openUrl");
        home.Inputs["url"].Value = "https://www.google.com";
        branch.Then.Add(search);
        branch.Else.Add(home);
        return new()
        {
            Variables = [new() { Name = "selectedText" }, new() { Name = "encodedText" },
                new() { Name = "selected", Type = ActionValueType.Boolean, DefaultValue = "false" }],
            Steps = [read, branch],
        };
    }

    public static ActionProgram SmartOpenSelection()
    {
        var read = Create(ActionSelectedText.Key);
        read.Outputs["output"] = "selectedText";
        var open = Create(ActionSmartOpen.Key);
        open.Inputs["text"] = new() { Variable = "selectedText" };
        return new() { Variables = [new() { Name = "selectedText" }], Steps = [read, open] };
    }
}

public static class ActionProgramValidator
{
    public static void Validate(ActionProgram program, IReadOnlyList<ActionSubprogram>? definitions = null,
        IReadOnlyList<ActionSubprogram>? shared = null)
    {
        if (program.Variables == null || program.Steps == null || program.Subprograms == null) throw ActionModules.Invalid("composite");
        var subprograms = definitions ?? program.Subprograms;
        ValidateDefinitions(subprograms);
        ValidateDefinitions(shared ?? []);
        ValidateBody(program.Variables, program.Steps, subprograms, shared ?? []);
        if (definitions == null)
            foreach (var sub in subprograms)
                try { ValidateBody(sub.Variables, sub.Steps, subprograms, shared ?? []); }
                catch (Exception ex) when (Diagnostic(ex) is { } diagnostic) { diagnostic.InSubprogram(sub.Id, sub.Name); throw; }
    }

    public static void ValidatePublicSubprograms(IReadOnlyList<ActionSubprogram> shared, bool validateContent = true)
    {
        ValidateDefinitions(shared);
        if (!validateContent) return;
        foreach (var sub in shared)
            try { ValidateBody(sub.Variables, sub.Steps, [], shared); }
            catch (Exception ex) when (Diagnostic(ex) is { } diagnostic) { diagnostic.InSubprogram(sub.Id, sub.Name, ActionSubprogramScope.Public); throw; }
    }

    private static void ValidateDefinitions(IReadOnlyList<ActionSubprogram> definitions)
    {
        var subIds = new HashSet<string>(StringComparer.Ordinal);
        foreach (var sub in definitions)
            if (sub == null || string.IsNullOrWhiteSpace(sub.Id) || !subIds.Add(sub.Id)
                || string.IsNullOrWhiteSpace(sub.Name)
                || sub.Variables == null || sub.Steps == null || sub.Variables.Any(v => v == null))
                throw ActionModules.Invalid(sub?.Name ?? "subprogram");
    }

    internal static ActionExpressionException? Diagnostic(Exception error) =>
        error as ActionExpressionException ?? (error as InvalidDataException)?.InnerException as ActionExpressionException;

    private static InvalidDataException UnknownPort(ActionProgramStep step, string key, string prefix)
    {
        if (step.Module != "sys:subprogram" || !key.StartsWith(prefix, StringComparison.Ordinal))
            return ActionModules.Invalid(prefix == "input:" ? step.Module + "." + key : key);
        string message = Strings.Lf("Call_Missing", key[prefix.Length..]) + "\n" + Strings.Get("Call_RepairHint");
        // Preserve the invalid-data contract and carry the exact call location back to the designer.
        return new InvalidDataException(message,
            new ActionExpressionException(ActionExpressionStage.Conversion, "", 0, 0, message).AtStep(step, key));
    }

    private static void ValidateBody(List<ActionVariable> declarations, List<ActionProgramStep> body,
                                     IReadOnlyList<ActionSubprogram> subprograms, IReadOnlyList<ActionSubprogram> shared)
    {
        var variables = new Dictionary<string, ActionVariable>(StringComparer.Ordinal)
            { [ActionModules.InputParameterName] = new() { Name = ActionModules.InputParameterName } };
        foreach (var variable in declarations)
        {
            if (variable == null || string.IsNullOrWhiteSpace(variable.Name) || variable.DefaultValue == null
                || !ActionExpression.IsVariableName(variable.Name)
                || variables.ContainsKey(variable.Name)) throw ActionModules.Invalid(variable?.Name ?? "variable");
            try
            {
                ActionVariableState.Validate(variable);
                ActionSpecifiedType.ValidateSyntax(variable);
                if (variable.Type == ActionValueType.Image && variable.DefaultValue.Length > 0) throw ActionModules.Invalid(Strings.Get("Flow_ImageNoDefault"));
                if (variable.Type == ActionValueType.Table) { using var table = ActionTables.Create(variable); }
                if (variable.HasDefaultExpression)
                    ActionExpression.Validate(variable.DefaultValue, new ActionVariableTypes(variables.Values));
                else if (variable.Type != ActionValueType.Specified) ActionParameters.InitialValue(variable);
            }
            catch (ActionExpressionException ex) { throw ex.AtVariable(variable.Name); }
            catch (Exception ex) when (variable.Type == ActionValueType.Table) { throw new ActionExpressionException(ActionExpressionStage.Conversion, variable.DefaultValue, 0, variable.DefaultValue.Length, ex.Message, ex).AtVariable(variable.Name); }
            variables.Add(variable.Name, variable);
        }
        var ids = new HashSet<string>(StringComparer.Ordinal);
        void Visit(List<ActionProgramStep> steps, int depth, bool insideLoop)
        {
            if (steps == null || depth > 32) throw ActionModules.Invalid("steps");
            foreach (var step in steps)
            {
                if (step == null || string.IsNullOrWhiteSpace(step.Id) || !ids.Add(step.Id)
                    || step.Inputs == null || step.Outputs == null || step.Then == null || step.Else == null)
                    throw ActionModules.Invalid("step");
                var module = ActionModules.Get(step, subprograms, shared);
                foreach (var port in module.Inputs.Where(p => p.Required && ActionModules.UsesInput(step, p.Key)))
                    if (!step.Inputs.TryGetValue(port.Key, out var value) || value == null || !port.AllowEmpty && string.IsNullOrEmpty(value.Variable) && string.IsNullOrEmpty(value.Value))
                        throw new ActionExpressionException(ActionExpressionStage.Conversion, "", 0, 0, Strings.Lf("Flow_RequiredInput", port.DisplayLabel)).AtStep(step, port.Key);
                foreach (var port in module.Inputs.Where(p => p.RequireVariable && ActionModules.UsesInput(step, p.Key)))
                    if (!step.Inputs.TryGetValue(port.Key, out var required) || string.IsNullOrEmpty(required?.Variable))
                        throw ActionModules.Invalid(step.Module + "." + port.Key);
                if (step.Timing != null && !ActionAppointment.IsModule(step.Module)) throw ActionModules.Invalid(step.Id);
                if (ActionModules.FixedScheduleMode(step) == "rule")
                    (step.Timing ?? throw ActionModules.Invalid(Strings.Get("Flow_ScheduleRule"))).Validate();
                if (step.SubprogramId == null || !Enum.IsDefined(step.SubprogramScope)
                    || (step.Module != "sys:subprogram" && (step.SubprogramId.Length > 0 || step.SubprogramScope != ActionSubprogramScope.Local)))
                    throw ActionModules.Invalid(step.Id);
                if (step.Module is "sys:break" or "sys:continue" && !insideLoop)
                    throw ActionModules.Invalid(Strings.Get(module.Label));
                foreach (var (key, binding) in step.Inputs)
                {
                    var port = module.Inputs.FirstOrDefault(p => p.Key == key) ?? throw UnknownPort(step, key, "input:");
                    if (binding == null || binding.Variable == null || binding.Value == null) throw ActionModules.Invalid(key);
                    if (ActionModules.FixedActionOperation(step) is { } operation && !ActionModules.UsesActionInput(operation, key)) continue;
                    if (ActionModules.FixedScheduleMode(step) is { } scheduleMode && !ActionModules.UsesScheduleInput(scheduleMode, key)) continue;
                    if (!ActionModules.UsesInput(step, key)) continue;
                    if (ActionModules.IsOptional(step, port, binding)) continue;
                    if (port.LiteralOnly)
                    {
                        try {
                            if (binding.Variable.Length > 0) throw ActionModules.Invalid(step.Module + "." + key);
                            ActionParameters.ConvertValue(binding.Value, port.Type);
                            var options = ActionModules.Choices(step.Module, key);
                            if (options.Length > 0 && !options.Any(option => option.Key == binding.Value)) throw ActionModules.Invalid(key);
                        } catch (Exception ex) { throw new ActionExpressionException(ActionExpressionStage.Conversion, binding.Value, 0, binding.Value.Length, ex.Message, ex).AtStep(step, key); }
                        continue;
                    }
                    if (binding.Variable.Length > 0)
                    {
                        if (!variables.TryGetValue(binding.Variable, out var source)
                            || (step.Module == "sys:if" && source.Type is not (ActionValueType.Boolean or ActionValueType.Specified)) || !ActionModules.CanBindInput(port, source.Type))
                            throw ActionModules.Invalid(binding.Variable);
                    }
                    else
                    {
                        try {
                            ActionParameters.ValidateLiteral(binding.Value, port.Type, new ActionVariableTypes(variables.Values));
                            if (step.Module is ActionLaunch.ProgramKey or ActionLaunch.FileKey or ActionLaunch.FolderKey)
                                ActionLaunch.ValidateLaunchLiteral(port, binding.Value);
                        }
                        catch (ActionExpressionException ex) { throw ex.AtStep(step, key); }
                    }
                    foreach (var name in binding.Variable.Length == 0 ? ActionParameters.VariableNames(binding.Value) : [])
                        if (!variables.ContainsKey(name)) throw ActionModules.Invalid(name);
                }
                if (step.Module == ActionKeyInput.Key) ActionKeyInput.ValidateStep(step);
                if (step.Module == ActionInputScript.Key) ActionInputScript.ValidateStep(step);
                if (step.Module == ActionStateStorage.Key) ActionStateStorage.ValidateStep(step);
                foreach (var (key, name) in step.Outputs)
                {
                    var port = module.Outputs.FirstOrDefault(p => p.Key == key) ?? throw UnknownPort(step, key, "output:");
                    if (name == null) throw ActionModules.Invalid(key);
                    if (!ActionModules.UsesOutput(step, key)) continue;
                    if (name.Length > 0 && (!variables.TryGetValue(name, out var target)
                        || !ActionModules.CanReceive(port.Type, target.Type)))
                        throw ActionModules.Invalid(name);
                }
                if (!ActionModules.HasBody(step.Module) && step.Then.Count > 0) throw ActionModules.Invalid(step.Id);
                if (step.Module != "sys:if" && step.Else.Count > 0) throw ActionModules.Invalid(step.Id);
                Visit(step.Then, depth + 1, step.Module != ActionAppointment.StepsModule && (insideLoop || ActionModules.IsLoop(step.Module)));
                Visit(step.Else, depth + 1, insideLoop);
            }
        }
        Visit(body, 0, false);
    }
}

public static class ActionParameters
{
    private static readonly Regex Token = new(@"\{([^{}\s](?:[^{}]*[^{}\s])?)\}", RegexOptions.CultureInvariant);

    public static object InitialValue(ActionVariable variable, IReadOnlyDictionary<string, object>? values = null,
                                       IReadOnlyDictionary<string, ActionValueType>? types = null)
    {
        if (variable.Type == ActionValueType.Specified) return ActionSpecifiedType.Initial(variable, values, types);
        if (variable.Type == ActionValueType.Image)
            return variable.DefaultValue.Length == 0 ? null! : throw ActionModules.Invalid(Strings.Get("Flow_ImageNoDefault"));
        if (variable.Type == ActionValueType.Table) return ActionTables.Create(variable);
        if (variable.HasDefaultExpression)
        {
            try
            {
                var result = ActionExpression.Evaluate(variable.DefaultValue, values ?? new Dictionary<string, object>(), types);
                return ConvertExpressionResult(result, variable.Type, variable.DefaultValue);
            }
            catch (ActionExpressionException ex) { throw ex.AtVariable(variable.Name); }
        }
        return ConvertValue(variable.DefaultValue.Length > 0 ? variable.DefaultValue : variable.Type switch
        {
            ActionValueType.Boolean => "false", ActionValueType.Number or ActionValueType.Integer => "0", ActionValueType.List => "[]",
            ActionValueType.DateTime => DateTime.MinValue.ToString("O", CultureInfo.InvariantCulture), _ => "",
        }, variable.Type);
    }

    public static IEnumerable<string> VariableNames(string value)
        => value.StartsWith("$$", StringComparison.Ordinal) ? Token.Matches(value).Select(m => m.Groups[1].Value) : [];

    internal static string RenameInterpolation(string value, string oldName, string newName)
        => Token.Replace(value, match => match.Groups[1].Value == oldName ? "{" + newName + "}" : match.Value);

    public static object ConvertValue(object? value, ActionValueType type) => type switch
    {
        ActionValueType.Text => value is string text ? text : value is IReadOnlyDictionary<string, object> dictionary ? ActionDictionary.Text(dictionary)
            : value is IReadOnlyList<object> textList ? string.Join("\r\n", textList.Select(item => item is IReadOnlyList<object> or IReadOnlyDictionary<string, object> or Newtonsoft.Json.Linq.JContainer
                ? ActionDictionary.JsonText(item) : System.Convert.ToString(item, CultureInfo.InvariantCulture) ?? ""))
            : System.Convert.ToString(value, CultureInfo.InvariantCulture)!,
        ActionValueType.Boolean => value is bool flag ? flag : bool.TryParse(value as string, out var parsed) ? parsed : throw ActionModules.Invalid("Boolean"),
        ActionValueType.Number => value is byte or sbyte or short or ushort or int or uint or long or ulong or float or double or decimal
            ? System.Convert.ToDouble(value, CultureInfo.InvariantCulture)
            : double.TryParse(value as string, NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed) ? parsed : throw ActionModules.Invalid("Number"),
        ActionValueType.Integer => IntegerValue(value),
        ActionValueType.DateTime => value is DateTime date ? date
            : value is string dateText && DateTime.TryParse(dateText, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var dateValue)
                ? dateValue : throw ActionModules.Invalid("DateTime"),
        ActionValueType.List => value is Newtonsoft.Json.Linq.JArray array ? array.Select(ActionJsonExtract.Value).ToList()
            : value is Newtonsoft.Json.Linq.JToken or System.Collections.IDictionary or IReadOnlyDictionary<string, object> ? throw ActionModules.Invalid("List")
            : value is IReadOnlyList<object> list ? list
            : value is System.Collections.IEnumerable sequence && value is not string ? sequence.Cast<object>().ToList()
            : ParseList(value as string ?? throw ActionModules.Invalid("List")),
        ActionValueType.Image => ActionImages.Convert(value)!,
        ActionValueType.Dictionary => ActionDictionary.ConvertValue(value),
        ActionValueType.Table => value is System.Data.DataTable table ? table : throw ActionModules.Invalid("Table"),
        ActionValueType.Any or ActionValueType.Specified => value!,
        _ => throw ActionModules.Invalid(type.ToString()),
    };

    private static long IntegerValue(object? value)
    {
        if (value is byte or sbyte or short or ushort or int or uint or long) return System.Convert.ToInt64(value, CultureInfo.InvariantCulture);
        if (value is ulong unsigned && unsigned <= long.MaxValue) return (long)unsigned;
        if (value is float or double)
        {
            double number = System.Convert.ToDouble(value, CultureInfo.InvariantCulture);
            // The upper bound is exclusive: a double cannot represent Int64.MaxValue exactly.
            if (double.IsFinite(number) && number >= long.MinValue && number < 9223372036854775808d && Math.Truncate(number) == number) return (long)number;
        }
        else if (value is decimal || value is string)
        {
            decimal number = value is decimal exact ? exact
                : decimal.TryParse((string)value, NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed) ? parsed : throw ActionModules.Invalid("Integer");
            if (value is string text)
            {
                // Decimal parsing can round a long mantissa into an integer; also check its exact textual scale.
                text = text.Trim(); int exponentAt = text.IndexOfAny(['e', 'E']); int exponent = 0;
                if (exponentAt >= 0 && !int.TryParse(text[(exponentAt + 1)..], NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out exponent))
                    throw ActionModules.Invalid("Integer");
                string mantissa = (exponentAt < 0 ? text : text[..exponentAt]).TrimStart('+', '-');
                int point = mantissa.IndexOf('.'); long integerEnd = (long)(point < 0 ? mantissa.Length : point) + exponent;
                string significant = mantissa.Replace(".", "", StringComparison.Ordinal).TrimEnd('0');
                if (significant.Length > 0 && significant.Length > integerEnd) throw ActionModules.Invalid("Integer");
            }
            if (number >= long.MinValue && number <= long.MaxValue && decimal.Truncate(number) == number) return (long)number;
        }
        throw ActionModules.Invalid("Integer");
    }

    private static IReadOnlyList<object> ParseList(string text)
    {
        if (text.Length == 0) return new List<object>();
        if (!text.TrimStart().StartsWith('['))
            return text.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n').Split('\n').Cast<object>().ToList();
        try
        {
            using var document = JsonDocument.Parse(text);
            object Read(JsonElement element) => element.ValueKind switch
            {
                JsonValueKind.Array => element.EnumerateArray().Select(Read).ToList(),
                JsonValueKind.String => element.GetString()!,
                JsonValueKind.Number => element.GetDouble(),
                JsonValueKind.True => true, JsonValueKind.False => false, JsonValueKind.Null => null!,
                _ => throw ActionModules.Invalid("List"),
            };
            if (document.RootElement.ValueKind != JsonValueKind.Array) throw ActionModules.Invalid("List");
            return (IReadOnlyList<object>)Read(document.RootElement);
        }
        catch (JsonException) { throw ActionModules.Invalid("List"); }
    }

    private static object ConvertExpressionResult(object? result, ActionValueType type, string source)
    {
        try { return ConvertValue(result, type); }
        catch (ActionExpressionException) { throw; }
        catch (Exception ex)
        {
            throw new ActionExpressionException(ActionExpressionStage.Conversion, source, 2, source.Length - 2, ex.Message, ex);
        }
    }

    private static bool NumericLiteral(string text) => decimal.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out _)
        || double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out _);

    public static void ValidateLiteral(string text, ActionValueType type, IReadOnlyDictionary<string, ActionValueType> types)
    {
        if (text.StartsWith("$$", StringComparison.Ordinal)) return;
        if (text.StartsWith("$=", StringComparison.Ordinal)) { ActionExpression.Validate(text, types); return; }
        try { ConvertValue(text, type); }
        catch (System.IO.InvalidDataException error) when (type is ActionValueType.Boolean or ActionValueType.Number or ActionValueType.Integer)
        {
            if (type == ActionValueType.Integer && NumericLiteral(text))
                throw new ActionExpressionException(ActionExpressionStage.Conversion, text, 0, text.Length, error.Message, error);
            try { ActionExpression.Validate("$=" + text, types); }
            catch (ActionExpressionException ex) { throw Remap(ex, text, Enumerable.Range(0, text.Length + 1).ToArray(), 2); }
        }
    }

    private static ActionExpressionException Remap(ActionExpressionException error, string original, int[] map, int prefix = 0)
    {
        int start = map[Math.Clamp(error.Offset - prefix, 0, map.Length - 1)];
        int end = map[Math.Clamp(error.Offset + error.Length - prefix, 0, map.Length - 1)];
        // A substituted token maps to its whole placeholder, even if it expands to many characters.
        if (end <= start && start < original.Length && original[start] == '{')
        {
            int close = original.IndexOf('}', start);
            if (close >= 0) end = close + 1;
        }
        return new(error.Stage, original, start, Math.Max(0, end - start), error.Detail, error);
    }

    public static object Resolve(ActionParameter binding, ActionValueType type, IReadOnlyDictionary<string, object> variables,
                                 IReadOnlyDictionary<string, ActionValueType>? types = null)
    {
        if (binding.Variable.Length > 0)
        {
            object value = variables.TryGetValue(binding.Variable, out var found) ? found : throw ActionModules.Invalid(binding.Variable);
            try { return ConvertValue(value, type); }
            catch (System.IO.InvalidDataException) when (value is string && type is ActionValueType.Boolean or ActionValueType.Number or ActionValueType.Integer)
            {
                string formula = (string)value;
                try
                {
                    if (type == ActionValueType.Integer && NumericLiteral(formula)) return ConvertExpressionResult(formula, type, formula);
                    return ConvertExpressionResult(ActionExpression.Evaluate("$=" + formula, variables, types), type, "$=" + formula);
                }
                catch (ActionExpressionException ex)
                {
                    if (ex.Expression == formula) throw;
                    throw Remap(ex, formula, Enumerable.Range(0, formula.Length + 1).ToArray(), 2);
                }
            }
        }
        string original = binding.Value, text = original;
        int[] map = Enumerable.Range(0, original.Length + 1).ToArray();

        void Interpolate()
        {
            var body = text[2..];
            var next = new System.Text.StringBuilder();
            var positions = new List<int>();
            int copied = 0;
            foreach (Match match in Token.Matches(body))
            {
                for (; copied < match.Index; copied++) { next.Append(body[copied]); positions.Add(map[copied + 2]); }
                string name = match.Groups[1].Value;
                if (!variables.TryGetValue(name, out var value))
                    throw new ActionExpressionException(ActionExpressionStage.Runtime, original, map[match.Index + 2],
                        match.Length, name);
                string replacement = (string)ConvertValue(value, ActionValueType.Text);
                next.Append(replacement);
                positions.AddRange(Enumerable.Repeat(map[match.Index + 2], replacement.Length));
                copied = match.Index + match.Length;
            }
            for (; copied < body.Length; copied++) { next.Append(body[copied]); positions.Add(map[copied + 2]); }
            positions.Add(map[^1]);
            text = next.ToString();
            map = positions.ToArray();
        }

        object Evaluate(bool formula = false)
        {
            string code = formula ? "$=" + text : text;
            try
            {
                var result = ActionExpression.Evaluate(code, variables, types);
                if (result is string formulaText && type is ActionValueType.Boolean or ActionValueType.Number or ActionValueType.Integer)
                {
                    if (type == ActionValueType.Integer && NumericLiteral(formulaText)) return ConvertExpressionResult(formulaText, type, code);
                    try { return ConvertValue(formulaText, type); }
                    catch (System.IO.InvalidDataException)
                    {
                        // Boolean/number parameters parse a textual intermediate result once more as a formula.
                        try { result = ActionExpression.Evaluate("$=" + formulaText, variables, types); }
                        catch (ActionExpressionException ex)
                        {
                            throw new ActionExpressionException(ex.Stage, code, 2, code.Length - 2, ex.Detail, ex);
                        }
                    }
                }
                return ConvertExpressionResult(result, type, code);
            }
            catch (ActionExpressionException ex) { throw Remap(ex, original, map, formula ? 2 : 0); }
        }

        if (text.StartsWith("$=", StringComparison.Ordinal)) return Evaluate();
        if (text.StartsWith("$$", StringComparison.Ordinal))
        {
            Interpolate();
            if (text.StartsWith("$=", StringComparison.Ordinal)) return Evaluate();
            if (text.StartsWith("$$", StringComparison.Ordinal)) Interpolate();
        }
        try { return ConvertValue(text, type); }
        catch (System.IO.InvalidDataException error) when (type is ActionValueType.Boolean or ActionValueType.Number or ActionValueType.Integer)
        {
            if (type == ActionValueType.Integer && NumericLiteral(text))
                throw Remap(new(ActionExpressionStage.Conversion, text, 0, text.Length, error.Message, error), original, map);
            return Evaluate(formula: true);
        }
    }
}

