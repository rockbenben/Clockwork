using System.IO;
using System.Runtime.InteropServices;
using Clockwork.Core;
using Clockwork.I18n;

namespace Clockwork.Native;

internal sealed class ExplorerPathException(string code, string message) : InvalidOperationException(message)
{
    internal string Code { get; } = code;
}
internal static class ShellExplorerPath
{
    [DllImport("shell32.dll", CharSet = CharSet.Unicode)] private static extern int SHParseDisplayName(string path, nint context, out nint pidl, uint attributes, out uint actual);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(nint window, out uint process);
    internal static bool IsExplorer(nint window) => Win32.GetClassName(window) is "CabinetWClass" or "ExploreWClass";
    internal static ActionExplorerPathResult Execute(ActionExplorerPathRequest request, Func<string> lastPath, Func<bool> cancelled)
    {
        if (Win32.InTestHost) throw new InvalidOperationException("Explorer discovery requires an explicit test replacement");
        try
        {
            ActionExplorerPath.Operation(request.Operation);
            return ShellFileSelection.Run<ActionExplorerPathResult>((check, begin) => {
                nint target = request.WindowHandle == 0 ? Win32.GetForegroundWindow() : checked((nint)request.WindowHandle);
                if (request.Operation == "setPath")
                {
                    string path = ActionExplorerPath.DirectoryPath(request.Path);
                    if (!Directory.Exists(path)) throw new ExplorerPathException("FILE_NOT_FOUND", Strings.Get("Flow_ExplorerDirectoryMissing"));
                    if (!IsExplorer(target)) throw new ExplorerPathException("EXPLORER_NOT_FOUND", Strings.Get("Flow_ExplorerNotFound"));
                    using var identity = ShellFileSelection.Lease(target);
                    void Current() { check(); ShellFileSelection.Validate(identity, target, request.WindowHandle == 0); }
                    Current(); using var view = ShellFileSelection.Open(target, Current, false) ?? throw new ExplorerPathException("EXPLORER_NOT_FOUND", Strings.Get("Flow_ExplorerNotFound"));
                    Navigate(view.Browser, path, Current, begin);
                    return new(true, "", [], "");
                }
                string current = CurrentPath(target, request.IncludeDesktop, true, check) ?? "";
                var all = request.IncludeAll ? AllPaths(check) : [];
                check(); return new(true, current, all, lastPath());
            }, cancelled);
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception error) { return new(false, "", [], "", error.Message, error is ExplorerPathException explorer ? explorer.Code : "FILE_FAILED") { Cause = error }; }
    }
    internal static string? CurrentPath(nint target, bool desktop, bool foreground, Action check)
    {
        if (Win32.InTestHost) throw new InvalidOperationException("Explorer discovery requires an explicit test replacement");
        check();
        if (desktop && (Win32.GetClassName(target) is "Progman" or "WorkerW"))
        {
            if (foreground && Win32.GetForegroundWindow() != target) return null;
            string path = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory); check(); return path.Length == 0 ? null : path;
        }
        if (!IsExplorer(target)) return null;
        using var identity = ShellFileSelection.Lease(target);
        void Current() { check(); ShellFileSelection.Validate(identity, target, foreground); }
        Current(); using var view = ShellFileSelection.Open(target, Current, false);
        view?.CheckCurrent(); string? result = view == null ? null : ShellViewLocation.ParsingName(view.View); view?.CheckCurrent(); Current(); return result;
    }
    internal static IReadOnlyList<string> AllPaths(Action check)
    {
        if (Win32.InTestHost) throw new InvalidOperationException("Explorer enumeration requires an explicit test replacement");
        check(); using var scope = new ShellComScope();
        var type = Type.GetTypeFromProgID("Shell.Application") ?? throw new ExplorerPathException("EXPLORER_NOT_FOUND", Strings.Get("Flow_ExplorerNotFound"));
        dynamic shell = scope.Own(Activator.CreateInstance(type)!); dynamic windows = scope.Own((object)shell.Windows()); int count = (int)windows.Count;
        if (count > 10_000) throw new InvalidDataException(Strings.Get("Flow_ExplorerFailed"));
        var paths = new List<string>(); var views = new HashSet<nint>(); long bytes = 0;
        for (int index = 0; index < count; index++)
        {
            check(); using var candidate = new ShellComScope(); object? item = windows.Item(index);
            if (item == null) continue;
            dynamic window = candidate.Own(item); long handle = Convert.ToInt64(window.HWND); if (handle < 0) handle = unchecked((uint)handle);
            nint target = checked((nint)handle); if (!IsExplorer(target)) continue;
            using var identity = ShellFileSelection.Lease(target);
            void Current() { check(); ShellFileSelection.Validate(identity, target, false); }
            Current(); var entry = ShellFileSelection.ViewFromWindow((object)window, candidate, target, Current, false, requireVisible: false);
            if (entry == null) continue;
            Marshal.ThrowExceptionForHR(entry.Value.View.GetWindow(out nint view));
            if (!views.Add(view)) continue;
            string path = ShellViewLocation.ParsingName(entry.Value.View); Current();
            if (path.Length == 0) continue;
            bytes += 2L * path.Length;
            if (bytes > 16 * 1024 * 1024) throw new InvalidDataException(Strings.Get("Flow_ExplorerFailed"));
            paths.Add(path);
        }
        check(); return paths;
    }
    internal static void Navigate(IShellSelectionBrowser browser, string path, Action check, Action begin)
    {
        if (!Directory.Exists(path)) throw new ExplorerPathException("FILE_NOT_FOUND", Strings.Get("Flow_ExplorerDirectoryMissing"));
        check(); nint expected = VisibleView(browser);
        Marshal.ThrowExceptionForHR(SHParseDisplayName(path, 0, out nint pidl, 0, out _));
        try
        {
            check(); if (VisibleView(browser) != expected) throw new ExplorerPathException("EXPLORER_NOT_FOUND", Strings.Get("Flow_ExplorerNotFound"));
            check(); begin(); check();
            // SAMEBROWSER prevents a new window; ACTIVATE_NOFOCUS preserves foreground ownership.
            Marshal.ThrowExceptionForHR(browser.BrowseObject(pidl, 0x00080001)); check();
        }
        finally { Marshal.FreeCoTaskMem(pidl); }
    }
    private static nint VisibleView(IShellSelectionBrowser browser)
    {
        using var scope = new ShellComScope(); Marshal.ThrowExceptionForHR(browser.QueryActiveShellView(out var view)); scope.Own(view);
        Marshal.ThrowExceptionForHR(view.GetWindow(out nint handle));
        if (!Win32.IsWindowVisible(handle)) throw new ExplorerPathException("EXPLORER_NOT_FOUND", Strings.Get("Flow_ExplorerNotFound"));
        return handle;
    }
    internal static (uint Process, uint Thread) Identity(nint target)
    {
        uint thread = GetWindowThreadProcessId(target, out uint process); return (process, thread);
    }
}
