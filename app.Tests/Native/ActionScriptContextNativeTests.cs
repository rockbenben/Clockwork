using System.Diagnostics;
using System.Runtime.InteropServices;
using Clockwork.Core;
using Clockwork.Native;

namespace Clockwork.Tests.Native;

public class ActionScriptContextNativeTests
{
    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern nint CreateWindowEx(uint extendedStyle,
        string className, string title, uint style, int x, int y, int width, int height, nint parent, nint menu, nint instance, nint parameter);
    [DllImport("user32.dll")] private static extern bool DestroyWindow(nint window);
    [DllImport("user32.dll")] private static extern uint GetDpiForWindow(nint window);
    [DllImport("user32.dll")] private static extern nint GetThreadDpiAwarenessContext();
    [DllImport("user32.dll")] private static extern nint SetThreadDpiAwarenessContext(nint context);
    [DllImport("user32.dll")] private static extern bool AreDpiAwarenessContextsEqual(nint first, nint second);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(nint window);
    [DllImport("user32.dll")] private static extern nint GetForegroundWindow();
    [Fact]
    public void Dpi_query_uses_the_points_monitor_and_restores_the_calling_thread_context()
    {
        nint previous = SetThreadDpiAwarenessContext(new(-4)); Assert.NotEqual(0, previous);
        nint window = 0;
        try
        {
            window = CreateWindowEx(0x08000080, "STATIC", "owned dpi fixture", 0x80000000, 2, 2, 1, 1, 0, 0, 0, 0); Assert.NotEqual(0, window);
            Assert.False(IsWindowVisible(window)); uint expected = GetDpiForWindow(window); Assert.NotEqual(0u, expected);
            nint unaware = SetThreadDpiAwarenessContext(new(-1)); Assert.NotEqual(0, unaware);
            nint before = GetThreadDpiAwarenessContext();
            nint foreground = GetForegroundWindow();
            Assert.Equal((int)expected, ActionScriptContextNative.DpiAt(new(2, 2)));
            DesktopForegroundChecks.AssertUnchanged(foreground, GetForegroundWindow());
            Assert.True(AreDpiAwarenessContextsEqual(before, GetThreadDpiAwarenessContext())); Assert.False(IsWindowVisible(window));
            Assert.Null(ActionScriptContextNative.DpiAt(new(int.MinValue, int.MinValue)));
            Assert.True(AreDpiAwarenessContextsEqual(before, GetThreadDpiAwarenessContext()));
        }
        finally { if (window != 0) Assert.True(DestroyWindow(window)); Assert.NotEqual(0, SetThreadDpiAwarenessContext(previous)); }
    }
    [Fact]
    public void Owned_window_snapshot_keeps_title_and_process_and_detects_closure()
    {
        nint window = CreateWindowEx(0x08000080, "STATIC", "owned context fixture", 0x80000000, -10000, -10000, 1, 1, 0, 0, 0, 0);
        Assert.NotEqual(0, window);
        try
        {
            var snapshot = ActionScriptContextNative.CaptureWindow(window.ToInt64()); Assert.NotNull(snapshot);
            Assert.Equal((uint)Environment.ProcessId, Win32.WindowPid(window));
            Assert.Equal("owned context fixture", snapshot.Title); Assert.Equal(Process.GetCurrentProcess().ProcessName, snapshot.Process);
            var native = new WindowWaitNative();
            Assert.True(snapshot.IsAvailable(), $"exists={native.Exists(window.ToInt64())}; identity={native.Identity(window.ToInt64())}; integrity={Win32.SameOrLowerIntegrity((uint)Environment.ProcessId)}; handle={snapshot.Handle}");
            Assert.False(IsWindowVisible(window));
            Assert.True(DestroyWindow(window)); window = 0; Assert.False(snapshot.IsAvailable());
        }
        finally { if (window != 0) Assert.True(DestroyWindow(window)); }
    }
    [Fact]
    public void Ambient_context_capture_is_blocked_in_tests_and_preexisting_origins_are_preserved()
    {
        Assert.Throws<InvalidOperationException>(() => ActionScriptContextNative.Capture(new(), 0));
        var invocation = new ActionInvocation(ActionEntrySource.Panel) { MouseOrigin = new(-1920, 100), ScriptOrigin = new(MouseDpi: 144) };
        Assert.Same(invocation, ActionOriginCapture.ForHost(invocation, new nint(123)));
    }
    [Fact]
    public void Integrity_level_comparison_is_stable_for_our_own_process_and_rejects_unknown_targets()
    {
        for (int i = 0; i < 128; i++) Assert.True(Win32.SameOrLowerIntegrity((uint)Environment.ProcessId));
        Assert.False(Win32.SameOrLowerIntegrity(0));
    }
}
