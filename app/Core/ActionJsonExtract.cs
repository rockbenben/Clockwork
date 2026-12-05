using System.Globalization;
using System.IO;
using System.Text.RegularExpressions;
using Clockwork.I18n;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace Clockwork.Core;

public static class ActionJsonExtract
{
    public const string Key = "sys:jsonExtract";
    public static readonly ActionModule Module = new(Key, "Flow_JsonExtract",
        // The page accepts a JToken as well as text; Any preserves that union instead of stringifying scalars.
        new ActionPort[] { new("data", ActionValueType.Any, "Flow_SubprogramInput") }
            .Concat(Enumerable.Range(0, 5).Select(i => new ActionPort("p" + i, ActionValueType.Text, "Flow_JsonPath", Position: i)))
            .Concat([new("dateAsString", ActionValueType.Boolean, "Flow_JsonDateText", "false"), new("stopIfFail", ActionValueType.Boolean, "Flow_StopIfFail", "true")]).ToArray(),
        new ActionPort[] { new("isSuccess", ActionValueType.Boolean, "Flow_Success") }
            .Concat(Enumerable.Range(0, 5).Select(i => new ActionPort("v" + i, ActionValueType.Any, "Flow_JsonValue", Position: i)))
            .Concat([new("rootToken", ActionValueType.Any, "Flow_JsonRoot")]).ToArray());

    internal static object Value(JToken? token) => token is JValue scalar ? scalar.Value! : token!;

    public static ActionModuleResult Execute(Func<string, object> input, Func<bool> cancelled)
    {
        void Check() { if (cancelled()) throw new OperationCanceledException(); }
        Check(); object data = input("data");
        string[] paths = Enumerable.Range(0, 5).Select(i => (string)input("p" + i)).ToArray();
        bool dateAsString = (bool)input("dateAsString");
        Check(); string field = "data";
        try
        {
            JToken root = data switch
            {
                JToken token => token,
                string text => Parse(text, dateAsString, Check),
                _ => throw ActionModules.Invalid(Strings.Get("Flow_SubprogramInput")),
            };
            var settings = new JsonSelectSettings { ErrorWhenNoMatch = false, RegexMatchTimeout = TimeSpan.FromSeconds(1) };
            JArray Many(string path)
            {
                var array = new JArray();
                foreach (var token in root.SelectTokens(path, settings)) { Check(); array.Add(token.DeepClone()); }
                return array;
            }
            var outputs = new Dictionary<string, object> { ["isSuccess"] = true, ["rootToken"] = root };
            for (int i = 0; i < paths.Length; i++)
            {
                Check(); field = "p" + i; string path = paths[i];
                if (path.Length == 0) continue;
                JToken? selected;
                if (path.StartsWith("list:", StringComparison.Ordinal))
                {
                    path = path[5..]; if (path.Length == 0) throw ActionModules.Invalid("list:");
                    selected = Many(path);
                }
                else
                {
                    try { selected = root.SelectToken(path, settings); }
                    catch (JsonException) { selected = Many(path); }
                }
                outputs["v" + i] = Value(selected);
            }
            Check(); return new(true, outputs);
        }
        catch (Exception ex) when (ex is JsonException or ArgumentException or InvalidDataException or RegexMatchTimeoutException)
        {
            var port = Module.Inputs.Single(p => p.Key == field);
            return new(false, new() { ["isSuccess"] = false }, port.DisplayLabel + ": " + ex.Message);
        }
    }

    private static JToken Parse(string text, bool dateAsString, Action check)
    {
        using var source = new CancellableText(text, check);
        using var reader = new JsonTextReader(source)
        {
            Culture = CultureInfo.InvariantCulture, MaxDepth = 64,
            DateParseHandling = dateAsString ? DateParseHandling.None : DateParseHandling.DateTime,
            DateTimeZoneHandling = DateTimeZoneHandling.RoundtripKind, FloatParseHandling = FloatParseHandling.Double,
        };
        var root = JToken.ReadFrom(reader, new JsonLoadSettings { CommentHandling = CommentHandling.Ignore });
        while (reader.Read()) { check(); if (reader.TokenType != JsonToken.Comment) throw new JsonReaderException("data"); }
        return root;
    }

    private sealed class CancellableText(string text, Action check) : TextReader
    {
        private readonly StringReader _source = new(text);
        public override int Read(char[] buffer, int index, int count) { check(); return _source.Read(buffer, index, count); }
        public override int Read() { check(); return _source.Read(); }
        public override int Peek() { check(); return _source.Peek(); }
        protected override void Dispose(bool disposing) { if (disposing) _source.Dispose(); base.Dispose(disposing); }
    }
}
