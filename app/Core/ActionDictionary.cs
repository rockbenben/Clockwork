using System.Globalization;
using System.IO;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace Clockwork.Core;

public static class ActionDictionary
{
    public static Dictionary<string, object> ConvertValue(object? value)
    {
        if (value is System.Data.DataRow row) return ActionTables.Row(row);
        if (value is Dictionary<string, object> dictionary) return dictionary;
        if (value is JObject token) return (Dictionary<string, object>)Data(token);
        if (value is IReadOnlyDictionary<string, object> readOnly) return new(readOnly, StringComparer.Ordinal);
        if (value is not string text) throw ActionModules.Invalid("Dictionary");
        if (text.StartsWith("json:", StringComparison.Ordinal)) return Parse(text[5..]);
        if (text.TrimStart().StartsWith('{')) return Parse(text);
        var result = new Dictionary<string, object>(StringComparer.Ordinal);
        var lines = text.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n').Split('\n');
        for (int i = 0; i < lines.Length; i++)
        {
            if (lines[i].Length == 0) continue;
            int colon = lines[i].IndexOf(':');
            if (colon < 0 || !result.TryAdd(lines[i][..colon], lines[i][(colon + 1)..]))
                throw ActionModules.Invalid("Dictionary:" + (i + 1).ToString(CultureInfo.InvariantCulture));
        }
        return result;
    }

    private static Dictionary<string, object> Parse(string text)
    {
        using var source = new StringReader(text);
        using var reader = new JsonTextReader(source) { DateParseHandling = DateParseHandling.None, MaxDepth = 64,
            FloatParseHandling = FloatParseHandling.Double, Culture = CultureInfo.InvariantCulture };
        var root = JToken.ReadFrom(reader);
        if (root is not JObject) throw ActionModules.Invalid("Dictionary");
        while (reader.Read()) if (reader.TokenType != JsonToken.Comment) throw ActionModules.Invalid("Dictionary");
        return (Dictionary<string, object>)Data(root);
    }

    internal static object Data(JToken token, int depth = 0)
    {
        if (depth > 64) throw ActionModules.Invalid("Dictionary depth");
        return token switch
        {
            JObject map => map.Properties().ToDictionary(p => p.Name, p => Data(p.Value, depth + 1), StringComparer.Ordinal),
            JArray list => list.Select(item => Data(item, depth + 1)).ToList(),
            _ => ActionJsonExtract.Value(token),
        };
    }

    public static string Text(IReadOnlyDictionary<string, object> value)
        => JsonText(value);

    internal static string JsonText(object value)
        => JToken.FromObject(value, Newtonsoft.Json.JsonSerializer.Create(new JsonSerializerSettings
        {
            Culture = CultureInfo.InvariantCulture, TypeNameHandling = TypeNameHandling.None,
            ReferenceLoopHandling = ReferenceLoopHandling.Error, MaxDepth = 64,
        })).ToString(Formatting.None);
}
