using System.Globalization;
using System.Text.Json;
using Clockwork.I18n;

namespace Clockwork.Core;

internal static class ActionVariableState
{
    internal static string Key(ActionVariable variable) => "$var:" + variable.Name;
    internal static void Validate(ActionVariable variable)
    {
        if (variable.IsState && variable.Type is ActionValueType.Any or ActionValueType.Image or ActionValueType.Table or ActionValueType.Specified)
            throw Error(variable, variable.DefaultValue, new InvalidOperationException(Strings.Get("Flow_StateVariableType")));
    }
    private static ActionExpressionException Error(ActionVariable variable, string source, Exception error)
        => new ActionExpressionException(ActionExpressionStage.Conversion, source, 0, source.Length, error.Message, error).AtVariable(variable.Name);
    internal static bool TryLoad(ActionVariable variable, ActionFlowHost host, out object value)
    {
        value = null!;
        if (!variable.IsState) return false;
        string source = Key(variable);
        try
        {
            var context = host.RunContext ?? throw new InvalidOperationException(Strings.Get("Flow_OpUnavailable"));
            if (!context.Runtime.StateValues.Available) throw new InvalidOperationException(Strings.Get("Flow_OpUnavailable"));
            string? text = ActionStateAccess.Read(context, source, false);
            if (text == null) return false;
            source = text;
            if (variable.Type is ActionValueType.List or ActionValueType.Dictionary)
            {
                _ = ActionStateData.Decode<JsonElement>(text);
                value = variable.Type == ActionValueType.List
                    ? ActionDictionary.Data(Newtonsoft.Json.Linq.JArray.Parse(text))
                    : ActionDictionary.ConvertValue(text);
            }
            else value = ActionParameters.ConvertValue(text, variable.Type);
            if (value is double number && !double.IsFinite(number)) throw new InvalidOperationException();
            return true;
        }
        catch (Exception error) when (error is not OperationCanceledException) { throw Error(variable, source, error); }
    }
    internal static Dictionary<string, string?> Encode(IEnumerable<ActionVariable> declarations, IReadOnlyDictionary<string, object> values)
    {
        var result = new Dictionary<string, string?>(StringComparer.Ordinal);
        foreach (var variable in declarations.Where(variable => variable.IsState && values.ContainsKey(variable.Name)))
        {
            string key = Key(variable);
            try
            {
                Validate(variable);
                object value = values[variable.Name];
                string text = variable.Type switch
                {
                    ActionValueType.Text => (string)value,
                    ActionValueType.Boolean => (bool)value ? "true" : "false",
                    ActionValueType.Number => double.IsFinite((double)value) ? ((double)value).ToString("R", CultureInfo.InvariantCulture) : throw new InvalidOperationException(),
                    ActionValueType.Integer => ((long)value).ToString(CultureInfo.InvariantCulture),
                    ActionValueType.DateTime => ((DateTime)value).ToString("O", CultureInfo.InvariantCulture),
                    _ => ActionStateData.Encode(value),
                };
                ActionStateData.Text(text);
                if (text == "*NULL*") throw new InvalidOperationException(Strings.Lf("Flow_StateVariableMarker", "*NULL*"));
                result.Add(key, text);
            }
            catch (Exception error) when (error is not OperationCanceledException) { throw Error(variable, key, error); }
        }
        return result;
    }
    internal static void Commit(ActionFlowHost host, IReadOnlyDictionary<string, string?> values)
    {
        if (values.Count == 0) return;
        var context = host.RunContext ?? throw new InvalidOperationException(Strings.Get("Flow_OpUnavailable"));
        if (!context.Runtime.StateValues.Available) throw new InvalidOperationException(Strings.Get("Flow_OpUnavailable"));
        ActionStateAccess.WriteMany(context, values, false);
    }
}
