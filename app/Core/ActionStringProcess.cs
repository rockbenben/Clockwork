using System.Globalization;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Clockwork.I18n;

namespace Clockwork.Core;

public static class ActionStringProcess
{
    public const string Key = "sys:stringProcess";
    public static readonly string[] Methods =
    [
        "toUpper", "toLower", "reverse", "substring", "trimStart", "trimEnd", "trim", "urlEncode", "urlDecode",
        "urlDataDecode", "htmlEncode", "htmlDecode", "intercappedToSentence", "base64Encode", "base64Decode",
        "removeEmptyLine", "mergeEmptyLine", "sortLinesAsc", "sortLinesDesc", "reverseLines", "toTitleCase",
        "formatJson", "md5", "sha256Hash", "sha1Hash", "escapeJson", "DecodeUnicode", "convertEncoding",
        "toCnNum", "cn2num", "num2cn", "ExpandEnvironmentVariables", "padLeft", "padRight", "insert", "append",
        "remove", "removeZeroWidthChars", "html2text",
    ];
    public static readonly ActionModule Module = new(Key, "Flow_StringProcess",
        [new("data", ActionValueType.Text, "Flow_SubprogramInput"), new("method", ActionValueType.Text, "Flow_StringMethod"),
         new("srcEncoding", ActionValueType.Text, "Flow_SourceEncoding", "utf-8"), new("dstEncoding", ActionValueType.Text, "Flow_TargetEncoding", "gbk"),
         new("start", ActionValueType.Integer, "Flow_TextStart", "0"), new("value", ActionValueType.Text, "Col_Text"),
         new("length", ActionValueType.Integer, "Flow_TextLength", "0"), new("totalWidth", ActionValueType.Integer, "Flow_TextWidth", "10"),
         new("paddingChar", ActionValueType.Text, "Flow_PaddingChar", " "), new("stopIfFail", ActionValueType.Boolean, "Flow_StopIfFail", "true")],
        [new("isSuccess", ActionValueType.Boolean, "Flow_Success"), new("output", ActionValueType.Text, "Flow_TextResult")]);

    public static bool UsesInput(string method, string key) => key switch
    {
        "srcEncoding" => method is "urlEncode" or "urlDecode" or "convertEncoding",
        "dstEncoding" => method == "convertEncoding",
        "start" => method is "substring" or "insert" or "remove",
        "value" => method is "insert" or "append",
        "length" => method is "substring" or "remove",
        "totalWidth" or "paddingChar" => method is "padLeft" or "padRight",
        _ => true,
    };

    private static Regex Pattern(string pattern) => new(pattern, RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));
    private static string[] Lines(string text) => text.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n').Split('\n');
    private static Encoding EncodingFor(string name) => Encoding.GetEncoding(name, EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback);
    private static readonly Encoding Utf8 = new UTF8Encoding(false, true);

    static ActionStringProcess() => Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);

    public static ActionModuleResult Execute(Func<string, object> input, Func<bool> cancelled)
    {
        void Check() { if (cancelled()) throw new OperationCanceledException(); }
        Check();
        string method = (string)input("method"), data = (string)input("data");
        if (!Methods.Contains(method, StringComparer.Ordinal)) throw ActionModules.Invalid("method: " + method);
        // Binding and integer conversion errors belong to the caller, outside the operation's continuation policy.
        var values = Module.Inputs.Where(p => p.Key is not ("data" or "method" or "stopIfFail") && UsesInput(method, p.Key))
            .ToDictionary(p => p.Key, p => input(p.Key));
        string Text(string key) => (string)values[key];
        int Integer(string key)
        {
            double number = Convert.ToDouble(values[key], CultureInfo.InvariantCulture);
            if (!double.IsFinite(number) || number != Math.Truncate(number) || number < int.MinValue || number > int.MaxValue)
                throw ActionModules.Invalid(key);
            return (int)number;
        }
        int start = values.ContainsKey("start") ? Integer("start") : 0;
        int length = values.ContainsKey("length") ? Integer("length") : 0;
        int width = values.ContainsKey("totalWidth") ? Integer("totalWidth") : 0;
        int Position() => checked(start < 0 ? data.Length + start : start);
        string Padded(bool left)
        {
            string pad = Text("paddingChar");
            if (pad.Length != 1) throw new ArgumentException("paddingChar");
            return left ? data.PadLeft(width, pad[0]) : data.PadRight(width, pad[0]);
        }
        string Substring()
        {
            int position = Position();
            int count = length > 0 ? length : checked(data.Length - position + length);
            return data.Substring(position, count);
        }
        string Multiline()
        {
            var lines = Lines(data);
            IEnumerable<string> result = method switch
            {
                "removeEmptyLine" => lines.Where(l => !string.IsNullOrWhiteSpace(l)),
                "sortLinesAsc" => lines.Order(StringComparer.Ordinal),
                "sortLinesDesc" => lines.OrderDescending(StringComparer.Ordinal),
                "reverseLines" => lines.Reverse(),
                _ => Merge(),
            };
            IEnumerable<string> Merge()
            {
                bool wasEmpty = false;
                foreach (string line in lines)
                {
                    Check(); bool empty = string.IsNullOrWhiteSpace(line);
                    if (!empty || !wasEmpty) yield return line;
                    wasEmpty = empty;
                }
            }
            return string.Join("\n", result.Select(line => { Check(); return line; }));
        }
        try
        {
            string output = method switch
            {
                "toUpper" => data.ToUpperInvariant(), "toLower" => data.ToLowerInvariant(),
                "toTitleCase" => CultureInfo.GetCultureInfo("en-US").TextInfo.ToTitleCase(data),
                "reverse" => Reverse(data, Check),
                "substring" => Substring(), "insert" => data.Insert(Position(), Text("value")),
                "append" => data + Text("value"), "remove" => data.Remove(Position(), length),
                "padLeft" => Padded(true), "padRight" => Padded(false),
                "trimStart" => data.TrimStart(), "trimEnd" => data.TrimEnd(), "trim" => data.Trim(),
                "removeZeroWidthChars" => data.Replace("\u200B", "").Replace("\u200C", "").Replace("\u200D", "").Replace("\u2060", "").Replace("\uFEFF", ""),
                "removeEmptyLine" or "mergeEmptyLine" or "sortLinesAsc" or "sortLinesDesc" or "reverseLines" => Multiline(),
                "intercappedToSentence" => Pattern(@"(?<=[a-z0-9])(?=[A-Z])|(?<=[A-Z])(?=[A-Z][a-z])").Replace(data, " "),
                "urlEncode" => FormEncode(data, EncodingFor(Text("srcEncoding")), Check),
                "urlDecode" => FormDecode(data, EncodingFor(Text("srcEncoding")), Check),
                "urlDataDecode" => Uri.UnescapeDataString(data),
                "htmlEncode" => WebUtility.HtmlEncode(data), "htmlDecode" => WebUtility.HtmlDecode(data),
                "html2text" => HtmlText(data),
                "base64Encode" => Convert.ToBase64String(Utf8.GetBytes(data)), "base64Decode" => Utf8.GetString(Convert.FromBase64String(data)),
                "md5" => Convert.ToHexStringLower(MD5.HashData(Utf8.GetBytes(data))),
                "sha1Hash" => Convert.ToHexStringLower(SHA1.HashData(Utf8.GetBytes(data))),
                "sha256Hash" => Convert.ToHexStringLower(SHA256.HashData(Utf8.GetBytes(data))),
                "escapeJson" => JsonSerializer.Serialize(data), "formatJson" => FormatJson(data),
                "DecodeUnicode" => Pattern(@"\\u([0-9a-fA-F]{4})").Replace(data, m => ((char)int.Parse(m.Groups[1].Value, NumberStyles.HexNumber, CultureInfo.InvariantCulture)).ToString()),
                "convertEncoding" => EncodingFor(Text("dstEncoding")).GetString(EncodingFor(Text("srcEncoding")).GetBytes(data)),
                "ExpandEnvironmentVariables" => Environment.ExpandEnvironmentVariables(data),
                "num2cn" => ActionChineseNumbers.FromNumber(data), "cn2num" => ActionChineseNumbers.ToNumber(data),
                "toCnNum" => ActionChineseNumbers.Money(data),
                _ => throw ActionModules.Invalid(method),
            };
            Check(); return new(true, new() { ["isSuccess"] = true, ["output"] = output });
        }
        catch (Exception ex) when (ex is ArgumentException or FormatException or OverflowException or JsonException or RegexMatchTimeoutException)
        {
            return new(false, new() { ["isSuccess"] = false }, Strings.Get("Flow_StringMethod") + " [" + method + "]: " + ex.Message);
        }
    }

    private static string Reverse(string text, Action check)
    {
        var elements = new List<string>(); var enumerator = StringInfo.GetTextElementEnumerator(text);
        while (enumerator.MoveNext()) { check(); elements.Add(enumerator.GetTextElement()); }
        elements.Reverse(); return string.Concat(elements);
    }
    private static string FormatJson(string text)
    {
        using var document = JsonDocument.Parse(text);
        return JsonSerializer.Serialize(document.RootElement, new JsonSerializerOptions { WriteIndented = true });
    }
    internal static string HtmlText(string text)
    {
        text = Pattern(@"(?is)<!--.*?-->|<(script|style)\b[^>]*>.*?</\1\s*>").Replace(text, "");
        text = Pattern(@"(?i)<br\b[^>]*>|</(?:p|div|li|tr|h[1-6])\s*>").Replace(text, "\n");
        return WebUtility.HtmlDecode(Pattern(@"<(?:/?[A-Za-z]|!)(?:[^'""<>]|""[^""]*""|'[^']*')*>").Replace(text, ""));
    }
    private static string FormEncode(string text, Encoding encoding, Action check)
    {
        var result = new StringBuilder();
        foreach (byte value in encoding.GetBytes(text))
        {
            check();
            if (value is >= (byte)'a' and <= (byte)'z' or >= (byte)'A' and <= (byte)'Z' or >= (byte)'0' and <= (byte)'9'
                or (byte)'-' or (byte)'_' or (byte)'.' or (byte)'*') result.Append((char)value);
            else if (value == ' ') result.Append('+');
            else result.Append('%').Append(value.ToString("X2", CultureInfo.InvariantCulture));
        }
        return result.ToString();
    }
    private static string FormDecode(string text, Encoding encoding, Action check)
    {
        var result = new StringBuilder(); var bytes = new List<byte>();
        void Flush() { if (bytes.Count > 0) { result.Append(encoding.GetString(bytes.ToArray())); bytes.Clear(); } }
        for (int i = 0; i < text.Length; i++)
        {
            check();
            if (text[i] == '%')
            {
                if (i + 2 >= text.Length || !byte.TryParse(text.AsSpan(i + 1, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var value))
                    throw new FormatException("data: %");
                bytes.Add(value); i += 2;
            }
            else { Flush(); result.Append(text[i] == '+' ? ' ' : text[i]); }
        }
        Flush(); return result.ToString();
    }
}
