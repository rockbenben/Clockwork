using Clockwork.Core;
using Clockwork.Native;
using Clockwork.Tests.Native;
using Clockwork.Views;

namespace Clockwork.Tests.Views;

public class ActionScriptDebugDesktopTests
{
    [Theory] [InlineData(false)] [InlineData(true)]
    public void A_destroyed_or_reused_target_is_never_replaced_by_the_current_foreground(bool reused)
    {
        var native = new WindowOperationsNativeTests.Api(); long foreground = 42;
        using var desktop = new ActionScriptDebugDesktop(native, () => foreground); desktop.CaptureTarget();
        if (reused) native.Lease.Reuse(); else native.Lease.Destroy();
        foreground = 0; desktop.CaptureTarget(); Assert.False(desktop.RestoreTarget(false)); Assert.Empty(native.Calls);
    }
    [Fact]
    public void Restore_verifies_identity_before_and_after_activation_and_restores_a_minimized_target()
    {
        var native = new WindowOperationsNativeTests.Api { IsMin = true }; using var desktop = new ActionScriptDebugDesktop(native, () => 42);
        desktop.CaptureTarget(); Assert.True(desktop.RestoreTarget(true)); Assert.Equal(["show:9", "activate"], native.Calls);
        Assert.Single(native.Lease.Marks); desktop.Dispose(); Assert.Empty(native.Lease.Marks); Assert.False(native.DeferredActivation!());
    }
    [Fact]
    public void No_target_can_continue_pure_code_but_cannot_admit_foreground_input()
    {
        var native = new WindowOperationsNativeTests.Api(); using var desktop = new ActionScriptDebugDesktop(native, () => 0);
        desktop.CaptureTarget(); Assert.True(desktop.RestoreTarget(false)); Assert.False(desktop.RestoreTarget(true)); Assert.Empty(native.Calls);
    }
    [Fact]
    public void A_failed_identity_capture_never_falls_back_to_an_unverified_handle()
    {
        var native = new WindowOperationsNativeTests.Api(); native.Lease.Denied = true;
        using var desktop = new ActionScriptDebugDesktop(native, () => 42);
        Assert.ThrowsAny<Exception>(desktop.CaptureTarget); Assert.False(desktop.RestoreTarget(false)); Assert.Empty(native.Calls);
    }
    [Fact]
    public void Editor_activation_rechecks_native_identity_on_a_dedicated_thread_without_reading_Wpf_properties()
    {
        var native = new Pump(); using var desktop = new ActionScriptDebugDesktop(native, () => 0);
        Assert.True(desktop.ActivateEditor(42)); Assert.NotEqual(Environment.CurrentManagedThreadId, native.Thread);
        Assert.Empty(native.Lease.Marks); Assert.False(native.Check!());
        native.Lease.Windows.Clear(); Assert.ThrowsAny<Exception>(() => desktop.ActivateEditor(42));
        Assert.Throws<InvalidOperationException>(() => new ActionScriptDebugDesktop().ActivateEditor(42));
    }
    private sealed class Pump : IWindowOperationNative
    {
        internal readonly ActionWindowProbeTests.Native Lease = new(); internal int Thread; internal Func<bool>? Check;
        public IWindowWaitNative Identity => Lease;
        public bool Activate(long handle, Func<bool> current)
        {
            Check = current; bool result = false; Exception? failure = null;
            var worker = new System.Threading.Thread(() => { try { Thread = Environment.CurrentManagedThreadId; result = current(); } catch (Exception error) { failure = error; } });
            worker.Start(); Assert.True(worker.Join(TimeSpan.FromSeconds(3))); Assert.Null(failure); return result;
        }
        public long Foreground() => throw new NotSupportedException();
        public ActionWindowRect Bounds(long handle) => throw new NotSupportedException();
        public ActionWindowRect WorkArea(long handle) => throw new NotSupportedException();
        public bool Topmost(long handle) => throw new NotSupportedException();
        public bool Maximized(long handle) => throw new NotSupportedException();
        public bool Minimized(long handle) => throw new NotSupportedException();
        public byte Alpha(long handle) => throw new NotSupportedException();
        public void Move(long handle, ActionWindowRect rect) => throw new NotSupportedException();
        public void Top(long handle, bool on) => throw new NotSupportedException();
        public void Bottom(long handle) => throw new NotSupportedException();
        public void Show(long handle, int command) => throw new NotSupportedException();
        public void Close(long handle) => throw new NotSupportedException();
        public void Kill(long handle, Action check) => throw new NotSupportedException();
        public void Transparency(long handle, byte alpha, Action check) => throw new NotSupportedException();
        public void Border(long handle, ActionWindowBorder color, Action check) => throw new NotSupportedException();
    }
}
