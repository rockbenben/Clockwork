using System.Windows.Threading;
using Clockwork.Core;

namespace Clockwork.Native;

internal readonly record struct ExplorerVisit(long Handle, uint Process, uint Thread, long Order);

internal sealed class ExplorerPathManager : IDisposable
{
    private readonly object _gate = new();
    private readonly AutoResetEvent _wake = new(false);
    private readonly Thread _worker;
    private readonly Func<ExplorerVisit, Action, string?> _read;
    private readonly Action<Exception> _error;
    private readonly ExplorerPathHistory _history = new();
    private ExplorerVisit? _last, _pending;
    private long _order;
    private bool _active, _closing;
    private ForegroundWatch? _watch;
    private DispatcherTimer? _timer;
    internal ExplorerPathManager(Func<ExplorerVisit, Action, string?> read, Action<Exception> error)
    {
        _read = read; _error = error;
        _worker = new Thread(Work) { IsBackground = true, Name = "Clockwork Explorer paths" };
        _worker.SetApartmentState(ApartmentState.STA); _worker.Start();
    }
    internal static ExplorerPathManager Create(Action<Exception> error)
    {
        if (Win32.InTestHost) throw new InvalidOperationException("Explorer observation requires an explicit test replacement");
        var manager = new ExplorerPathManager((visit, check) => {
            void Current()
            {
                check(); if (ShellExplorerPath.Identity((nint)visit.Handle) != (visit.Process, visit.Thread)) throw new OperationCanceledException();
            }
            try { Current(); string? path = ShellExplorerPath.CurrentPath((nint)visit.Handle, false, false, Current); Current(); return path; }
            catch (InvalidOperationException) { return null; }
        }, error);
        try
        {
            manager._watch = new ForegroundWatch(window => manager.Capture(window, true));
            manager._timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(500) };
            manager._timer.Tick += (_, _) => manager.Capture(Win32.GetForegroundWindow(), false);
            manager._timer.Start(); manager.Capture(Win32.GetForegroundWindow(), true); return manager;
        }
        catch { manager.Dispose(); throw; }
    }
    private void Capture(nint window, bool entry)
    {
        var identity = ShellExplorerPath.Identity(window);
        Observe(window.ToInt64(), identity.Process, identity.Thread, ShellExplorerPath.IsExplorer(window), entry);
    }
    internal void Observe(long handle, uint process, uint thread, bool explorer, bool entry)
    {
        lock (_gate)
        {
            if (_closing) return;
            if (explorer && handle != 0 && process != 0 && thread != 0)
            {
                if (entry || !_active || _last is not { } previous || previous.Handle != handle || previous.Process != process || previous.Thread != thread)
                {
                    _last = new(handle, process, thread, ++_order); _history.Begin(_order);
                }
                _active = true; _pending = _last;
            }
            else
            {
                if (!_active || _last == null) return;
                _active = false; _pending = _last;
            }
            _wake.Set();
        }
    }
    internal string LastPath => _history.LastPath;
    internal ActionExplorerPathResult Execute(ActionExplorerPathRequest request, Func<bool> cancelled)
    {
        lock (_gate) if (_closing) throw new ObjectDisposedException(nameof(ExplorerPathManager));
        bool Stopped() { if (cancelled()) return true; lock (_gate) return _closing; }
        return ShellExplorerPath.Execute(request, () => _history.LastPath, Stopped);
    }
    private void Check() { lock (_gate) if (_closing) throw new OperationCanceledException(); }
    private void Report(Exception error) { try { _error(error); } catch { } }
    private void Work()
    {
        try
        {
            while (true)
            {
                _wake.WaitOne(); ExplorerVisit? visit;
                lock (_gate) { if (_closing) return; visit = _pending; _pending = null; }
                if (visit == null) continue;
                try
                {
                    string? path = _read(visit.Value, Check);
                    lock (_gate) { if (_closing) return; if (path != null) _history.Observe(visit.Value.Order, path); }
                }
                catch (OperationCanceledException) { }
                catch (Exception error) { Report(error); }
            }
        }
        finally { _wake.Dispose(); }
    }
    public void Dispose()
    {
        lock (_gate) { if (_closing) return; _closing = true; _pending = null; _wake.Set(); }
        void StopObservation() { _timer?.Stop(); _watch?.Dispose(); }
        if (_timer == null || _timer.Dispatcher.CheckAccess()) StopObservation();
        else _timer.Dispatcher.BeginInvoke(StopObservation);
        // Keep one worker for a hung provider; exit waits remain bounded.
        if (Thread.CurrentThread != _worker && !_worker.Join(1500)) Report(new TimeoutException("Explorer path observation is still finishing."));
    }
}
