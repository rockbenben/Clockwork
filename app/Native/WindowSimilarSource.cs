using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;
using Clockwork.Core;
using Clockwork.I18n;

namespace Clockwork.Native;

internal sealed class WindowSimilarSource(IWindowWaitNative identity, Func<long, WindowSimilarSnapshot?>? read = null, Action<Action<long>>? enumerate = null) : IWindowSimilarSource
{
    private readonly Func<long, WindowSimilarSnapshot?> _read = read ?? WindowSimilarReader.Read;
    internal static WindowSimilarTarget Lost(WindowSimilarSnapshot snapshot, Exception failure) => new(snapshot, () => null, failure: failure);
    public WindowSimilarTarget Acquire(long handle)
    {
        if (identity is WindowWaitNative) WindowSimilarReader.GuardTestTarget(handle);
        var lease = WindowWaitIdentity.Acquire(handle, identity);
        try {
            var snapshot = _read(handle) ?? throw new InvalidOperationException(Strings.Get("Flow_OpLost"));
            if (lease.State != ActionWindowTargetState.Present) throw new InvalidOperationException(Strings.Get("Flow_OpLost"));
            return new(snapshot, () => {
                if (lease.State != ActionWindowTargetState.Present) return null;
                var current = _read(handle); return lease.State == ActionWindowTargetState.Present ? current : null;
            }, lease.Dispose);
        }
        catch (Exception ex) {
            try { lease.Dispose(); } catch (Exception cleanup) { throw new AggregateException(ex, cleanup); }
            throw;
        }
    }
    public IReadOnlyList<WindowSimilarTarget> Capture(WindowSimilarTarget reference, Func<bool> cancelled)
    {
        if (enumerate == null && Win32.InTestHost) throw new InvalidOperationException("window enumeration requires an explicit test replacement");
        var captured = new List<WindowSimilarTarget>();
        void Visit(long handle) {
            if (cancelled()) throw new OperationCanceledException();
            if (handle == reference.Snapshot.Handle) {
                var current = reference.Current();
                if (current is { Visible: true } && reference.Snapshot.Similar(current)) captured.Add(new(current, reference.Current));
                return;
            }
            if (read == null) {
                WindowSimilarReader.GuardTestTarget(handle);
                if (!Win32.IsWindowVisible((nint)handle) || !identity.TopLevel(handle)) return;
            }
            WindowSimilarTarget? target = null;
            try {
                // Lease inside the enumeration callback, before reading application metadata.
                target = Acquire(handle);
                if (target.Snapshot.Visible && reference.Snapshot.Similar(target.Snapshot)) { captured.Add(target); target = null; }
            }
            catch (Exception ex) when (ex is not (OperationCanceledException or AggregateException)) {
                WindowSimilarSnapshot? info = null;
                try { info = _read(handle); } catch (Exception unavailable) when (unavailable is not (OperationCanceledException or AggregateException)) { }
                // An unleased candidate may contribute an honest failure, never a native operation.
                if (info is { Visible: true } && reference.Snapshot.Similar(info)) captured.Add(Lost(info, ex));
            }
            finally { target?.Dispose(); }
        }
        try {
            if (enumerate != null) enumerate(Visit);
            else {
                Exception? failure = null;
                bool ok = EnumWindows((handle, _) => { try { Visit(handle.ToInt64()); return true; } catch (Exception ex) { failure = ex; return false; } }, 0);
                if (failure != null) throw failure; if (!ok) throw new Win32Exception(Marshal.GetLastWin32Error());
            }
            if (cancelled()) throw new OperationCanceledException(); return captured;
        }
        catch (Exception ex) {
            var failures = new List<Exception> { ex };
            foreach (var target in captured) { try { target.Dispose(); } catch (Exception cleanup) { failures.Add(cleanup); } }
            if (failures.Count > 1) throw new AggregateException(failures); throw;
        }
    }
    private delegate bool EnumCallback(nint handle, nint data);
    [DllImport("user32.dll", SetLastError = true)] private static extern bool EnumWindows(EnumCallback callback, nint data);
}

internal static class WindowSimilarReader
{
    // rcDevice in the SDK declaration belongs to its _MAC branch, not the Windows ABI.
    [StructLayout(LayoutKind.Sequential)] internal struct Placement {
        public uint Length, Flags, Show; public int MinX, MinY, MaxX, MaxY, Left, Top, Right, Bottom;
    }
    private delegate bool EnumCallback(nint handle, nint data);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(nint handle, out uint process);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern int GetClassName(nint handle, StringBuilder text, int size);
    [DllImport("user32.dll", SetLastError = true)] private static extern bool GetWindowPlacement(nint handle, ref Placement placement);
    [DllImport("user32.dll")] private static extern bool EnumChildWindows(nint parent, EnumCallback callback, nint data);
    [DllImport("dwmapi.dll")] private static extern int DwmGetWindowAttribute(nint handle, int attr, out uint data, uint size);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern nint OpenProcess(uint access, bool inherit, uint pid);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern bool QueryFullProcessImageName(nint process, uint flags, StringBuilder path, ref uint size);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern int GetApplicationUserModelId(nint process, ref uint size, StringBuilder? appId);
    [DllImport("kernel32.dll")] private static extern bool CloseHandle(nint handle);
    internal static void GuardTestTarget(long handle)
    {
        if (Win32.InTestHost) { GetWindowThreadProcessId((nint)handle, out uint pid); if (pid != Environment.ProcessId) throw new InvalidOperationException("tests may read only their own windows"); }
    }
    internal static Placement ReadPlacement(long handle)
    {
        GuardTestTarget(handle); var placement = new Placement { Length = (uint)Marshal.SizeOf<Placement>() };
        if (!GetWindowPlacement((nint)handle, ref placement)) throw new Win32Exception(Marshal.GetLastWin32Error()); return placement;
    }
    private static string Class(long handle)
    {
        var text = new StringBuilder(512); int length = GetClassName((nint)handle, text, text.Capacity);
        if (length == 0 || length >= text.Capacity - 1) throw new InvalidOperationException(Strings.Get("Flow_WindowQueryFailed")); return text.ToString();
    }
    private static (string Image, string Application) Process(uint pid)
    {
        nint process = OpenProcess(0x1000, false, pid); if (process == 0) throw new Win32Exception(Marshal.GetLastWin32Error());
        try {
            string image = "";
            for (int length = 1024; length <= 32768; length *= 2) {
                var buffer = new StringBuilder(length); uint size = (uint)length;
                if (QueryFullProcessImageName(process, 0, buffer, ref size)) { image = buffer.ToString(); break; }
                int error = Marshal.GetLastWin32Error(); if (error != 122) throw new Win32Exception(error);
            }
            if (image.Length == 0) throw new InvalidOperationException(Strings.Get("Flow_OpIdentity"));
            uint count = 0; int status = GetApplicationUserModelId(process, ref count, null); string app = "";
            if (status == 122 && count is > 0 and <= 32768) {
                var buffer = new StringBuilder((int)count); status = GetApplicationUserModelId(process, ref count, buffer);
                if (status == 0) app = buffer.ToString(); else throw new Win32Exception(status);
            }
            else if (status is not (0 or 15703 or 15700)) throw new Win32Exception(status);
            return (image, app);
        }
        finally { CloseHandle(process); }
    }
    internal static WindowSimilarSnapshot? Read(long handle)
    {
        GuardTestTarget(handle);
        var native = new WindowWaitNative(); if (!native.Exists(handle) || !native.TopLevel(handle)) return null;
        uint tid = GetWindowThreadProcessId((nint)handle, out uint pid); if (tid == 0 || pid == 0) return null;
        var process = Process(pid); string name = Class(handle), app = WindowApplicationId.Read(handle), content = "";
        if (app.Length == 0) app = process.Application;
        if (app.Length == 0 && System.IO.Path.GetFileName(process.Image).Equals("ApplicationFrameHost.exe", StringComparison.OrdinalIgnoreCase)) {
            var identities = new HashSet<string>(StringComparer.Ordinal); Exception? failure = null;
            EnumChildWindows((nint)handle, (child, _) => {
                try {
                    if (!Class(child.ToInt64()).Equals("Windows.UI.Core.CoreWindow", StringComparison.Ordinal)) return true;
                    GetWindowThreadProcessId(child, out uint childPid); if (childPid == 0 || childPid == pid) return true;
                    var detail = Process(childPid); string childApp = WindowApplicationId.Read(child.ToInt64());
                    if (childApp.Length == 0) childApp = detail.Application;
                    identities.Add(childApp.Length > 0 ? "app:" + childApp : "process:" + childPid + ":" + detail.Image.ToUpperInvariant()); return true;
                } catch (Exception ex) { failure = ex; return false; }
            }, 0);
            if (failure != null) throw failure;
            if (identities.Count == 1) content = identities.Single();
        }
        var placement = ReadPlacement(handle); bool visible = Win32.IsWindowVisible((nint)handle);
        if (visible && DwmGetWindowAttribute((nint)handle, 14, out uint cloaked, 4) == 0 && cloaked != 0) visible = false;
        if (!native.Exists(handle) || GetWindowThreadProcessId((nint)handle, out uint after) != tid || after != pid || !native.TopLevel(handle)) return null;
        return new(handle, pid, tid, process.Image, name, app, content, visible, Win32.IsIconic((nint)handle), (placement.Flags & 2) != 0);
    }
}

internal static class WindowApplicationId
{
    [StructLayout(LayoutKind.Sequential)] internal struct PropertyKey { public Guid Format; public uint Id; }
    [StructLayout(LayoutKind.Explicit, Size = 24)] internal struct Variant {
        [FieldOffset(0)] public ushort Type; [FieldOffset(8)] public nint Text;
    }
    [ComImport, Guid("886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IPropertyStore {
        [PreserveSig] int GetCount(out uint count); [PreserveSig] int GetAt(uint index, out PropertyKey key);
        [PreserveSig] int GetValue(ref PropertyKey key, out Variant value); [PreserveSig] int SetValue(ref PropertyKey key, ref Variant value); [PreserveSig] int Commit();
    }
    internal static PropertyKey Key => new() { Format = new("9F4C2855-9F79-4B39-A8D0-E1D42DE1D5F3"), Id = 5 };
    [DllImport("shell32.dll")] internal static extern int SHGetPropertyStoreForWindow(nint window, ref Guid id, [MarshalAs(UnmanagedType.Interface)] out IPropertyStore store);
    [DllImport("ole32.dll")] internal static extern int PropVariantClear(ref Variant value);
    [DllImport("ole32.dll")] private static extern int CoInitializeEx(nint reserved, uint model);
    [DllImport("ole32.dll")] private static extern void CoUninitialize();
    internal static string Read(long handle)
    {
        WindowSimilarReader.GuardTestTarget(handle);
        int init = CoInitializeEx(0, 0); if (init < 0 && init != unchecked((int)0x80010106)) Marshal.ThrowExceptionForHR(init);
        IPropertyStore? store = null;
        try {
            Guid id = typeof(IPropertyStore).GUID; Marshal.ThrowExceptionForHR(SHGetPropertyStoreForWindow((nint)handle, ref id, out store));
            var key = Key; var value = new Variant();
            try {
                Marshal.ThrowExceptionForHR(store.GetValue(ref key, out value));
                if (value.Type is 0 or 1) return "";
                if (value.Type != 31) throw new InvalidOperationException(Strings.Get("Flow_OpIdentity"));
                return Marshal.PtrToStringUni(value.Text) ?? "";
            }
            finally { Marshal.ThrowExceptionForHR(PropVariantClear(ref value)); }
        }
        finally { if (store != null) Marshal.ReleaseComObject(store); if (init >= 0) CoUninitialize(); }
    }
}
