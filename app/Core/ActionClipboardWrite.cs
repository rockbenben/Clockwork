using System.Windows.Media.Imaging;
using Clockwork.I18n;

namespace Clockwork.Core;

public sealed record ActionClipboardWriteRequest(string Type, string Text = "", string Html = "", BitmapSource? Image = null,
    bool FastMode = false, string CustomFormat = "", bool HideInHistory = false, byte[]? Bytes = null,
    IReadOnlyList<string>? Files = null, bool Cut = false);

public static class ActionClipboardWrite
{
    public const string Key = "sys:writeClipboard";
    public static readonly string[] Types = ["auto", "html", "text", "image", "rtf", "csv", "custom", "clear", "clearHistory"];
    public static readonly ActionModule Module = new(Key, "Flow_WriteClipboard",
        [new("type", ActionValueType.Text, "Flow_Type", "auto"), new("customFormat", ActionValueType.Text, "Flow_ClipboardCustom"),
         new("input", ActionValueType.Any, "Flow_SubprogramInput", RequireVariable: true), new("html", ActionValueType.Text, "Flow_ClipboardFragment"),
         new("text", ActionValueType.Text, "Flow_Text"), new("imageVar", ActionValueType.Image, "Flow_Image", RequireVariable: true),
         new("fastMode", ActionValueType.Boolean, "Flow_ClipboardFastImage", "false"), new("successMsg", ActionValueType.Text, "Flow_ClipboardSuccessMessage"),
         new("stopIfFail", ActionValueType.Boolean, "Flow_StopIfFail", "true")], [new("isSuccess", ActionValueType.Boolean, "Flow_Success")]);
    public static (string Key, string Label)[] Choices(string key) => key == "type" ? [
        ("auto", "Flow_ClipboardWrite_auto"), ("html", "Flow_ClipFormat_Html"), ("text", "Flow_ClipFormat_UnicodeText"),
        ("image", "Flow_Image"), ("rtf", "Flow_ClipFormat_Rtf"), ("csv", "Flow_ClipFormat_CommaSeparatedValue"),
        ("custom", "Flow_ClipFormat_Custom"), ("clear", "Flow_ClipboardWrite_clear"), ("clearHistory", "Flow_ClipboardWrite_clearHistory")] : [];
    private static string? FixedType(ActionProgramStep step)
    {
        var binding = step.Inputs.GetValueOrDefault("type"); var type = binding?.Value ?? "auto";
        return (binding == null || binding.Variable.Length == 0) && Types.Contains(type) ? type : null;
    }
    public static bool UsesInput(ActionProgramStep step, string key) => step.Module != Key || FixedType(step) is not { } type || key switch
    {
        "customFormat" => type == "custom", "input" => type == "auto", "html" => type == "html",
        "text" => type is "html" or "text" or "rtf" or "csv" or "custom", "imageVar" or "fastMode" => type == "image", _ => true,
    };

    public static ActionModuleResult Execute(Func<string, object> input, Action<ActionClipboardWriteRequest, Func<bool>> write, Func<bool> cancelled)
    {
        void Check() { if (cancelled()) throw new OperationCanceledException(); }
        Check(); string type = (string)input("type");
        object? automatic = type == "auto" ? input("input") : null;
        var image = type == "image" ? input("imageVar") : type == "auto" && ActionImages.IsImage(automatic) ? automatic : null;
        string text = type is "html" or "text" or "rtf" or "csv" or "custom" ? (string)input("text")
            : "";
        string html = type == "html" ? (string)input("html") : "", custom = type == "custom" ? (string)input("customFormat") : "";
        bool fast = type == "image" && (bool)input("fastMode"); Check();
        try
        {
            if (!Types.Contains(type)) throw ActionModules.Invalid("type");
            if (type == "image" && image == null) throw ActionModules.Invalid("imageVar");
            var bitmap = image != null ? ActionImages.Convert(image) : null;
            if (type == "auto") { type = bitmap == null ? "text" : "image"; if (bitmap == null) text = (string)ActionParameters.ConvertValue(automatic, ActionValueType.Text); }
            if (type == "html" && text.Length == 0) text = html;
            var request = new ActionClipboardWriteRequest(type, text, html, bitmap, fast, custom);
            Check(); write(request, cancelled); Check();
            return new(true, new() { ["isSuccess"] = true });
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex) { return new(false, new() { ["isSuccess"] = false }, Strings.Get("Flow_WriteClipboard") + ": " + ex.Message); }
    }
}
