using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using Clockwork.I18n;

namespace Clockwork.Core;

public sealed record ActionClipboardRequest(string Format, string CustomFormat = "");
public sealed record ActionClipboardBuffer(byte[] Data, long ElapsedMs = -1, int SystemCodePage = 65001, byte[]? Html = null);

public static class ActionClipboardText
{
    public const string Key = "sys:getClipboardText";
    public static readonly string[] Formats = ["UnicodeText", "Rtf", "Html", "CommaSeparatedValue", "Custom"];
    public static readonly string[] Encodings = ["utf-8", "utf-16", "utf-16BE", "us-ascii", "utf-7", "utf-32", "default"];
    public static readonly ActionModule Module = new(Key, "Flow_ReadClipboard",
        [new("format", ActionValueType.Text, "Flow_ClipboardFormat", "UnicodeText"), new("customFormat", ActionValueType.Text, "Flow_ClipboardCustom"),
         new("encoding", ActionValueType.Text, "Flow_ClipboardEncoding", "utf-8"), new("waitMs", ActionValueType.Integer, "Flow_ClipboardRetry", "400"),
         new("stopIfFail", ActionValueType.Boolean, "Flow_StopIfFail", "true")],
        [new("isSuccess", ActionValueType.Boolean, "Flow_Success"), new("output", ActionValueType.Text, "Flow_ClipboardFullText"),
         new("cleanHtml", ActionValueType.Text, "Flow_ClipboardFragment"), new("htmlDoc", ActionValueType.Text, "Flow_ClipboardDocument"),
         new("url", ActionValueType.Text, "Flow_ClipboardSourceUrl"), new("elapsedMs", ActionValueType.Integer, "Flow_ClipboardAge")]);

    static ActionClipboardText() => Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
    public static (string Key, string Label)[] Choices(string key) => key switch
    {
        "format" => Formats.Select(f => (f, "Flow_ClipFormat_" + f)).ToArray(),
        "encoding" => Encodings.Select(e => (e, e == "default" ? "Flow_ClipboardSystemEncoding" : "Flow_ClipEncoding_" + e.Replace('-', '_'))).ToArray(), _ => [],
    };
    private static string? FixedFormat(ActionProgramStep step)
    {
        var binding = step.Inputs.GetValueOrDefault("format");
        var value = binding?.Value ?? "UnicodeText";
        return (binding == null || binding.Variable.Length == 0) && Formats.Contains(value) ? value : null;
    }
    public static bool UsesInput(ActionProgramStep step, string key) => step.Module != Key || key is not ("customFormat" or "encoding") || FixedFormat(step) is null or "Custom";
    public static bool UsesOutput(ActionProgramStep step, string key) => step.Module != Key || key is not ("cleanHtml" or "htmlDoc") || FixedFormat(step) is null or "Html";

    public static ActionModuleResult Execute(Func<string, object> input, Func<ActionClipboardRequest, Func<bool>, ActionClipboardBuffer?> read,
        Func<bool> cancelled, Func<int, bool> wait, Func<long>? milliseconds = null)
    {
        void Check() { if (cancelled()) throw new OperationCanceledException(); }
        Check(); string format = (string)input("format");
        string custom = format == "Custom" ? (string)input("customFormat") : "";
        string encoding = format == "Custom" ? (string)input("encoding") : "";
        long retryMs = (long)input("waitMs");
        if (retryMs < 0) throw ActionModules.Invalid("waitMs");
        Check(); var timer = Stopwatch.StartNew(); milliseconds ??= () => timer.ElapsedMilliseconds;
        long started = milliseconds(); string? error = null; string errorField = "format";
        if (!Formats.Contains(format)) return Failure("format", format);
        if (format == "Custom" && (custom.Length == 0 || custom.Length > 255 || custom.Contains('\0'))) return Failure("customFormat", custom);
        while (true)
        {
            Check();
            try
            {
                errorField = "format";
                var data = read(new(format, custom), cancelled); Check();
                if (data != null)
                {
                    string codec = format switch { "UnicodeText" => "utf-16", "Html" => "utf-8", "Custom" => encoding, _ => "default" };
                    if (format == "Custom") errorField = "encoding";
                    var decoder = Decoder(codec, data.SystemCodePage);
                    string text = Decode(data.Data, decoder);
                    var outputs = new Dictionary<string, object> { ["isSuccess"] = true, ["output"] = text, ["url"] = "", ["elapsedMs"] = Math.Max(-1, data.ElapsedMs) };
                    if (format == "Html")
                    {
                        var html = ActionClipboardHtml.Parse(text, data.Data);
                        outputs["cleanHtml"] = html.Fragment; outputs["htmlDoc"] = html.Document; outputs["url"] = html.SourceUrl;
                    }
                    else if (data.Html != null)
                    {
                        try { outputs["url"] = ActionClipboardHtml.ReadSourceUrl(Decode(data.Html, Decoder("utf-8", data.SystemCodePage))); }
                        catch (Exception ex) when (ex is DecoderFallbackException or InvalidDataException) { }
                    }
                    Check(); return new(true, outputs);
                }
                error = Strings.Get("Flow_ClipboardMissing");
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex) { error = ex.Message; }
            long elapsed = Math.Max(0, milliseconds() - started);
            if (elapsed >= retryMs) return Failure(errorField, error ?? "");
            Check(); if (!wait((int)Math.Min(10, retryMs - elapsed))) throw new OperationCanceledException();
        }
    }

    private static ActionModuleResult Failure(string field, string error) => new(false, new() { ["isSuccess"] = false },
        Module.Inputs.Single(p => p.Key == field).DisplayLabel + ": " + error);

    internal static Encoding Decoder(string name, int codePage)
    {
        if (name == "default") return Encoding.GetEncoding(codePage, EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback);
        if (name == "utf-7")
        {
            // Only the explicitly requested legacy format uses UTF-7; do not enable it process-wide.
#pragma warning disable SYSLIB0001
            return new UTF7Encoding();
#pragma warning restore SYSLIB0001
        }
        return Encoding.GetEncoding(name, EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback);
    }

    internal static string Decode(byte[] data, Encoding encoding)
    {
        int width = encoding.CodePage is 1200 or 1201 ? 2 : encoding.CodePage is 12000 or 12001 ? 4 : 1;
        int length = data.Length;
        for (int i = 0; i <= data.Length - width; i += width)
            if (data.AsSpan(i, width).IndexOfAnyExcept((byte)0) < 0) { length = i; break; }
        string text = encoding.GetString(data, 0, length);
        return text.StartsWith('\uFEFF') ? text[1..] : text;
    }
}
