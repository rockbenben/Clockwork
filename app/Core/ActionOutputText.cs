using Clockwork.I18n;

namespace Clockwork.Core;

public sealed record ActionOutputTextRequest(string Content, string Method, long Before, long After, long Between, bool AppendReturn, bool HideInHistory);
public interface IActionTextOutputSession : IDisposable
{
    IDisposable EnterPaste();
    void Prepare();
    void CheckTarget();
    void ClipboardReady();
    void Paste();
    void Text(string scalar);
    void Return();
}

public static class ActionOutputText
{
    public const string Key = "sys:outputText";
    public static readonly ActionModule Module = new(Key, "Flow_OutputText", [
        new("content", ActionValueType.Text, "Flow_Text"), new("method", ActionValueType.Text, "Flow_OutputMethod", "paste"),
        new("delayBeforePaste", ActionValueType.Integer, "Flow_OutputBefore", "50"), new("delayAfterPaste", ActionValueType.Integer, "Flow_OutputAfter", "10"),
        new("delayBetweenChar", ActionValueType.Integer, "Flow_OutputBetween", "0"), new("appendReturn", ActionValueType.Boolean, "Flow_OutputReturn", "false"),
        new("hideInHistory", ActionValueType.Boolean, "Flow_OutputHistory", "false"), new("stopIfFail", ActionValueType.Boolean, "Flow_StopIfFail", "true")
    ], [new("isSuccess", ActionValueType.Boolean, "Flow_Success")]);
    public static string Method(string value) => value is "paste" or "input" ? value : throw ActionModules.Invalid("method");
    private static string? FixedMethod(ActionProgramStep step)
    {
        var p = step.Inputs.GetValueOrDefault("method"); string value = p?.Value ?? "paste";
        return (p == null || p.Variable.Length == 0) && value is "paste" or "input" ? value : null;
    }
    public static bool Uses(string method, string key) => key switch {
        "delayBeforePaste" or "delayAfterPaste" or "hideInHistory" => method == "paste", "delayBetweenChar" => method == "input", _ => true,
    };
    public static bool UsesInput(ActionProgramStep step, string key) => step.Module != Key || FixedMethod(step) is not { } method || Uses(method, key);
    public static (string Key, string Label)[] Choices(string key) => key == "method" ? [("input", "Flow_OutputInput"), ("paste", "Flow_OutputPaste")] : [];
    public static string Content(string text)
    {
        for (int i = 0; i < text.Length; i++) {
            if (text[i] == '\0') throw ActionModules.Invalid("content: NUL");
            if (char.IsHighSurrogate(text[i]) && i + 1 < text.Length && char.IsLowSurrogate(text[i + 1])) i++;
            else if (char.IsSurrogate(text[i])) throw ActionModules.Invalid("content: UTF-16");
        }
        return text;
    }
    public static IEnumerable<string> Scalars(string text)
    {
        for (int i = 0; i < text.Length; i++) {
            if (text[i] == '\r') { if (i + 1 < text.Length && text[i + 1] == '\n') i++; yield return "\n"; }
            else if (char.IsHighSurrogate(text[i])) { yield return text.Substring(i, 2); i++; }
            else yield return text[i].ToString();
        }
    }
    public static ActionModuleResult Execute(ActionOutputTextRequest request, Func<IActionTextOutputSession>? create,
        Action<ActionClipboardWriteRequest, Func<bool>> write, Func<int, bool> wait, Func<bool> cancelled)
    {
        void Check() { if (cancelled()) throw new OperationCanceledException(); }
        void Wait(long milliseconds) { Check(); while (milliseconds > 0) { int slice = (int)Math.Min(milliseconds, 50); if (!wait(slice)) throw new OperationCanceledException(); Check(); milliseconds -= slice; } }
        Check();
        try {
            Method(request.Method); Content(request.Content);
            if (request.Method == "paste" ? request.Before < 0 || request.After < 0 : request.Between < 0) throw ActionModules.Invalid("delay");
            if (request.Content.Length == 0 && !request.AppendReturn) return new(true, new() { ["isSuccess"] = true });
            if (create == null) throw new InvalidOperationException(Strings.Get("Flow_OpUnavailable"));
            using var session = create(); Check();
            using var paste = request.Method == "paste" && request.Content.Length > 0 ? session.EnterPaste() : null;
            session.Prepare(); Check();
            if (request.Content.Length > 0 && request.Method == "paste") {
                WriteAndPaste(session, new("text", request.Content, HideInHistory: request.HideInHistory), write, cancelled, Wait, Check, request.Before, request.After);
            }
            else if (request.Method == "input") {
                bool first = true;
                foreach (string scalar in Scalars(request.Content)) { if (!first) Wait(request.Between); Check(); session.Text(scalar); first = false; }
            }
            if (request.AppendReturn) { Check(); session.Return(); }
            Check(); return new(true, new() { ["isSuccess"] = true });
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex) { return new(false, new() { ["isSuccess"] = false }, Strings.Get("Flow_OutputText") + ": " + ex.Message); }
    }
    internal static ActionModuleResult ExecuteClipboardPaste(Func<ActionClipboardWriteRequest> prepare, Func<IActionTextOutputSession>? create,
        Action<ActionClipboardWriteRequest, Func<bool>> write, Func<int, bool> wait, Func<bool> cancelled)
    {
        void Check() { if (cancelled()) throw new OperationCanceledException(); }
        void Wait(long milliseconds) { Check(); if (!wait(checked((int)milliseconds))) throw new OperationCanceledException(); Check(); }
        Check();
        try {
            if (create == null) throw new InvalidOperationException(Strings.Get("Flow_OpUnavailable"));
            using var session = create(); Check();
            var request = prepare(); Check();
            using var paste = session.EnterPaste(); session.Prepare(); Check();
            WriteAndPaste(session, request, write, cancelled, Wait, Check, 50, 10);
            return new(true, new() { ["isSuccess"] = true });
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex) { return new(false, new() { ["isSuccess"] = false }, Strings.Get("Flow_OutputText") + ": " + ex.Message); }
    }
    private static void WriteAndPaste(IActionTextOutputSession session, ActionClipboardWriteRequest request,
        Action<ActionClipboardWriteRequest, Func<bool>> write, Func<bool> cancelled, Action<long> wait, Action check, long before, long after)
    {
        session.CheckTarget(); write(request, cancelled); check(); session.ClipboardReady();
        wait(before); session.Paste(); check(); wait(after);
    }
}
