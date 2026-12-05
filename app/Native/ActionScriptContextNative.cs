using System.ComponentModel;
using System.Runtime.InteropServices;
using Clockwork.Core;

namespace Clockwork.Native;

internal static class ActionScriptContextNative
{
    [StructLayout(LayoutKind.Sequential)] private struct Point { public int X, Y; }
    [DllImport("user32.dll")] private static extern nint WindowFromPoint(Point point);
    [DllImport("user32.dll")] private static extern nint GetAncestor(nint window, uint kind);
    [DllImport("user32.dll")] private static extern nint MonitorFromPoint(Point point, uint flags);
    [DllImport("user32.dll")] private static extern nint MonitorFromWindow(nint window, uint flags);
    [DllImport("user32.dll")] private static extern uint GetDpiForWindow(nint window);
    [DllImport("user32.dll", SetLastError = true)] private static extern nint SetThreadDpiAwarenessContext(nint context);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern nint CreateWindowEx(uint extendedStyle,
        string className, string title, uint style, int x, int y, int width, int height, nint parent, nint menu, nint instance, nint parameter);
    [DllImport("user32.dll", SetLastError = true)] private static extern bool DestroyWindow(nint window);
    internal static ActionScriptOrigin Capture(ActionInvocation invocation, nint active)
    {
        if (Win32.InTestHost) throw new InvalidOperationException("native script context requires an explicit test replacement");
        long mouse = invocation.Pointer?.Root ?? 0;
        if (invocation.Pointer == null && invocation.Source is not ActionEntrySource.Panel and not ActionEntrySource.Gesture and not ActionEntrySource.CommandLine
            && invocation.MouseOrigin is { } point)
            mouse = GetAncestor(WindowFromPoint(new() { X = point.X, Y = point.Y }), 2).ToInt64();
        var mouseWindow = CaptureWindow(mouse); var activeWindow = active.ToInt64() == mouse ? mouseWindow : CaptureWindow(active.ToInt64());
        int? dpi = null;
        if (invocation.MouseOrigin is { } position) try { dpi = DpiAt(position); } catch { }
        return new(mouseWindow, activeWindow, mouseWindow?.Process, dpi);
    }
    internal static ActionScriptWindowSnapshot? CaptureWindow(long handle)
    {
        if (handle == 0) return null;
        try
        {
            var native = new WindowWaitNative(); var identity = native.Identity(handle);
            if (identity.Process == 0 || identity.Thread == 0 || !Win32.SameOrLowerIntegrity(identity.Process)) return null;
            var node = new WindowInformationNative().Read(handle);
            if (node == null || !native.Exists(handle) || native.Identity(handle) != identity) return null;
            return new(handle, node.Title, node.ProcessName, () => native.Exists(handle) && native.Identity(handle) == identity && Win32.SameOrLowerIntegrity(identity.Process));
        }
        catch { return null; }
    }
    internal static int? DpiAt(ActionMousePoint point)
    {
        // A foreign window may be DPI-unaware or span monitors. Use an owned, never-shown PMv2 window at the actual point.
        nint previous = SetThreadDpiAwarenessContext(new(-4)); if (previous == 0) return null;
        nint window = 0;
        try
        {
            nint monitor = MonitorFromPoint(new() { X = point.X, Y = point.Y }, 0); if (monitor == 0) return null;
            window = CreateWindowEx(0x08000080, "STATIC", "", 0x80000000, point.X, point.Y, 1, 1, 0, 0, 0, 0);
            if (window == 0 || MonitorFromWindow(window, 0) != monitor) return null;
            uint dpi = GetDpiForWindow(window); return dpi is > 0 and <= int.MaxValue ? (int)dpi : null;
        }
        finally
        {
            try { if (window != 0 && !DestroyWindow(window)) throw new Win32Exception(Marshal.GetLastWin32Error(), "DestroyWindow"); }
            finally { if (SetThreadDpiAwarenessContext(previous) == 0) throw new Win32Exception(Marshal.GetLastWin32Error(), "SetThreadDpiAwarenessContext"); }
        }
    }
}
