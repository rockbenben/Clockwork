using System.Collections.Frozen;
using System.Text.Json;
using Clockwork.I18n;

namespace Clockwork.Core;

public sealed record ActionRunProcessRequest(string Path, string Arguments = "", string WorkingDirectory = "1", string WindowStyle = "0",
    bool RunAs = false, bool WaitInputIdle = false, bool WaitExit = false, bool ActivateIfRunning = false,
    string ActivateHotkey = "", string AlternativePath = "", string Username = "", string Password = "", string OutputEncoding = "oem", string Environment = "")
{
    public IReadOnlySet<string> Outputs { get; init; } = Array.Empty<string>().ToFrozenSet();
    public bool Interactive { get; init; } = true;
    internal bool UseStartupToken { get; init; }
    public bool Capture => Outputs.Overlaps(new[] { "stdout", "stdoutOnly", "stderr" });
    public bool AwaitExit => WaitExit || Capture || Outputs.Contains("exitCode");
}

public static class ActionRun
{
    public const string Key = "sys:run";
    internal static (string Path, string Arguments) PowerShellBindings(string target, string arguments, string alternativePath)
    {
        string script = "LaunchTarget.ResolveLaunchTarget(" + JsonSerializer.Serialize(target) + ", " + JsonSerializer.Serialize(alternativePath) + ")";
        return ("$= LaunchTarget.PowerShellExeFor(" + script + ") ?? throw new InvalidOperationException(Clockwork.I18n.Strings.Get(\"Err_ScriptNeedsPwsh\"))",
            "$= LaunchTarget.PowerShellFileArgs(" + script + ", " + JsonSerializer.Serialize(arguments) + ")");
    }

    public static readonly ActionModule Module = new(Key, "Flow_RunOpen", [
        new("path", ActionValueType.Text, "Ed_Target", Required: true), new("arg", ActionValueType.Text, "Ed_Args"),
        new("setWorkingDir", ActionValueType.Text, "Ed_WorkDir", "1"), new("windowStyle", ActionValueType.Text, "Ed_WindowStyle", "0"),
        new("runas", ActionValueType.Boolean, "Ed_Elevated", "false"), new("waitInputIdle", ActionValueType.Boolean, "Flow_RunWaitIdle", "false"),
        new("waitExit", ActionValueType.Boolean, "Flow_RunWaitExit", "false"), new("activateWindowIfRunning", ActionValueType.Boolean, "Ed_ActivateIfRunning", "false"),
        new("activateWindowHotkey", ActionValueType.Text, "Flow_RunActivateHotkey"), new("alternativePath", ActionValueType.Text, "Ed_AltTargets"),
        new("username", ActionValueType.Text, "Flow_RunUsername"), new("password", ActionValueType.Text, "Flow_RunPassword"),
        new("outputEncoding", ActionValueType.Text, "Flow_RunEncoding", "oem", Required: true), new("envVariables", ActionValueType.Text, "Flow_RunEnvironment"),
        new("stopIfFail", ActionValueType.Boolean, "Flow_StopIfFail", "true"),
    ], [new("isSuccess", ActionValueType.Boolean, "Flow_Success"), new("pid", ActionValueType.Integer, "Flow_InfoPid"),
        new("mainWinHandle", ActionValueType.Integer, "Flow_WindowHandle"), new("mainWinTitle", ActionValueType.Text, "Flow_WaitTitle"),
        new("stdout", ActionValueType.Text, "Flow_RunConsole"), new("stdoutOnly", ActionValueType.Text, "Flow_RunStdout"),
        new("stderr", ActionValueType.Text, "Flow_RunStderr"), new("exitCode", ActionValueType.Integer, "Flow_RunExitCode")]);
    public static string Text(string value, string field, bool multiline = false)
    {
        if (value.Length > (field == "password" ? 65536 : 262144) || value.Contains('\0') || !multiline && value.IndexOfAny(['\r', '\n']) >= 0) throw ActionModules.Invalid(field);
        return value;
    }
    public static string Target(string value) => !string.IsNullOrWhiteSpace(Text(value, "path")) ? value : throw ActionModules.Invalid("path");
    public static string Style(string value) => value is "0" or "1" or "2" or "3" ? value : throw ActionModules.Invalid("windowStyle");
    public static string Encoding(string value) => value is "oem" or "utf8" ? value : throw ActionModules.Invalid("outputEncoding");
    public static string Hotkey(string value) { Text(value, "activateWindowHotkey"); if (value.Length > 0) ActionSendKeys.Validate(value); return value; }
    public static void Validate(ActionRunProcessRequest request)
    {
        Target(request.Path); Style(request.WindowStyle); Encoding(request.OutputEncoding); Hotkey(request.ActivateHotkey);
        Text(request.Arguments, "arg", true); Text(request.WorkingDirectory, "setWorkingDir"); Text(request.Username, "username"); Text(request.Password, "password", true);
        Text(request.AlternativePath, "alternativePath", true); EnvironmentVariables(request.Environment);
        if (request.Password.Length > 0 && request.Username.Length == 0) throw ActionModules.Invalid("username");
        if (request.Outputs.Any(key => !Module.Outputs.Any(port => port.Key == key))) throw ActionModules.Invalid("outputs");
    }
    public static Dictionary<string, string> EnvironmentVariables(string value)
    {
        Text(value, "envVariables", true); var variables = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (string raw in value.Split('\n')) {
            string line = raw.TrimEnd('\r'); if (string.IsNullOrWhiteSpace(line)) continue; int separator = line.IndexOf('=');
            if (separator <= 0) throw ActionModules.Invalid("envVariables"); string name = line[..separator].Trim();
            if (name.Length == 0 || name.Length > 32767 || name.Any(char.IsControl) || variables.Count >= 256 || !variables.TryAdd(name, line[(separator + 1)..])) throw ActionModules.Invalid("envVariables");
        }
        return variables;
    }
    public static (string Key, string Label)[] Choices(string field) => field switch {
        "windowStyle" => [("0", "WinStyle_Default"), ("1", "WinStyle_Hidden"), ("2", "WinStyle_Minimized"), ("3", "WinStyle_Maximized")],
        "outputEncoding" => [("utf8", "Flow_ClipEncoding_utf_8"), ("oem", "Flow_RunOem")], _ => [],
    };
    public static async Task<ActionModuleResult> Execute(ActionRunProcessRequest request, Func<ActionRunProcessRequest, Func<bool>, Task<ActionModuleResult>>? run, Func<bool> cancelled)
    {
        void Check() { if (cancelled()) throw new OperationCanceledException(); }
        Check();
        try { Validate(request); var result = await (run?.Invoke(request, cancelled) ?? throw new InvalidOperationException(Strings.Get("Flow_OpUnavailable"))).ConfigureAwait(false); Check(); return result; }
        catch (OperationCanceledException) when (cancelled()) { throw; }
        catch (Exception error) { Check(); return new(false, new() { ["isSuccess"] = false }, error.Message); }
    }
}
