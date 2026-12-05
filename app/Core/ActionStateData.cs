using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace Clockwork.Core;

internal static class ActionStateData
{
    internal const int MaxBytes = 1024 * 1024;
    private static readonly JsonSerializerOptions Options = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase, Converters = { new ByteArrayConverter() } };
    internal static void Text(string value)
    {
        ArgumentNullException.ThrowIfNull(value);
        if (Encoding.UTF8.GetByteCount(value) > MaxBytes) throw Limit();
    }
    private static ActionScriptException Limit() => new(ActionScriptStage.Runtime, 1, 1, "LIMIT_EXCEEDED", Clockwork.I18n.Strings.Get("Script_LimitExceeded"));
    internal static string Encode(object? value) => ActionScriptOutput.EncodeState(value);
    internal static bool Supports(Type type)
    {
        if (Nullable.GetUnderlyingType(type) is { } nullable) return Supports(nullable);
        if (type == typeof(object) || type == typeof(string) || type == typeof(bool) || type == typeof(char)
            || type == typeof(byte) || type == typeof(sbyte) || type == typeof(short) || type == typeof(ushort) || type == typeof(int) || type == typeof(uint)
            || type == typeof(long) || type == typeof(ulong) || type == typeof(float) || type == typeof(double) || type == typeof(decimal)
            || type == typeof(Guid) || type == typeof(DateTime) || type == typeof(DateTimeOffset) || type == typeof(TimeSpan)
            || type == typeof(JsonElement) || type == typeof(JsonNode) || type == typeof(JsonObject) || type == typeof(JsonArray)
            || type == typeof(Pt) || type == typeof(Rect) || type == typeof(ActionInfo) || type == typeof(ActionErrorCode)) return true;
        if (type.IsArray) return type.GetArrayRank() == 1 && Supports(type.GetElementType()!);
        if (!type.IsGenericType) return false;
        var generic = type.GetGenericTypeDefinition(); var args = type.GetGenericArguments();
        return generic == typeof(List<>) && Supports(args[0]) || generic == typeof(Dictionary<,>) && args[0] == typeof(string) && Supports(args[1]);
    }
    internal static T? Decode<T>(string value)
        => (T?)Decode(value, typeof(T));
    internal static object? Decode(string value, Type type)
    {
        if (!Supports(type)) throw new NotSupportedException();
        Text(value);
        var reader = new Utf8JsonReader(Encoding.UTF8.GetBytes(value), new JsonReaderOptions { MaxDepth = int.MaxValue });
        int count = 0;
        while (reader.Read())
        {
            if (reader.CurrentDepth > 32) throw Limit();
            if (reader.CurrentDepth > 0 && reader.TokenType is not (JsonTokenType.PropertyName or JsonTokenType.EndArray or JsonTokenType.EndObject) && ++count > 10_000) throw Limit();
        }
        var result = JsonSerializer.Deserialize(value, type, Options);
        // A typed conversion must not introduce non-finite values that the common data codec rejects.
        _ = Encode(result);
        return result;
    }
    private sealed class ByteArrayConverter : JsonConverter<byte[]>
    {
        public override byte[] Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
        {
            if (reader.TokenType != JsonTokenType.StartArray) throw new JsonException();
            var values = new List<byte>();
            while (reader.Read())
            {
                if (reader.TokenType == JsonTokenType.EndArray) return values.ToArray();
                if (reader.TokenType != JsonTokenType.Number || !reader.TryGetByte(out byte value)) throw new JsonException();
                values.Add(value);
            }
            throw new JsonException();
        }
        public override void Write(Utf8JsonWriter writer, byte[] value, JsonSerializerOptions options)
        {
            writer.WriteStartArray(); foreach (byte item in value) writer.WriteNumberValue(item); writer.WriteEndArray();
        }
    }
}
