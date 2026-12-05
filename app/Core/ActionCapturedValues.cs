using System.Collections;
using System.Text.Json;

namespace Clockwork.Core;

// Appointments persist data, never CLR type names or a live variable frame.
public static class ActionCapturedValues
{
    internal static JsonElement FreezeVariable(ActionVariable variable, object? value)
    {
        if (variable.Type != ActionValueType.Specified) return Freeze(value, variable.Type);
        var type = ActionSpecifiedType.Resolve(variable);
        ActionSpecifiedType.Assign(variable, value);
        if (!ActionStateData.Supports(type)) throw ActionModules.Invalid("capture " + variable.CSharpType);
        return JsonSerializer.Deserialize<JsonElement>(ActionStateData.Encode(value));
    }
    internal static object ReadVariable(ActionVariable variable, JsonElement value)
    {
        if (variable.Type != ActionValueType.Specified) return Read(value, variable.Type);
        try { return ActionSpecifiedType.Assign(variable, ActionStateData.Decode(value.GetRawText(), ActionSpecifiedType.Resolve(variable))); }
        catch (ActionExpressionException) { throw; }
        catch (Exception error)
        { throw new ActionExpressionException(ActionExpressionStage.Conversion, value.GetRawText(), 0, value.GetRawText().Length, error.Message, error).AtVariable(variable.Name); }
    }
    public static JsonElement Freeze(object? value, ActionValueType? type = null) => JsonSerializer.SerializeToElement(type switch
    {
        ActionValueType.Table => throw ActionModules.Invalid(Clockwork.I18n.Strings.Get("Flow_TableNoCapture")),
        ActionValueType.Integer => ActionParameters.ConvertValue(value, ActionValueType.Integer),
        ActionValueType.DateTime => ((DateTime)ActionParameters.ConvertValue(value, ActionValueType.DateTime)).ToString("O", System.Globalization.CultureInfo.InvariantCulture),
        _ => Data(value, 0),
    });

    private static object? Data(object? value, int depth)
    {
        if (depth > 32) throw ActionModules.Invalid("capture depth");
        if (value is System.Data.DataTable) throw ActionModules.Invalid(Clockwork.I18n.Strings.Get("Flow_TableNoCapture"));
        if (value is null or string or bool) return value;
        if (value is Newtonsoft.Json.Linq.JToken) throw ActionModules.Invalid("capture JToken");
        if (value is byte or sbyte or short or ushort or int or uint or long or ulong or float or double or decimal)
        {
            var number = Convert.ToDouble(value, System.Globalization.CultureInfo.InvariantCulture);
            return double.IsFinite(number) ? number : throw ActionModules.Invalid("capture number");
        }
        if (value is IReadOnlyDictionary<string, object> dictionary)
            return dictionary.ToDictionary(p => p.Key, p => Data(p.Value, depth + 1));
        if (value is IDictionary map)
        {
            var result = new Dictionary<string, object?>();
            foreach (DictionaryEntry entry in map)
                if (entry.Key is string key) result.Add(key, Data(entry.Value, depth + 1));
                else throw ActionModules.Invalid("capture key");
            return result;
        }
        if (value is IList list) return list.Cast<object?>().Select(item => Data(item, depth + 1)).ToList();
        if (value is IReadOnlyList<object> items) return items.Select(item => Data(item, depth + 1)).ToList();
        throw ActionModules.Invalid("capture " + value.GetType().Name);
    }

    public static object Read(JsonElement value, ActionValueType? type = null)
    {
        if (type == ActionValueType.Table) throw ActionModules.Invalid(Clockwork.I18n.Strings.Get("Flow_TableNoCapture"));
        if (type == ActionValueType.Integer)
            return value.ValueKind == JsonValueKind.Number && value.TryGetInt64(out long number) ? number : throw ActionModules.Invalid("capture Integer");
        if (type == ActionValueType.DateTime)
            return value.ValueKind == JsonValueKind.String && DateTime.TryParseExact(value.GetString(), "O", System.Globalization.CultureInfo.InvariantCulture,
                System.Globalization.DateTimeStyles.RoundtripKind, out var date) ? date : throw ActionModules.Invalid("capture DateTime");
        return value.ValueKind switch
        {
            JsonValueKind.Null => null!, JsonValueKind.String => value.GetString()!,
            JsonValueKind.True => true, JsonValueKind.False => false,
            JsonValueKind.Number => double.IsFinite(value.GetDouble()) ? value.GetDouble() : throw ActionModules.Invalid("capture number"),
            JsonValueKind.Array => value.EnumerateArray().Select(item => Read(item)).ToList(),
            JsonValueKind.Object => value.EnumerateObject().ToDictionary(p => p.Name, p => Read(p.Value)),
            _ => throw ActionModules.Invalid("capture value"),
        };
    }
}
