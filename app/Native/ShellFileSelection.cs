using System.Diagnostics;
using System.IO;
using System.Runtime.ExceptionServices;
using System.Runtime.InteropServices;
using Clockwork.Core;
using Clockwork.I18n;

namespace Clockwork.Native;

internal interface IFileSelectionView : IDisposable
{
    IReadOnlyList<string> Paths(bool all);
    long Select(IReadOnlyList<string> paths, Action check, Action begin);
}
internal static class ShellFileSelection
{
    [DllImport("user32.dll")] private static extern nint GetAncestor(nint window, uint flags);
    [DllImport("user32.dll")] private static extern bool IsWindow(nint window);
    [DllImport("shell32.dll")] private static extern nint ILCombine(nint parent, nint child);
    [DllImport("shell32.dll")] private static extern nint ILClone(nint pidl);
    [DllImport("shell32.dll")] private static extern uint ILGetSize(nint pidl);
    private static readonly Guid BrowserService = new("4C96BE40-915C-11CF-99D3-00AA004AE837");
    private static readonly Guid BrowserId = typeof(IShellSelectionBrowser).GUID;
    internal static IReadOnlyList<string>? Read(nint target, Func<bool> cancelled)
        => Run((check, _) => {
            using var identity = Lease(target); void Current() { check(); Validate(identity, target, true); }
            Current(); using var view = Open(target, Current, true); var paths = view?.Paths(false); Current(); return paths;
        }, cancelled);
    internal static long Set(nint target, string rules, bool foreground, Func<bool> cancelled)
        => Run((check, begin) => {
            using var identity = Lease(target); void Current() { check(); Validate(identity, target, foreground); }
            Current(); using var view = Open(target, Current, false) ?? throw new InvalidOperationException(Strings.Get("Flow_FileSelectionFailed"));
            return Set(view, rules, Current, begin);
        }, cancelled);
    internal static long Set(IFileSelectionView view, string rules, Action check, Action begin)
    {
        var match = ActionSelectedFiles.Rules(rules);
        var selected = ActionSelectedFiles.CheckedPaths(view.Paths(true).Where(path => { check(); return match(path); }), check);
        check(); return view.Select(selected, check, begin);
    }
    internal static WindowWaitIdentity Lease(nint target)
    {
        if (Win32.InTestHost) throw new InvalidOperationException("shell selection discovery requires an explicit test replacement");
        if (target == 0 || Win32.WindowPid(target) == Environment.ProcessId) throw new InvalidOperationException(Strings.Get("Flow_FileSelectionFailed"));
        if (!Win32.SameOrLowerIntegrity(Win32.WindowPid(target))) throw new InvalidOperationException(Strings.Get("Flow_OutputTarget"));
        return WindowWaitIdentity.Acquire(target.ToInt64(), new WindowWaitNative());
    }
    internal static void Validate(WindowWaitIdentity identity, nint target, bool foreground)
    {
        if (identity.State != ActionWindowTargetState.Present || !Win32.SameOrLowerIntegrity(Win32.WindowPid(target))
            || foreground && Win32.GetForegroundWindow() != target) throw new InvalidOperationException(Strings.Get("Flow_OutputTarget"));
    }
    internal static ShellFolderView? Open(nint target, Action check, bool desktop)
    {
        if (!desktop && Win32.GetClassName(target) is not "CabinetWClass" and not "ExploreWClass") return null;
        var scope = new ShellComScope();
        try
        {
            check(); var type = Type.GetTypeFromProgID("Shell.Application") ?? throw new InvalidOperationException(Strings.Get("Flow_FileSelectionFailed"));
            dynamic shell = scope.Own(Activator.CreateInstance(type)!); dynamic windows = scope.Own((object)shell.Windows());
            int count = (int)windows.Count;
            if (count > 10_000) throw new InvalidDataException(Strings.Get("Flow_FileSelectionFailed"));
            for (int index = 0; index < count; index++)
            {
                check(); var candidate = new ShellComScope();
                try
                {
                    dynamic window = candidate.Own((object)windows.Item(index));
                    long handle = Convert.ToInt64(window.HWND); if (handle < 0) handle = unchecked((uint)handle);
                    if ((nint)handle != target) continue;
                    var view = ViewFromWindow((object)window, candidate, target, check, false);
                    if (view == null) continue;
                    var result = new ShellFolderView(view.Value.View, candidate, check, view.Value.Browser); candidate = null!; return result;
                }
                catch (COMException) { check(); }
                finally { candidate?.Dispose(); }
            }
            if (!desktop) return null;
            object? location = null, root = null; int desktopWindow;
            object dispatch = windows.FindWindowSW(ref location, ref root, 8, out desktopWindow, 1);
            if (dispatch == null) return null;
            var desktopScope = new ShellComScope();
            try
            {
                desktopScope.Own(dispatch); var view = ViewFromWindow(dispatch, desktopScope, target, check, true);
                if (view == null) return null;
                var result = new ShellFolderView(view.Value.View, desktopScope, check, view.Value.Browser); desktopScope = null!; return result;
            }
            finally { desktopScope?.Dispose(); }
        }
        finally { scope.Dispose(); }
    }
    internal static (IShellSelectionBrowser Browser, IShellSelectionView View)? ViewFromWindow(object window, ShellComScope scope, nint target, Action check, bool desktop, bool requireVisible = true)
    {
        check(); if (window is not IShellSelectionServices services) return null;
        Marshal.ThrowExceptionForHR(services.QueryService(BrowserService, BrowserId, out object browser)); scope.Own(browser);
        Marshal.ThrowExceptionForHR(((IShellSelectionBrowser)browser).QueryActiveShellView(out var view)); scope.Own(view);
        Marshal.ThrowExceptionForHR(view.GetWindow(out var handle)); check();
        // Inactive Explorer tabs may share a frame HWND; never use their hidden views.
        nint root = GetAncestor(handle, 2);
        bool sameDesktop = desktop && (Win32.GetClassName(target) is "Progman" or "WorkerW")
            && (Win32.GetClassName(root) is "Progman" or "WorkerW") && Win32.WindowPid(root) == Win32.WindowPid(target);
        return (root == target || sameDesktop) && (!requireVisible || Win32.IsWindowVisible(handle)) ? ((IShellSelectionBrowser)browser, view) : null;
    }
    internal sealed class ShellFolderView : IFileSelectionView
    {
        private readonly ShellComScope _scope;
        private readonly Action _check;
        private readonly IShellSelectionView _view;
        private readonly IShellSelectionFolderView _folderView;
        private readonly nint _handle;
        private readonly string _folderPath;
        internal IShellSelectionBrowser Browser { get; }
        internal IShellSelectionView View => _view;
        internal ShellFolderView(IShellSelectionView view, ShellComScope scope, Action check, IShellSelectionBrowser browser)
        {
            _scope = scope; _check = check; _view = view; Browser = browser; _folderView = (IShellSelectionFolderView)view;
            Marshal.ThrowExceptionForHR(view.GetWindow(out _handle)); _folderPath = CurrentFolder();
        }
        private nint FolderPidl() => ShellViewLocation.AbsolutePidl(_view);
        private string CurrentFolder() => ShellViewLocation.ParsingName(_view);
        private void Check()
        {
            _check(); if (!IsWindow(_handle) || !Win32.IsWindowVisible(_handle) || !string.Equals(_folderPath, CurrentFolder(), StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException(Strings.Get("Flow_OpLost"));
        }
        internal void CheckCurrent() => Check();
        public IReadOnlyList<string> Paths(bool all)
        {
            var paths = new List<string>(); Visit(all, (path, _) => paths.Add(path));
            return ActionSelectedFiles.CheckedPaths(paths, Check, all ? 100_000 : ActionClipboardFiles.CountLimit);
        }
        private void Visit(bool all, Action<string, nint> visit)
        {
            Check(); uint flags = all ? 2u : 1u;
            Marshal.ThrowExceptionForHR(_folderView.ItemCount(flags, out int count));
            if (count == 0) return;
            if (count < 0 || count > (all ? 100_000 : ActionClipboardFiles.CountLimit)) throw new InvalidDataException(Strings.Get("Flow_FileSelectionFailed"));
            nint parent = FolderPidl();
            try
            {
                using var scope = new ShellComScope();
                Marshal.ThrowExceptionForHR(_folderView.Items(flags, typeof(IShellSelectionEnum).GUID, out var items)); scope.Own(items);
                int visited = 0;
                while (true)
                {
                    Check(); Marshal.ThrowExceptionForHR(items.Next(1, out nint child, out uint fetched));
                    if (fetched == 0) { Marshal.FreeCoTaskMem(child); break; }
                    try
                    {
                        if (++visited > (all ? 100_000 : ActionClipboardFiles.CountLimit)) throw new InvalidDataException(Strings.Get("Flow_FileSelectionFailed"));
                        nint full = ILCombine(parent, child); if (full == 0) throw new OutOfMemoryException();
                        try
                        {
                            if (ShellViewLocation.FileSystemPath(full) is { } path) visit(path, child);
                        }
                        finally { Marshal.FreeCoTaskMem(full); }
                    }
                    finally { Marshal.FreeCoTaskMem(child); }
                }
                Check();
            }
            finally { Marshal.FreeCoTaskMem(parent); }
        }
        public long Select(IReadOnlyList<string> paths, Action check, Action begin)
        {
            var desired = paths.ToHashSet(StringComparer.OrdinalIgnoreCase); var children = new List<(string Path, nint Pidl)>(); long bytes = 0;
            try
            {
                Visit(paths.Count != 0, (path, child) => {
                    if (paths.Count != 0 && !desired.Contains(path)) return;
                    bytes += ILGetSize(child);
                    if (children.Count >= ActionClipboardFiles.CountLimit || bytes > ActionClipboardFiles.ByteLimit) throw new InvalidDataException(Strings.Get("Flow_FileSelectionFailed"));
                    nint copy = ILClone(child); if (copy == 0) throw new OutOfMemoryException(); children.Add((path, copy));
                });
                if (paths.Count != 0 && !children.Select(c => c.Path).ToHashSet(StringComparer.OrdinalIgnoreCase).SetEquals(desired))
                    throw new InvalidOperationException(Strings.Get("Flow_FileSelectionFailed"));
                Check(); check(); begin();
                for (int index = 0; index < children.Count; index++)
                {
                    Check(); check(); Marshal.ThrowExceptionForHR(_view.SelectItem(children[index].Pidl, 0x40000000u | (paths.Count == 0 ? 0u : index == 0 ? 5u : 1u)));
                }
                Check(); check(); var actual = Paths(false);
                if (!actual.ToHashSet(StringComparer.OrdinalIgnoreCase).SetEquals(desired)) throw new InvalidOperationException(Strings.Get("Flow_FileSelectionFailed"));
                return actual.Count;
            }
            finally { foreach (var child in children) Marshal.FreeCoTaskMem(child.Pidl); }
        }
        public void Dispose() => _scope.Dispose();
    }
    internal static T Run<T>(Func<Action, Action, T> work, Func<bool> cancelled)
    {
        T result = default!; Exception? error = null; int admission = 0, abandoned = 0; var timer = Stopwatch.StartNew();
        void Check() { if (Volatile.Read(ref abandoned) != 0 || cancelled()) throw new OperationCanceledException(); }
        var thread = new Thread(() => {
            try { Check(); result = work(Check, () => {
                if (timer.ElapsedMilliseconds >= 1500) throw new TimeoutException(Strings.Get("Flow_FileSelectionFailed"));
                Check(); if (Interlocked.CompareExchange(ref admission, 1, 0) != 0) throw new OperationCanceledException(); Check();
            }); }
            catch (Exception failure) { error = failure; }
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA); thread.Start();
        while (!thread.Join(10))
        {
            bool stopped = cancelled(); bool timeout = timer.ElapsedMilliseconds >= 1500;
            if (!stopped && (!timeout || Volatile.Read(ref admission) == 1)) continue;
            Interlocked.Exchange(ref abandoned, 1);
            // Once a setter enters COM, wait for it to return: abandoning would allow late writes.
            if (Interlocked.CompareExchange(ref admission, 2, 0) == 1) continue;
            if (stopped) throw new OperationCanceledException();
            throw new TimeoutException(Strings.Get("Flow_FileSelectionFailed"));
        }
        if (cancelled()) throw new OperationCanceledException();
        if (error != null) ExceptionDispatchInfo.Capture(error).Throw();
        return result;
    }
}
