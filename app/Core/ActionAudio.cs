using System.IO;
using Clockwork.I18n;

namespace Clockwork.Core;

public sealed record ActionAudioRequest(string Operation, string Id, string Mute, double Volume, bool ReturnAll, IReadOnlySet<string> Outputs)
{
    public bool Wants(string field) => Outputs.Contains(field);
    public bool WantsRaw => Wants(ActionAudio.IsList(Operation) ? "deviceObjectList" : "deviceObject");
}
public sealed record ActionAudioDevice(string Id, string Name, string State, string Icon = "", bool? Mute = null, double? Volume = null, double? Peak = null);

public sealed class ActionAudioRaw(object value, IReadOnlyList<IDisposable> owned) : IDisposable
{
    private IReadOnlyList<IDisposable> _owned = owned.ToArray();
    public object Value { get; } = value;
    internal void Transfer() => _owned = [];
    public void Dispose()
    {
        var resources = _owned; _owned = [];
        List<Exception>? failures = null;
        foreach (var resource in resources.Reverse()) try { resource.Dispose(); } catch (Exception error) { (failures ??= []).Add(error); }
        if (failures != null) throw new AggregateException(failures);
    }
}
public sealed record ActionAudioReply(bool Success, IReadOnlyList<ActionAudioDevice> Devices, string? Error = null, ActionAudioRaw? Raw = null) : IDisposable
{
    public void Dispose() => Raw?.Dispose();
}

public static class ActionAudio
{
    public const string Key = "sys:audioControl";
    public static readonly string[] Operations = ["GetOutputDeviceList", "GetOutputDefaultDevice", "GetInputDeviceList", "GetInputDefaultDevice", "GetDeviceById", "SetDefaultDeviceById", "SetDeviceMute", "SetDeviceVolume"];
    public static readonly ActionModule Module = new(Key, "Flow_Audio", [
        new("operation", ActionValueType.Text, "Flow_WaitMode", "GetOutputDeviceList", Required: true),
        new("id", ActionValueType.Text, "Flow_AudioId", Required: true, AllowEmpty: true),
        new("mute", ActionValueType.Text, "Vol_mute", "true", Required: true),
        new("volume", ActionValueType.Number, "Flow_AudioVolume", "0.1", Required: true),
        new("returnAll", ActionValueType.Boolean, "Flow_AudioAll", "false"),
        new("deviceName", ActionValueType.Text, "Flow_AudioName"),
        new("stopIfFail", ActionValueType.Boolean, "Flow_StopIfFail", "true")
    ], [
        new("isSuccess", ActionValueType.Boolean, "Flow_Success"), new("deviceList", ActionValueType.List, "Flow_AudioList"),
        new("deviceId", ActionValueType.Text, "Flow_AudioId"), new("deviceName", ActionValueType.Text, "Flow_AudioName"),
        new("deviceState", ActionValueType.Text, "Flow_AudioState"), new("mute", ActionValueType.Boolean, "Vol_mute"),
        new("isPlaying", ActionValueType.Boolean, "Flow_AudioPlaying"), new("volume", ActionValueType.Number, "Flow_AudioVolume"),
        new("masterPeakValue", ActionValueType.Number, "Flow_AudioPeak"), new("deviceObject", ActionValueType.Any, "Flow_AudioObject"),
        new("deviceObjectList", ActionValueType.Any, "Flow_AudioObjects")
    ]);
    public static bool IsList(string operation) => operation is "GetOutputDeviceList" or "GetInputDeviceList";
    public static bool IsQuery(string operation) => operation is "GetOutputDefaultDevice" or "GetInputDefaultDevice" or "GetDeviceById";
    public static bool UsesInput(string operation, string field) => field is "operation" or "stopIfFail" || field switch {
        "id" => operation is "GetDeviceById" or "SetDefaultDeviceById" or "SetDeviceMute" or "SetDeviceVolume",
        "mute" => operation == "SetDeviceMute", "volume" => operation == "SetDeviceVolume", "returnAll" => IsList(operation), _ => false,
    };
    public static bool UsesOutput(string operation, string field) => field == "isSuccess" || field switch {
        "deviceList" or "deviceObjectList" => IsList(operation), "deviceId" => operation is "GetOutputDefaultDevice" or "GetInputDefaultDevice", _ => IsQuery(operation),
    };
    private static string? Fixed(ActionProgramStep step) => step.Inputs.GetValueOrDefault("operation") is { Variable.Length: 0 } input && Operations.Contains(input.Value) ? input.Value : null;
    public static bool UsesInput(ActionProgramStep step, string field) => step.Module != Key || Fixed(step) is not { } operation || UsesInput(operation, field);
    public static bool UsesOutput(ActionProgramStep step, string field) => step.Module != Key || Fixed(step) is not { } operation || UsesOutput(operation, field);
    public static (string Key, string Label)[] Choices(string field) => field switch {
        "operation" => Operations.Select(operation => (operation, "Flow_Audio_" + operation)).ToArray(),
        "mute" => [("true", "Vol_mute"), ("false", "Vol_unmute"), ("toggle", "Flow_AudioToggle")], _ => [],
    };
    public static string Operation(string value) => Operations.Contains(value) ? value : throw ActionModules.Invalid("operation");
    public static string Id(string value, string operation)
    {
        value = value.Trim();
        if (value.Length > 4096 || value.IndexOfAny(['\0', '\r', '\n']) >= 0 || value.Length == 0 && operation is "GetDeviceById" or "SetDefaultDeviceById") throw ActionModules.Invalid("id");
        return value;
    }
    public static string Mute(string value) => bool.TryParse(value, out var flag) ? flag ? "true" : "false"
        : string.Equals(value.Trim(), "toggle", StringComparison.OrdinalIgnoreCase) ? "toggle" : throw ActionModules.Invalid("mute");
    public static double Volume(double value) => double.IsFinite(value) && value is >= 0 and <= 1 ? value : throw ActionModules.Invalid("volume");

    public static ActionModuleResult Result(ActionAudioRequest request, ActionAudioReply reply)
    {
        var outputs = new Dictionary<string, object> { ["isSuccess"] = false };
        foreach (var port in Module.Outputs.Where(port => port.Key != "isSuccess" && UsesOutput(request.Operation, port.Key) && request.Wants(port.Key)))
            outputs[port.Key] = port.Type switch { ActionValueType.Text => "", ActionValueType.Boolean => false, ActionValueType.Number => 0d, ActionValueType.List => new List<object>(), _ => null! };
        string failure = reply.Error ?? Strings.Get("Flow_AudioFailed");
        if (!reply.Success) return new(false, outputs, failure);
        try
        {
            if (reply.Devices == null || reply.Devices.Count > 4096 || IsQuery(request.Operation) && reply.Devices.Count != 1) throw ActionModules.Invalid("deviceList");
            foreach (var device in reply.Devices)
                if (device == null || device.Name == null || device.State == null || device.Icon == null || string.IsNullOrEmpty(device.Id) || device.Id.Length > 4096 || device.Id.IndexOfAny(['\0', '\r', '\n', '|']) >= 0
                    || device.Name.Length > 262144 || device.State.Length > 1024 || device.Icon.Length > 32767) throw ActionModules.Invalid("deviceList");
            var values = new Dictionary<string, object> { ["isSuccess"] = true };
            foreach (string field in outputs.Keys.Where(field => field != "isSuccess"))
            {
                var device = IsQuery(request.Operation) ? reply.Devices[0] : null;
                values[field] = field switch {
                    "deviceList" => reply.Devices.Select(device => (object)Line(device)).ToList(),
                    "deviceObject" or "deviceObjectList" => reply.Raw?.Value ?? throw ActionModules.Invalid(field),
                    "deviceId" => device!.Id, "deviceName" => device!.Name, "deviceState" => device!.State,
                    "mute" => device!.Mute ?? throw ActionModules.Invalid(field),
                    "volume" => Volume(device!.Volume ?? throw ActionModules.Invalid(field)),
                    "masterPeakValue" => Volume(device!.Peak ?? throw ActionModules.Invalid(field)),
                    "isPlaying" => Volume(device!.Peak ?? throw ActionModules.Invalid(field)) > 0,
                    _ => throw ActionModules.Invalid(field),
                };
            }
            return new(true, values);
        }
        catch (Exception error) when (error is ArgumentException or InvalidOperationException or InvalidDataException) { return new(false, outputs, Strings.Get("Flow_AudioFailed") + " " + error.Message); }
    }
    private static string Line(ActionAudioDevice device)
    {
        string Display(string value) => value.Replace('\r', ' ').Replace('\n', ' ').Replace('|', '｜');
        string icon = device.Icon.Contains(']') || device.Icon.IndexOfAny(['\r', '\n', '\0']) >= 0 ? "" : device.Icon;
        return "[icon:" + icon + "]" + Display(device.Name) + "(" + Strings.Get("Flow_AudioState") + ": " + Display(device.State) + ", ID: " + device.Id + ")|" + device.Id;
    }
}
