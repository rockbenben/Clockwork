using System.IO;
using System.Text.RegularExpressions;
using Clockwork.I18n;

namespace Clockwork.Core;

public sealed record ActionMessageButton(string Title, string Value, string Icon = "", string Tooltip = "", char? AccessKey = null);
public sealed record ActionMessageBoxRequest(string Operation, string Message, string Title, string Icon,
    IReadOnlyList<ActionMessageButton> Buttons, string DefaultButton, bool RestoreFocus, string CloseResult)
{
    public object? Owner { get; init; }
}

public static class ActionMessageBox
{
    public const string Key = "sys:MsgBox";
    public static readonly string[] Operations = ["default", "custom"];
    public static readonly string[] Icons = ["None", "Information", "Question", "Warning", "Error"];
    public static readonly string[] ButtonSets = ["OK", "OKCancel", "YesNo"];
    public static readonly ActionModule Module = new(Key, "Flow_MsgBox", [
        new("operation", ActionValueType.Text, "Flow_WaitMode", "default", Required: true),
        new("message", ActionValueType.Text, "Flow_Message", "Hello.", Required: true),
        new("title", ActionValueType.Text, "Flow_MsgTitle", "Quicker", Required: true, AllowEmpty: true),
        new("icon", ActionValueType.Text, "Flow_MsgIcon", "Information", Required: true),
        new("customIcon", ActionValueType.Text, "Flow_MsgIcon", "Information", Required: true, AllowEmpty: true),
        new("buttons", ActionValueType.Text, "Flow_MouseButton", "OK", Required: true),
        new("customButtons", ActionValueType.Text, "Flow_MouseButton", "[fa:Regular_Check:#4caf50]是(_Y)|Yes\r\n[fa:Regular_Times:#dc3545]否(_N)|No\r\n[fa:Light_Undo:#444444]取消(_C)|Cancel", Required: true),
        new("defaultButton", ActionValueType.Text, "Flow_MsgDefault", "Yes", Required: true, AllowEmpty: true),
        new("restoreFocus", ActionValueType.Boolean, "Flow_MsgRestore", "true")
    ], [new("result", ActionValueType.Text, "Flow_MsgResult"), new("okOrYes", ActionValueType.Boolean, "Flow_MsgConfirmed")]);

    public static string Operation(string value) => Operations.Contains(value) ? value : throw ActionModules.Invalid("operation");
    public static string Icon(string value) => Icons.Contains(value) ? value : throw ActionModules.Invalid("icon");
    public static string ButtonSet(string value) => ButtonSets.Contains(value) ? value : throw ActionModules.Invalid("buttons");
    public static string Message(string value) => value.Length <= 262144 ? value : throw ActionModules.Invalid("message");
    public static bool UsesInput(ActionProgramStep step, string key)
    {
        if (step.Module != Key) return true;
        var mode = step.Inputs.GetValueOrDefault("operation");
        if (mode?.Variable.Length > 0 || !Operations.Contains(mode?.Value)) return true;
        return key switch { "icon" or "buttons" => mode!.Value == "default", "customIcon" or "customButtons" or "defaultButton" => mode!.Value == "custom", _ => true };
    }
    public static bool UsesOutput(ActionProgramStep step, string key)
        => step.Module != Key || key != "okOrYes" || step.Inputs.GetValueOrDefault("operation") is not { Variable.Length: 0, Value: "custom" };
    public static (string Key, string Label)[] Choices(string key) => key switch
    {
        "operation" => [("default", "Flow_MsgStandard"), ("custom", "Flow_MsgCustom")],
        "icon" => Icons.Select(v => (v, "Flow_MsgIcon_" + v)).ToArray(),
        "customIcon" => new[] { "" }.Concat(Icons.Skip(1)).Select(v => (v, "Flow_MsgIcon_" + (v.Length == 0 ? "None" : v))).ToArray(),
        "buttons" => ButtonSets.Select(v => (v, "Flow_MsgButtons_" + v)).ToArray(), _ => []
    };
    public static IReadOnlyList<ActionMessageButton> StandardButtons(string set) => ButtonSet(set) switch
    {
        "OKCancel" => [new(Strings.Get("Ed_Ok"), "OK"), new(Strings.Get("Ed_Cancel"), "Cancel")],
        "YesNo" => [new(Strings.Get("Reminder_Popup_Yes"), "Yes"), new(Strings.Get("Reminder_Popup_No"), "No")],
        _ => [new(Strings.Get("Ed_Ok"), "OK")]
    };
    public static IReadOnlyList<ActionMessageButton> ParseButtons(string text)
    {
        if (text.Length > 65536) throw ActionModules.Invalid("customButtons");
        var result = new List<ActionMessageButton>();
        using var reader = new StringReader(text);
        while (reader.ReadLine() is { } line)
        {
            if (string.IsNullOrWhiteSpace(line)) continue;
            if (result.Count == 64) throw ActionModules.Invalid("customButtons");
            int bar = line.IndexOf('|');
            string title = (bar < 0 ? line : line[..bar]).Trim(), icon = "", tooltip = "";
            if (title.StartsWith('['))
            {
                int close = title.IndexOf(']');
                if (close <= 1) throw ActionModules.Invalid("customButtons");
                icon = title[1..close]; title = title[(close + 1)..];
            }
            char? access = null;
            var shortcut = Regex.Match(title, @"\(_([^\s()])\)", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));
            if (shortcut.Success) { access = shortcut.Groups[1].Value[0]; title = title.Remove(shortcut.Index, shortcut.Length); }
            if (title.EndsWith(')') && title.LastIndexOf('(') is var start && start >= 0)
            { tooltip = title[(start + 1)..^1]; title = title[..start]; }
            title = title.Trim();
            if (title.Length == 0) throw ActionModules.Invalid("customButtons");
            result.Add(new(title, bar < 0 ? title : line[(bar + 1)..], icon, tooltip, access));
        }
        return result.Count > 0 ? result : throw ActionModules.Invalid("customButtons");
    }
    public static Dictionary<string, object> Outputs(ActionMessageBoxRequest request, string value)
    {
        if ((request.Operation == "default" || value.Length > 0) && !request.Buttons.Any(b => b.Value == value)) throw ActionModules.Invalid("result");
        var outputs = new Dictionary<string, object> { ["result"] = value };
        if (request.Operation == "default") outputs["okOrYes"] = value is "OK" or "Yes";
        return outputs;
    }
}
