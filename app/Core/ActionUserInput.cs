using System.Globalization;
using System.Text.RegularExpressions;
using Clockwork.I18n;

namespace Clockwork.Core;

public sealed record ActionUserInputRequest(string Type, string Prompt, string DefaultValue, string TextTools,
    string ExtraSettings, string Pattern, bool Required, string Location, bool RestoreFocus, bool CloseOnDeactivated,
    bool SubmitWithReturn, string FontFamily, double FontSize, string ImeState, string Help, bool TopMost,
    string Title, CultureInfo Culture)
{
    public Func<ActionTextToolCall,Func<bool>,ActionTextToolResult>? RunTool { get; init; }
    public Func<IReadOnlyList<ActionSelectItem>>? SelectableActions { get; init; }
    public object? Owner { get; init; }
}
public sealed record ActionUserInputReply(bool Accepted, string Text = "");

public static class ActionUserInput
{
    public const string Key = "sys:userInput";
    public static readonly string[] Types = ["text", "multiline", "number", "date_time"];
    public static readonly string[] ImeStates = ["NO_CONTROL", "ON", "OFF"];
    public static readonly string[] Locations = ActionWaitWindow.Locations.Where(v => v != "LastPosition").ToArray();
    public static readonly ActionModule Module = new(Key, "Flow_UserInput", [
        new("type", ActionValueType.Text, "Flow_Type", "text", Required: true),
        new("prompt", ActionValueType.Text, "Flow_WaitPrompt", "请输入内容", Required: true),
        new("defaultValue", ActionValueType.Text, "Ed_AskDefault"),
        new("texttools", ActionValueType.Text, "Flow_InputTools"),
        new("extraSettings", ActionValueType.Text, "Flow_InputExtra"),
        new("pattern", ActionValueType.Text, "Flow_InputPattern"),
        new("isRequired", ActionValueType.Boolean, "Flow_InputRequired", "false"),
        new("winLocation", ActionValueType.Text, "Flow_WaitLocation", "CenterScreen"),
        new("restoreFocus", ActionValueType.Boolean, "Flow_MsgRestore", "true"),
        new("closeOnDeactivated", ActionValueType.Boolean, "Flow_InputDeactivate", "false"),
        new("submitWithReturn", ActionValueType.Boolean, "Flow_InputReturn", "false"),
        new("fontfamily", ActionValueType.Text, "Flow_KeyFont"),
        new("fontsize", ActionValueType.Number, "Flow_WaitFontSize", "14.0", Required: true),
        new("imeState", ActionValueType.Text, "Flow_InputIme", "NO_CONTROL"),
        new("help", ActionValueType.Text, "Flow_WaitHelp"),
        new("topMost", ActionValueType.Boolean, "Flow_InputTopMost", "false"),
        new("stopIfFail", ActionValueType.Boolean, "Flow_StopIfFail", "true")
    ], [new("isSuccess", ActionValueType.Boolean, "Flow_Success"), new("textValue", ActionValueType.Text, "Flow_TextResult"),
        new("numberValue", ActionValueType.Number, "Flow_Number"), new("datetimeValue", ActionValueType.DateTime, "Flow_DateTime"),
        new("isEmpty", ActionValueType.Boolean, "Flow_InputEmpty")]);
    public static string Type(string value) => Types.Contains(value) ? value : throw ActionModules.Invalid("type");
    public static string Location(string value) => Locations.Contains(value) ? value : throw ActionModules.Invalid("winLocation");
    public static string Ime(string value) => ImeStates.Contains(value) ? value : throw ActionModules.Invalid("imeState");
    public static double FontSize(double value) => double.IsFinite(value) && value is >= 1 and <= 256 ? value : throw ActionModules.Invalid("fontsize");
    public static string Pattern(string value)
    {
        if (value.Length > 65536) throw ActionModules.Invalid("pattern");
        if (value.Length > 0) _ = new Regex(value, RegexOptions.None, TimeSpan.FromSeconds(1));
        return value;
    }
    public static string Text(string value, string field) => value.Length <= 262144 ? value : throw ActionModules.Invalid(field);
    internal static string DefaultValue(string type, object value, CultureInfo culture) => type switch
    {
        "date_time" when value is DateTime date => date.ToString("O", CultureInfo.InvariantCulture),
        "number" when value is byte or sbyte or short or ushort or int or uint or long or ulong or float or double or decimal => Convert.ToString(value, culture)!,
        _ => (string)ActionParameters.ConvertValue(value, ActionValueType.Text)
    };
    private static string? FixedType(ActionProgramStep step)
    {
        var value = step.Inputs.GetValueOrDefault("type");
        return value?.Variable.Length == 0 && Types.Contains(value.Value) ? value.Value : null;
    }
    public static bool UsesInput(ActionProgramStep step, string key) => step.Module != Key || FixedType(step) is not { } type || key switch
    {
        "texttools" or "extraSettings" or "imeState" => type is "text" or "multiline",
        "pattern" or "fontfamily" or "fontsize" => type != "date_time",
        "submitWithReturn" => type == "multiline", _ => true
    };
    public static bool UsesOutput(ActionProgramStep step, string key) => step.Module != Key || FixedType(step) is not { } type || key switch
    { "numberValue" => type == "number", "datetimeValue" => type == "date_time", _ => true };
    public static (string Key, string Label)[] Choices(string key) => (key switch { "type" => Types, "imeState" => ImeStates, "winLocation" => Locations, _ => [] })
        .Select(v => (v, key == "winLocation" ? "Flow_Wait_" + v : "Flow_Input_" + v)).ToArray();

    public static string? Validate(ActionUserInputRequest request, string text)
    {
        if (text.Length > 262144) return Strings.Get("Input_Invalid");
        if (request.Required && string.IsNullOrWhiteSpace(text)) return Strings.Get("Flow_InputRequiredError");
        if (text.Length == 0) return null;
        if (request.Type == "number" && !Number(text, request.Culture, out _)) return Strings.Get("Flow_InputNumberError");
        if (request.Type == "date_time" && !TryDate(text, request.Culture, out _)) return Strings.Get("Flow_InputDateError");
        if (request.Pattern.Length > 0)
        {
            try { if (!Regex.IsMatch(text, request.Pattern, RegexOptions.None, TimeSpan.FromSeconds(1))) return Strings.Get("Flow_InputPatternError"); }
            catch (RegexMatchTimeoutException) { return Strings.Get("Flow_InputPatternError"); }
        }
        return null;
    }
    private static bool Number(string text, CultureInfo culture, out double value)
        => double.TryParse(text, NumberStyles.Float | NumberStyles.AllowThousands, culture, out value) && double.IsFinite(value);
    internal static bool TryDate(string text, CultureInfo culture, out DateTime value)
        => DateTime.TryParseExact(text, ["O", "yyyy-MM-dd", "yyyy-MM-dd HH:mm:ss", "yyyy-MM-dd'T'HH:mm:ss"], CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out value)
            || DateTime.TryParse(text, culture, DateTimeStyles.AllowWhiteSpaces, out value);
    public static Dictionary<string, object> Outputs(ActionUserInputRequest request, ActionUserInputReply reply)
    {
        string text = reply.Accepted ? reply.Text : "";
        if (reply.Accepted && Validate(request, text) is { } error) throw new InvalidOperationException(error);
        var values = new Dictionary<string, object> { ["isSuccess"] = reply.Accepted, ["textValue"] = text, ["isEmpty"] = text.Length == 0 };
        if (request.Type == "number") { Number(text, request.Culture, out double value); values["numberValue"] = text.Length == 0 ? 0d : value; }
        if (request.Type == "date_time") { TryDate(text, request.Culture, out var value); values["datetimeValue"] = text.Length == 0 ? DateTime.MinValue : value; }
        return values;
    }
}
