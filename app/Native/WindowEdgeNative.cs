using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using Clockwork.Core;
using Clockwork.I18n;

namespace Clockwork.Native;

internal sealed class WindowEdgeBusyException() : InvalidOperationException(Strings.Get("Flow_EdgeBusy"));
internal sealed class WindowEdgeNative : IWindowEdgeFactory
{
    public bool HasOwner(long handle)
    {
        WindowEdgeOwnership.Validate(handle);
        if (WindowEdgeOwnership.LiveOwner(handle)) return true;
        if (WindowEdgeOwnership.HasData(handle)) {
            if (new WindowWaitNative().Identity(handle).Process == Environment.ProcessId) throw new InvalidOperationException(Strings.Get("Flow_EdgeUnsupported"));
            using var lease = WindowEdgeOwnership.Acquire(handle); RestoreStale(lease); lease.Clear();
        }
        return false;
    }
    public IWindowEdgeSession Open(long handle)
    {
        var initial = Snapshot(handle, null) ?? throw new InvalidOperationException(Strings.Get("Flow_OpLost"));
        if (!initial.Supported || initial.Minimized || initial.Fullscreen) throw new InvalidOperationException(Strings.Get("Flow_EdgeUnsupported"));
        WindowEdgeOwnership.RequireIntegrity(new WindowWaitNative().Identity(handle).Process);
        var lease = WindowEdgeOwnership.Acquire(handle);
        try {
            if (lease.Stale) RestoreStale(lease);
            var state = Snapshot(handle, null) ?? throw new InvalidOperationException(Strings.Get("Flow_OpLost"));
            lease.Initialize(state); return new Session(lease);
        }
        catch { try { if (!lease.Stale && lease.Current) lease.Clear(); } finally { lease.Dispose(); } throw; }
    }
    private sealed class Session(WindowEdgeOwnership lease) : IWindowEdgeSession
    {
        private bool _visual;
        private readonly WindowEdgeRegion _region = new(lease);
        private ActionWindowRect? _reveal;
        public WindowEdgeSnapshot? Read(ActionWindowRect? hint)
        {
            if (!lease.Current) return null;
            var state = Snapshot(lease.Handle, hint); if (state == null) return null;
            if (_region.Active) {
                var actual = state.Maximized || state.Minimized ? state.NormalBounds : state.Bounds;
                if (_reveal != null && WindowEdgeController.Near(actual, _reveal)) {
                    bool restored = _region.Restore(); _reveal = null;
                    if (!restored) throw new InvalidOperationException(Strings.Get("Flow_EdgeUnsupported"));
                    return Snapshot(lease.Handle, hint);
                }
                if (!_region.Expected) { _region.Forget(); throw new InvalidOperationException(Strings.Get("Flow_EdgeUnsupported")); }
            }
            return state;
        }
        public void Remember(ActionWindowRect shown, bool hidden) { lease.Check(); lease.SaveShown(shown, hidden); }
        public void Move(ActionWindowRect bounds, WindowEdgeSnapshot snapshot, ActionWindowRect? clip)
        {
            lease.Check();
            if (clip != null) { _region.Crop(bounds, clip); _reveal = null; } else _reveal = bounds;
            lease.Check(); MoveNative(lease.Handle, bounds, snapshot);
        }
        public void Visual(bool docked, ActionWindowBorder border)
        {
            lease.Check();
            if (docked == _visual) return;
            if (docked) {
                _visual = true;
                SetTop(lease.Handle, true); lease.Check();
                if (border.Text != "none") { new WindowOperationApi().Border(lease.Handle, border, lease.Check); lease.Set("ColorChanged", 1); }
            }
            else { RestoreVisual(lease); _visual = false; }
        }
        public bool Restored(WindowEdgeSnapshot snapshot) => snapshot.Topmost == (lease.Get("Topmost") == 2) && BorderMarker(lease.Handle) == lease.Get("Border") - 2;
        public void Release(bool restored)
        {
            try {
                if (restored && lease.Current) { _region.Restore(); _region.DeleteSnapshot(); lease.Clear(); }
                else if (!lease.Current) _region.DeleteIfTargetLost();
            } finally { lease.Dispose(); }
        }
    }
    private static void RestoreVisual(WindowEdgeOwnership lease)
    {
        lease.Check(); SetTop(lease.Handle, lease.Get("Topmost") == 2);
        if (lease.Get("ColorChanged") != 0) {
            long marker = lease.Get("Border") - 2;
            string text = marker == -1 ? "none" : marker == 0 ? "" : "#" + (marker - 1).ToString("X6", CultureInfo.InvariantCulture);
            new WindowOperationApi().Border(lease.Handle, ActionWindowOperations.ParseBorder(text), lease.Check); lease.Set("ColorChanged", 0);
        }
    }
    private static void RestoreStale(WindowEdgeOwnership lease)
    {
        // Fixed window properties survive an owner crash; no process pointer or GDI handle is persisted.
        var state = Snapshot(lease.Handle, lease.Shown) ?? throw new InvalidOperationException(Strings.Get("Flow_OpLost"));
        var shown = WindowEdgeController.Clamp(lease.Shown, state.Monitor.Work);
        if (lease.Get("Hidden") != 0) MoveNative(lease.Handle, shown, state);
        RestoreVisual(lease);
        long deadline = Environment.TickCount64 + 2000;
        do {
            lease.Check(); state = Snapshot(lease.Handle, shown) ?? throw new InvalidOperationException(Strings.Get("Flow_OpLost"));
            var actual = state.Minimized || state.Maximized ? state.NormalBounds : state.Bounds;
            if ((lease.Get("Hidden") == 0 || WindowEdgeController.Near(actual, shown)) && state.Topmost == (lease.Get("Topmost") == 2)) {
                var region = new WindowEdgeRegion(lease); region.Restore(); region.DeleteSnapshot(); return;
            }
            Thread.Sleep(10);
        } while (Environment.TickCount64 < deadline);
        throw new InvalidOperationException(Strings.Get("Flow_EdgePending"));
    }
    [StructLayout(LayoutKind.Sequential)] private struct Rect { public int Left, Top, Right, Bottom; public readonly ActionWindowRect Value => new(Left, Top, Right, Bottom); internal static Rect From(ActionWindowRect r) => new() { Left = r.Left, Top = r.Top, Right = r.Right, Bottom = r.Bottom }; }
    [StructLayout(LayoutKind.Sequential)] private struct MonitorInfo { public int Size; public Rect Bounds, Work; public uint Flags; }
    [StructLayout(LayoutKind.Sequential)] private struct Point { public int X, Y; }
    [StructLayout(LayoutKind.Sequential)] private struct GuiInfo { public uint Size, Flags; public nint Active, Focus, Capture, Menu, MoveSize, Caret; public Rect CaretRect; }
    private delegate bool MonitorCallback(nint monitor, nint dc, ref Rect rect, nint data);
    [DllImport("user32.dll", SetLastError = true)] private static extern bool GetWindowRect(nint handle, out Rect rect);
    [DllImport("user32.dll")] private static extern nint MonitorFromRect(ref Rect rect, uint flags);
    [DllImport("user32.dll")] private static extern nint MonitorFromWindow(nint handle, uint flags);
    [DllImport("user32.dll", SetLastError = true)] private static extern bool GetMonitorInfo(nint monitor, ref MonitorInfo info);
    [DllImport("user32.dll", SetLastError = true)] private static extern bool EnumDisplayMonitors(nint dc, nint clip, MonitorCallback callback, nint data);
    [DllImport("user32.dll")] private static extern uint GetDpiForWindow(nint window);
    [DllImport("user32.dll")] private static extern nint GetForegroundWindow();
    [DllImport("user32.dll")] private static extern bool GetCursorPos(out Point point);
    [DllImport("user32.dll")] private static extern bool GetGUIThreadInfo(uint thread, ref GuiInfo info);
    [DllImport("user32.dll", EntryPoint = "GetWindowLongW", SetLastError = true)] private static extern int GetWindowLong(nint handle, int index);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassName(nint handle, StringBuilder name, int size);
    [DllImport("user32.dll", SetLastError = true)] private static extern bool SetWindowPos(nint handle, nint after, int x, int y, int width, int height, uint flags);
    [DllImport("user32.dll", SetLastError = true)] private static extern bool SetWindowPlacement(nint handle, ref WindowSimilarReader.Placement placement);
    [DllImport("dwmapi.dll")] private static extern int DwmGetWindowAttribute(nint handle, int attr, out Rect rect, uint size);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern nint GetProp(nint handle, string name);
    private static long BorderMarker(long handle) => GetProp((nint)handle, WindowInformationNative.BorderColorProperty).ToInt64();
    private static void Require(bool ok) { if (!ok) { int error = Marshal.GetLastWin32Error(); if (error == 0) throw new InvalidOperationException(Strings.Get("Flow_OpFailed")); throw new Win32Exception(error); } }
    private static int Style(long handle, int index) { Marshal.SetLastPInvokeError(0); int value = GetWindowLong((nint)handle, index); if (value == 0 && Marshal.GetLastWin32Error() != 0) throw new Win32Exception(Marshal.GetLastWin32Error()); return value; }
    private static WindowEdgeMonitor Monitor(nint id) { var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() }; Require(GetMonitorInfo(id, ref info)); return new(id.ToInt64(), info.Bounds.Value, info.Work.Value); }
    internal static WindowEdgeSnapshot? Snapshot(long handle, ActionWindowRect? hint)
    {
        WindowSimilarReader.GuardTestTarget(handle);
        var native = new WindowWaitNative(); if (!native.Exists(handle) || !native.TopLevel(handle)) return null;
        var identity = native.Identity(handle); Require(GetWindowRect((nint)handle, out var bounds));
        var frame = DwmGetWindowAttribute((nint)handle, 9, out Rect visible, 16) == 0 && visible.Right > visible.Left && visible.Bottom > visible.Top ? visible.Value : bounds.Value;
        nint monitor; if (hint != null) { var rect = Rect.From(hint); monitor = MonitorFromRect(ref rect, 2); } else monitor = MonitorFromWindow((nint)handle, 2);
        var screen = Monitor(monitor); var monitors = new List<WindowEdgeMonitor>(); Exception? failure = null;
        bool monitorOk = EnumDisplayMonitors(0, 0, (nint m, nint _, ref Rect r, nint data) => { try { monitors.Add(Monitor(m)); return true; } catch (Exception ex) { failure = ex; return false; } }, 0);
        if (failure != null) throw failure; Require(monitorOk);
        var placement = WindowSimilarReader.ReadPlacement(handle); uint dpi = GetDpiForWindow((nint)handle); if (dpi == 0) throw new InvalidOperationException(Strings.Get("Flow_OpLost"));
        var gui = new GuiInfo { Size = (uint)Marshal.SizeOf<GuiInfo>() }; bool interactive = GetCursorPos(out var point) && GetGUIThreadInfo(identity.Thread, ref gui);
        var name = new StringBuilder(512); int length = GetClassName((nint)handle, name, name.Capacity); if (length <= 0 || length >= name.Capacity - 1) throw new InvalidOperationException(Strings.Get("Flow_OpIdentity"));
        bool max = Win32.IsZoomed((nint)handle), min = Win32.IsIconic((nint)handle); int style = Style(handle, -16), extended = Style(handle, -20);
        bool supported = identity.Process != Environment.ProcessId && (style & unchecked((int)0x80000000)) == 0 && (extended & 0x80) == 0
            && name.ToString() is not ("Progman" or "WorkerW" or "Shell_TrayWnd" or "Shell_SecondaryTrayWnd" or "NotifyIconOverflowWindow");
        int dx = screen.Work.Left - screen.Bounds.Left, dy = screen.Work.Top - screen.Bounds.Top;
        var normal = new ActionWindowRect(checked(placement.Left + dx), checked(placement.Top + dy), checked(placement.Right + dx), checked(placement.Bottom + dy));
        if (!native.Exists(handle) || native.Identity(handle) != identity) return null;
        return new(bounds.Value, frame, screen) { NormalBounds = normal, Monitors = monitors, Dpi = dpi, Cursor = interactive ? new WindowEdgePoint(point.X, point.Y) : null,
            Dragging = interactive && (gui.Flags & 2) != 0, Visible = Win32.IsWindowVisible((nint)handle), Minimized = min, Maximized = max,
            Fullscreen = !max && frame.Left <= screen.Bounds.Left && frame.Top <= screen.Bounds.Top && frame.Right >= screen.Bounds.Right && frame.Bottom >= screen.Bounds.Bottom,
            Topmost = (extended & 8) != 0, Foreground = GetForegroundWindow() == (nint)handle, Supported = supported };
    }
    private static void SetTop(long handle, bool on) => Require(SetWindowPos((nint)handle, on ? -1 : -2, 0, 0, 0, 0, 0x4013));
    private static void MoveNative(long handle, ActionWindowRect bounds, WindowEdgeSnapshot snapshot)
    {
        if (snapshot.Maximized || snapshot.Minimized) {
            var placement = WindowSimilarReader.ReadPlacement(handle); int x = snapshot.Monitor.Work.Left - snapshot.Monitor.Bounds.Left, y = snapshot.Monitor.Work.Top - snapshot.Monitor.Bounds.Top;
            placement.Left = checked(bounds.Left - x); placement.Top = checked(bounds.Top - y); placement.Right = checked(bounds.Right - x); placement.Bottom = checked(bounds.Bottom - y); placement.Flags |= 4;
            Require(SetWindowPlacement((nint)handle, ref placement));
        }
        else Require(SetWindowPos((nint)handle, 0, bounds.Left, bounds.Top, checked((int)bounds.Width), checked((int)bounds.Height), 0x4014u | (bounds.Width == snapshot.Bounds.Width && bounds.Height == snapshot.Bounds.Height ? 1u : 0u)));
    }
}

internal sealed class WindowEdgeOwnership : IDisposable
{
    private const string Prefix = "Clockwork.Edge.";
    private static readonly string[] Fields = ["Version", "Owner", "Started", "Nonce", "Pid", "Tid", "Left", "Top", "Right", "Bottom", "Hidden", "Topmost", "Border", "ColorChanged", "RegionKind", "RegionId", "RegionHash"];
    private static readonly long Started = ProcessStart();
    private static long ProcessStart() { using var process = Process.GetCurrentProcess(); return process.StartTime.ToFileTimeUtc(); }
    private readonly Mutex _mutex;
    private readonly (uint Process, uint Thread) _identity;
    private readonly long _nonce;
    private bool _disposed;
    internal long Handle { get; }
    internal bool Stale { get; }
    internal (uint Process, uint Thread) Identity => _identity;
    internal string RegionDirectory { get; }
    private WindowEdgeOwnership(long handle, Mutex mutex, bool stale, string? regionDirectory)
    {
        Handle = handle; _mutex = mutex; Stale = stale; RegionDirectory = regionDirectory ?? System.IO.Path.Combine(System.IO.Path.GetTempPath(), "Clockwork.WindowRegions"); _identity = new WindowWaitNative().Identity(handle);
        _nonce = BitConverter.ToInt64(RandomNumberGenerator.GetBytes(8)) & long.MaxValue; if (_nonce == 0) _nonce = 1;
        long oldOwner = Get("Owner"), oldStarted = Get("Started"), oldNonce = Get("Nonce");
        try { Set("Nonce", _nonce); Set("Owner", Environment.ProcessId); Set("Started", Started); }
        catch {
            if (Current) { Set("Owner", oldOwner); Set("Started", oldStarted); Set("Nonce", oldNonce); }
            throw;
        }
    }
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern nint GetProp(nint window, string name);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern bool SetProp(nint window, string name, nint value);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern nint RemoveProp(nint window, string name);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern nint OpenProcess(uint access, bool inherit, uint pid);
    [DllImport("advapi32.dll", SetLastError = true)] private static extern bool OpenProcessToken(nint process, uint access, out nint token);
    [DllImport("advapi32.dll", SetLastError = true)] private static extern bool GetTokenInformation(nint token, int kind, nint data, uint length, out uint needed);
    [DllImport("advapi32.dll")] private static extern nint GetSidSubAuthorityCount(nint sid);
    [DllImport("advapi32.dll")] private static extern nint GetSidSubAuthority(nint sid, uint index);
    [DllImport("kernel32.dll")] private static extern bool CloseHandle(nint handle);
    internal static void Validate(long handle)
    {
        WindowSimilarReader.GuardTestTarget(handle); var native = new WindowWaitNative();
        if (handle == 0 || !native.Exists(handle) || !native.TopLevel(handle)) throw new InvalidOperationException(Strings.Get("Flow_WindowInvalid"));
    }
    internal static bool HasData(long handle) => Property(handle, "Version") != 0;
    internal static bool LiveOwner(long handle)
    {
        long owner = Property(handle, "Owner"); if (owner == 0) return false;
        try { using var process = Process.GetProcessById(checked((int)owner)); return !process.HasExited && process.StartTime.ToFileTimeUtc() == Property(handle, "Started"); }
        catch (ArgumentException) { return false; } catch (InvalidOperationException) { return false; } catch { return true; }
    }
    internal static WindowEdgeOwnership Acquire(long handle, string? regionDirectory = null)
    {
        Validate(handle); var mutex = new Mutex(false, "Local\\Clockwork.Edge.Window." + unchecked((ulong)handle).ToString(CultureInfo.InvariantCulture)); bool acquired = false;
        try {
            try { acquired = mutex.WaitOne(0); } catch (AbandonedMutexException) { acquired = true; }
            if (!acquired || LiveOwner(handle)) throw new WindowEdgeBusyException();
            bool stale = HasData(handle); if (stale && Property(handle, "Version") != 2) throw new WindowEdgeBusyException();
            var identity = new WindowWaitNative().Identity(handle);
            if (stale && (Property(handle, "Pid") != identity.Process || Property(handle, "Tid") != identity.Thread)) throw new InvalidOperationException(Strings.Get("Flow_OpLost"));
            return new(handle, mutex, stale, regionDirectory);
        }
        catch { if (acquired) mutex.ReleaseMutex(); mutex.Dispose(); throw; }
    }
    internal bool SameTarget => new WindowWaitNative().Exists(Handle) && new WindowWaitNative().Identity(Handle) == _identity;
    internal bool Current => !_disposed && Property(Handle, "Nonce") == _nonce && SameTarget;
    internal void Check() { if (!Current) throw new InvalidOperationException(Strings.Get("Flow_OpLost")); }
    private static long Property(long handle, string name) => GetProp((nint)handle, Prefix + name).ToInt64();
    internal long Get(string field) => Property(Handle, field);
    internal void Set(string field, long value) { if (!SetProp((nint)Handle, Prefix + field, (nint)value)) throw new Win32Exception(Marshal.GetLastWin32Error()); }
    internal void Initialize(WindowEdgeSnapshot state)
    {
        Check(); RequireIntegrity(_identity.Process);
        Set("Pid", _identity.Process); Set("Tid", _identity.Thread); Set("Topmost", state.Topmost ? 2 : 1);
        long border = GetProp((nint)Handle, WindowInformationNative.BorderColorProperty).ToInt64(); Set("Border", border + 2); Set("ColorChanged", 0);
        SaveShown(state.Maximized ? state.NormalBounds : state.Bounds, false); Set("RegionKind", 0); Set("RegionId", 0); Set("RegionHash", 0); Set("Version", 2);
    }
    internal ActionWindowRect Shown => new(Decode(Get("Left")), Decode(Get("Top")), Decode(Get("Right")), Decode(Get("Bottom")));
    private static int Decode(long value) => checked((int)(value - 0x80000001L));
    internal void SaveShown(ActionWindowRect shown, bool hidden)
    {
        Check(); Set("Left", (long)shown.Left + 0x80000001L); Set("Top", (long)shown.Top + 0x80000001L);
        Set("Right", (long)shown.Right + 0x80000001L); Set("Bottom", (long)shown.Bottom + 0x80000001L); Set("Hidden", hidden ? 1 : 0);
    }
    internal void Clear()
    {
        Check(); foreach (string field in Fields.Where(f => f is not ("Owner" or "Nonce"))) { Check(); Remove(field); }
        Check(); Remove("Owner"); Check(); Remove("Nonce");
    }
    internal static void RequireIntegrity(uint pid)
    {
        uint Level(uint processId) {
            nint process = OpenProcess(0x1000, false, processId); if (process == 0) throw new Win32Exception(Marshal.GetLastWin32Error()); nint token = 0, data = 0;
            try {
                if (!OpenProcessToken(process, 8, out token)) throw new Win32Exception(Marshal.GetLastWin32Error());
                GetTokenInformation(token, 25, 0, 0, out uint needed); if (needed == 0 || needed > 65536) throw new InvalidOperationException(Strings.Get("Flow_EdgeUnsupported"));
                data = Marshal.AllocHGlobal((int)needed); if (!GetTokenInformation(token, 25, data, needed, out _)) throw new Win32Exception(Marshal.GetLastWin32Error());
                nint sid = Marshal.ReadIntPtr(data); byte count = Marshal.ReadByte(GetSidSubAuthorityCount(sid)); if (count == 0) throw new InvalidOperationException(Strings.Get("Flow_EdgeUnsupported"));
                return unchecked((uint)Marshal.ReadInt32(GetSidSubAuthority(sid, (uint)(count - 1))));
            }
            finally { if (data != 0) Marshal.FreeHGlobal(data); if (token != 0) CloseHandle(token); CloseHandle(process); }
        }
        if (Level(pid) > Level((uint)Environment.ProcessId)) throw new InvalidOperationException(Strings.Get("Flow_EdgeUnsupported"));
    }
    private void Remove(string field) { Marshal.SetLastPInvokeError(0); nint old = RemoveProp((nint)Handle, Prefix + field); int error = Marshal.GetLastWin32Error(); if (old == 0 && error != 0) throw new Win32Exception(error); }
    public void Dispose()
    {
        if (_disposed) return;
        try { if (Current) { Set("Owner", 0); Set("Started", 0); } }
        finally { _disposed = true; try { _mutex.ReleaseMutex(); } finally { _mutex.Dispose(); } }
    }
}
