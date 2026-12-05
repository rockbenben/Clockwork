using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;
using Clockwork.Core;
using Clockwork.I18n;

namespace Clockwork.Native;

internal interface IWindowWaitNative
{
    long[] Enumerate(Func<bool> cancelled);
    bool Exists(long handle);
    bool TopLevel(long handle);
    (uint Process, uint Thread) Identity(long handle);
    void Mark(long handle, string name);
    bool HasMark(long handle, string name);
    void Unmark(long handle, string name);
    long Foreground();
    ActionWindowInfo? Read(long handle, long foreground, Dictionary<uint, string> processNames, ActionWindowRequest request);
}

internal sealed class WindowWaitIdentity : IDisposable
{
    private readonly IWindowWaitNative _native;
    private readonly long _handle;
    private readonly string _name = "Clockwork.WaitWindow." + Guid.NewGuid().ToString("N");
    private readonly (uint Process, uint Thread) _identity;
    private bool _marked;
    private WindowWaitIdentity(long handle, IWindowWaitNative native) { _handle = handle; _native = native; _identity = native.Identity(handle); }
    internal static WindowWaitIdentity Acquire(long handle, IWindowWaitNative native)
    {
        if (handle == 0 || !native.Exists(handle) || !native.TopLevel(handle)) throw new ActionWindowTargetException(Strings.Get("Flow_WindowInvalid"));
        var lease = new WindowWaitIdentity(handle, native);
        try
        {
            if (lease._identity.Process == 0 || lease._identity.Thread == 0) throw new ActionWindowTargetException(Strings.Get("Flow_WindowInvalid"));
            try { native.Mark(handle, lease._name); lease._marked = true; }
            catch (Exception ex) { throw new ActionWindowTargetException(Strings.Get("Flow_WindowIdentityFailed") + " " + ex.Message, ex); }
            if (lease.State != ActionWindowTargetState.Present) throw new ActionWindowTargetException(Strings.Get("Flow_WindowInvalid"));
            return lease;
        }
        catch { lease.Dispose(); throw; }
    }
    internal ActionWindowTargetState State
    {
        get
        {
            if (!_native.Exists(_handle)) return ActionWindowTargetState.Destroyed;
            bool same = _native.TopLevel(_handle) && _native.HasMark(_handle, _name) && _native.Identity(_handle) == _identity;
            return !_native.Exists(_handle) ? ActionWindowTargetState.Destroyed : same ? ActionWindowTargetState.Present : ActionWindowTargetState.Reused;
        }
    }
    public void Dispose()
    {
        if (!_marked) return;
        if (_native.Exists(_handle) && _native.HasMark(_handle, _name)) _native.Unmark(_handle, _name);
        _marked = false;
    }
}

public sealed class ActionWindowProbe : IActionWindowProbe
{
    private readonly ActionWindowRequest _request;
    private readonly IWindowWaitNative _native;
    private readonly WindowWaitIdentity? _identity;
    private ActionWindowProbe(ActionWindowRequest request, IWindowWaitNative native)
    {
        _request = request; _native = native;
        if (request.TargetType == "handle") _identity = WindowWaitIdentity.Acquire(request.Handle, native);
    }
    public static IActionWindowProbe Create(ActionWindowRequest request)
    {
        if (Win32.InTestHost) throw new InvalidOperationException("native window waits require an explicit test replacement");
        return new ActionWindowProbe(request, new WindowWaitNative());
    }
    internal static IActionWindowProbe Create(ActionWindowRequest request, IWindowWaitNative native) => new ActionWindowProbe(request, native);
    public ActionWindowScan Check(Func<bool> cancelled)
    {
        void CheckCancel() { if (cancelled()) throw new OperationCanceledException(); }
        CheckCancel();
        if (_identity is { State: var state } && state != ActionWindowTargetState.Present) return new([], state);
        long foreground = _native.Foreground(); var processes = new Dictionary<uint, string>(); var windows = new List<ActionWindowInfo>();
        foreach (long handle in _identity == null ? _native.Enumerate(cancelled) : new[] { _request.Handle })
        {
            CheckCancel(); ActionWindowInfo? info;
            try { info = _native.Read(handle, foreground, processes, _request); }
            catch { if (_identity is { State: var lost } && lost != ActionWindowTargetState.Present) return new([], lost); throw; }
            CheckCancel();
            if (info != null) windows.Add(info);
        }
        if (_identity is { State: var after } && after != ActionWindowTargetState.Present) return new([], after);
        return new(windows);
    }
    public void Dispose() => _identity?.Dispose();
}

internal sealed class WindowWaitNative : IWindowWaitNative
{
    private delegate bool EnumCallback(nint handle, nint data);
    [DllImport("user32.dll", SetLastError = true)] private static extern bool EnumWindows(EnumCallback callback, nint data);
    [DllImport("user32.dll")] private static extern bool IsWindow(nint handle);
    [DllImport("user32.dll")] private static extern nint GetAncestor(nint handle, uint flags);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(nint handle, out uint process);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern bool SetProp(nint handle, string name, nint value);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern nint GetProp(nint handle, string name);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern nint RemoveProp(nint handle, string name);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern int GetWindowText(nint handle, StringBuilder text, int capacity);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern nint SendMessageTimeout(nint handle, uint message, nuint capacity, StringBuilder text, uint flags, uint timeout, out nuint result);
    public bool Exists(long handle) => IsWindow((nint)handle);
    public bool TopLevel(long handle) => GetAncestor((nint)handle, 2) == (nint)handle && (Win32.GetWindowLong((nint)handle, -16) & 0x40000000) == 0;
    public (uint Process, uint Thread) Identity(long handle) { uint thread = GetWindowThreadProcessId((nint)handle, out uint pid); return (pid, thread); }
    public void Mark(long handle, string name) { if (!SetProp((nint)handle, name, 1)) throw new Win32Exception(Marshal.GetLastWin32Error()); }
    public bool HasMark(long handle, string name) => GetProp((nint)handle, name) == 1;
    public void Unmark(long handle, string name)
    {
        if (RemoveProp((nint)handle, name) == 0 && Exists(handle) && HasMark(handle, name)) throw new Win32Exception(Marshal.GetLastWin32Error());
    }
    public long Foreground() => Win32.GetForegroundWindow().ToInt64();
    public long[] Enumerate(Func<bool> cancelled)
    {
        var handles = new List<long>(); Exception? failure = null;
        bool ok = EnumWindows((handle, _) =>
        {
            try { if (cancelled()) throw new OperationCanceledException(); handles.Add(handle.ToInt64()); return true; }
            catch (Exception ex) { failure = ex; return false; }
        }, 0);
        if (failure != null) throw failure;
        if (!ok) throw new Win32Exception(Marshal.GetLastWin32Error());
        return handles.ToArray();
    }
    public ActionWindowInfo? Read(long handle, long foreground, Dictionary<uint, string> processNames, ActionWindowRequest request)
    {
        if (!Exists(handle) || !TopLevel(handle)) return null;
        var identity = Identity(handle); if (identity.Process == 0 || identity.Thread == 0) return null;
        bool visible = Win32.IsWindowVisible((nint)handle);
        if (request.TargetType == "query" && !request.IncludeHidden && !visible) return null;
        if (!processNames.TryGetValue(identity.Process, out var process)) processNames[identity.Process] = process = Win32.ProcessNameForPid(identity.Process);
        if (request.TargetType == "query" && request.ProcessName.Length > 0 && !process.Equals(request.ProcessName, StringComparison.OrdinalIgnoreCase)) return null;
        string className = Win32.GetClassName((nint)handle);
        if (!Exists(handle) || Identity(handle) != identity) return null;
        if (className.Length == 0) throw new InvalidOperationException(Strings.Get("Flow_WindowQueryFailed"));
        if (request.TargetType == "query" && request.ClassName.Length > 0 && !className.Equals(request.ClassName, StringComparison.OrdinalIgnoreCase)) return null;
        string title = ReadCaption(handle, identity.Process);
        if (request.ForKeyboardInput && !IsKeyboardTarget((nint)handle, identity.Process, visible, handle == foreground, title)) return null;
        var result = new ActionWindowInfo(handle, title, process, className, visible, handle == foreground, Win32.IsIconic((nint)handle));
        return Exists(handle) && Identity(handle) == identity ? result : null;
    }

    private static bool IsKeyboardTarget(nint handle, uint process, bool visible, bool foreground, string title)
    {
        const int noActivate = 0x08000000, appWindow = 0x00040000, systemMenu = 0x00080000;
        int extended = Win32.GetWindowLong(handle, Win32.GWL_EXSTYLE);
        if (process == Environment.ProcessId || (extended & (Win32.WS_EX_TOOLWINDOW | noActivate)) != 0)
            return false;
        if (visible && foreground) return true;
        if (Win32.GetWindow(handle, Win32.GW_OWNER) != 0) return false;
        // Hidden tray helpers can have captions too. Only restore windows with application chrome.
        return visible || (!string.IsNullOrWhiteSpace(title) &&
            ((extended & appWindow) != 0 || (Win32.GetWindowLong(handle, -16) & systemMenu) != 0));
    }
    internal string ReadCaption(long handle, uint process)
    {
        for (int capacity = 256; capacity <= 1_048_576; capacity *= 2)
        {
            var text = new StringBuilder(capacity); int length;
            if (process == Environment.ProcessId)
            {
                // Unlike foreign caption reads, GetWindowText can block on our own UI thread.
                Marshal.SetLastPInvokeError(0);
                if (SendMessageTimeout((nint)handle, 0xD, (nuint)capacity, text, 0x22, 50, out var count) == 0)
                {
                    if (!Exists(handle)) return "";
                    throw new Win32Exception(Marshal.GetLastWin32Error() is var error && error != 0 ? error : 1460);
                }
                length = checked((int)count);
            }
            else
            {
                Marshal.SetLastPInvokeError(0); length = GetWindowText((nint)handle, text, capacity);
                if (length == 0 && Marshal.GetLastWin32Error() != 0 && Exists(handle)) throw new Win32Exception(Marshal.GetLastWin32Error());
            }
            if (length < capacity - 1) return text.ToString();
        }
        throw new InvalidOperationException(Strings.Get("Flow_WindowQueryFailed"));
    }
}
