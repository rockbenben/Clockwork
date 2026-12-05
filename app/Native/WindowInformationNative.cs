using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;
using Clockwork.Core;
using Clockwork.I18n;

namespace Clockwork.Native;

public sealed class WindowInformationNative : IActionWindowInformationSource
{
    internal const string BorderColorProperty = "Clockwork.Action.BorderColor.Rgb";
    [StructLayout(LayoutKind.Sequential)] private struct Point { public int X, Y; }
    [StructLayout(LayoutKind.Sequential)] private struct Rect { public int Left, Top, Right, Bottom; }
    private delegate bool EnumCallback(nint window, nint data);
    [DllImport("user32.dll")] private static extern bool IsWindow(nint window);
    [DllImport("user32.dll")] private static extern bool GetCursorPos(out Point point);
    [DllImport("user32.dll")] private static extern nint WindowFromPoint(Point point);
    [DllImport("user32.dll")] private static extern nint GetAncestor(nint window, uint kind);
    [DllImport("user32.dll")] private static extern nint GetParent(nint window);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(nint window, out uint pid);
    [DllImport("user32.dll", SetLastError = true)] private static extern bool EnumWindows(EnumCallback callback, nint data);
    [DllImport("user32.dll", SetLastError = true)] private static extern bool EnumChildWindows(nint parent, EnumCallback callback, nint data);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern nint FindWindow(string? className, string? title);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern nint FindWindowEx(nint parent, nint after, string? className, string? title);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassName(nint window, StringBuilder text, int capacity);
    [DllImport("user32.dll", SetLastError = true)] private static extern bool GetWindowRect(nint window, out Rect rect);
    [DllImport("dwmapi.dll")] private static extern int DwmGetWindowAttribute(nint window, uint attr, out Rect rect, uint size);
    [DllImport("user32.dll", SetLastError = true)] private static extern bool GetLayeredWindowAttributes(nint window, out uint color, out byte alpha, out uint flags);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern nint GetProp(nint window, string name);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern nint OpenProcess(uint access, bool inherit, uint pid);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern bool QueryFullProcessImageName(nint process, uint flags, StringBuilder text, ref uint count);
    [DllImport("kernel32.dll")] private static extern bool CloseHandle(nint handle);
    private readonly Dictionary<uint, (string Name, string Path)> _processes = [];
    public static IActionWindowInformationSource Create()
    {
        if (Win32.InTestHost) throw new InvalidOperationException("native window information requires an explicit test replacement");
        return new WindowInformationNative();
    }
    public static ActionPointerSnapshot? CapturePointer(out ActionMousePoint? position)
    {
        position = null;
        if (!GetCursorPos(out var point)) return null;
        position = new(point.X, point.Y);
        nint window = WindowFromPoint(point);
        return window == 0 ? null : new(window.ToInt64(), GetAncestor(window, 2).ToInt64());
    }
    public long Foreground() => Win32.GetForegroundWindow().ToInt64();
    public long Pointed() => CapturePointer(out _)?.Window ?? 0;
    public long Ancestor(long handle, bool owner = false) => GetAncestor((nint)handle, owner ? 3u : 2u).ToInt64();
    // Title comparison stays in the bounded reader: native FindWindow(title) can block on our own UI.
    public long FindTopCandidate(string className) => FindWindow(Null(className), null).ToInt64();
    public long FindChildCandidate(long parent, long after, string className) => FindWindowEx((nint)parent, (nint)after, Null(className), null).ToInt64();
    private static string? Null(string text) => text.Length == 0 ? null : text;
    public IReadOnlyList<long> TopWindows(Func<bool> cancelled) => Enumerate(null, cancelled);
    public IReadOnlyList<long> Children(long parent, Func<bool> cancelled)
    {
        if (!IsWindow((nint)parent)) throw new InvalidOperationException(Strings.Get("Flow_InfoNotFound"));
        return Enumerate(parent, cancelled);
    }
    private static IReadOnlyList<long> Enumerate(long? parent, Func<bool> cancelled)
    {
        var results = new List<long>(); Exception? failure = null;
        EnumCallback callback = (window, _) => { try { if (cancelled()) throw new OperationCanceledException(); results.Add(window.ToInt64()); return true; } catch (Exception ex) { failure = ex; return false; } };
        bool ok = parent is { } value ? EnumChildWindows((nint)value, callback, 0) : EnumWindows(callback, 0);
        if (failure != null) throw failure;
        // EnumChildWindows has no defined failure return value, including for an empty child list.
        if (parent == null && !ok) throw new Win32Exception(Marshal.GetLastWin32Error());
        return results;
    }
    public ActionWindowNode? Read(long handle)
    {
        if (!IsWindow((nint)handle)) return null;
        uint thread = GetWindowThreadProcessId((nint)handle, out uint pid); if (thread == 0 || pid == 0) return null;
        string title = new WindowWaitNative().ReadCaption(handle, pid); var classBuffer = new StringBuilder(512);
        int classLength = GetClassName((nint)handle, classBuffer, classBuffer.Capacity); string className = classBuffer.ToString();
        if (!IsWindow((nint)handle) || GetWindowThreadProcessId((nint)handle, out uint after) != thread || after != pid) return null;
        if (classLength == 0 || classLength >= classBuffer.Capacity - 1) throw new InvalidOperationException(Strings.Get("Flow_WindowQueryFailed"));
        if (!_processes.TryGetValue(pid, out var process)) _processes[pid] = process = ProcessDetails(pid);
        var node = new ActionWindowNode(handle, title, className, pid, process.Name, process.Path, GetParent((nint)handle).ToInt64(), Win32.IsWindowVisible((nint)handle));
        return IsWindow((nint)handle) && GetWindowThreadProcessId((nint)handle, out uint finalPid) == thread && finalPid == pid ? node : null;
    }
    private static (string Name, string Path) ProcessDetails(uint pid)
    {
        nint handle = OpenProcess(0x1000, false, pid); if (handle == 0) return ("", "");
        try
        {
            for (int size = 1024; size <= 32768; size *= 2)
            {
                var text = new StringBuilder(size); uint count = (uint)size;
                if (QueryFullProcessImageName(handle, 0, text, ref count))
                {
                    string path = text.ToString(), name = path[(path.LastIndexOf('\\') + 1)..];
                    return (name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? name[..^4] : name, path);
                }
                if (Marshal.GetLastWin32Error() != 122) break;
            }
            return ("", "");
        }
        finally { CloseHandle(handle); }
    }
    public ActionWindowAppearance Appearance(long handle, bool includeInvisibleBorder)
    {
        if (!IsWindow((nint)handle) || !GetWindowRect((nint)handle, out var rect)) throw new InvalidOperationException(Strings.Get("Flow_InfoNotFound"));
        if (!includeInvisibleBorder && DwmGetWindowAttribute((nint)handle, 9, out var frame, (uint)Marshal.SizeOf<Rect>()) == 0 && frame.Right > frame.Left && frame.Bottom > frame.Top) rect = frame;
        int style = Win32.GetWindowLong((nint)handle, -20); byte alpha = 255;
        if ((style & 0x80000) != 0 && GetLayeredWindowAttributes((nint)handle, out _, out var opacity, out uint flags) && (flags & 2) != 0) alpha = opacity;
        long color = GetProp((nint)handle, BorderColorProperty).ToInt64();
        if (!IsWindow((nint)handle)) throw new InvalidOperationException(Strings.Get("Flow_InfoNotFound"));
        return new(new(rect.Left, rect.Top, rect.Right, rect.Bottom), (style & 8) != 0, Win32.IsIconic((nint)handle) ? 2 : Win32.IsZoomed((nint)handle) ? 3 : 1,
            alpha, color == -1 ? "none" : color is >= 1 and <= 0x1000000 ? "#" + (color - 1).ToString("X6", System.Globalization.CultureInfo.InvariantCulture) : "");
    }
    // Selection deliberately considers translucent top-level surfaces that WindowFromPoint can skip.
    internal static long SelectAt(int x, int y, long excluded)
    {
        long selected = 0;
        EnumWindows((window, _) => {
            if (window.ToInt64() == excluded || !Win32.IsWindowVisible(window) || !GetWindowRect(window, out var rect)) return true;
            if (x < rect.Left || x >= rect.Right || y < rect.Top || y >= rect.Bottom) return true;
            selected = window.ToInt64(); return false;
        }, 0);
        return selected;
    }
}
