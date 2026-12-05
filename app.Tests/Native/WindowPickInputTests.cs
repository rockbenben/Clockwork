using System.Runtime.InteropServices;
using Clockwork.Native;

namespace Clockwork.Tests.Native;

public class WindowPickInputTests
{
    private sealed class Native : IKeyboardWaitNative
    {
        public KeyboardWaitHookProc? Callback;
        public readonly ManualResetEvent Pumped = new(false);
        public Action? Events;
        public bool FailInstall { get; set; }
        public int Installed, Removed;
        public nint Install(int kind, KeyboardWaitHookProc callback) { Assert.Equal(14, kind); if (FailInstall) throw new InvalidOperationException("install failed"); Installed++; Callback = callback; return 14; }
        public void Remove(nint hook) { Assert.Equal((nint)14, hook); Removed++; }
        public int[] HeldKeys() => throw new Exception("picker never queries keyboard state");
        public bool Pump(WaitHandle stop) { try { Events?.Invoke(); } finally { Pumped.Set(); } stop.WaitOne(); return false; }
        public nint Next(int code, nint message, nint data) => 123;
        public nint Mouse(int message, int x, int y, uint flags = 0, int code = 0)
        {
            var data = new ActionKeyboardSource.MouseData { X = x, Y = y, Flags = flags }; nint memory = Marshal.AllocHGlobal(Marshal.SizeOf<ActionKeyboardSource.MouseData>());
            try { Marshal.StructureToPtr(data, memory, false); return Callback!(code, message, memory); } finally { Marshal.FreeHGlobal(memory); }
        }
    }
    [Fact]
    public void Real_test_host_cannot_install_the_picker_hook()
    {
        using var input = new WindowPickInput(_ => Assert.Fail("must not post"), (_, _) => Assert.Fail("must not pick"), () => true, (_, _) => false);
        Assert.Throws<InvalidOperationException>(input.Start);
    }
    [Fact]
    public void Only_a_physical_outside_click_is_consumed_as_a_pair_and_selection_is_posted()
    {
        var native = new Native(); var posted = new List<Action>(); var result = new List<nint>(); bool active = false; (int X, int Y)? selected = null;
        native.Events = () =>
        {
            result.Add(native.Mouse(0x201, 100, 200)); active = true;
            result.Add(native.Mouse(0x201, 10, 10)); result.Add(native.Mouse(0x201, 100, 200, flags: 1)); result.Add(native.Mouse(0x204, 100, 200));
            result.Add(native.Mouse(0x201, 100, 200, code: -1)); result.Add(native.Mouse(0x201, 100, 200));
            result.Add(native.Mouse(0x202, 200, 300, flags: 1)); active = false; result.Add(native.Mouse(0x202, 200, 300));
            Assert.Null(selected);
        };
        using (var input = new WindowPickInput(posted.Add, (x, y) => selected = (x, y), () => active, (x, y) => x < 50 && y < 50, native))
        { input.Start(); Assert.True(native.Pumped.WaitOne(2000)); }
        Assert.Equal(new nint[] { 123, 123, 123, 123, 123, 1, 123, 1 }, result);
        Assert.Single(posted)(); Assert.Equal((100, 200), selected); Assert.Equal(1, native.Installed); Assert.Equal(1, native.Removed);
    }
    [Fact]
    public void Installation_and_pump_failures_are_reported_and_leave_no_installed_hook()
    {
        var native = new Native { FailInstall = true }; var input = new WindowPickInput(_ => { }, (_, _) => { }, () => true, (_, _) => false, native);
        Assert.Throws<InvalidOperationException>(input.Start); Assert.Throws<InvalidOperationException>(input.Dispose); Assert.Equal(0, native.Removed);
        native = new Native { Events = () => throw new InvalidOperationException("pump failed") };
        input = new WindowPickInput(_ => { }, (_, _) => { }, () => true, (_, _) => false, native);
        try { input.Start(); } catch (InvalidOperationException) { }
        Assert.True(native.Pumped.WaitOne(2000)); Assert.Throws<InvalidOperationException>(input.Dispose); Assert.Equal(1, native.Removed);
    }
}
