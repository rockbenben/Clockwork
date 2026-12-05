using Clockwork.Core;
using Clockwork.Native;

namespace Clockwork.Views;

internal sealed class ActionDialogFocus : IDisposable
{
    private readonly nint _handle;
    private readonly WindowWaitIdentity _identity;
    private ActionDialogFocus(nint handle, WindowWaitIdentity identity) { _handle = handle; _identity = identity; }
    internal static ActionDialogFocus? Capture()
    {
        nint handle = Win32.GetForegroundWindow();
        try { return new(handle, WindowWaitIdentity.Acquire(handle.ToInt64(), new WindowWaitNative())); }
        catch (ActionWindowTargetException) { return null; }
    }
    internal void Restore(nint dialog, nint owner)
    {
        bool Current()
        {
            nint foreground = Win32.GetForegroundWindow();
            return _identity.State == ActionWindowTargetState.Present && Win32.IsWindowEnabled(_handle)
                && (foreground == dialog || foreground == owner || foreground == _handle);
        }
        if (Win32.GetForegroundWindow() != _handle && Current() && !ForegroundNudge.Activate(_handle, isCurrent: Current))
            App.Instance?.AppendErrorLog("Dialog closed but the original foreground could not be restored.");
    }
    public void Dispose() => _identity.Dispose();
}
