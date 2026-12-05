using System.IO;
using Clockwork.I18n;

namespace Clockwork.Core;

public sealed record ActionExplorerPathRequest(string Operation, string Path = "", long WindowHandle = 0, bool IncludeAll = true, bool IncludeDesktop = false);
public sealed record ActionExplorerPathResult(bool Success, string CurrentPath, IReadOnlyList<string> AllPaths, string LastPath, string? Error = null, string? ErrorCode = null)
{
    internal Exception? Cause { get; init; }
}

public static class ActionExplorerPath
{
    public const string Key = "sys:getExplorerPath";
    public static readonly string[] Operations = ["getPath", "setPath"];
    public static readonly ActionModule Module = new(Key, "Flow_ExplorerPaths", [
        new("operation", ActionValueType.Text, "Flow_WaitMode", "getPath", Required: true),
        new("path", ActionValueType.Text, "Flow_ExplorerTarget"),
        new("stopIfFail", ActionValueType.Boolean, "Flow_StopIfFail", "true"),
    ], [new("isSuccess", ActionValueType.Boolean, "Flow_Success"), new("output", ActionValueType.Text, "Flow_ExplorerCurrent"),
        new("allPathList", ActionValueType.List, "Flow_ExplorerAll"), new("lastPath", ActionValueType.Text, "Flow_ExplorerLast")]);
    public static string Operation(string value) => Operations.Contains(value) ? value : throw ActionModules.Invalid("operation");
    public static (string Key, string Label)[] Choices(string key) => key == "operation" ? Operations.Select(v => (v, "Flow_Explorer_" + v)).ToArray() : [];
    public static bool UsesInput(ActionProgramStep step, string key)
    {
        if (step.Module != Key || key != "path") return true;
        var binding = step.Inputs.GetValueOrDefault("operation"); return binding?.Variable.Length > 0 || binding?.Value != "getPath";
    }
    public static bool UsesOutput(ActionProgramStep step, string key)
    {
        if (step.Module != Key || key == "isSuccess") return true;
        var binding = step.Inputs.GetValueOrDefault("operation"); return binding?.Variable.Length > 0 || binding?.Value != "setPath";
    }
    public static string DirectoryPath(string path)
    {
        if (string.IsNullOrEmpty(path)) throw ActionModules.Invalid("path");
        return Path.GetFullPath(path);
    }
    public static ActionModuleResult Result(string operation, ActionExplorerPathResult result)
    {
        var outputs = new Dictionary<string, object> { ["isSuccess"] = result.Success };
        if (operation == "getPath")
        {
            outputs["output"] = result.Success ? result.CurrentPath : "";
            outputs["allPathList"] = result.Success ? result.AllPaths.Cast<object>().ToList() : new List<object>();
            outputs["lastPath"] = result.Success ? result.LastPath : "";
        }
        return new(result.Success, outputs, result.Success ? null : result.Error ?? Strings.Get("Flow_ExplorerFailed"));
    }
}

internal sealed class ExplorerPathHistory
{
    private readonly object _gate = new();
    private long _order;
    private string _path = "";
    internal string LastPath { get { lock (_gate) return _path; } }
    internal void Begin(long order) { lock (_gate) if (order > _order) _order = order; }
    internal void Observe(long order, string path)
    {
        if (string.IsNullOrEmpty(path)) return;
        lock (_gate) { if (order < _order) return; _order = order; _path = path; }
    }
}
