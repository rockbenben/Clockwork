using System.Globalization;
using Clockwork.I18n;

namespace Clockwork.Core;

public static class ActionStateStorage
{
    public const string Key = "sys:stateStorage";
    public static readonly string[] Operations = ["readActionState", "saveActionState", "UpdateActionBadge", "UpdateOverlyIcon", "UpdateContextMenu", "readGlobalState", "saveGlobalState"];
    public static readonly ActionModule Module = new(Key, "Flow_StateStorage", [
        new("type", ActionValueType.Text, "Flow_Type", "readActionState", Required: true),
        new("key", ActionValueType.Text, "Col_Name"), new("value", ActionValueType.Text, "Flow_DictValue"),
        new("defaultValue", ActionValueType.Text, "Ed_AskDefault"), new("inputIfEmpty", ActionValueType.Boolean, "Flow_StateAskEmpty", "false"),
        new("prompt", ActionValueType.Text, "Flow_WaitPrompt"), new("overlayIcon", ActionValueType.Text, "Flow_StateOverlay"),
        new("badgeText", ActionValueType.Text, "Flow_StateBadge"), new("badgeColor", ActionValueType.Text, "Flow_StateBadgeColor"),
        new("badgeTextColor", ActionValueType.Text, "Flow_StateBadgeTextColor"), new("actionContextMenu", ActionValueType.Text, "Flow_StateMenu"),
        new("stopIfFail", ActionValueType.Boolean, "Flow_StopIfFail", "true")
    ], [new("isSuccess", ActionValueType.Boolean, "Flow_Success"), new("value", ActionValueType.Any, "Flow_DictValue"), new("isEmpty", ActionValueType.Boolean, "Flow_InputEmpty")]);
    public static string Operation(string value) => Operations.Contains(value) ? value : throw ActionModules.Invalid("type");
    public static bool IsRead(string operation) => operation is "readActionState" or "readGlobalState";
    public static bool UsesInput(string operation, string field) => field is "type" or "stopIfFail" || field switch {
        "key" => IsRead(operation) || operation is "saveActionState" or "saveGlobalState",
        "value" => operation is "saveActionState" or "saveGlobalState",
        "defaultValue" or "inputIfEmpty" or "prompt" => IsRead(operation),
        "overlayIcon" => operation == "UpdateOverlyIcon", "badgeText" or "badgeColor" or "badgeTextColor" => operation == "UpdateActionBadge",
        "actionContextMenu" => operation == "UpdateContextMenu", _ => false,
    };
    private static string? Fixed(ActionProgramStep step) => step.Inputs.GetValueOrDefault("type") is { Variable.Length: 0 } parameter && Operations.Contains(parameter.Value) ? parameter.Value : null;
    public static bool UsesInput(ActionProgramStep step, string field) => step.Module != Key || Fixed(step) is not { } operation || UsesInput(operation, field)
        && (field != "prompt" || step.Inputs.GetValueOrDefault("inputIfEmpty") is not { Variable.Length: 0, Value: "false" });
    public static bool UsesOutput(ActionProgramStep step, string field) => step.Module != Key || Fixed(step) is not { } operation || IsRead(operation);
    public static (string Key, string Label)[] Choices(string field) => field == "type" ? [
        ("readActionState", "Flow_StateRead"), ("saveActionState", "Flow_StateSave"), ("UpdateActionBadge", "Flow_StateBadge"),
        ("UpdateOverlyIcon", "Flow_StateOverlay"), ("UpdateContextMenu", "Flow_StateMenu"),
        ("readGlobalState", "Flow_StateGlobalRead"), ("saveGlobalState", "Flow_StateGlobalSave")
    ] : [];
    internal static void ValidateStep(ActionProgramStep step)
    {
        foreach (var port in Module.Inputs.Where(port => UsesInput(step, port.Key)))
        {
            if (port.Key != "type" && Fixed(step) == null) continue;
            if (step.Inputs.GetValueOrDefault(port.Key) is not { Variable.Length: 0 } binding || binding.Value.StartsWith("$=", StringComparison.Ordinal) || binding.Value.StartsWith("$$", StringComparison.Ordinal)) continue;
            try
            {
                if (port.Key == "type") Operation(binding.Value);
                else if (port.Key == "key") ActionStateValues.Key(binding.Value);
                else if (port.Key is "value" or "defaultValue") ActionStateData.Text(binding.Value);
                else if (port.Key == "badgeText") ActionBadge.Parse(binding.Value, null, null);
                else if (port.Key is "badgeColor" or "badgeTextColor" && binding.Value.Length > 0 && !ActionButtonColor.IsValid(binding.Value)) throw ActionModules.Invalid(port.Key);
                else if (port.Key == "overlayIcon") ActionOverlay.Parse(binding.Value, null);
                else if (port.Key == "actionContextMenu") ActionScriptMenu.Parse(binding.Value);
            }
            catch (Exception error) { throw new ActionExpressionException(ActionExpressionStage.Conversion, binding.Value, 0, binding.Value.Length, error.Message, error).AtStep(step, port.Key); }
        }
    }
    internal static ActionModuleResult Execute(string operation, Func<string, object> input, ActionFlowHost host)
    {
        void Check() { if (host.IsCancelled()) throw new OperationCanceledException(); }
        Check();
        bool read = IsRead(operation), global = operation is "readGlobalState" or "saveGlobalState";
        try
        {
            var context = host.RunContext ?? throw new InvalidOperationException(Strings.Get("Flow_ActionHostMissing"));
            if (read || operation is "saveActionState" or "saveGlobalState")
            {
                if (!context.Runtime.StateValues.Available) throw new InvalidOperationException(Strings.Get("Flow_OpUnavailable"));
                string key = (string)input("key"); ActionStateValues.Key(key); Check();
                if (!read)
                {
                    string value = (string)input("value"); Check();
                    ActionStateAccess.Write(context, key, value == "*NULL*" ? null : value, global); Check(); return new(true, []);
                }
                string? stored = ActionStateAccess.Read(context, key, global); Check();
                string valueText = string.IsNullOrEmpty(stored) ? (string)input("defaultValue") : stored; ActionStateData.Text(valueText);
                bool acquired = stored != null || valueText.Length > 0;
                if (valueText.Length == 0 && (bool)input("inputIfEmpty"))
                {
                    string prompt = (string)input("prompt");
                    var request = new ActionUserInputRequest("text", prompt.Length == 0 ? key : prompt, "", "", "", "", false,
                        "CenterScreen", true, false, false, "", 14, "NO_CONTROL", "", false, context.Action.Name,
                        CultureInfo.ReadOnly((CultureInfo)CultureInfo.CurrentCulture.Clone())) { Owner = host.DialogOwner };
                    Check(); var reply = (host.ReadUserInput ?? throw new InvalidOperationException(Strings.Get("Flow_OpUnavailable")))(request, host.IsCancelled); Check();
                    acquired = reply.Accepted;
                    if (reply.Accepted) { ActionStateAccess.Write(context, key, reply.Text, global); valueText = reply.Text; }
                }
                Check(); return new(true, new() { ["isSuccess"] = acquired, ["value"] = valueText, ["isEmpty"] = valueText.Length == 0 });
            }
            if (context.Host.SavedActionIds?.Contains(context.Action.Id) != true) throw ActionModules.Invalid("actionId");
            switch (operation)
            {
                case "UpdateActionBadge":
                    string text = (string)input("badgeText");
                    string? Color(string field) { string value = (string)input(field); return value.Length == 0 ? null : value; }
                    var badge = text.Length == 0 ? null : ActionBadge.Parse(text, Color("badgeColor"), Color("badgeTextColor"));
                    Check(); (host.SetActionBadge ?? throw new InvalidOperationException(Strings.Get("Flow_OpUnavailable")))(context.Action.Id, badge); break;
                case "UpdateOverlyIcon":
                    var overlay = ActionOverlay.Parse((string)input("overlayIcon"), null);
                    Check(); (host.SetActionOverlay ?? throw new InvalidOperationException(Strings.Get("Flow_OpUnavailable")))(context.Action.Id, overlay); break;
                case "UpdateContextMenu":
                    string definition = (string)input("actionContextMenu"); var menu = definition.Length == 0 ? null : ActionScriptMenu.Parse(definition);
                    Check(); (host.SetActionContextMenu ?? throw new InvalidOperationException(Strings.Get("Flow_OpUnavailable")))(context.Action.Id, menu); break;
                default: throw ActionModules.Invalid("type");
            }
            Check(); return new(true, []);
        }
        catch (Exception error) when (error is not OperationCanceledException and not ActionExpressionException)
        { Check(); return new(false, read ? new() { ["isSuccess"] = false } : [], error.Message); }
    }
}
