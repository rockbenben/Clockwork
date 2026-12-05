using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;
using Clockwork.Native;
using Clockwork.Views;

namespace Clockwork.Tests.Views;

[Collection("WPF")]
public class OwnedFileDialogCancellationTests(WpfHost host)
{
    private sealed class Dialogs : IDisposable
    {
        private delegate nint Subclass(nint window, uint message, nint wp, nint lp, nuint id, nuint data);
        [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern nint CreateWindowEx(uint extended, string type, string title, uint style, int x, int y, int width, int height, nint owner, nint menu, nint instance, nint data);
        [DllImport("user32.dll")] private static extern bool DestroyWindow(nint window);
        [DllImport("user32.dll")] internal static extern bool EnableWindow(nint window, bool enabled);
        [DllImport("comctl32.dll")] private static extern bool SetWindowSubclass(nint window, Subclass callback, nuint id, nuint data);
        [DllImport("comctl32.dll")] private static extern bool RemoveWindowSubclass(nint window, Subclass callback, nuint id);
        [DllImport("comctl32.dll")] private static extern nint DefSubclassProc(nint window, uint message, nint wp, nint lp);
        private readonly List<nint> _windows = [];
        private readonly Subclass _callback;
        internal readonly List<nint> Closed = [];
        internal Dialogs() => _callback = (window,message,wp,lp,_,_) => {
            if (message == Win32.WM_CLOSE) { Closed.Add(window); return 0; }
            return DefSubclassProc(window,message,wp,lp);
        };
        internal nint Create(nint owner, string type = "#32770")
        {
            nint window = CreateWindowEx(0, type, "Owned cancellation fixture", 0x80000000, -10000, -10000, 1, 1, owner, 0, 0, 0);
            Assert.True(window != 0, "CreateWindowEx: " + Marshal.GetLastWin32Error()); _windows.Add(window);
            Assert.True(SetWindowSubclass(window,_callback,1,0)); return window;
        }
        public void Dispose()
        { foreach (nint window in _windows.AsEnumerable().Reverse()) { RemoveWindowSubclass(window,_callback,1); DestroyWindow(window); } GC.KeepAlive(_callback); }
    }
    private void Pump() => host.Dispatcher.Invoke(() => { }, DispatcherPriority.Background);
    [Fact]
    public void Cancellation_closes_only_the_new_dialog_owned_by_this_request() => host.Invoke(() =>
    {
        var owner = new System.Windows.Window(); var other = new System.Windows.Window();
        nint foreground = Win32.GetForegroundWindow();
        try
        {
            nint handle = new WindowInteropHelper(owner).EnsureHandle(), otherHandle = new WindowInteropHelper(other).EnsureHandle();
            using var dialogs = new Dialogs(); _ = dialogs.Create(handle);
            bool stopped = false;
            using var cancel = new OwnedFileDialogCancellation(owner, () => stopped);
            nint ours = dialogs.Create(handle); _ = dialogs.Create(otherHandle); _ = dialogs.Create(handle, "STATIC");
            cancel.Poll(); Pump(); Assert.Empty(dialogs.Closed);
            stopped = true; cancel.Poll(); Pump(); Assert.NotEmpty(dialogs.Closed); Assert.All(dialogs.Closed, h => Assert.Equal(ours,h));
            DesktopForegroundChecks.AssertUnchanged(foreground, Win32.GetForegroundWindow());
        }
        finally { other.Close(); owner.Close(); }
    });
    [Fact]
    public void Cancellation_unwinds_the_enabled_native_child_before_its_disabled_parent() => host.Invoke(() =>
    {
        var owner = new System.Windows.Window();
        try
        {
            nint handle = new WindowInteropHelper(owner).EnsureHandle(); using var dialogs = new Dialogs();
            using var cancel = new OwnedFileDialogCancellation(owner, () => true);
            nint root = dialogs.Create(handle), child = dialogs.Create(root);
            Dialogs.EnableWindow(root,false); cancel.Poll(); Pump(); Assert.NotEmpty(dialogs.Closed); Assert.All(dialogs.Closed,h => Assert.Equal(child,h));
            dialogs.Closed.Clear(); Dialogs.EnableWindow(child,false); Dialogs.EnableWindow(root,true); cancel.Poll(); Pump(); Assert.NotEmpty(dialogs.Closed); Assert.All(dialogs.Closed,h => Assert.Equal(root,h));
        }
        finally { owner.Close(); }
    });
    [Fact]
    public void Ambiguous_roots_are_not_closed_and_disposal_ends_all_admissions() => host.Invoke(() =>
    {
        var owner = new System.Windows.Window();
        try
        {
            nint handle = new WindowInteropHelper(owner).EnsureHandle(); using var dialogs = new Dialogs();
            var cancel = new OwnedFileDialogCancellation(owner, () => true);
            try { _ = dialogs.Create(handle); _ = dialogs.Create(handle); cancel.Poll(); Pump(); Assert.Empty(dialogs.Closed); }
            finally { cancel.Dispose(); }
            cancel.Poll(); Pump(); Assert.Empty(dialogs.Closed);
        }
        finally { owner.Close(); }
    });
}
