using System.ComponentModel;
using System.Runtime.InteropServices;
using Clockwork.Core;
using Clockwork.I18n;

namespace Clockwork.Native;

internal interface IWindowOperationNative
{
    IWindowWaitNative Identity { get; }
    long Foreground(); ActionWindowRect Bounds(long handle); ActionWindowRect WorkArea(long handle);
    bool Topmost(long handle); bool Maximized(long handle); bool Minimized(long handle); byte Alpha(long handle);
    void Move(long handle, ActionWindowRect rect); void Top(long handle, bool on); void Bottom(long handle);
    void Show(long handle, int command); bool Activate(long handle, Func<bool> current); void Close(long handle);
    void Kill(long handle, Action check); void Transparency(long handle, byte alpha, Action check); void Border(long handle, ActionWindowBorder color, Action check);
}

public sealed class WindowOperationsNative : IActionWindowOperations
{
    private readonly IWindowOperationNative _native;
    private readonly IWindowSimilarSource? _similar;
    private readonly Func<IActionWindowEdgeControl>? _edges;
    internal WindowOperationsNative(IWindowOperationNative native, IWindowSimilarSource? similar = null, Func<IActionWindowEdgeControl>? edges = null) { _native = native; _similar = similar; _edges = edges; }
    public static IActionWindowOperations Create() => Create(null);
    internal static IActionWindowOperations Create(Func<IActionWindowEdgeControl>? edges)
    {
        if (Win32.InTestHost) throw new InvalidOperationException("native window operations require an explicit test replacement");
        var native = new WindowOperationApi(); return new WindowOperationsNative(native, new WindowSimilarSource(native.Identity), edges);
    }
    public ActionModuleResult Execute(ActionWindowOperationCommand command, Func<bool> cancelled)
    {
        void Cancel() { if (cancelled()) throw new OperationCanceledException(); }
        Cancel(); long handle = command.Handle == 0 ? _native.Foreground() : command.Handle;
        if (command.Type == "edgeAutoHide") return (_edges?.Invoke() ?? throw new InvalidOperationException(Strings.Get("Flow_OpUnavailable"))).Configure(handle,
            command.EdgeOptions ?? throw ActionModules.Invalid("edgeAutoHide"), cancelled);
        if (ActionWindowOperations.IsSimilar(command.Type)) return WindowSimilarOperations.Execute(command with { Handle = handle }, _similar ?? throw new InvalidOperationException(Strings.Get("Flow_OpUnavailable")), _native, cancelled);
        var outputs = new Dictionary<string, object>();
        using var identity = WindowWaitIdentity.Acquire(handle, _native.Identity);
        void CheckIdentity() { if (identity.State != ActionWindowTargetState.Present) throw new InvalidOperationException(Strings.Get("Flow_OpLost")); }
        void Check() { Cancel(); CheckIdentity(); }
        bool Current() => !cancelled() && identity.State == ActionWindowTargetState.Present;
        Check();
        switch (command.Type)
        {
            case "move": {
                var rect = ActionWindowOperations.MoveRect(command, _native.Bounds(handle)); Check(); _native.Move(handle, rect); break;
            }
            case "move_ex": {
                var rect = ActionWindowOperations.AreaRect(command.Area, _native.WorkArea(handle)); Check(); _native.Move(handle, rect); break;
            }
            case "setTopmost": case "removeTopmost": case "toggleTopMost": {
                bool on = command.Type == "setTopmost" || command.Type == "toggleTopMost" && !_native.Topmost(handle);
                Check(); _native.Top(handle, on); Check();
                bool actual = _native.Topmost(handle); if (actual != on) throw new InvalidOperationException(Strings.Get("Flow_OpFailed"));
                if (command.Type == "toggleTopMost") outputs["isTopmost"] = actual; break;
            }
            case "setBottom": Check(); _native.Bottom(handle); break;
            case "show": {
                string show = ActionWindowOperations.Show(command.ShowCommand);
                int state = show == "TOGGLE_MAXIMIZE" ? _native.Maximized(handle) ? 9 : 3 : int.Parse(show, System.Globalization.CultureInfo.InvariantCulture);
                Check(); _native.Show(handle, state); break;
            }
            case "SET_FOREGROUND": {
                int state = _native.Minimized(handle) ? 9 : 5; Check(); _native.Show(handle, state); Check();
                if (!_native.Activate(handle, Current)) throw new InvalidOperationException(Strings.Get("Flow_OpFailed")); break;
            }
            case "close": Check(); _native.Close(handle); break;
            case "kill": Check(); _native.Kill(handle, Check); break;
            case "set_trans": {
                byte alpha = ActionWindowOperations.Alpha(command.Alpha, _native.Alpha(handle)); Check(); _native.Transparency(handle, alpha, CheckIdentity); break;
            }
            case "setBorderColor": Check(); _native.Border(handle, command.Border, CheckIdentity); break;
            default: throw new InvalidOperationException(Strings.Get("Flow_OpUnsupported") + " " + command.Type);
        }
        return new(true, outputs);
    }
}

internal sealed class WindowOperationApi(Func<long, uint, int>? setBorder = null) : IWindowOperationNative
{
    public IWindowWaitNative Identity { get; } = new WindowWaitNative();
    [StructLayout(LayoutKind.Sequential)] private struct Rect { public int Left, Top, Right, Bottom; public readonly ActionWindowRect Value => new(Left, Top, Right, Bottom); }
    [StructLayout(LayoutKind.Sequential)] private struct MonitorInfo { public int Size; public Rect Monitor, Work; public uint Flags; }
    [DllImport("user32.dll")] private static extern nint GetForegroundWindow();
    [DllImport("user32.dll", SetLastError = true)] private static extern bool GetWindowRect(nint h, out Rect rect);
    [DllImport("user32.dll")] private static extern nint MonitorFromWindow(nint h, uint flags);
    [DllImport("user32.dll", SetLastError = true)] private static extern bool GetMonitorInfo(nint monitor, ref MonitorInfo info);
    [DllImport("user32.dll", SetLastError = true)] private static extern bool MoveWindow(nint h, int x, int y, int width, int height, bool repaint);
    [DllImport("user32.dll", SetLastError = true)] private static extern bool SetWindowPos(nint h, nint after, int x, int y, int width, int height, uint flags);
    [DllImport("user32.dll", SetLastError = true)] private static extern bool ShowWindowAsync(nint h, int command);
    [DllImport("user32.dll", SetLastError = true)] private static extern bool PostMessage(nint h, uint msg, nint w, nint l);
    [DllImport("user32.dll", SetLastError = true)] private static extern bool GetLayeredWindowAttributes(nint h, out uint color, out byte alpha, out uint flags);
    [DllImport("user32.dll", SetLastError = true)] private static extern bool SetLayeredWindowAttributes(nint h, uint color, byte alpha, uint flags);
    [DllImport("user32.dll", EntryPoint = "SetWindowLongW", SetLastError = true)] private static extern int SetWindowLong(nint h, int index, int value);
    [DllImport("user32.dll", EntryPoint = "GetWindowLongW", SetLastError = true)] private static extern int GetWindowLong(nint h, int index);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern bool SetProp(nint h, string name, nint data);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern nint GetProp(nint h, string name);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern nint RemoveProp(nint h, string name);
    [DllImport("dwmapi.dll")] private static extern int DwmSetWindowAttribute(nint h, int attr, ref uint data, uint size);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern nint OpenProcess(uint access, bool inherit, uint pid);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern bool TerminateProcess(nint process, uint code);
    [DllImport("kernel32.dll")] private static extern bool CloseHandle(nint handle);
    private static void Require(bool ok) { if (!ok) { int error = Marshal.GetLastWin32Error(); if (error == 0) throw new InvalidOperationException(Strings.Get("Flow_OpFailed")); throw new Win32Exception(error); } }
    public long Foreground() => GetForegroundWindow().ToInt64();
    public ActionWindowRect Bounds(long handle) { Require(GetWindowRect((nint)handle, out var rect)); return rect.Value; }
    public ActionWindowRect WorkArea(long handle)
    {
        var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() }; Require(GetMonitorInfo(MonitorFromWindow((nint)handle, 2), ref info)); return info.Work.Value;
    }
    private static int ExtendedStyle(long handle)
    {
        Marshal.SetLastPInvokeError(0); int style = GetWindowLong((nint)handle, -20);
        if (style == 0 && Marshal.GetLastWin32Error() != 0) throw new Win32Exception(Marshal.GetLastWin32Error()); return style;
    }
    public bool Topmost(long handle) => (ExtendedStyle(handle) & 8) != 0;
    public bool Maximized(long handle) => Win32.IsZoomed((nint)handle);
    public bool Minimized(long handle) => Win32.IsIconic((nint)handle);
    public byte Alpha(long handle)
    {
        if ((ExtendedStyle(handle) & 0x80000) == 0) return 255;
        Require(GetLayeredWindowAttributes((nint)handle, out _, out byte alpha, out uint flags));
        return (flags & 2) != 0 ? alpha : (byte)255;
    }
    public void Move(long handle, ActionWindowRect rect) => Require(MoveWindow((nint)handle, rect.Left, rect.Top, checked((int)rect.Width), checked((int)rect.Height), true));
    private void GuardZOrder(long handle)
    {
        // Changing our WPF windows' style bits would leave Window.Topmost out of sync.
        if (Identity.Identity(handle).Process == Environment.ProcessId) throw new InvalidOperationException(Strings.Get("Flow_OpOwnWindow"));
    }
    public void Top(long handle, bool on) { GuardZOrder(handle); Require(SetWindowPos((nint)handle, on ? -1 : -2, 0, 0, 0, 0, 0x13)); }
    public void Bottom(long handle) { GuardZOrder(handle); Require(SetWindowPos((nint)handle, 1, 0, 0, 0, 0, 0x13)); }
    public void Show(long handle, int command) => Require(ShowWindowAsync((nint)handle, command));
    public bool Activate(long handle, Func<bool> current) => ForegroundNudge.Activate((nint)handle, isCurrent: current);
    public void Close(long handle) => Require(PostMessage((nint)handle, 0x10, 0, 0));
    public void Kill(long handle, Action check)
    {
        uint pid = Identity.Identity(handle).Process;
        if (pid == 0 || pid == Environment.ProcessId) throw new InvalidOperationException(Strings.Get("Flow_OpOwnWindow"));
        nint process = OpenProcess(0x1001, false, pid); if (process == 0) throw new Win32Exception(Marshal.GetLastWin32Error());
        try { check(); if (Identity.Identity(handle).Process != pid) throw new InvalidOperationException(Strings.Get("Flow_OpLost")); Require(TerminateProcess(process, 1)); }
        finally { CloseHandle(process); }
    }
    public void Transparency(long handle, byte alpha, Action check)
    {
        int style = ExtendedStyle(handle); bool added = (style & 0x80000) == 0; uint color = 0, flags = 2;
        if (!added) Require(GetLayeredWindowAttributes((nint)handle, out color, out _, out flags));
        check();
        if (added) { Marshal.SetLastPInvokeError(0); int old = SetWindowLong((nint)handle, -20, style | 0x80000); if (old == 0 && Marshal.GetLastWin32Error() != 0) throw new Win32Exception(Marshal.GetLastWin32Error()); }
        try { check(); Require(SetLayeredWindowAttributes((nint)handle, color, alpha, flags | 2)); }
        catch {
            if (added) { check(); Marshal.SetLastPInvokeError(0); int old = SetWindowLong((nint)handle, -20, style); if (old == 0 && Marshal.GetLastWin32Error() != 0) throw new Win32Exception(Marshal.GetLastWin32Error()); }
            throw;
        }
    }
    public void Border(long handle, ActionWindowBorder color, Action check)
    {
        string name = WindowInformationNative.BorderColorProperty; check(); nint previous = GetProp((nint)handle, name);
        nint marker = color.Text.Length == 0 ? 0 : color.Text == "none" ? -1 : (nint)(Convert.ToInt64(color.Text[1..], 16) + 1);
        void Store(nint data) {
            check(); if (data != 0) Require(SetProp((nint)handle, name, data));
            else if (GetProp((nint)handle, name) != 0) Require(RemoveProp((nint)handle, name) != 0);
        }
        // DWMWA_BORDER_COLOR is documented for setting, not for reading a previous arbitrary color.
        // Commit metadata first: if DWM rejects the request only our marker needs restoring.
        Store(marker);
        try { check(); uint next = color.Value; Marshal.ThrowExceptionForHR(setBorder != null ? setBorder(handle, next) : DwmSetWindowAttribute((nint)handle, 34, ref next, 4)); }
        catch { Store(previous); throw; }
    }
}
