using System.ComponentModel;
using System.Globalization;
using System.Runtime.InteropServices;
using Clockwork.Core;
using Clockwork.I18n;

namespace Clockwork.Native;

internal interface IActionMousePlatform
{
    ActionMouseSnapshot Current();
    ActionMousePoint PrimarySize();
    bool Enter(Func<bool> cancelled);
    void Exit();
    void Move(ActionMousePoint point);
    bool IsDown(int key);
    uint Click(int button, int count);
    uint Release(int button);
    uint Button(int button, bool down);
    uint Wheel(int direction, bool horizontal);
    ActionWindowRect Window(long handle);
    void Modifier(ushort key, bool down);
}

internal sealed class ActionMouseNative(IActionMousePlatform api, Func<bool> cancelled) : IActionMouse
{
    private ActionMousePoint? _expectedPosition;
    internal static IActionMouse Create(Func<bool> cancelled)
    {
        if (Win32.InTestHost) throw new InvalidOperationException("native mouse operations require an explicit test replacement");
        return new ActionMouseNative(new Platform(cancelled), cancelled);
    }
    private void Check() { if (cancelled()) throw new OperationCanceledException(); }
    public ActionMouseSnapshot Current() { Check(); return api.Current(); }
    public ActionMousePoint PrimarySize() { Check(); return api.PrimarySize(); }
    public ActionWindowRect Window(long handle) { Check(); var rect = api.Window(handle); Check(); return rect; }
    public void Modifier(ushort key, bool down)
    {
        Check(); if (key is not (0x10 or 0x11)) throw ActionModules.Invalid("type");
        // The key-operation host owns its foreground guard and injection lock; do not acquire a second lock here.
        api.Modifier(key, down); Check();
    }
    private void Locked(Action action)
    {
        Check(); if (!api.Enter(cancelled)) throw new InvalidOperationException(Strings.Get("Flow_OutputBusy"));
        try { Check(); action(); } finally { api.Exit(); }
    }
    public void Move(ActionMousePoint point) => Locked(() =>
    {
        api.Move(point);
        // SetCursorPos may succeed while ClipCursor clamps the destination; do not click a known wrong point.
        if (api.Current().Position != point) throw new InvalidOperationException(Strings.Get("Flow_MouseClipped"));
        _expectedPosition = point;
    });
    public void Click(string button, int count) => Locked(() =>
    {
        int code = ButtonCode(button);
        if (count is not (1 or 2)) throw ActionModules.Invalid("extAction");
        if (_expectedPosition is { } expected && api.Current().Position != expected) throw new InvalidOperationException(Strings.Get("Flow_MouseClipped"));
        if (api.IsDown(code < 3 ? code : code + 1)) throw new InvalidOperationException(Strings.Get("Flow_KeyInputHeld"));
        uint accepted = api.Click(code, count);
        if ((accepted & 1) != 0 && api.Release(code) != 1 && api.Release(code) != 1)
            throw new ActionKeyInputCleanupException(new InvalidOperationException(Strings.Get("Flow_SendKeysFailed")));
        if (accepted != count * 2) throw new InvalidOperationException(Strings.Get("Flow_SendKeysFailed"));
    });
    private static int ButtonCode(string button) => button switch { "left" => 1, "right" => 2, "middle" => 3, "x1" => 4, "x2" => 5, _ => throw ActionModules.Invalid("btn") };
    public void Button(string button, bool down) => Locked(() =>
    {
        if (api.Button(ButtonCode(button), down) != 1) throw new InvalidOperationException(Strings.Get("Flow_SendKeysFailed"));
    });
    public void Scroll(long horizontal, long vertical)
    {
        void Axis(long remaining, bool horizontalAxis)
        {
            while (remaining != 0) {
                int direction = Math.Sign(remaining);
                Locked(() => { if (api.Wheel(direction, horizontalAxis) != 1) throw new InvalidOperationException(Strings.Get("Flow_SendKeysFailed")); });
                remaining -= direction;
            }
        }
        Axis(horizontal, true); Axis(vertical, false); Check();
    }

    [StructLayout(LayoutKind.Sequential)] private struct CursorInfo { public int Size, Flags; public nint Cursor; public int X, Y; }
    [DllImport("user32.dll", SetLastError = true)] private static extern bool GetCursorInfo(ref CursorInfo info);
    [DllImport("user32.dll", EntryPoint = "LoadCursorW")] private static extern nint LoadCursor(nint instance, nint resource);
    [DllImport("user32.dll", SetLastError = true)] private static extern bool SetCursorPos(int x, int y);
    [DllImport("user32.dll")] private static extern int GetSystemMetrics(int index);
    [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int key);
    internal static string CursorName(nint cursor, Func<int, nint> load)
    {
        foreach (var (code, name) in new (int, string)[] { (32512, "Arrow"), (32513, "IBeam"), (32649, "Hand"), (32646, "SizeAll"), (32644, "SizeWE"), (32645, "SizeNS"), (32643, "SizeNESW"), (32642, "SizeNWSE"), (32514, "Wait"), (32650, "Appstarting") })
            if (cursor != 0 && load(code) == cursor) return name;
        return cursor.ToInt64().ToString(CultureInfo.InvariantCulture);
    }
    internal static ActionWindowRect ReadWindow(IWindowOperationNative native, long handle, Func<bool> cancelled)
    {
        void Check() { if (cancelled()) throw new OperationCanceledException(); }
        Check(); if (handle == 0) handle = native.Foreground();
        if (handle == 0 || !native.Identity.Exists(handle)) throw new InvalidOperationException(Strings.Get("Flow_WindowInvalid"));
        var identity = native.Identity.Identity(handle);
        if (identity.Process == 0 || identity.Thread == 0) throw new InvalidOperationException(Strings.Get("Flow_WindowInvalid"));
        Check(); var rect = native.Bounds(handle); Check();
        if (!native.Identity.Exists(handle) || native.Identity.Identity(handle) != identity) throw new InvalidOperationException(Strings.Get("Flow_WindowInvalid"));
        return rect;
    }
    internal sealed class Platform(Func<bool> cancelled) : IActionMousePlatform
    {
        public ActionMouseSnapshot Current()
        {
            var info = new CursorInfo { Size = Marshal.SizeOf<CursorInfo>() };
            if (!GetCursorInfo(ref info)) throw new Win32Exception(Marshal.GetLastWin32Error());
            return new(new(info.X, info.Y), CursorName(info.Cursor, id => LoadCursor(0, (nint)id)));
        }
        public ActionMousePoint PrimarySize() => new(GetSystemMetrics(0), GetSystemMetrics(1));
        public bool Enter(Func<bool> cancelled) => InjectionLock.Enter(cancelled);
        public void Exit() => InjectionLock.Exit(true);
        public void Move(ActionMousePoint point) { if (!SetCursorPos(point.X, point.Y)) throw new Win32Exception(Marshal.GetLastWin32Error()); }
        public bool IsDown(int key) => (GetAsyncKeyState(key) & 0x8000) != 0;
        public uint Click(int button, int count) => Win32.SendMouseButton([], button, count);
        public uint Release(int button) => Win32.ReleaseMouseButton(button);
        public uint Button(int button, bool down) => Win32.SendMouseButtonState(button, down);
        public uint Wheel(int direction, bool horizontal) => Win32.SendWheel([], direction, horizontal);
        public ActionWindowRect Window(long handle) => ReadWindow(new WindowOperationApi(), handle, cancelled);
        public void Modifier(ushort key, bool down) => ActionKeyOperationNative.Create(cancelled).SetKey(key, down);
    }
}
