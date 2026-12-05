using System.Data;
using Clockwork.I18n;

namespace Clockwork.Core;

public sealed record ActionMonitorDevice(string Id, string Name, string LogicalName, bool IsPrimary,
    int? X = null, int? Y = null, int? Width = null, int? Height = null,
    int? WorkX = null, int? WorkY = null, int? WorkWidth = null, int? WorkHeight = null, double? DpiX = null, double? DpiY = null);
public sealed record ActionMonitorRequest(string Operation, string Target, string ScreenId, double Brightness, long Step, bool ShowOsd);
public interface IActionMonitorBrightness : IDisposable
{
    double Read();
    double Set(double percentage);
}
public interface IActionMonitorSource : IDisposable
{
    IReadOnlyList<ActionMonitorDevice> Devices { get; }
    string? MouseLogicalName { get; }
    IActionMonitorBrightness Open(ActionMonitorDevice device);
}

public static class ActionMonitor
{
    public const string Key = "sys:monitor";
    public static readonly string[] Operations = ["get", "set", "increase", "decrease", "listMonitors", "getMonitor", "showBrightnessOsd"];
    public static readonly string[] Targets = ["mouse", "primary", "specified", "all"];
    public static readonly ActionModule Module = new(Key, "Flow_Monitor", [
        new("operation", ActionValueType.Text, "Flow_WaitMode", "get", Required: true),
        new("target", ActionValueType.Text, "Flow_MonitorTarget", "mouse"), new("screenId", ActionValueType.Text, "Flow_MonitorId", Required: true, AllowEmpty: true),
        new("targetBrightness", ActionValueType.Number, "Flow_MonitorBrightness", "50.0"), new("step", ActionValueType.Integer, "Flow_MonitorStep", "5"),
        new("showOsd", ActionValueType.Boolean, "Flow_MonitorOsd", "false"), new("stopIfFail", ActionValueType.Boolean, "Flow_StopIfFail", "true")
    ], [new("brightness", ActionValueType.Number, "Flow_MonitorBrightness"), new("screenId", ActionValueType.Text, "Flow_MonitorId"),
        new("results", ActionValueType.Table, "Flow_MonitorResults"), new("isSuccess", ActionValueType.Boolean, "Flow_Success"), new("errMessage", ActionValueType.Text, "Flow_GroupError")]);
    public static bool Modifies(string operation) => operation is "set" or "increase" or "decrease";
    public static bool Info(string operation) => operation is "listMonitors" or "getMonitor";
    public static bool UsesInput(string operation, string target, string field) => field is "operation" or "stopIfFail" || field switch {
        "target" => operation != "listMonitors", "screenId" => operation != "listMonitors" && target == "specified",
        "targetBrightness" => operation == "set", "step" => operation is "increase" or "decrease", "showOsd" => Modifies(operation), _ => false,
    };
    public static bool UsesOutput(string operation, string target, string field) => field switch {
        "brightness" => !Info(operation) && target != "all", "screenId" => operation != "listMonitors" && target != "all", _ => true,
    };
    private static string? Fixed(ActionProgramStep step, string field, string[] options)
    {
        var binding = step.Inputs.GetValueOrDefault(field); string value = binding?.Value ?? (field == "operation" ? "get" : "mouse");
        return binding?.Variable.Length > 0 || !options.Contains(value) ? null : value;
    }
    public static bool UsesInput(ActionProgramStep step, string field) => step.Module != Key || Fixed(step, "operation", Operations) is not { } op
        || (field == "screenId" && op != "listMonitors" && Fixed(step, "target", Targets) == null) || UsesInput(op, Fixed(step, "target", Targets) ?? "", field);
    public static bool UsesOutput(ActionProgramStep step, string field) => step.Module != Key || Fixed(step, "operation", Operations) is not { } op
        || (op != "listMonitors" && field != "brightness" && Fixed(step, "target", Targets) == null)
        || (op is not ("listMonitors" or "getMonitor") && Fixed(step, "target", Targets) == null) || UsesOutput(op, Fixed(step, "target", Targets) ?? "all", field);
    public static (string Key, string Label)[] Choices(string field) => field switch {
        "operation" => Operations.Select(op => (op, "Flow_Monitor_" + op)).ToArray(), "target" => Targets.Select(target => (target, "Flow_Monitor_" + target)).ToArray(), _ => [],
    };
    public static string Operation(string op) => Operations.Contains(op) ? op : throw ActionModules.Invalid("operation");
    public static string Target(string target) => Targets.Contains(target) ? target : throw ActionModules.Invalid("target");
    public static string Id(string value) => !string.IsNullOrWhiteSpace(value) && value.Length <= 4096 && value.IndexOfAny(['\0', '\r', '\n']) < 0 ? value : throw ActionModules.Invalid("screenId");
    public static double Percentage(double value) => double.IsFinite(value) ? Math.Clamp(value, 0, 100) : throw ActionModules.Invalid("targetBrightness");
    private static double ReadValue(double value) => double.IsFinite(value) && value is >= 0 and <= 100 ? value : throw ActionModules.Invalid("brightness");
    public static long Amount(long value) => value is >= 1 and <= 100 ? value : throw ActionModules.Invalid("step");
    public static DataTable Table(bool info)
    {
        var table = new DataTable("results") { Locale = System.Globalization.CultureInfo.InvariantCulture };
        void Column(string name, Type type) => table.Columns.Add(name, type);
        Column("screenId", typeof(string)); Column("displayName", typeof(string));
        if (info) {
            Column("logicalName", typeof(string)); Column("isPrimary", typeof(bool));
            foreach (string field in new[] { "x", "y", "width", "height", "workX", "workY", "workWidth", "workHeight" }) Column(field, typeof(int));
            Column("dpiX", typeof(double)); Column("dpiY", typeof(double));
        } else { Column("previousBrightness", typeof(double)); Column("targetBrightness", typeof(double)); Column("brightness", typeof(double)); Column("status", typeof(string)); Column("message", typeof(string)); }
        return table;
    }
    public static IReadOnlyList<ActionMonitorDevice> Select(IActionMonitorSource source, ActionMonitorRequest request)
    {
        var devices = source.Devices;
        bool Dpi(double? value) => value == null || double.IsFinite(value.Value) && value > 0;
        if (devices == null || devices.Count > 256 || devices.Any(d => d == null || string.IsNullOrEmpty(d.Id) || d.Id.Length > 4096 || d.Id.IndexOfAny(['\0', '\r', '\n']) >= 0
            || d.Name == null || d.Name.Length > 262144 || string.IsNullOrEmpty(d.LogicalName) || d.LogicalName.Length > 4096 || !Dpi(d.DpiX) || !Dpi(d.DpiY))
            || devices.Select(d => d.Id).Distinct(StringComparer.Ordinal).Count() != devices.Count) throw ActionModules.Invalid("results");
        if (request.Operation == "listMonitors" || request.Target == "all") return devices.ToArray();
        var matches = devices.Where(d => request.Target switch { "primary" => d.IsPrimary, "mouse" => d.LogicalName == source.MouseLogicalName, "specified" => d.Id == request.ScreenId, _ => false }).ToArray();
        if (matches.Length != 1) throw new InvalidOperationException(Strings.Get(matches.Length == 0 ? "Flow_MonitorMissing" : "Flow_MonitorAmbiguous"));
        return matches;
    }
    public static ActionModuleResult Execute(ActionMonitorRequest request, Func<IActionMonitorSource>? create, Func<bool> cancelled,
        Action<ActionMonitorOsdRequest>? showOsd = null)
    {
        void Check() { if (cancelled()) throw new OperationCanceledException(); }
        var results = Table(Info(request.Operation)); var outputs = new Dictionary<string, object> { ["results"] = results, ["isSuccess"] = false, ["errMessage"] = "" };
        bool osd = Modifies(request.Operation) && request.ShowOsd || request.Operation == "showBrightnessOsd";
        try {
            Check(); Operation(request.Operation); if (request.Operation != "listMonitors") Target(request.Target);
            if (request.Operation != "listMonitors" && request.Target == "specified") Id(request.ScreenId);
            if (request.Operation == "set") Percentage(request.Brightness);
            if (request.Operation is "increase" or "decrease") Amount(request.Step);
            using var source = create?.Invoke() ?? throw new InvalidOperationException(Strings.Get("Flow_OpUnavailable")); Check();
            var selected = Select(source, request); if (selected.Count == 0) throw new InvalidOperationException(Strings.Get("Flow_MonitorMissing"));
            if (selected.Count == 1 && UsesOutput(request.Operation, request.Target, "screenId")) outputs["screenId"] = selected[0].Id;
            if (osd && showOsd == null) throw new NotSupportedException(Strings.Get("Flow_MonitorOsdUnavailable"));
            var placement = osd ? selected.Count == 1 ? selected[0] : source.Devices.FirstOrDefault(device => device.LogicalName == source.MouseLogicalName) : null;
            if (osd && placement == null) throw new InvalidOperationException(Strings.Get("Flow_MonitorMissing"));
            var osdItems = new List<ActionMonitorOsdItem>();
            var failures = new List<string>();
            foreach (var device in selected) {
                Check();
                if (Info(request.Operation)) {
                    object V(object? value) => value ?? DBNull.Value;
                    results.Rows.Add(device.Id, device.Name, device.LogicalName, device.IsPrimary, V(device.X), V(device.Y), V(device.Width), V(device.Height), V(device.WorkX), V(device.WorkY), V(device.WorkWidth), V(device.WorkHeight), V(device.DpiX), V(device.DpiY));
                    continue;
                }
                double? previous = null, target = null, current = null; string error = "";
                try {
                    using var brightness = source.Open(device); Check(); previous = ReadValue(brightness.Read()); Check(); current = previous;
                    if (Modifies(request.Operation)) { target = Percentage(request.Operation == "set" ? request.Brightness : previous.Value + (request.Operation == "increase" ? request.Step : -request.Step)); current = null; Check(); current = ReadValue(brightness.Set(target.Value)); Check(); }
                } catch (OperationCanceledException) when (cancelled()) { throw; }
                catch (Exception failure) { error = failure.Message; failures.Add(device.Name + ": " + error); }
                object N(double? value) => value is { } number ? number : DBNull.Value;
                results.Rows.Add(device.Id, device.Name, N(previous), N(target), N(current), error.Length == 0 ? "success" : "error", error);
                if (osd) osdItems.Add(new(device, current, error));
                if (current is { } actual && UsesOutput(request.Operation, request.Target, "brightness")) outputs["brightness"] = actual;
            }
            Check();
            if (osd) showOsd!(new(osdItems.ToArray(), placement!));
            Check(); outputs["isSuccess"] = failures.Count == 0; outputs["errMessage"] = string.Join("\n", failures);
            return new(failures.Count == 0, outputs, failures.Count == 0 ? null : (string)outputs["errMessage"]);
        } catch (OperationCanceledException) when (cancelled()) { results.Dispose(); throw; }
        catch (Exception failure) { outputs["isSuccess"] = false; outputs["errMessage"] = failure.Message; return new(false, outputs, failure.Message); }
    }
}
