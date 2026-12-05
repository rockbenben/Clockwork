using System.IO;
using System.Net;
using System.Text;
using System.Text.Json;
using Clockwork.I18n;

namespace Clockwork.Core;

public sealed record ActionNotificationCommand(string Operation, string Data = "", string Action = "")
{
    internal ActionInputScriptPlan? InputScript { get; init; }
    internal bool TargetsSource => Action == "_this_";

    internal ActionDefinition[] FindTargets(ActionLibraryDocument document, string? sourceId)
    {
        string? identifier = TargetsSource ? sourceId : Action;
        var byId = document.Actions.Where(action => action.Id == identifier).ToArray();
        // A notification can outlive its source. Only an explicitly named target may fall back to a title.
        return TargetsSource || byId.Length > 0 ? byId : document.Actions.Where(action => action.Name == identifier).ToArray();
    }
}
public sealed record ActionNotificationButton(string Title, ActionNotificationCommand Command);
public sealed record ActionNotificationClick(IReadOnlyList<ActionNotificationCommand> Card, IReadOnlyList<ActionNotificationButton> Buttons);
public sealed record ActionNotificationRequest(string Type, string Message, string Title, string Placement, int MaxLines,
    int DurationSeconds, bool ShowTime, string Duplicate, ActionNotificationClick Click, string SourceActionId = "");

public static class ActionNotification
{
    public const string Key = "sys:notify";
    public static readonly string[] Types = ["Success", "Info", "Warning", "Error", "WindowsToast"];
    public static readonly string[] Placements = ["BottomCenter", "TopLeft", "TopCenter", "TopRight", "BottomLeft", "BottomRight", "FixedBottomCenter"];
    public static readonly ActionModule Module = new(Key, "Flow_Notify", [
        new("type", ActionValueType.Text, "Flow_Type", "Info", Required: true),
        new("msg", ActionValueType.Text, "Flow_Message"), new("title", ActionValueType.Text, "Flow_MsgTitle"),
        new("placement", ActionValueType.Text, "Flow_WaitLocation", "BottomCenter", Required: true),
        new("maxLines", ActionValueType.Integer, "Flow_NotifyMaxLines", "0", Required: true),
        new("durationSeconds", ActionValueType.Integer, "Flow_NotifyDuration", "0"),
        new("showTime", ActionValueType.Boolean, "Flow_NotifyTime", "false"),
        new("duplicate", ActionValueType.Text, "Flow_NotifyDuplicate"), new("clickAction", ActionValueType.Text, "Flow_NotifyClick")
    ], []);
    internal static string DefaultPlacement(string placement)
        => placement != "BottomCenter" && Placements.Contains(placement) ? placement : "FixedBottomCenter";

    public static bool UsesInput(ActionProgramStep step, string key) => step.Module != Key
        || step.Inputs.GetValueOrDefault("type") is not { Variable.Length: 0, Value: "WindowsToast" }
        || key is not ("placement" or "durationSeconds" or "showTime" or "duplicate");
    public static (string Key, string Label)[] Choices(string field) => field == "type" ? [
        ("Success", "Flow_Success"), ("Info", "Flow_MsgIcon_Information"), ("Warning", "Flow_MsgIcon_Warning"),
        ("Error", "Flow_MsgIcon_Error"), ("WindowsToast", "Flow_NotifyWindows")]
        : field == "placement" ? Placements.Select(p => (p, p == "BottomCenter" ? "Flow_NotifyDefault" : "Flow_Wait_" + (p == "FixedBottomCenter" ? "BottomCenter" : p))).ToArray() : [];
    public static string Type(string value)
    {
        if (!Types.Contains(value)) throw ActionModules.Invalid("type");
        if (value == "WindowsToast") throw new NotSupportedException(Strings.Get("Flow_OpUnavailable") + " WindowsToast");
        return value;
    }
    public static string Placement(string value) => Placements.Contains(value) ? value : throw ActionModules.Invalid("placement");
    public static string Text(string value, string field) => value.Length <= 262144 ? value : throw ActionModules.Invalid(field);
    public static int Lines(long value) => value is >= 0 and <= int.MaxValue ? (int)value : throw ActionModules.Invalid("maxLines");
    public static int Duration(long value) => value is >= -1 and <= 30 ? (int)value : throw ActionModules.Invalid("durationSeconds");
    public static (string Mode, string Id) Duplicate(string value)
    {
        if (value.Length > 1024) throw ActionModules.Invalid("duplicate");
        if (value.Length == 0) return ("new", "");
        int colon = value.IndexOf(':');
        bool prefixed = colon >= 0 && value[..colon] is "replace" or "count" or "ignore";
        string mode = prefixed ? value[..colon] : "replace", id = prefixed ? value[(colon + 1)..] : value;
        return mode is "replace" or "count" or "ignore" && !string.IsNullOrWhiteSpace(id) ? (mode, id) : throw ActionModules.Invalid("duplicate");
    }
    public static string VisibleMessage(string value, int maxLines)
    {
        if (maxLines == 0) return value;
        int lines = 1;
        for (int i = 0; i < value.Length; i++)
            if (value[i] is '\r' or '\n')
            {
                if (lines++ >= maxLines) return value[..i];
                if (value[i] == '\r' && i + 1 < value.Length && value[i + 1] == '\n') i++;
            }
        return value;
    }
    public static int Milliseconds(ActionNotificationRequest request, int defaultSeconds)
    {
        if (defaultSeconds is < 0 or > 30) throw ActionModules.Invalid("durationSeconds");
        if (request.DurationSeconds == -1) return 0;
        if (request.DurationSeconds > 0) return request.DurationSeconds * 1000;
        int seconds = defaultSeconds == 0 ? Math.Clamp(3 + request.Message.Length / 40, 3, 30) : defaultSeconds;
        return Math.Max(request.Click.Buttons.Count > 0 ? 10 : 1, seconds) * 1000;
    }
    public static ActionNotificationClick Click(string value, string message)
    {
        if (value.Length > 65536) throw ActionModules.Invalid("clickAction");
        if (string.IsNullOrWhiteSpace(value)) return new([new("copy", message)], []);
        var lines = value.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');
        if (lines[0].Trim() is not ("@button" or "@buttons"))
        {
            var commands = lines.Where(l => !string.IsNullOrWhiteSpace(l)).Select(l => Command("run", l.Trim(), "")).ToArray();
            if (commands.Length > 64) throw ActionModules.Invalid("clickAction");
            return new(commands, []);
        }
        string body = string.Join('\n', lines.Skip(1)).Trim();
        var buttons = new List<ActionNotificationButton>();
        if (body.StartsWith('['))
        {
            try
            {
                using var json = JsonDocument.Parse(body, new() { MaxDepth = 8 });
                if (json.RootElement.ValueKind != JsonValueKind.Array) throw ActionModules.Invalid("clickAction");
                foreach (var item in json.RootElement.EnumerateArray())
                {
                    if (item.ValueKind != JsonValueKind.Object) throw ActionModules.Invalid("clickAction");
                    var fields = new Dictionary<string,string>(StringComparer.Ordinal);
                    foreach (var property in item.EnumerateObject())
                        if (property.Name is not ("Title" or "Operation" or "Data" or "Action") || property.Value.ValueKind != JsonValueKind.String
                            || !fields.TryAdd(property.Name, property.Value.GetString()!)) throw ActionModules.Invalid("clickAction");
                    buttons.Add(new(fields.GetValueOrDefault("Title", ""), Command(fields.GetValueOrDefault("Operation", ""), fields.GetValueOrDefault("Data", ""), fields.GetValueOrDefault("Action", ""))));
                }
            }
            catch (JsonException error) { throw new InvalidDataException(Strings.Get("Input_Invalid") + " clickAction", error); }
        }
        else foreach (string line in body.Split('\n').Where(l => !string.IsNullOrWhiteSpace(l)))
        {
            int bar = line.IndexOf('|'); if (bar <= 0) throw ActionModules.Invalid("clickAction");
            var fields = new Dictionary<string,string>(StringComparer.Ordinal);
            foreach (string pair in line[(bar + 1)..].Split('&'))
            {
                int at = pair.IndexOf('='); if (at <= 0) throw ActionModules.Invalid("clickAction");
                string name = Decode(pair[..at]);
                if (name is not ("operation" or "data" or "action") || !fields.TryAdd(name, Decode(pair[(at + 1)..]))) throw ActionModules.Invalid("clickAction");
            }
            buttons.Add(new(line[..bar].Trim(), Command(fields.GetValueOrDefault("operation", ""), fields.GetValueOrDefault("data", ""), fields.GetValueOrDefault("action", ""))));
        }
        if (buttons.Count is < 1 or > 2 || buttons.Any(b => string.IsNullOrWhiteSpace(b.Title))) throw ActionModules.Invalid("clickAction");
        return new([], buttons.AsReadOnly());
    }
    private static ActionNotificationCommand Command(string operation, string data, string action)
    {
        if (operation is not ("none" or "copy" or "open" or "run" or "action" or "paste" or "inputtext" or "sendkeys" or "pastefile" or "pasteimage" or "selectfile" or "inputscript") || operation == "action" && string.IsNullOrWhiteSpace(action)
            || operation is "open" or "run" && (string.IsNullOrWhiteSpace(data) || data.IndexOfAny(['\r','\n']) >= 0)
            || data.Contains('\0') || action.IndexOfAny(['\r','\n','\0']) >= 0) throw ActionModules.Invalid("clickAction");
        if (operation == "sendkeys") ActionSendKeys.Validate(data);
        if (operation is "paste" or "inputtext") ActionOutputText.Content(data);
        if (operation is "pastefile" or "pasteimage" or "selectfile") FilePath(data);
        return new(operation, data, action) { InputScript = operation == "inputscript" ? ActionInputScript.Parse(data) : null };
    }
    internal static string FilePath(string data)
    {
        ActionOutputText.Content(data);
        if (!Path.IsPathFullyQualified(data) || data.IndexOfAny(['\r', '\n', '"']) >= 0) throw ActionModules.Invalid("clickAction");
        return Path.GetFullPath(data);
    }
    private static string Decode(string value)
    {
        for (int i = 0; i < value.Length; i++) if (value[i] == '%')
        { if (i + 2 >= value.Length || !Uri.IsHexDigit(value[i + 1]) || !Uri.IsHexDigit(value[i + 2])) throw ActionModules.Invalid("clickAction"); i += 2; }
        var utf8 = new UTF8Encoding(false, true); byte[] bytes = utf8.GetBytes(value.Replace('+', ' '));
        return utf8.GetString(WebUtility.UrlDecodeToBytes(bytes, 0, bytes.Length));
    }
}
