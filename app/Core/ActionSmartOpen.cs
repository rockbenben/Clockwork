using System.IO;
using Clockwork.I18n;

namespace Clockwork.Core;

public sealed record ActionSmartOpenRequest(QuickOpenTarget Target, bool Interactive = true);

public static class ActionSmartOpen
{
    public const string Key = "cw:smartOpen";
    public static readonly ActionModule Module = new(Key, "Flow_SmartOpen", [
        new("text", ActionValueType.Text, "Ed_Text", Required: true, AllowEmpty: true),
        new("stopIfFail", ActionValueType.Boolean, "Flow_StopIfFail", "true"),
    ], [new("isSuccess", ActionValueType.Boolean, "Flow_Success"), new("kind", ActionValueType.Text, "Flow_Type"),
        new("target", ActionValueType.Text, "Ed_Target"), new("errMessage", ActionValueType.Text, "Flow_GroupError")]);
    public static string Text(string value) => value.Length <= 262144 && !value.Contains('\0') ? value : throw ActionModules.Invalid("text");
    public static string Kind(QuickOpenKind kind) => kind switch {
        QuickOpenKind.Url => "url", QuickOpenKind.Path => "path", QuickOpenKind.Magnet => "magnet", QuickOpenKind.Registry => "registry", _ => throw ActionModules.Invalid("kind"),
    };
    public static void Validate(QuickOpenTarget target)
    {
        Kind(target.Kind);
        if (string.IsNullOrWhiteSpace(target.Target) || target.Target.Length > 262144 || target.Target.Any(char.IsControl)) throw ActionModules.Invalid("target");
        bool valid = target.Kind switch {
            QuickOpenKind.Registry => target.Target.Length <= 32767 && SmartOpen.NormalizeRegistryKey(target.Target) == target.Target,
            QuickOpenKind.Path => target.Target.Length <= 32767 && Path.IsPathFullyQualified(target.Target) && !target.Target.Contains('"'),
            QuickOpenKind.Magnet => target.Target.StartsWith("magnet:?", StringComparison.OrdinalIgnoreCase) && target.Target.Length > 8,
            _ => Uri.TryCreate(target.Target, UriKind.Absolute, out var uri) && !uri.IsFile && uri.Scheme.Length > 1
                && (uri.Scheme is "http" or "https" or "ftp" or "mailto" || target.Target.Contains("://", StringComparison.Ordinal)),
        };
        if (!valid) throw ActionModules.Invalid("target");
    }
    public static ActionModuleResult Execute(string text, bool interactive, Action<ActionSmartOpenRequest, Func<bool>>? open, Func<bool> cancelled)
    {
        void Check() { if (cancelled()) throw new OperationCanceledException(); }
        var outputs = new Dictionary<string, object> { ["isSuccess"] = false, ["errMessage"] = "" }; string error = "";
        try {
            Check(); Text(text);
            var target = SmartOpen.Classify(text) ?? throw new InvalidOperationException(Strings.Get("Flow_SmartUnrecognized")); Check(); Validate(target);
            outputs["kind"] = Kind(target.Kind); outputs["target"] = target.Target;
            if (target.Kind == QuickOpenKind.Registry && !interactive) throw new InvalidOperationException(Strings.Get("Flow_SmartRegistryInteractive"));
            if (open == null) throw new InvalidOperationException(Strings.Get("Flow_OpUnavailable"));
            Check(); open(new(target, interactive), cancelled); Check();
        } catch (OperationCanceledException) when (cancelled()) { throw; }
        catch (Exception failure) { error = failure.Message.Length > 0 ? failure.Message : Strings.Get("Flow_OpUnavailable"); }
        Check(); bool success = error.Length == 0; outputs["isSuccess"] = success; outputs["errMessage"] = error;
        return new(success, outputs, success ? null : error);
    }
}
