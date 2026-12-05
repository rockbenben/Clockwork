namespace Clockwork.Core;

public static class ActionStepGroup
{
    public const string Key = "sys:group";
    public static readonly ActionModule Module = new(Key, "Flow_StepGroup", [
        new("skipErr", ActionValueType.Boolean, "Flow_GroupIgnore", "false"),
        new("skipWhenDebugging", ActionValueType.Boolean, "Flow_GroupSkipDebug", "false"),
        new("useMultiThread", ActionValueType.Boolean, "Flow_GroupParallel", "false"),
        new("waitAny", ActionValueType.Boolean, "Flow_GroupWaitAny", "false"),
        new("cancelRemainingOnWaitAny", ActionValueType.Boolean, "Flow_GroupCancelRemaining", "false")
    ], [new("isSuccess", ActionValueType.Boolean, "Flow_Success"), new("errorMessage", ActionValueType.Text, "Flow_GroupError")]);
}
