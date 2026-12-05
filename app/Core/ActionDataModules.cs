using System.IO;
using System.Net;
using Clockwork.I18n;

namespace Clockwork.Core;

public static class ActionDataModules
{
    public const string DictionaryKey = "sys:dictOperations";
    public static readonly string[] DictionaryMethods = ["get", "set", "setOriginValue", "remove", "clear", "keyList", "valueList", "reverse",
        "queryStringToDict", "dictToQueryString", "dictToQueryStringNoEncode"];
    public static readonly ActionModule[] All =
    [
        new(DictionaryKey, "Flow_DictOperations",
            [new("type", ActionValueType.Text, "Flow_Type", "setOriginValue"), new("dict", ActionValueType.Dictionary, "Flow_Dictionary", RequireVariable: true),
             new("queryString", ActionValueType.Text, "Flow_QueryString"), new("key", ActionValueType.Text, "Flow_DictKey"), new("value", ActionValueType.Text, "Flow_DictValue"),
             new("returnEmptyIfKeyNotExist", ActionValueType.Boolean, "Flow_DictMissingEmpty", "false"),
             new("ignoreCase", ActionValueType.Boolean, "Flow_IgnoreCase", "false"), new("stopIfFail", ActionValueType.Boolean, "Flow_StopIfFail", "false")],
            [new("isSuccess", ActionValueType.Boolean, "Flow_Success"), new("value", ActionValueType.Any, "Flow_TextResult")]),
        ActionAssignment.Module,
    ];

    public static bool IsModule(string key) => key is DictionaryKey or ActionAssignment.Key;
    public static (string Key, string Label)[] Choices(string module, string key) => module == DictionaryKey && key == "type"
        ? DictionaryMethods.Select(m => (m, "Flow_Dict_" + m)).ToArray() : [];
    public static string? FixedMethod(ActionProgramStep step)
    {
        var binding = step.Inputs.GetValueOrDefault("type");
        var method = binding?.Value ?? "setOriginValue";
        return (binding == null || binding.Variable.Length == 0) && DictionaryMethods.Contains(method) ? method : null;
    }
    public static bool UsesInput(string method, string key) => key switch
    {
        "dict" => method != "queryStringToDict", "queryString" => method == "queryStringToDict",
        "key" or "ignoreCase" => method is "get" or "set" or "setOriginValue" or "remove",
        "value" => method is "set" or "setOriginValue", "returnEmptyIfKeyNotExist" => method == "get", _ => true,
    };
    public static bool UsesInput(ActionProgramStep step, string key) => step.Module != DictionaryKey || FixedMethod(step) is not { } method || UsesInput(method, key);
    public static bool UsesOutput(ActionProgramStep step, string key) => step.Module != DictionaryKey || key != "value"
        || FixedMethod(step) is not ("set" or "setOriginValue" or "remove" or "clear");
    public static ActionModule Describe(ActionProgramStep step, ActionModule module) => step.Module != DictionaryKey ? module : module with
    {
        // The raw-value operation must not stringify the object before storing its reference.
        Inputs = module.Inputs.Select(p => p.Key == "value" && FixedMethod(step) is null or "setOriginValue" ? p with { Type = ActionValueType.Any } : p).ToArray(),
    };

    public static ActionModuleResult Execute(string module, Func<string, object> input, Func<bool> cancelled, ActionValueType assignmentTarget = ActionValueType.Any)
    {
        if (module == ActionAssignment.Key) return ActionAssignment.Execute(input, assignmentTarget, cancelled);
        if (!IsModule(module)) throw ActionModules.Invalid(module);
        void Check() { if (cancelled()) throw new OperationCanceledException(); }
        Check(); string method = (string)input("type");
        if (!DictionaryMethods.Contains(method)) return new(false, new() { ["isSuccess"] = false }, Strings.Get("Flow_Type") + ": " + method);
        var args = All[0].Inputs.Where(p => p.Key is not ("type" or "stopIfFail") && UsesInput(method, p.Key))
            .ToDictionary(p => p.Key, p => input(p.Key));
        if (method == "set") args["value"] = ActionParameters.ConvertValue(args["value"], ActionValueType.Text);
        Check();
        var outputs = new Dictionary<string, object> { ["isSuccess"] = true };
        string field = method == "queryStringToDict" ? "queryString" : "dict";
        try
        {
            if (method == "queryStringToDict")
            {
                var parsed = new Dictionary<string, object>(StringComparer.Ordinal);
                string query = (string)args["queryString"];
                if (query.StartsWith('?')) query = query[1..];
                foreach (string pair in query.Split('&', StringSplitOptions.RemoveEmptyEntries))
                {
                    Check(); int separator = pair.IndexOf('=');
                    parsed[WebUtility.UrlDecode(separator < 0 ? pair : pair[..separator])] = WebUtility.UrlDecode(separator < 0 ? "" : pair[(separator + 1)..]);
                }
                outputs["value"] = parsed;
            }
            else
            {
                var dict = (Dictionary<string, object>)args["dict"];
                string key = args.GetValueOrDefault("key") as string ?? "";
                if (args.GetValueOrDefault("ignoreCase") is true && !dict.ContainsKey(key))
                {
                    var found = dict.Keys.FirstOrDefault(k => string.Equals(k, key, StringComparison.OrdinalIgnoreCase));
                    if (found != null) key = found;
                }
                Check();
                switch (method)
                {
                    case "get":
                        field = "key";
                        outputs["value"] = dict.TryGetValue(key, out var value) ? value
                            : (bool)args["returnEmptyIfKeyNotExist"] ? null! : throw ActionModules.Invalid(key);
                        break;
                    case "set": case "setOriginValue": dict[key] = args["value"]; break;
                    case "remove": dict.Remove(key); break;
                    case "clear": dict.Clear(); break;
                    case "keyList": outputs["value"] = dict.Keys.Cast<object>().ToList(); break;
                    case "valueList":
                        var values = new List<object>();
                        foreach (var item in dict.Values) { Check(); values.Add(ActionParameters.ConvertValue(item, ActionValueType.Text)); }
                        outputs["value"] = values; break;
                    case "reverse":
                        var reversed = new Dictionary<string, object>(StringComparer.Ordinal);
                        foreach (var pair in dict)
                        {
                            Check(); if (pair.Value is not string text || !reversed.TryAdd(text, pair.Key)) throw ActionModules.Invalid(pair.Key);
                        }
                        outputs["value"] = reversed; break;
                    case "dictToQueryString": case "dictToQueryStringNoEncode":
                        string Encode(string text) => method == "dictToQueryString" ? WebUtility.UrlEncode(text) : text;
                        var pairs = new List<string>();
                        foreach (var pair in dict) { Check(); pairs.Add(Encode(pair.Key) + "=" + Encode((string)ActionParameters.ConvertValue(pair.Value, ActionValueType.Text))); }
                        outputs["value"] = string.Join("&", pairs); break;
                }
            }
            Check(); return new(true, outputs);
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidDataException or Newtonsoft.Json.JsonException)
        {
            return new(false, new() { ["isSuccess"] = false }, All[0].Inputs.Single(p => p.Key == field).DisplayLabel + ": " + ex.Message);
        }
    }
}
