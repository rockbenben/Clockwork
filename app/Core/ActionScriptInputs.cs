using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Clockwork.I18n;

namespace Clockwork.Core;

public static class ActionScriptInputs
{
    public static string Format(object? value) => value switch {
        null => "", string text => text, DateTimeOffset date => date.ToString("O", CultureInfo.InvariantCulture),
        TimeSpan duration => duration.ToString("c", CultureInfo.InvariantCulture),
        bool flag => flag ? "true" : "false", IFormattable number => number.ToString(null, CultureInfo.InvariantCulture),
        _ => JsonSerializer.Serialize(value),
    };

    public static object? Parse(ActionScriptParameter parameter, string text)
    {
        var type = Nullable.GetUnderlyingType(parameter.Type) ?? parameter.Type;
        if (parameter.Required && string.IsNullOrWhiteSpace(text)) throw Error(parameter, "Script_Required");
        object? value;
        try
        {
            if (type == typeof(string)) value = text.Length == 0 && !parameter.Required && parameter.DefaultValue == null ? null : text;
            else if (string.IsNullOrWhiteSpace(text) && (Nullable.GetUnderlyingType(parameter.Type) != null || !parameter.Required && parameter.DefaultValue == null)) value = null;
            else if (type == typeof(bool)) value = bool.Parse(text);
            else if (type == typeof(int)) value = int.Parse(text, NumberStyles.Integer, CultureInfo.InvariantCulture);
            else if (type == typeof(long)) value = long.Parse(text, NumberStyles.Integer, CultureInfo.InvariantCulture);
            else if (type == typeof(double)) { var number = double.Parse(text, NumberStyles.Float, CultureInfo.InvariantCulture); if (!double.IsFinite(number)) throw new FormatException(); value = number; }
            else if (type == typeof(decimal)) value = decimal.Parse(text, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint | NumberStyles.AllowExponent, CultureInfo.InvariantCulture);
            else if (type == typeof(DateTimeOffset)) value = DateTimeOffset.Parse(text, CultureInfo.InvariantCulture, DateTimeStyles.None);
            else if (type == typeof(TimeSpan)) value = TimeSpan.ParseExact(text, "c", CultureInfo.InvariantCulture);
            else if (type == typeof(string[])) value = JsonSerializer.Deserialize<string[]>(text);
            else if (type == typeof(int[])) value = JsonSerializer.Deserialize<int[]>(text);
            else if (type == typeof(object)) value = JsonNode.Parse(text);
            else throw new FormatException();
        }
        catch (Exception error) when (error is FormatException or OverflowException or JsonException)
        { throw Error(parameter, "Script_ParameterType", error); }
        Validate(parameter, value); return value;
    }

    public static void Validate(ActionScriptParameter parameter, object? value)
    {
        if (parameter.Required && (value == null || value is string s && string.IsNullOrWhiteSpace(s))) throw Error(parameter, "Script_Required");
        if (value != null && !parameter.Type.IsInstanceOfType(value)) throw Error(parameter, "Script_ParameterType");
        if (value == null && parameter.Type.IsValueType && Nullable.GetUnderlyingType(parameter.Type) == null) throw Error(parameter, "Script_ParameterType");
        if (value is string selected && parameter.Options.Length > 0 && !parameter.Options.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries)
            .Any(line => line[(line.IndexOf('|') + 1)..] == selected)) throw Error(parameter, "Script_ParameterType");
    }
    private static ActionScriptException Error(ActionScriptParameter parameter, string key, Exception? inner = null)
        => new(ActionScriptStage.Parameters, parameter.Line, parameter.Column, "INVALID_ARGUMENT", Strings.Lf(key, parameter.Title), inner) { OperationId = "input" };
}
