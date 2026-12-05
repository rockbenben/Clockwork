using System.IO;
using System.Text.Json.Serialization;
using Clockwork.I18n;

namespace Clockwork.Core;

public abstract class LaunchOperation : ActionContent
{
    public string Target { get; set; } = "";
}

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed class StartProgramOperation : LaunchOperation
{
    public string Arguments { get; set; } = "";
    public string WorkingDirectory { get; set; } = "";
    public bool RunAs { get; set; }
    public bool ActivateIfRunning { get; set; }
    public string WindowStyle { get; set; } = "0";
    public string AlternativePath { get; set; } = "";
}

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed class OpenFileOperation : LaunchOperation;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed class OpenFolderOperation : LaunchOperation;

public enum ActionLaunchKind { Program, File, Folder }
public sealed record ActionLaunchRequest(ActionLaunchKind Kind, string Target, string Arguments = "", string WorkingDirectory = "",
    bool RunAs = false, bool ActivateIfRunning = false, string WindowStyle = "0", string AlternativePath = "", bool Interactive = true)
{
    internal bool UseStartupToken { get; init; }
}

public static class ActionLaunch
{
    internal const string ProgramKey = "cw:startProgram";
    internal const string FileKey = "cw:openFile";
    internal const string FolderKey = "cw:openFolder";
    internal static ActionModule PathModule(string key, string label) => new(key, label, [
        new("path", ActionValueType.Text, "Ed_Target", Required: true), new("stopIfFail", ActionValueType.Boolean, "Flow_StopIfFail", "true")
    ], [new("isSuccess", ActionValueType.Boolean, "Flow_Success")]);
    internal static readonly ActionModule ProgramModule = new(ProgramKey, "Kind_app", [
        new("path", ActionValueType.Text, "Ed_Target", Required: true), new("arg", ActionValueType.Text, "Ed_Args"),
        new("setWorkingDir", ActionValueType.Text, "Ed_WorkDir"), new("windowStyle", ActionValueType.Text, "Ed_WindowStyle", "0"),
        new("runas", ActionValueType.Boolean, "Ed_Elevated", "false"), new("activateWindowIfRunning", ActionValueType.Boolean, "Ed_ActivateIfRunning", "false"),
        new("alternativePath", ActionValueType.Text, "Ed_AltTargets"), new("stopIfFail", ActionValueType.Boolean, "Flow_StopIfFail", "true"),
    ], [new("isSuccess", ActionValueType.Boolean, "Flow_Success")]);

    internal static ActionProgramStep ProgramStep(StartProgramOperation app, Func<string, string> literal, string module)
    {
        var step = ActionModules.Create(module);
        // The process module needs an explicit interpreter. The program launcher resolves scripts itself.
        bool script = module == ActionRun.Key && LaunchTarget.IsPowerShellScript(LaunchTarget.NormalizeTarget(app.Target));
        var launch = script ? ActionRun.PowerShellBindings(app.Target, app.Arguments, app.AlternativePath)
            : (Path: literal(app.Target), Arguments: literal(app.Arguments));
        step.Inputs["path"].Value = launch.Path;
        step.Inputs["arg"].Value = launch.Arguments;
        step.Inputs["alternativePath"].Value = script ? "" : literal(app.AlternativePath);
        step.Inputs["setWorkingDir"].Value = literal(app.WorkingDirectory);
        step.Inputs["windowStyle"].Value = app.WindowStyle;
        step.Inputs["runas"].Value = app.RunAs ? "true" : "false";
        step.Inputs["activateWindowIfRunning"].Value = app.ActivateIfRunning ? "true" : "false";
        return step;
    }

    public static string Kind(ActionContent content) => content switch {
        StartProgramOperation => "startProgram", OpenFileOperation => "openFile", OpenFolderOperation => "openFolder",
        UrlOperation => "openUrl", BasicOperation basic => basic.Kind, ScriptOperation => "script",
        BuiltinActionCall => "builtin", ActionTemplateCall => "template", _ => "composite",
    };
    public static ActionLaunchRequest Request(LaunchOperation operation)
    {
        CheckTarget(operation.Target);
        if (operation is StartProgramOperation program) {
            CheckText(program.Arguments, "Ed_Args"); CheckText(program.WorkingDirectory, "Ed_WorkDir");
            ActionRun.Style(program.WindowStyle); ActionRun.Text(program.AlternativePath, "alternativePath", true);
            return new(ActionLaunchKind.Program, operation.Target, program.Arguments, program.WorkingDirectory,
                program.RunAs, program.ActivateIfRunning, program.WindowStyle, program.AlternativePath);
        }
        return operation switch {
            OpenFileOperation => new(ActionLaunchKind.File, operation.Target),
            OpenFolderOperation => new(ActionLaunchKind.Folder, operation.Target),
            _ => throw Invalid("Ed_Args"),
        };
    }
    internal static void ValidateLaunchLiteral(ActionPort port, string value)
    {
        if (value.StartsWith("$=", StringComparison.Ordinal) || value.StartsWith("$$", StringComparison.Ordinal)) return;
        try {
            switch (port.Key) {
                case "path": CheckTarget(value); break;
                case "arg" or "setWorkingDir": CheckText(value, port.Label); break;
                case "windowStyle": ActionRun.Style(value); break;
                case "alternativePath": ActionRun.Text(value, port.Key, true); break;
            }
        }
        catch (InvalidDataException ex) { throw new ActionExpressionException(ActionExpressionStage.Conversion, value, 0, value.Length, ex.Message, ex); }
    }
    private static void CheckTarget(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) throw Invalid("Ed_Target");
        CheckText(value, "Ed_Target");
    }
    private static void CheckText(string? value, string key)
    {
        if (value == null || value.IndexOfAny(['\r', '\n', '\0']) >= 0) throw Invalid(key);
    }
    private static InvalidDataException Invalid(string key) => new(Strings.Get("Input_Invalid") + " " + Strings.Get(key));
}
