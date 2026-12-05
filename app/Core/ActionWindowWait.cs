using System.IO;
using Clockwork.I18n;

namespace Clockwork.Core;

public sealed record ActionWindowRequest(string WaitFor, string TargetType, long Handle, string TitleContains,
    string ProcessName, string ClassName, bool IncludeHidden, double TimeoutSeconds)
{
    internal bool ForKeyboardInput { get; init; }
}
public sealed record ActionWindowInfo(long Handle, string Title, string ProcessName, string ClassName, bool Visible, bool Foreground, bool Minimized);
public enum ActionWindowTargetState { Present, Destroyed, Reused }
public sealed record ActionWindowScan(IReadOnlyList<ActionWindowInfo> Windows, ActionWindowTargetState TargetState = ActionWindowTargetState.Present);
public interface IActionWindowProbe : IDisposable { ActionWindowScan Check(Func<bool> cancelled); }
public sealed class ActionWindowTargetException(string message, Exception? inner = null) : Exception(message, inner);

public static class ActionWindowWait
{
    public const string Key = "sys:waitWindow";
    public static readonly string[] Conditions = ["appeared", "disappeared", "foreground", "minimized", "restored"];
    public static readonly string[] TargetTypes = ["query", "handle"];
    public static readonly ActionModule Module = new(Key, "Flow_NativeWindowWait",
        [new("waitFor", ActionValueType.Text, "Flow_WindowCondition", "appeared"), new("targetType", ActionValueType.Text, "Flow_WindowTarget", "query"),
         new("hWnd", ActionValueType.Integer, "Flow_WindowHandle", "0"), new("titleContains", ActionValueType.Text, "Flow_WindowTitleContains"),
         new("processName", ActionValueType.Text, "Col_Process"), new("className", ActionValueType.Text, "Flow_WindowClass"),
         new("includeHidden", ActionValueType.Boolean, "Flow_WindowIncludeHidden", "false"), new("timeoutSeconds", ActionValueType.Number, "Flow_WaitSeconds", "10.0"),
         new("stopIfFail", ActionValueType.Boolean, "Flow_StopIfFail", "true")],
        [new("isSuccess", ActionValueType.Boolean, "Flow_Success"), new("outcome", ActionValueType.Text, "Flow_WindowOutcome"),
         new("hWnd", ActionValueType.Integer, "Flow_WindowHandle"), new("matchedCount", ActionValueType.Integer, "Flow_WindowCount"),
         new("title", ActionValueType.Text, "Flow_WaitTitle"), new("processName", ActionValueType.Text, "Col_Process"),
         new("className", ActionValueType.Text, "Flow_WindowClass"), new("isVisible", ActionValueType.Boolean, "Flow_WindowVisible"),
         new("isForeground", ActionValueType.Boolean, "Flow_WindowForeground"), new("isMinimized", ActionValueType.Boolean, "Flow_WindowMinimized"),
         new("elapsedMs", ActionValueType.Integer, "Flow_WindowElapsed"), new("attemptCount", ActionValueType.Integer, "Flow_WindowAttempts"),
         new("message", ActionValueType.Text, "Flow_Message")]);
    private static string? FixedTarget(ActionProgramStep step) => step.Inputs.GetValueOrDefault("targetType") is { Variable.Length: 0 } p
        ? TargetTypes.Contains(p.Value) ? p.Value : null : step.Inputs.ContainsKey("targetType") ? null : "query";
    public static bool UsesInput(ActionProgramStep step, string key) => step.Module != Key || FixedTarget(step) is not { } target
        || key == "hWnd" && target == "handle" || key is not ("hWnd" or "titleContains" or "processName" or "className" or "includeHidden")
        || target == "query" && key != "hWnd";
    public static (string Key, string Label)[] Choices(string key) => (key == "waitFor" ? Conditions : key == "targetType" ? TargetTypes : [])
        .Select(value => (value, "Flow_Window_" + value)).ToArray();
    public static string ProcessFilter(string value)
    {
        value = value.Trim();
        if (value.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || value.Contains('/') || value.Contains('\\')) throw new ActionWindowTargetException(Strings.Get("Flow_WindowBadProcess"));
        if (value.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
        {
            value = value[..^4]; if (value.Length == 0) throw new ActionWindowTargetException(Strings.Get("Flow_WindowBadProcess"));
        }
        return value;
    }
    public static bool Matches(ActionWindowRequest request, ActionWindowInfo window) => (request.IncludeHidden || window.Visible)
        && (request.TitleContains.Length == 0 || window.Title.Contains(request.TitleContains, StringComparison.OrdinalIgnoreCase))
        && (request.ProcessName.Length == 0 || window.ProcessName.Length > 0 && window.ProcessName.Equals(request.ProcessName, StringComparison.OrdinalIgnoreCase))
        && (request.ClassName.Length == 0 || window.ClassName.Equals(request.ClassName, StringComparison.OrdinalIgnoreCase));
    public static ActionModuleResult Execute(ActionWindowRequest request, Func<ActionWindowRequest, IActionWindowProbe>? create,
        Func<bool> cancelled, Func<bool> windowClosed, Func<int, bool> wait, Func<long> clock)
    {
        long started = clock(), attempts = 0; ActionWindowInfo? selected = null; long count = 0;
        ActionModuleResult Result(string outcome, string? message = null)
        {
            message ??= outcome == "matched" ? "" : Strings.Get(outcome switch {
                "timedOut" => "Flow_WaitTimeout", "canceled" => "Run_Cancelled", "targetLost" => "Flow_WindowLost", _ => "Flow_WindowInvalid" });
            var values = new Dictionary<string, object> { ["isSuccess"] = outcome == "matched", ["outcome"] = outcome,
                ["hWnd"] = selected?.Handle ?? 0L, ["matchedCount"] = count, ["title"] = selected?.Title ?? "",
                ["processName"] = selected?.ProcessName ?? "", ["className"] = selected?.ClassName ?? "", ["isVisible"] = selected?.Visible ?? false,
                ["isForeground"] = selected?.Foreground ?? false, ["isMinimized"] = selected?.Minimized ?? false,
                ["elapsedMs"] = Math.Max(0, clock() - started), ["attemptCount"] = attempts, ["message"] = message };
            return new(outcome == "matched", values, message.Length == 0 ? null : message);
        }
        try
        {
            if (cancelled() || windowClosed()) return Result("canceled");
            if (!Conditions.Contains(request.WaitFor) || !TargetTypes.Contains(request.TargetType)
                || request.TargetType == "handle" && request.Handle == 0
                || !double.IsFinite(request.TimeoutSeconds) || request.TimeoutSeconds < 0 || request.TimeoutSeconds * 1000 >= long.MaxValue)
                return Result("invalidTarget");
            long maximum = (long)Math.Ceiling(request.TimeoutSeconds * 1000);
            request = request.TargetType == "query" ? request with { ProcessName = ProcessFilter(request.ProcessName) } : request;
            using var probe = (create ?? throw new InvalidOperationException(Strings.Get("Flow_WindowUnavailable")))(request);
            while (true)
            {
                if (cancelled() || windowClosed()) return Result("canceled");
                attempts++;
                var scan = probe.Check(() => cancelled() || windowClosed());
                if (cancelled() || windowClosed()) return Result("canceled");
                if (request.TargetType == "handle" && scan.TargetState != ActionWindowTargetState.Present)
                {
                    selected = null; count = 0;
                    return Result(scan.TargetState == ActionWindowTargetState.Destroyed && request.WaitFor == "disappeared" ? "matched" : "targetLost");
                }
                if (request.TargetType == "handle" && scan.Windows.Count != 1) throw new InvalidOperationException(Strings.Get("Flow_WindowQueryFailed"));
                var candidates = request.TargetType == "query" ? scan.Windows.Where(w => Matches(request, w)).ToArray() : scan.Windows.ToArray();
                if (request.ForKeyboardInput)
                    candidates = candidates.OrderByDescending(w => w.Foreground).ThenByDescending(w => w.Visible).ToArray();
                count = candidates.LongLength;
                bool Satisfies(ActionWindowInfo info) => request.WaitFor switch {
                    "appeared" => true, "foreground" => info.Foreground, "minimized" => info.Minimized, "restored" => !info.Minimized, _ => false };
                selected = candidates.FirstOrDefault(Satisfies) ?? candidates.FirstOrDefault();
                if (maximum > 0 && clock() - started > maximum) return Result("timedOut");
                if (request.WaitFor == "disappeared" ? count == 0 : candidates.Any(Satisfies)) return Result("matched");
                long elapsed = Math.Max(0, clock() - started);
                if (maximum > 0 && elapsed >= maximum) return Result("timedOut");
                int slice = maximum == 0 ? 20 : (int)Math.Min(20, maximum - elapsed);
                if (!wait(slice)) return Result("canceled");
            }
        }
        catch (ActionWindowTargetException ex) { return Result("invalidTarget", ex.Message); }
        catch (OperationCanceledException) { return Result("canceled"); }
        catch (Exception ex) { return Result("error", ex.Message); }
    }
}
