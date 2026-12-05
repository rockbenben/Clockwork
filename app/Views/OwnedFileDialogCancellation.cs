using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;
using Clockwork.Core;
using Clockwork.Native;

namespace Clockwork.Views;

internal sealed class OwnedFileDialogCancellation : IDisposable
{
    private delegate bool EnumCallback(nint window, nint data);
    [DllImport("user32.dll")] private static extern bool EnumThreadWindows(uint thread, EnumCallback callback, nint data);
    [DllImport("kernel32.dll")] private static extern uint GetCurrentThreadId();
    private readonly nint _owner;
    private readonly uint _thread;
    private readonly Func<bool> _cancelled;
    private readonly HashSet<nint> _before;
    private readonly DispatcherTimer _timer;
    private readonly WindowWaitNative _native = new();
    private readonly WindowWaitIdentity _ownerIdentity;
    private WindowWaitIdentity? _dialogIdentity;
    private nint _dialog;
    private bool _disposed;

    internal OwnedFileDialogCancellation(Window owner, Func<bool> cancelled)
    {
        _owner = new WindowInteropHelper(owner).Handle; _thread = GetCurrentThreadId(); _cancelled = cancelled;
        if (_owner == 0 || _native.Identity(_owner.ToInt64()) != ((uint)Environment.ProcessId, _thread)) throw new InvalidOperationException("File picker owner must belong to this UI thread.");
        _ownerIdentity = WindowWaitIdentity.Acquire(_owner.ToInt64(), _native); _before = Snapshot().ToHashSet();
        _timer = new DispatcherTimer(DispatcherPriority.Normal, owner.Dispatcher) { Interval = TimeSpan.FromMilliseconds(100) };
        _timer.Tick += (_, _) => Poll(); _timer.Start();
    }
    private nint[] Snapshot()
    {
        var windows = new List<nint>(); EnumThreadWindows(_thread, (window, _) => { windows.Add(window); return true; }, 0); return windows.ToArray();
    }
    private bool OwnDialog(nint window) => _native.Exists(window.ToInt64()) && Win32.GetClassName(window) == "#32770"
        && _native.Identity(window.ToInt64()) == ((uint)Environment.ProcessId, _thread);
    internal void Poll()
    {
        if (_disposed || !_cancelled() || _ownerIdentity.State != ActionWindowTargetState.Present) return;
        var windows = Snapshot();
        if (_dialog == 0)
        {
            var candidates = windows.Where(w => !_before.Contains(w) && OwnDialog(w) && Win32.GetWindow(w, 4) == _owner).ToArray();
            if (candidates.Length != 1) return;
            _dialog = candidates[0]; _dialogIdentity = WindowWaitIdentity.Acquire(_dialog.ToInt64(), _native);
        }
        if (_dialogIdentity?.State != ActionWindowTargetState.Present) return;
        var enabled = windows.Where(OwnDialog).Where(w => Win32.IsWindowEnabled(w) && DescendsFrom(w, _dialog)).ToArray();
        if (enabled.Length != 1) return;
        nint target = enabled[0];
        if (_dialogIdentity.State == ActionWindowTargetState.Present && OwnDialog(target) && DescendsFrom(target, _dialog) && Win32.IsWindowEnabled(target))
            if (Win32.PostMessage(target, Win32.WM_CLOSE, 0, 0) == 0) App.Instance?.AppendErrorLog("Unable to close the owned file picker after cancellation.");
    }
    private bool DescendsFrom(nint window, nint root)
    {
        var visited = new HashSet<nint>();
        for (int i = 0; i < 16 && window != 0 && visited.Add(window); i++, window = Win32.GetWindow(window, 4))
        { if (!OwnDialog(window)) return false; if (window == root) return true; }
        return false;
    }
    public void Dispose()
    {
        if (_disposed) return; _disposed = true; _timer.Stop();
        try { _dialogIdentity?.Dispose(); } finally { _ownerIdentity.Dispose(); }
    }
}
