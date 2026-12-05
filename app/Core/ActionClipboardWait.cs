using Clockwork.I18n;

namespace Clockwork.Core;

public sealed record ActionClipboardSnapshot(uint Sequence, long ElapsedMs = -1);

public static class ActionClipboardWait
{
    public const string Key = "sys:waitClipboardChange";
    public static readonly ActionModule Module = new(Key, "Flow_WaitClipboard",
        [new("maxWaitSeconds", ActionValueType.Number, "Flow_WaitSeconds", "10"), new("recentChangeMs", ActionValueType.Integer, "Flow_RecentChange", "10"),
         new("monitorWaitWin", ActionValueType.Boolean, "Flow_MonitorWait", "false"), new("stopIfFail", ActionValueType.Boolean, "Flow_StopIfFail", "true")],
        [new("isSuccess", ActionValueType.Boolean, "Flow_ClipboardChanged")]);

    public static long Duration(double seconds)
    {
        double milliseconds = seconds * 1000;
        if (!double.IsFinite(milliseconds) || milliseconds < 0 || milliseconds >= long.MaxValue) throw ActionModules.Invalid("maxWaitSeconds");
        return (long)Math.Ceiling(milliseconds);
    }
    public static ActionModuleResult Execute(long maximumMs, long recentMs, Func<ActionClipboardSnapshot> snapshot,
        Func<bool> cancelled, Func<bool> windowClosed, Func<int, bool> wait, Func<long> milliseconds)
    {
        void Check() { if (cancelled()) throw new OperationCanceledException(); }
        ActionModuleResult Result(bool success, string? error = null) => new(success, new() { ["isSuccess"] = success }, error);
        Check(); long started = milliseconds();
        try
        {
            var initial = snapshot(); Check();
            if (initial.Sequence == 0) throw new InvalidOperationException(Strings.Get("Flow_ClipboardUnavailable"));
            if (windowClosed()) return Result(false, Strings.Get("Flow_WaitClosed"));
            if (initial.ElapsedMs >= 0 && initial.ElapsedMs <= recentMs) return Result(true);
            while (true)
            {
                Check(); if (windowClosed()) return Result(false, Strings.Get("Flow_WaitClosed"));
                long elapsed = Math.Max(0, milliseconds() - started);
                if (elapsed >= maximumMs) return Result(false, Strings.Get("Flow_WaitTimeout"));
                if (!wait((int)Math.Min(10, maximumMs - elapsed))) throw new OperationCanceledException();
                Check(); var current = snapshot(); Check();
                if (windowClosed()) return Result(false, Strings.Get("Flow_WaitClosed"));
                if (current.Sequence == 0) throw new InvalidOperationException(Strings.Get("Flow_ClipboardUnavailable"));
                if (current.Sequence != initial.Sequence) return Result(true);
            }
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex) { return Result(false, ex.Message); }
    }
}
