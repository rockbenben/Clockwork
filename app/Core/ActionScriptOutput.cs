using System.Collections;
using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Clockwork.Core;

internal static class ActionScriptOutput
{
    private const int MaxBytes = 1024 * 1024;
    private static ActionScriptException Error(string code) => new(ActionScriptStage.Output, 1, 1, code, ActionScriptCompiler.Description(code, code)) { OperationId = "return" };
    private sealed class Buffer : MemoryStream
    {
        public override void Write(byte[] buffer, int offset, int count) { Limit(count); base.Write(buffer, offset, count); }
        public override void Write(ReadOnlySpan<byte> buffer) { Limit(buffer.Length); base.Write(buffer); }
        private void Limit(int count) { if (Length + count > MaxBytes) throw Error("LIMIT_EXCEEDED"); }
    }
    internal static object? Encode(object? value) => EncodeChecked(value, false);
    internal static string EncodeState(object? value) => (string)EncodeChecked(value, true)!;
    private static object? EncodeChecked(object? value, bool state)
    {
        try { return EncodeCore(value, state); }
        catch (ActionApiException error)
        {
            throw new ActionScriptException(ActionScriptStage.Output, 1, 1, error.Code.Value, error.Message, error) { Detail = error.Detail, OperationId = "return" };
        }
        catch (Exception error) when (error is not ActionScriptException and not ActionScriptStopped and not ActionScriptExit and not OperationCanceledException)
        {
            throw new ActionScriptException(ActionScriptStage.Output, 1, 1, "CODEC_UNSUPPORTED", ActionScriptCompiler.Description("CODEC_UNSUPPORTED", error.Message), error) { OperationId = "return" };
        }
    }
    private static object? EncodeCore(object? value, bool state)
    {
        int count = 0, textBytes = 0;
        void Text(string text)
        {
            textBytes = checked(textBytes + System.Text.Encoding.UTF8.GetByteCount(text));
            if (textBytes > MaxBytes) throw Error("LIMIT_EXCEEDED");
        }
        var seen = new HashSet<object>(ReferenceEqualityComparer.Instance);
        object? Data(object? item, int depth, bool countItem = true)
        {
            if (depth > 0 && countItem && ++count > 10_000 || depth > 32) throw Error("LIMIT_EXCEEDED");
            if (item is null or bool or byte or sbyte or short or ushort or int or uint or long or ulong or decimal) return item;
            if (item is float single && float.IsFinite(single)) return single;
            if (item is double number && double.IsFinite(number)) return number;
            if (item is char ch) return ch.ToString();
            if (item is Guid guid) return guid.ToString("D");
            if (item is string text) { Text(text); return text; }
            if (item is DateTime date) return date.ToString("O", CultureInfo.InvariantCulture);
            if (item is DateTimeOffset offset) return offset.ToString("O", CultureInfo.InvariantCulture);
            if (item is TimeSpan duration) return duration.ToString("c", CultureInfo.InvariantCulture);
            if (item is JsonElement element)
            {
                return element.ValueKind switch {
                    JsonValueKind.Null => null, JsonValueKind.True => true, JsonValueKind.False => false,
                    JsonValueKind.String => Data(element.GetString(), depth, false), JsonValueKind.Number => element.Clone(),
                    JsonValueKind.Array => element.EnumerateArray().Select(v => Data(v, depth + 1)).ToArray(),
                    JsonValueKind.Object => element.EnumerateObject().ToDictionary(p => { Text(p.Name); return p.Name; }, p => Data(p.Value, depth + 1)),
                    _ => throw Error("CODEC_UNSUPPORTED"),
                };
            }
            if (item is JsonValue json)
            {
                if (json.TryGetValue<JsonElement>(out var parsed)) return Data(parsed, depth, false);
                if (json.TryGetValue<string>(out var str)) return Data(str, depth, false);
                if (json.TryGetValue<bool>(out var flag)) return flag;
                if (json.TryGetValue<int>(out var integer)) return integer;
                if (json.TryGetValue<long>(out var wide)) return wide;
                if (json.TryGetValue<double>(out var real)) return Data(real, depth, false);
                if (json.TryGetValue<decimal>(out var precise)) return precise;
                if (json.TryGetValue<object>(out var boxed) && !ReferenceEquals(boxed, json)) return Data(boxed, depth, false);
                throw Error("CODEC_UNSUPPORTED");
            }
            if (!seen.Add(item)) throw Error("CODEC_UNSUPPORTED");
            try
            {
                if (item is Pt point) return Data(new Dictionary<string, object?> { ["x"] = point.X, ["y"] = point.Y }, depth, false);
                if (item is Rect rect) return Data(new Dictionary<string, object?> { ["x"] = rect.X, ["y"] = rect.Y, ["width"] = rect.Width, ["height"] = rect.Height }, depth, false);
                if (item is ProcInfo process) return Data(new Dictionary<string, object?> { ["pid"] = process.Pid, ["name"] = process.Name, ["path"] = process.Path, ["startedAt"] = process.StartedAt }, depth, false);
                if (item is ProcUsage usage) return Data(new Dictionary<string, object?> { ["pid"] = usage.Pid, ["name"] = usage.Name, ["cpuPercent"] = usage.CpuPercent, ["memoryBytes"] = usage.MemoryBytes }, depth, false);
                if (item is ProcResult processResult) return Data(new Dictionary<string, object?> { ["exitCode"] = processResult.ExitCode, ["standardOutput"] = processResult.StandardOutput, ["standardError"] = processResult.StandardError }, depth, false);
                if (item is ActionInfo info) return Data(new Dictionary<string, object?> { ["id"] = info.Id, ["title"] = info.Title,
                    ["icon"] = info.Icon, ["description"] = info.Description, ["sharedId"] = info.SharedId, ["sharedRevision"] = info.SharedRevision }, depth, false);
                if (item is ActionErrorCode code) return Data(new Dictionary<string, object?> { ["value"] = code.Value }, depth, false);
                if (!state && item is Ctx context) return Data(new Dictionary<string, object?> { ["actionId"] = context.ActionId, ["runId"] = context.RunId.ToString(),
                    ["actionTitle"] = context.ActionTitle, ["trigger"] = context.Trigger, ["startedAt"] = context.StartedAt, ["debugging"] = context.Debugging,
                    ["text"] = context.Text, ["mouse"] = context.Mouse, ["mouseWindow"] = null, ["activeWindow"] = null,
                    ["mouseProcess"] = context.MouseProcess, ["mouseDpi"] = context.MouseDpi, ["image"] = null, ["input"] = context.Input }, depth, false);
                if (item is JsonObject obj) return obj.ToDictionary(p => { Text(p.Key); return p.Key; }, p => Data(p.Value, depth + 1));
                if (item is JsonArray array) return array.Select(v => Data(v, depth + 1)).ToArray();
                var type = item.GetType();
                if (item is ReadOnlyDictionary<string, object?> readOnly)
                    return readOnly.ToDictionary(p => { Text(p.Key); return p.Key; }, p => Data(p.Value, depth + 1));
                if (item is Array a && a.Rank == 1 || type.IsGenericType && type.GetGenericTypeDefinition() == typeof(List<>))
                {
                    var list = new List<object?>(); foreach (var child in (IEnumerable)item) list.Add(Data(child, depth + 1)); return list;
                }
                if (type.IsGenericType && type.GetGenericTypeDefinition() == typeof(Dictionary<,>) && type.GetGenericArguments()[0] == typeof(string))
                {
                    var result = new Dictionary<string, object?>();
                    foreach (DictionaryEntry entry in (IDictionary)item) { Text((string)entry.Key); result.Add((string)entry.Key, Data(entry.Value, depth + 1)); }
                    return result;
                }
                if (item is ITuple tuple)
                {
                    var result = new Dictionary<string, object?>();
                    for (int i = 0; i < tuple.Length; i++) result.Add("item" + (i + 1), Data(tuple[i], depth + 1));
                    return result;
                }
                if (type.IsDefined(typeof(CompilerGeneratedAttribute), false) && type.Name.Contains("AnonymousType", StringComparison.Ordinal))
                    return type.GetProperties().ToDictionary(p => JsonNamingPolicy.CamelCase.ConvertName(p.Name), p => Data(p.GetValue(item), depth + 1));
                throw Error("CODEC_UNSUPPORTED");
            }
            finally { seen.Remove(item); }
        }
        object? result = Data(value, 0);
        using var bytes = new Buffer();
        using (var writer = new Utf8JsonWriter(bytes)) { JsonSerializer.Serialize(writer, result); }
        return state || result is IDictionary or IList or JsonElement ? Encoding.UTF8.GetString(bytes.ToArray()) : result;
    }
}
