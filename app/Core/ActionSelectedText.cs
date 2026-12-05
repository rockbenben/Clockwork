using Clockwork.I18n;

namespace Clockwork.Core;

public sealed record ActionSelectedTextRequest(int WaitMs, string Format, bool WithoutClipboard);
public sealed record SelectedTextResult(bool Success, string Text, string? Error = null, string CleanHtml = "", string SourceUrl = "");

public static class ActionSelectedText
{
    public const string Key = "sys:getSelectedText";
    public static readonly string[] Formats = ["UnicodeText", "Rtf", "Html", "CommaSeparatedValue"];
    public static readonly ActionModule Module = new(Key, "Kind_copySelection", [
        new("format", ActionValueType.Text, "Flow_ClipboardFormat", "UnicodeText", Required: true),
        new("waitMs", ActionValueType.Integer, "Flow_WaitMs", "250"),
        new("tryNoClipboard", ActionValueType.Boolean, "Flow_SelectionWithoutClipboard", "false"),
        new("useActionParam", ActionValueType.Boolean, "Flow_UseActionParam", "false"),
        new("trim", ActionValueType.Boolean, "Flow_Trim", "false"),
        new("stopIfFail", ActionValueType.Boolean, "Flow_StopIfFail", "true"),
    ], [new("isSuccess", ActionValueType.Boolean, "Flow_Success"), new("output", ActionValueType.Text, "Flow_Text"),
        new("cleanHtml", ActionValueType.Text, "Flow_ClipboardFragment"), new("outputEncoded", ActionValueType.Text, "Flow_Encoded"),
        new("url", ActionValueType.Text, "Flow_ClipboardSourceUrl")]);
    public static (string Key, string Label)[] Choices(string key) => key == "format" ? Formats.Select(f => (f, "Flow_ClipFormat_" + f)).ToArray() : [];
    public static string Format(string value) => Formats.Contains(value) ? value : throw ActionModules.Invalid("format");
    public static bool UsesOutput(ActionProgramStep step, string key)
    {
        if (step.Module != Key || key != "cleanHtml") return true;
        var binding = step.Inputs.GetValueOrDefault("format"); string value = binding?.Value ?? "UnicodeText";
        return binding?.Variable.Length > 0 || !Formats.Contains(value) || value == "Html";
    }
    public static ActionModuleResult Execute(Func<string, object> input, Func<ActionSelectedTextRequest, Func<bool>, SelectedTextResult> read,
        string parameter, Func<bool> cancelled)
    {
        void Check() { if (cancelled()) throw new OperationCanceledException(); }
        Check(); string format = Format((string)input("format"));
        bool useParameter = (bool)input("useActionParam") && parameter.Length > 0;
        bool trim = (bool)input("trim"); SelectedTextResult selected;
        if (useParameter) selected = new(true, parameter);
        else
        {
            bool withoutClipboard = (bool)input("tryNoClipboard");
            int wait = withoutClipboard ? 0 : checked((int)(long)input("waitMs"));
            if (wait < 0) throw ActionModules.Invalid("waitMs");
            Check();
            try { selected = read(new(wait, format, withoutClipboard), cancelled); }
            catch (OperationCanceledException) { throw; }
            catch (Exception error) { selected = new(false, "", error.Message); }
        }
        Check(); string text = selected.Success ? selected.Text : "";
        string fragment = selected.Success ? selected.CleanHtml : "";
        if (trim) { text = text.Trim(); fragment = fragment.Trim(); }
        var outputs = new Dictionary<string, object> { ["isSuccess"] = selected.Success, ["output"] = text,
            ["outputEncoded"] = Uri.EscapeDataString(text), ["url"] = selected.Success ? selected.SourceUrl : "" };
        if (format == "Html") outputs["cleanHtml"] = fragment;
        Check(); return new(selected.Success, outputs, selected.Success ? null : selected.Error ?? Strings.Get("Flow_SelectionFailed"));
    }
}
