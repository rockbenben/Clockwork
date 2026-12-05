using System.Windows;
using System.Windows.Threading;
using System.Windows.Interop;
using Clockwork.Core;
using Clockwork.Native;

namespace Clockwork.Views;

internal static class ActionAppointmentTimingEditor
{
    internal static ReminderEditorWindow Create(ActionAppointmentTiming timing, bool allowRelative)
        => new(timing.ToReminder(), actions: new(), timingOnly: true, allowRelativeTiming: allowRelative);

    public static ActionAppointmentTiming? Edit(Window? owner, ActionAppointmentTiming timing, Func<bool>? cancelled = null, bool allowRelative = false)
    {
        if (cancelled?.Invoke() == true) return null;
        var editor = Create(timing, allowRelative);
        if (owner?.IsVisible == true) { editor.Owner = owner; editor.ShowActivated = owner.ShowActivated; }
        else
        {
            editor.WindowStartupLocation = WindowStartupLocation.CenterScreen;
            editor.Topmost = true;
        }
        DialogForeground.Arm(editor, cancelled);
        // Close one enabled frame at a time. A different invocation's modal must unwind on its own.
        var timer = new DispatcherTimer(DispatcherPriority.Normal, editor.Dispatcher) { Interval = TimeSpan.FromMilliseconds(100) };
        // ShowDialog disables native HWNDs without changing WPF's IsEnabled dependency property.
        bool Enabled(Window window) => Win32.IsWindowEnabled(new WindowInteropHelper(window).Handle);
        Window? EnabledChild(Window window)
        {
            foreach (var child in window.OwnedWindows.Cast<Window>().ToArray())
            {
                var nested = EnabledChild(child);
                if (nested != null) return nested;
                if (child.IsVisible && Enabled(child)) return child;
            }
            return null;
        }
        timer.Tick += (_, _) =>
        {
            if (cancelled?.Invoke() != true || !editor.IsVisible) return;
            if (EnabledChild(editor) is { } child) { child.Close(); return; }
            if (Enabled(editor)) { timer.Stop(); editor.DialogResult = false; }
        };
        if (cancelled != null) timer.Start();
        try { return editor.ShowDialog() == true && cancelled?.Invoke() != true ? ActionAppointmentTiming.FromReminder(editor.Result!) : null; }
        finally { timer.Stop(); }
    }
}
