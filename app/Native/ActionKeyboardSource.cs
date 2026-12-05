using System.ComponentModel;
using System.Runtime.InteropServices;
using Clockwork.Core;

namespace Clockwork.Native;

internal delegate nint KeyboardWaitHookProc(int code, nint message, nint data);
internal interface IKeyboardWaitNative
{
    nint Install(int kind, KeyboardWaitHookProc callback);
    void Remove(nint hook);
    int[] HeldKeys();
    bool Pump(WaitHandle stop);
    nint Next(int code, nint message, nint data);
}

public sealed class ActionKeyboardSource : IActionKeyboardSource
{
    private readonly bool _includeMouse;
    private readonly IKeyboardWaitNative _native;
    private readonly ManualResetEvent _stop = new(false), _ready = new(false);
    private Thread? _thread;
    private Exception? _error;
    private bool _disposed;
    public Exception? Error => Volatile.Read(ref _error);
    public ActionKeyboardSource(ActionKeyboardOptions options) : this(options, new KeyboardWaitNative()) { }
    internal ActionKeyboardSource(ActionKeyboardOptions options, IKeyboardWaitNative native)
        : this(options.Operation == "waitKeyDown" && options.Keys.Any(ActionKeyboardState.IsMouse), native) { }
    internal ActionKeyboardSource(bool includeMouse, IKeyboardWaitNative native) { _includeMouse = includeMouse; _native = native; }
    public void Start(ActionKeyboardState state) => Start(state.Seed, (input, _) => state.Receive(input));
    internal void Start(Action<IEnumerable<int>> seed, Func<ActionKeyEvent, int, bool> receive, Action<Exception>? failed = null)
    {
        if (Win32.InTestHost && _native is KeyboardWaitNative) throw new InvalidOperationException("native keyboard waits require an explicit test replacement");
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_thread != null) throw new InvalidOperationException("keyboard source already started");
        _thread = new Thread(() => Run(seed, receive, failed)) { IsBackground = true, Name = "Clockwork action keyboard wait" };
        try { _thread.Start(); }
        catch { _thread = null; throw; }
        _ready.WaitOne();
        if (Error is { } error) throw error;
    }
    private void Run(Action<IEnumerable<int>> seed, Func<ActionKeyEvent, int, bool> receive, Action<Exception>? failed)
    {
        nint keyboard = 0, mouse = 0;
        nint Receive(bool isMouse, int code, nint message, nint data)
        {
            if (code == 0 && !_stop.WaitOne(0))
            {
                try
                {
                    var keyboardData = isMouse ? default : Marshal.PtrToStructure<KeyboardData>(data);
                    ActionKeyEvent? e = isMouse ? MouseEvent((int)message, Marshal.PtrToStructure<MouseData>(data), Environment.TickCount64)
                        : KeyboardEvent((int)message, keyboardData, Environment.TickCount64);
                    if (e is { } input && receive(input, (int)keyboardData.Scan) && !isMouse) return 1;
                }
                catch (Exception ex) { Volatile.Write(ref _error, ex); _stop.Set(); }
            }
            return _native.Next(code, message, data);
        }
        KeyboardWaitHookProc keyboardCallback = (code, message, data) => Receive(false, code, message, data);
        KeyboardWaitHookProc mouseCallback = (code, message, data) => Receive(true, code, message, data);
        try
        {
            keyboard = _native.Install(13, keyboardCallback);
            if (_includeMouse) mouse = _native.Install(14, mouseCallback);
            // No message dispatch occurs between installation and seeding. Generic modifier aliases are excluded by HeldKeys.
            seed(_native.HeldKeys()); _ready.Set();
            while (!_stop.WaitOne(0) && _native.Pump(_stop)) { }
            if (!_stop.WaitOne(0)) throw new InvalidOperationException("keyboard message loop ended unexpectedly");
        }
        catch (Exception ex) { Volatile.Write(ref _error, ex); }
        finally
        {
            foreach (nint hook in new[] { mouse, keyboard })
                if (hook != 0) try { _native.Remove(hook); }
                    catch (Exception ex) { Volatile.Write(ref _error, Error == null ? ex : new AggregateException(Error, ex)); }
            GC.KeepAlive(keyboardCallback); GC.KeepAlive(mouseCallback); _ready.Set();
            if (Error is { } error) failed?.Invoke(error);
        }
    }
    [StructLayout(LayoutKind.Sequential)] internal readonly record struct KeyboardData(uint Key, uint Scan, uint Flags, uint Time, nint Extra);
    [StructLayout(LayoutKind.Sequential)] internal struct MouseData { public int X, Y; public uint Data, Flags, Time; public nint Extra; }
    internal static ActionKeyEvent? KeyboardEvent(int message, KeyboardData data, long clock)
    {
        if (message is not (0x100 or 0x101 or 0x104 or 0x105)) return null;
        int key = checked((int)data.Key);
        key = key switch { 16 => data.Scan == 0x36 ? 161 : 160, 17 => (data.Flags & 1) != 0 ? 163 : 162,
            18 => (data.Flags & 1) != 0 ? 165 : 164, _ => key };
        return new(key, message is 0x100 or 0x104, (data.Flags & 0x12) != 0, clock);
    }
    internal static ActionKeyEvent? MouseEvent(int message, MouseData data, long clock)
    {
        int key = message switch { 0x201 or 0x202 => 1, 0x204 or 0x205 => 2, 0x207 or 0x208 => 4,
            0x20B or 0x20C => (data.Data >> 16) == 1 ? 5 : (data.Data >> 16) == 2 ? 6 : 0,
            0x20A when (short)(data.Data >> 16) != 0 => ActionKeyboardState.Wheel, _ => 0 };
        return key == 0 ? null : new(key, message is 0x201 or 0x204 or 0x207 or 0x20B or 0x20A, (data.Flags & 3) != 0, clock, true);
    }
    public void Dispose()
    {
        if (_disposed) return;
        _stop.Set(); _thread?.Join(); _disposed = true; _stop.Dispose(); _ready.Dispose();
        if (Error is { } error) throw error;
    }
}

internal sealed class KeyboardWaitNative : IKeyboardWaitNative
{
    [StructLayout(LayoutKind.Sequential)] private struct Message { public nint Window; public uint Id; public nuint WParam; public nint LParam; public uint Time; public int X, Y; public uint Private; }
    [DllImport("user32.dll", SetLastError = true)] private static extern nint SetWindowsHookEx(int kind, KeyboardWaitHookProc callback, nint module, uint thread);
    [DllImport("user32.dll", SetLastError = true)] private static extern bool UnhookWindowsHookEx(nint hook);
    [DllImport("user32.dll")] private static extern nint CallNextHookEx(nint hook, int code, nint message, nint data);
    [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int key);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern nint GetModuleHandle(string? name);
    [DllImport("user32.dll", SetLastError = true)] private static extern uint MsgWaitForMultipleObjects(uint count, nint[] handles, bool all, uint milliseconds, uint mask);
    [DllImport("user32.dll")] private static extern bool PeekMessage(out Message message, nint window, uint min, uint max, uint remove);
    [DllImport("user32.dll")] private static extern bool TranslateMessage(ref Message message);
    [DllImport("user32.dll")] private static extern nint DispatchMessage(ref Message message);
    public nint Install(int kind, KeyboardWaitHookProc callback)
    {
        nint hook = SetWindowsHookEx(kind, callback, GetModuleHandle(null), 0);
        return hook != 0 ? hook : throw new Win32Exception(Marshal.GetLastWin32Error());
    }
    public void Remove(nint hook) { if (!UnhookWindowsHookEx(hook)) throw new Win32Exception(Marshal.GetLastWin32Error()); }
    public nint Next(int code, nint message, nint data) => CallNextHookEx(0, code, message, data);
    public int[] HeldKeys() => Enumerable.Range(1, 254).Where(key => !ActionKeyboardState.IsMouse(key) && key is not (16 or 17 or 18)
        && (GetAsyncKeyState(key) & 0x8000) != 0).ToArray();
    public bool Pump(WaitHandle stop)
    {
        uint result = MsgWaitForMultipleObjects(1, [stop.SafeWaitHandle.DangerousGetHandle()], false, uint.MaxValue, 0x04FF);
        if (result == uint.MaxValue) throw new Win32Exception(Marshal.GetLastWin32Error());
        if (result == 0) return false;
        while (PeekMessage(out var message, 0, 0, 0, 1))
        {
            if (message.Id == 0x12) throw new InvalidOperationException("keyboard message loop ended unexpectedly");
            TranslateMessage(ref message); DispatchMessage(ref message);
        }
        return true;
    }
}
