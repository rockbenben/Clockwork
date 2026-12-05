using System.ComponentModel;
using System.Runtime.InteropServices;
using Clockwork.Core;
using Clockwork.I18n;

namespace Clockwork.Native;

internal sealed record ActionMonitorEntry(ActionMonitorDevice Device, long Handle, bool PhysicalIdentity);
internal sealed record ActionMonitorCatalog(IReadOnlyList<ActionMonitorEntry> Entries, string? MouseLogicalName);
internal interface IActionMonitorPlatform
{
    ActionMonitorCatalog Capture();
    IActionMonitorBrightness Open(long handle, Func<bool> cancelled);
}

internal static class ActionMonitorNative
{
    internal static IActionMonitorSource Create(Func<bool> cancelled)
    {
        if (Win32.InTestHost) throw new InvalidOperationException("native monitor access requires an explicit test replacement");
        return new Source(new Platform(cancelled), cancelled);
    }
    internal sealed class Source : IActionMonitorSource
    {
        private readonly IActionMonitorPlatform _platform;
        private readonly Func<bool> _cancelled;
        private bool _closed;
        public IReadOnlyList<ActionMonitorDevice> Devices { get; }
        public string? MouseLogicalName { get; }
        internal Source(IActionMonitorPlatform platform, Func<bool> cancelled)
        {
            _platform = platform; _cancelled = cancelled; Check(); var snapshot = platform.Capture(); Check();
            Devices = snapshot.Entries.Select(entry => entry.Device).ToArray(); MouseLogicalName = snapshot.MouseLogicalName;
        }
        private void Check() { ObjectDisposedException.ThrowIf(_closed, this); if (_cancelled()) throw new OperationCanceledException(); }
        public IActionMonitorBrightness Open(ActionMonitorDevice device)
        {
            Check(); var current = _platform.Capture(); Check();
            var matches = current.Entries.Where(entry => entry.Device.Id == device.Id).ToArray();
            if (matches.Length != 1) throw new InvalidOperationException(Strings.Get("Flow_MonitorMissing"));
            var entry = matches[0];
            if (!entry.PhysicalIdentity || current.Entries.Count(item => item.Handle == entry.Handle) != 1) throw new InvalidOperationException(Strings.Get("Flow_MonitorAmbiguous"));
            var brightness = _platform.Open(entry.Handle, _cancelled);
            try { Check(); return brightness; } catch { brightness.Dispose(); throw; }
        }
        public void Dispose() => _closed = true;
    }
    [StructLayout(LayoutKind.Sequential)] private struct Rect { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)] private struct Point { public int X, Y; }
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)] private struct MonitorInfo
    {
        public int Size; public Rect Bounds, Work; public uint Flags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string Device;
    }
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)] private struct DisplayDevice
    {
        public int Size;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string Name;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string Description;
        public uint Flags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string Id;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string Key;
    }
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)] private struct PhysicalMonitor
    {
        public nint Handle;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string Description;
    }
    private delegate bool MonitorCallback(nint monitor, nint dc, ref Rect rect, nint data);
    [DllImport("user32.dll", SetLastError = true)] private static extern bool EnumDisplayMonitors(nint dc, nint clip, MonitorCallback callback, nint data);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern bool GetMonitorInfo(nint monitor, ref MonitorInfo info);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern bool EnumDisplayDevices(string device, uint index, ref DisplayDevice info, uint flags);
    [DllImport("user32.dll")] private static extern bool GetCursorPos(out Point point);
    [DllImport("user32.dll")] private static extern nint MonitorFromPoint(Point point, uint flags);
    [DllImport("user32.dll")] private static extern nint MonitorFromWindow(nint window, uint flags);
    [DllImport("user32.dll")] private static extern uint GetDpiForWindow(nint window);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern nint CreateWindowEx(uint extended, string name, string title, uint style, int x, int y, int width, int height, nint parent, nint menu, nint instance, nint parameter);
    [DllImport("user32.dll", SetLastError = true)] private static extern bool DestroyWindow(nint window);
    [DllImport("dxva2.dll", SetLastError = true)] private static extern bool GetNumberOfPhysicalMonitorsFromHMONITOR(nint monitor, out uint count);
    [DllImport("dxva2.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern bool GetPhysicalMonitorsFromHMONITOR(nint monitor, uint count, [Out] PhysicalMonitor[] monitors);
    [DllImport("dxva2.dll", SetLastError = true)] private static extern bool DestroyPhysicalMonitors(uint count, [In] PhysicalMonitor[] monitors);
    [DllImport("dxva2.dll", SetLastError = true)] private static extern bool GetMonitorBrightness(nint monitor, out uint minimum, out uint current, out uint maximum);
    [DllImport("dxva2.dll", SetLastError = true)] private static extern bool SetMonitorBrightness(nint monitor, uint value);
    private static void Require(bool value) { if (!value) { int error = Marshal.GetLastWin32Error(); throw new InvalidOperationException(Strings.Get("Flow_MonitorFailed") + (error == 0 ? "" : " " + new Win32Exception(error).Message)); } }

    private sealed class Platform(Func<bool> cancelled) : IActionMonitorPlatform
    {
        private void Check() { if (cancelled()) throw new OperationCanceledException(); }
        public ActionMonitorCatalog Capture()
        {
            Check(); var entries = new List<ActionMonitorEntry>(); Exception? failure = null; string? mouseName = null;
            nint mouse = GetCursorPos(out var point) ? MonitorFromPoint(point, 0) : 0;
            bool success = EnumDisplayMonitors(0, 0, (nint monitor, nint _, ref Rect rectangle, nint data) => {
                try {
                    Check(); var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() }; Require(GetMonitorInfo(monitor, ref info));
                    if (mouse == monitor) mouseName = info.Device;
                    double? dpi = Dpi(monitor, info.Bounds); bool found = false;
                    for (uint index = 0; index < 256; index++) {
                        Check(); var device = new DisplayDevice { Size = Marshal.SizeOf<DisplayDevice>() };
                        if (!EnumDisplayDevices(info.Device, index, ref device, 1)) break;
                        if ((device.Flags & 1) == 0 || string.IsNullOrEmpty(device.Id)) continue;
                        Add(device.Id, device.Description, true); found = true;
                    }
                    if (!found) Add("logical:" + info.Device, info.Device, false);
                    void Add(string id, string title, bool physical) {
                        if (entries.Count >= 256) throw ActionModules.Invalid("results");
                        entries.Add(new(new(id, title, info.Device, (info.Flags & 1) != 0,
                            info.Bounds.Left, info.Bounds.Top, checked(info.Bounds.Right - info.Bounds.Left), checked(info.Bounds.Bottom - info.Bounds.Top),
                            info.Work.Left, info.Work.Top, checked(info.Work.Right - info.Work.Left), checked(info.Work.Bottom - info.Work.Top), dpi, dpi), monitor.ToInt64(), physical));
                    }
                    return true;
                } catch (Exception error) { failure = error; return false; }
            }, 0);
            if (failure != null) throw failure; Require(success); Check(); return new(entries, mouseName);
        }
        public IActionMonitorBrightness Open(long handle, Func<bool> stopped)
        {
            Check(); Require(GetNumberOfPhysicalMonitorsFromHMONITOR((nint)handle, out uint count)); Check();
            if (count != 1) throw new InvalidOperationException(Strings.Get(count == 0 ? "Flow_MonitorUnsupported" : "Flow_MonitorAmbiguous"));
            var monitors = new PhysicalMonitor[count]; Require(GetPhysicalMonitorsFromHMONITOR((nint)handle, count, monitors));
            var lease = new Brightness(monitors, stopped); try { Check(); return lease; } catch { lease.Dispose(); throw; }
        }
        private static double? Dpi(nint monitor, Rect bounds)
        {
            // A never-shown per-monitor-aware HWND avoids GetDpiForMonitor's awareness restriction.
            nint probe = CreateWindowEx(0x08000080, "STATIC", "", 0x80000000, bounds.Left, bounds.Top, 1, 1, 0, 0, 0, 0);
            if (probe == 0) return null;
            try { uint dpi = MonitorFromWindow(probe, 0) == monitor ? GetDpiForWindow(probe) : 0; return dpi == 0 ? null : dpi; }
            finally { Require(DestroyWindow(probe)); }
        }
    }
    internal static double Normalize(uint minimum, uint current, uint maximum)
        => maximum > minimum && current >= minimum && current <= maximum ? (current - minimum) * 100d / (maximum - minimum) : throw ActionModules.Invalid("brightness");
    internal static uint Raw(uint minimum, uint maximum, double percentage)
        => maximum > minimum ? (uint)Math.Round(minimum + (maximum - minimum) * ActionMonitor.Percentage(percentage) / 100, MidpointRounding.AwayFromZero) : throw ActionModules.Invalid("brightness");
    private sealed class Brightness(PhysicalMonitor[] monitors, Func<bool> cancelled) : IActionMonitorBrightness
    {
        private bool _closed;
        private void Check() { ObjectDisposedException.ThrowIf(_closed, this); if (cancelled()) throw new OperationCanceledException(); }
        public double Read() { Check(); Require(GetMonitorBrightness(monitors[0].Handle, out uint min, out uint current, out uint max)); Check(); return Normalize(min, current, max); }
        public double Set(double percentage)
        {
            Check(); Require(GetMonitorBrightness(monitors[0].Handle, out uint min, out uint current, out uint max)); Check(); Normalize(min, current, max);
            uint raw = Raw(min, max, percentage); Check(); Require(SetMonitorBrightness(monitors[0].Handle, raw)); Check(); return Read();
        }
        public void Dispose() { if (_closed) return; _closed = true; Require(DestroyPhysicalMonitors((uint)monitors.Length, monitors)); }
    }
}
