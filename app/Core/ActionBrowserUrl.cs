using Clockwork.I18n;

namespace Clockwork.Core;

public sealed record ActionBrowserUrlReply(bool Success, string Url, string? Error = null);

public static class ActionBrowserUrl
{
    public const string Key = "sys:getChromeUrl";
    public static readonly ActionModule Module = new(Key, "Kind_browserUrl",
        [new("stopIfFail", ActionValueType.Boolean, "Flow_StopIfFail", "true")],
        [new("isSuccess", ActionValueType.Boolean, "Flow_Success"), new("output", ActionValueType.Text, "Ed_Url")]);

    public static ActionModuleResult Execute(Func<Func<bool>, ActionBrowserUrlReply>? read, Func<bool> cancelled)
    {
        void Check() { if (cancelled()) throw new OperationCanceledException(); }
        Check(); ActionBrowserUrlReply reply;
        try { reply = read?.Invoke(cancelled) ?? new(false, "", Strings.Get("Flow_OpUnavailable")); }
        catch (OperationCanceledException) when (cancelled()) { throw; }
        catch (Exception error) { reply = new(false, "", error.Message); }
        Check();
        bool success = reply.Success && !string.IsNullOrWhiteSpace(reply.Url) && reply.Url.Length <= 262144 && !reply.Url.Contains('\0');
        return new(success, new() { ["isSuccess"] = success, ["output"] = success ? reply.Url : "" },
            success ? null : reply.Error ?? Strings.Get("Flow_BrowserUrlFailed"));
    }
}
