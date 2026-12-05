using System.Globalization;
using System.IO;
using Clockwork.I18n;

namespace Clockwork.Core;

public sealed record ActionProcessQuery(string Name, int? Pid = null);
public sealed record ActionProcessMainWindow(long Handle, string Title);
public interface IActionProcessLease : IDisposable
{
    int Id { get; }
    string ReadPath();
    DateTime ReadStartTime();
    ActionProcessMainWindow ReadMainWindow();
}
public interface IActionProcessSource : IDisposable
{
    IReadOnlyList<int> Find(ActionProcessQuery query);
    int? ForegroundPid();
    IActionProcessLease Open(int pid, string expectedName);
}

public static class ActionProcessInformation
{
    public const string CheckKey = "sys:checkProcessExists", ActiveKey = "sys:getActiveProcessInfo";
    public static bool IsModule(string key) => key is CheckKey or ActiveKey;
    public static readonly ActionModule CheckModule = new(CheckKey, "Flow_ProcessCheck", [
        new("process", ActionValueType.Text, "Flow_ProcessQuery", Required: true), new("stopIfFail", ActionValueType.Boolean, "Flow_StopIfFail", "true"),
    ], [new("isSuccess", ActionValueType.Boolean, "Flow_Success"), new("isExists", ActionValueType.Boolean, "Flow_ProcessExists"),
        new("pid", ActionValueType.Integer, "Flow_InfoPid"), new("pidList", ActionValueType.List, "Flow_ProcessIds"),
        new("path", ActionValueType.Text, "Flow_InfoPath"), new("mainWinHandle", ActionValueType.Integer, "Flow_WindowHandle"),
        new("mainwinTitle", ActionValueType.Text, "Flow_WaitTitle"), new("startTime", ActionValueType.DateTime, "Flow_ProcessStartTime")]);
    public static readonly ActionModule ActiveModule = new(ActiveKey, "Flow_ProcessActive", [new("stopIfFail", ActionValueType.Boolean, "Flow_StopIfFail", "true")],
        [new("isSuccess", ActionValueType.Boolean, "Flow_Success"), new("path", ActionValueType.Text, "Flow_InfoPath"),
         new("procName", ActionValueType.Text, "Ed_Process"), new("pid", ActionValueType.Integer, "Flow_InfoPid")]);
    public static ActionProcessQuery Query(string value)
    {
        value = value.Trim();
        if (value.Length == 0 || value.Length > 260 || value.Any(char.IsControl) || value.IndexOfAny(['\\', '/', ':', '"', '*', '?']) >= 0) throw ActionModules.Invalid("process");
        if (value.All(char.IsAsciiDigit)) return int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out int pid)
            ? new("", pid) : throw ActionModules.Invalid("process");
        string name = Name(value); if (name.Length == 0 || (value[0] is '+' or '-') && value[1..].All(char.IsAsciiDigit)) throw ActionModules.Invalid("process");
        return new(name);
    }
    public static void Validate(ActionProcessQuery query)
    {
        if (query.Pid is { } pid) { if (pid < 0 || query.Name != "") throw ActionModules.Invalid("process"); }
        else if (string.IsNullOrWhiteSpace(query.Name) || query.Name.Length > 260 || query.Name.Equals(".exe", StringComparison.OrdinalIgnoreCase)
            || query.Name.Any(char.IsControl) || query.Name.IndexOfAny(['\\', '/', ':', '"', '*', '?']) >= 0) throw ActionModules.Invalid("process");
    }
    public static string Name(string path)
    {
        string name = Path.GetFileName(path); return name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? name[..^4] : name;
    }
    public static ActionModuleResult Execute(bool active, ActionProcessQuery? query, Func<IActionProcessSource>? create, Func<bool> cancelled)
    {
        void Check() { if (cancelled()) throw new OperationCanceledException(); }
        var outputs = new Dictionary<string, object> { ["isSuccess"] = false }; var errors = new List<string>();
        try {
            Check();
            if (!active) { if (query == null) throw ActionModules.Invalid("process"); Validate(query); }
            if (active) query = null;
            using var source = create?.Invoke() ?? throw new InvalidOperationException(Strings.Get("Flow_OpUnavailable")); Check();
            int[] ids;
            if (active) { int? pid = source.ForegroundPid(); if (pid is not > 0) throw new InvalidOperationException(Strings.Get("Flow_ProcessUnavailable")); ids = [pid.Value]; }
            else {
                var found = source.Find(query!); Check();
                if (found == null || found.Count > 65536 || found.Any(id => id < 0) || found.Distinct().Count() != found.Count || query!.Pid is { } specified && found.Any(id => id != specified)) throw ActionModules.Invalid("pidList");
                ids = found.ToArray(); outputs["isExists"] = ids.Length > 0; outputs["pidList"] = ids.Select(id => (object)(long)id).ToList();
            }
            Check();
            if (ids.Length > 0) {
                int id = ids[0]; outputs["pid"] = (long)id;
                using var process = source.Open(id, query?.Name ?? ""); Check();
                if (process.Id != id) throw ActionModules.Invalid("pid");
                void Read(string field, Func<object> read) {
                    Check(); try { object value = read(); Check(); outputs[field] = value; }
                    catch (OperationCanceledException) when (cancelled()) { throw; }
                    catch (Exception error) { errors.Add(field + ": " + error.Message); }
                }
                bool mismatch = false;
                Read("path", () => {
                    string path = process.ReadPath();
                    if (string.IsNullOrEmpty(path) || path.Length > 32768 || path.Contains('\0') || !Path.IsPathFullyQualified(path)) throw ActionModules.Invalid("path");
                    if (query?.Name.Length > 0 && !Name(path).Equals(query.Name, StringComparison.OrdinalIgnoreCase)) { mismatch = true; throw new InvalidOperationException(Strings.Get("Flow_ProcessUnavailable")); }
                    return path;
                });
                if (mismatch) throw new InvalidOperationException(Strings.Get("Flow_ProcessUnavailable"));
                if (active) { if (outputs.TryGetValue("path", out var path)) outputs["procName"] = Name((string)path); }
                else {
                    Read("startTime", () => process.ReadStartTime());
                    Check();
                    try {
                        var window = process.ReadMainWindow(); Check();
                        if (window == null || window.Handle < 0 || window.Title == null || window.Title.Length > 1048576 || window.Title.Contains('\0') || window.Handle == 0 && window.Title.Length != 0) throw ActionModules.Invalid("mainWinHandle");
                        outputs["mainWinHandle"] = window.Handle; outputs["mainwinTitle"] = window.Title;
                    } catch (OperationCanceledException) when (cancelled()) { throw; }
                    catch (Exception error) { errors.Add("mainWinHandle: " + error.Message); }
                }
            }
            Check();
        } catch (OperationCanceledException) when (cancelled()) { throw; }
        catch (Exception error) { errors.Add(error.Message); }
        Check(); bool success = errors.Count == 0; outputs["isSuccess"] = success;
        return new(success, outputs, success ? null : string.Join("\n", errors));
    }
}
