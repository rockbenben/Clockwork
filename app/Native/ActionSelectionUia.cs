using System.Text;
using System.Windows.Automation;
using Clockwork.Core;
using Clockwork.Engine;
using Clockwork.I18n;

namespace Clockwork.Native;

internal static class ActionSelectionUia
{
    internal static SelectedTextResult Read(nint target, Func<bool> cancelled, bool acceptEmptySelection = false)
    {
        if (Win32.InTestHost) throw new InvalidOperationException("native UIA selection requires an explicit test replacement");
        if (cancelled()) throw new OperationCanceledException();
        try
        {
            uint process = Win32.WindowPid(target);
            if (target == 0 || process == Environment.ProcessId || !Win32.SameOrLowerIntegrity(process)) return Failed();
            using var identity = WindowWaitIdentity.Acquire(target.ToInt64(), new WindowWaitNative());
            return ReadElement(() => AutomationElement.FocusedElement,
                () => identity.State == ActionWindowTargetState.Present && Win32.GetForegroundWindow() == target, cancelled, acceptEmptySelection);
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception error) { return Failed(error.Message); }
    }
    internal static SelectedTextResult ReadElement(Func<AutomationElement?> element, Func<bool> current, Func<bool> cancelled, bool acceptEmptySelection = false)
    {
        string? text = null;
        try
        {
            SystemCommands.RunUia(() => {
                Check(current, cancelled);
                var focused = element();
                if (focused == null || focused.Current.IsPassword || !focused.TryGetCurrentPattern(TextPattern.Pattern, out var value)
                    || value is not TextPattern pattern || pattern.SupportedTextSelection == SupportedTextSelection.None) return;
                var ranges = pattern.GetSelection();
                if (ranges.Length > 10_000) throw new InvalidOperationException(Strings.Get("Flow_SelectionTooLarge"));
                text = Collect(ranges.Select(range => new Func<int, string>(range.GetText)).ToArray(), current, cancelled);
                Check(current, cancelled);
            }, cancelled);
            return text != null && (text.Length != 0 || acceptEmptySelection) ? new(true, text) : Failed();
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception error) { return Failed(error.Message); }
    }
    private static void Check(Func<bool> current, Func<bool> cancelled)
    {
        if (cancelled()) throw new OperationCanceledException();
        if (!current()) throw new InvalidOperationException(Strings.Get("Flow_OutputTarget"));
    }
    internal static string Collect(IReadOnlyList<Func<int, string>> ranges, Func<bool> current, Func<bool> cancelled)
    {
        const int limit = 8 * 1024 * 1024;
        if (ranges.Count > 10_000) throw new InvalidOperationException(Strings.Get("Flow_SelectionTooLarge"));
        var text = new StringBuilder();
        foreach (var range in ranges)
        {
            Check(current, cancelled);
            string value = range(limit - text.Length + 1); Check(current, cancelled);
            if (value.Length == 0) continue;
            int separator = text.Length > 0 ? 2 : 0;
            if ((long)text.Length + value.Length + separator > limit) throw new InvalidOperationException(Strings.Get("Flow_SelectionTooLarge"));
            if (separator > 0) text.Append("\r\n"); text.Append(value);
        }
        return text.ToString();
    }
    private static SelectedTextResult Failed(string? detail = null)
    {
        string message = Strings.Get("Flow_SelectionUiaFailed");
        return new(false, "", message + (string.IsNullOrEmpty(detail) || detail == message ? "" : " " + detail));
    }
}
