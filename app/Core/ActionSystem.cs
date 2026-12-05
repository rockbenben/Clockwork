using Clockwork.I18n;

namespace Clockwork.Core;

public interface IActionSystemOperations : IDisposable
{
    long RecycleItems();
    void Execute(string operation);
}

public sealed record ActionSystemRequest(string Operation, bool AllowUnattended = false, bool Interactive = true);

// These are Clockwork business operations; the V2 catalog does not define this module.
public static class ActionSystem
{
    public const string Key = "cw:system";
    public static readonly string[] Operations = ["showDesktop", "lockScreen", "monitorOff", "sleep", "hibernate", "signOut", "restart", "shutdown", "emptyRecycleBin", "notificationsOn", "notificationsOff"];
    public static readonly ActionModule Module = new(Key, "Kind_system", [
        new("operation", ActionValueType.Text, "Flow_Type", "showDesktop", Required: true),
        new("allowUnattended", ActionValueType.Boolean, "Ed_AllowUnattended", "false"),
        new("stopIfFail", ActionValueType.Boolean, "Flow_StopIfFail", "true"),
    ], [new("isSuccess", ActionValueType.Boolean, "Flow_Success"), new("attempted", ActionValueType.Boolean, "Flow_SystemAttempted"), new("errMessage", ActionValueType.Text, "Flow_GroupError")]);
    public static string Operation(string value) => Operations.Contains(value) ? value : throw ActionModules.Invalid("operation");
    public static bool Destructive(string value) => value is "signOut" or "restart" or "shutdown" or "emptyRecycleBin";
    public static bool RequiresUnattendedPermission(string value) => value is "signOut" or "restart" or "shutdown";
    public static bool UsesInput(ActionProgramStep step, string key)
        => step.Module != Key || key != "allowUnattended" || step.Inputs.GetValueOrDefault("operation") is not { Variable.Length: 0 } input
            || !Operations.Contains(input.Value) || RequiresUnattendedPermission(input.Value);
    public static (string Key, string Label)[] Choices(string key)
        => key == "operation" ? Operations.Select(value => (value, "Sys_" + value)).ToArray() : [];

    public static ActionModuleResult Execute(ActionSystemRequest request, Func<IActionSystemOperations>? create, Func<string, bool>? confirm, Func<bool> cancelled)
    {
        void Check() { if (cancelled()) throw new OperationCanceledException(); }
        bool attempted = false; string error = "";
        try {
            Check(); Operation(request.Operation);
            if (RequiresUnattendedPermission(request.Operation) && !request.Interactive && !request.AllowUnattended) throw new InvalidOperationException(Strings.Get("Flow_SystemUnattended"));
            using var source = create?.Invoke() ?? throw new InvalidOperationException(Strings.Get("Flow_OpUnavailable")); Check();
            bool empty = false;
            if (request.Operation == "emptyRecycleBin") {
                long count = source.RecycleItems(); Check();
                if (count < 0) throw ActionModules.Invalid("recycleItems"); empty = count == 0;
            }
            if (!empty) {
                if (Destructive(request.Operation) && request.Interactive) {
                    if (confirm == null) throw new InvalidOperationException(Strings.Get("Flow_OpUnavailable"));
                    bool accepted = confirm(request.Operation); Check();
                    if (!accepted) throw new InvalidOperationException(Strings.Get("Flow_SystemCanceled"));
                }
                Check(); attempted = true; source.Execute(request.Operation); Check();
            }
        } catch (OperationCanceledException) when (cancelled()) { throw; }
        catch (Exception failure) { error = string.IsNullOrEmpty(failure.Message) ? Strings.Get("Flow_SystemFailed") : failure.Message; }
        Check(); bool success = error.Length == 0;
        return new(success, new Dictionary<string, object> { ["isSuccess"] = success, ["attempted"] = attempted, ["errMessage"] = error }, success ? null : error);
    }
}
