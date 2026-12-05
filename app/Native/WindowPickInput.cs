using System.Runtime.InteropServices;

namespace Clockwork.Native;

internal sealed class WindowPickInput(Action<Action> post, Action<int, int> picked, Func<bool> active, Func<int, int, bool> inside,
    IKeyboardWaitNative? replacement = null) : IDisposable
{
    private readonly IKeyboardWaitNative _native = replacement ?? new KeyboardWaitNative();
    private readonly ManualResetEvent _stop = new(false), _ready = new(false);
    private Thread? _thread;
    private Exception? _error;
    private bool _disposed;
    internal Exception? Error => Volatile.Read(ref _error);
    internal void Start()
    {
        if (Win32.InTestHost && _native is KeyboardWaitNative) throw new InvalidOperationException("window picking requires an explicit test replacement");
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_thread != null) throw new InvalidOperationException("window picker input already started");
        _thread = new Thread(Run) { IsBackground = true, Name = "Clockwork window picker" };
        try { _thread.Start(); } catch { _thread = null; throw; }
        _ready.WaitOne(); if (Error is { } error) throw error;
    }
    private void Run()
    {
        nint hook = 0; bool pending = false; int x = 0, y = 0;
        KeyboardWaitHookProc callback = (code, message, data) =>
        {
            if (code == 0 && !_stop.WaitOne(0))
            {
                try
                {
                    var e = Marshal.PtrToStructure<ActionKeyboardSource.MouseData>(data);
                    if ((e.Flags & 3) == 0)
                    {
                        if ((int)message == 0x202 && pending)
                        {
                            pending = false; int selectedX = x, selectedY = y; post(() => picked(selectedX, selectedY)); return 1;
                        }
                        if ((int)message == 0x201 && active() && !inside(e.X, e.Y))
                        {
                            pending = true; x = e.X; y = e.Y; return 1;
                        }
                    }
                }
                catch (Exception ex) { Volatile.Write(ref _error, ex); _stop.Set(); }
            }
            return _native.Next(code, message, data);
        };
        try
        {
            hook = _native.Install(14, callback); _ready.Set();
            while (!_stop.WaitOne(0) && _native.Pump(_stop)) { }
            if (!_stop.WaitOne(0)) throw new InvalidOperationException("window picker input loop ended unexpectedly");
        }
        catch (Exception ex) { Volatile.Write(ref _error, ex); }
        finally
        {
            if (hook != 0) try { _native.Remove(hook); } catch (Exception ex) { Volatile.Write(ref _error, Error == null ? ex : new AggregateException(Error, ex)); }
            GC.KeepAlive(callback); _ready.Set();
        }
    }
    public void Dispose()
    {
        if (_disposed) return;
        _stop.Set(); _thread?.Join(); _disposed = true; _stop.Dispose(); _ready.Dispose();
        if (Error is { } error) throw error;
    }
}
