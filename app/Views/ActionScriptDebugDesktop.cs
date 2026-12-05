using System.Windows;
using System.Windows.Interop;
using Clockwork.Core;
using Clockwork.Native;

namespace Clockwork.Views;

public interface IActionScriptDebugDesktop : IDisposable
{
    void CaptureTarget();
    bool RestoreTarget(bool required);
    void ShowEditor(Window window);
}

internal sealed class ActionScriptDebugDesktop : IActionScriptDebugDesktop
{
    private readonly object _gate = new();
    private readonly IWindowOperationNative _native;
    private readonly Func<long> _foreground;
    private WindowWaitIdentity? _identity;
    private long _target;
    private bool _failed;
    internal ActionScriptDebugDesktop() : this(new WindowOperationApi(), () => Win32.ForegroundWindowOfOthers().ToInt64()) { }
    internal ActionScriptDebugDesktop(IWindowOperationNative native, Func<long> foreground) { _native = native; _foreground = foreground; }
    public void CaptureTarget()
    {
        if (Win32.InTestHost && _native is WindowOperationApi) throw new InvalidOperationException("debug desktop requires an explicit test replacement");
        lock (_gate)
        {
            long handle = _foreground();
            if (handle == 0 || handle == _target) return;
            _identity?.Dispose(); _identity = null; _target = handle; _failed = true;
            _identity = WindowWaitIdentity.Acquire(handle, _native.Identity); _failed = false;
        }
    }
    public bool RestoreTarget(bool required)
    {
        if (Win32.InTestHost && _native is WindowOperationApi) throw new InvalidOperationException("debug desktop requires an explicit test replacement");
        lock (_gate)
        {
            if (_target == 0) return !required && !_failed;
            bool Current() => !_failed && _identity?.State == ActionWindowTargetState.Present;
            if (!Current()) return false;
            if (_native.Minimized(_target)) _native.Show(_target, 9);
            return _native.Activate(_target, Current) && Current() && _native.Foreground() == _target;
        }
    }
    public void ShowEditor(Window window)
    {
        if (Win32.InTestHost) throw new InvalidOperationException("debug desktop requires an explicit test replacement");
        var handle = new WindowInteropHelper(window).Handle;
        ActivateEditor(handle.ToInt64());
    }
    internal bool ActivateEditor(long handle)
    {
        if (Win32.InTestHost && _native is WindowOperationApi) throw new InvalidOperationException("debug desktop requires an explicit test replacement");
        if (handle == 0) return false;
        // The foreground pump rechecks this on its own thread; WPF properties cannot be read there.
        using var identity = WindowWaitIdentity.Acquire(handle, _native.Identity);
        return _native.Activate(handle, () => identity.State == ActionWindowTargetState.Present);
    }
    public void Dispose() { lock (_gate) { _identity?.Dispose(); _identity = null; _target = 0; _failed = false; } }
}
