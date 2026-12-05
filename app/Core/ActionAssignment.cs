using Clockwork.I18n;

namespace Clockwork.Core;

public static class ActionAssignment
{
    public const string Key = "sys:assign";
    public static readonly ActionModule Module = new(Key, "Flow_Assign",
        [new("input", ActionValueType.Any, "Flow_SubprogramInput"), new("stopIfFail", ActionValueType.Boolean, "Flow_StopIfFail", "true")],
        [new("isSuccess", ActionValueType.Boolean, "Flow_Success"), new("output", ActionValueType.Any, "Flow_TextResult")]);

    public static ActionModuleResult Execute(Func<string, object> input, ActionValueType target, Func<bool> cancelled)
    {
        void Check() { if (cancelled()) throw new OperationCanceledException(); }
        Check();
        if (target == ActionValueType.Table) return new(false, new() { ["isSuccess"] = false }, Strings.Get("Flow_TableNoAssign"));
        object value = input("input"); Check();
        try
        {
            value = ActionParameters.ConvertValue(value, target);
            // Assignment creates a container; ordinary bindings deliberately retain their references.
            if (target == ActionValueType.List)
            {
                var copy = new List<object>();
                foreach (var item in (IReadOnlyList<object>)value) { Check(); copy.Add(item); }
                value = copy;
            }
            else if (target == ActionValueType.Dictionary)
            {
                var original = (Dictionary<string, object>)value;
                var copy = new Dictionary<string, object>(original.Comparer);
                foreach (var pair in original) { Check(); copy.Add(pair.Key, pair.Value); }
                value = copy;
            }
            Check(); return new(true, new() { ["isSuccess"] = true, ["output"] = value });
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return new(false, new() { ["isSuccess"] = false }, Strings.Get("Flow_TextResult") + " (" + target + "): " + ex.Message);
        }
    }
}
