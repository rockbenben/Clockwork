using System.Windows;
using System.Windows.Interop;
using Clockwork.Native;

namespace Clockwork.Views;

internal static class DialogForeground
{
    internal static void Arm(Window dialog, Func<bool>? cancelled = null)
    {
        if (!dialog.ShowActivated || Win32.InTestHost) return;

        var previous = Win32.GetForegroundWindow();
        bool firstRender = true;
        int stopped = 0;
        dialog.Closed += (_, _) => Interlocked.Exchange(ref stopped, 1);

        dialog.ContentRendered += async (_, _) =>
        {
            if (!firstRender) return;
            firstRender = false;
            var handle = new WindowInteropHelper(dialog).Handle;
            // Another modal may have just closed, briefly leaving no foreground before Windows restores it.
            var original = previous == 0 ? Win32.GetForegroundWindow() : previous;
            bool IsForeground() => Win32.GetForegroundWindow() == handle;
            bool CanActivate() => Volatile.Read(ref stopped) == 0 && cancelled?.Invoke() != true
                && Win32.IsWindowVisible(handle) && Win32.IsWindowEnabled(handle)
                && StillAtOriginalForeground(handle, original, Win32.GetForegroundWindow());

            // Some presenters create the HWND to place it on the correct monitor. Wait until it is visible,
            // then leave its dispatcher free to service the window messages that activation can send back.
            if (!CanActivate()) return;
            await Task.Run(() => ForegroundNudge.Activate(handle, isCurrent: CanActivate));
            // The input queues have detached by now. Check the real foreground, even if WPF raised Activated.
            if (IsForeground()) return;
            await Task.Delay(250);
            if (!CanActivate()) return;
            await Task.Run(() => ForegroundNudge.Activate(handle, isCurrent: CanActivate));
            if (CanActivate())
                App.Instance?.AppendErrorLog($"dialog shown but foreground not acquired: {dialog.GetType().Name}");
        };
    }

    internal static bool StillAtOriginalForeground(nint dialog, nint previous, nint current)
        => current != dialog && (current == 0 || current == previous);
}
