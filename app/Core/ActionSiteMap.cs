using System.IO;
using Clockwork.I18n;

namespace Clockwork.Core;

public sealed record ActionSiteMapRequest(string Url, string Mode);
public sealed record ActionSiteMapReply(bool Success, string Path, string? Error = null);

public static class ActionSiteMap
{
    // This is Clockwork's existing source-mapping business, not a Quicker system-module contract.
    public const string Key = "clockwork:siteMap";
    public static readonly ActionModule Module = new(Key, "Kind_siteMap", [
        new("url", ActionValueType.Text, "Ed_Url", Required: true),
        new("mode", ActionValueType.Text, "Ed_SiteMapAction", "open", Required: true),
        new("stopIfFail", ActionValueType.Boolean, "Flow_StopIfFail", "true")
    ], [new("isSuccess", ActionValueType.Boolean, "Flow_Success"), new("path", ActionValueType.Text, "Flow_SiteMapPath")]);
    public static (string Key, string Label)[] Choices(string field) => field == "mode"
        ? [("open", "Val_SiteMapOpen"), ("reveal", "Val_SiteMapReveal"), ("none", "Val_SiteMapNone")] : [];
    public static string Mode(string value) => value is "open" or "reveal" or "none" ? value : throw ActionModules.Invalid("mode");
    public static string Url(string value) => value.Length <= 262144 && !value.Contains('\0') ? value : throw ActionModules.Invalid("url");

    public static ActionModuleResult Execute(ActionSiteMapRequest request,
        Func<ActionSiteMapRequest, Func<bool>, ActionSiteMapReply>? run, Func<bool> cancelled)
    {
        void Check() { if (cancelled()) throw new OperationCanceledException(); }
        Check(); ActionSiteMapReply reply;
        try { reply = run?.Invoke(request, cancelled) ?? new(false, "", Strings.Get("Flow_OpUnavailable")); }
        catch (OperationCanceledException) when (cancelled()) { throw; }
        catch (Exception error) { reply = new(false, "", error.Message); }
        Check();
        string path = reply.Path ?? "";
        bool valid = path.Length == 0 || path.Length <= 32767 && path.IndexOfAny(['\r', '\n', '\0', '"']) < 0 && Path.IsPathFullyQualified(path);
        bool success = reply.Success && valid && path.Length > 0;
        return new(success, new() { ["isSuccess"] = success, ["path"] = valid ? path : "" }, success ? null
            : reply.Error ?? Strings.Get("Input_Invalid") + " " + Strings.Get("Flow_SiteMapPath"));
    }
}
