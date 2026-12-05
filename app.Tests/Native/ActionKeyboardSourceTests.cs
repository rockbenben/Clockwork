using System.Runtime.InteropServices;
using Clockwork.Core;
using Clockwork.Native;
using Clockwork.Tests.Core;

namespace Clockwork.Tests.Native;

public class ActionKeyboardSourceTests
{
    private sealed class Native : IKeyboardWaitNative
    {
        public readonly List<int> Installed = [], Removed = [];
        public int FailKind;
        public int FailRemove { get; set; }
        public int[] Held = [];
        public Action? OnPump;
        public readonly ManualResetEvent Pumped = new(false);
        public readonly Dictionary<int, KeyboardWaitHookProc> Callbacks = [];
        public nint Install(int kind, KeyboardWaitHookProc callback)
        {
            if (kind == FailKind) throw new InvalidOperationException("install failed");
            Installed.Add(kind); Callbacks[kind] = callback; return kind;
        }
        public void Remove(nint hook) { Removed.Add((int)hook); if ((int)hook == FailRemove) throw new InvalidOperationException("remove failed"); }
        public int[] HeldKeys() => Held;
        public bool Pump(WaitHandle stop) { OnPump?.Invoke(); Pumped.Set(); stop.WaitOne(); return false; }
        public nint Next(int code, nint message, nint data) => 123;
        public nint Keyboard(int code, int message, uint key, uint scan = 0, uint flags = 0)
        {
            var data = new ActionKeyboardSource.KeyboardData(key, scan, flags, 0, 0); nint memory = Marshal.AllocHGlobal(Marshal.SizeOf<ActionKeyboardSource.KeyboardData>());
            try { Marshal.StructureToPtr(data, memory, false); return Callbacks[13](code, message, memory); } finally { Marshal.FreeHGlobal(memory); }
        }
    }
    [Fact]
    public async Task Assistant_only_installs_a_keyboard_hook_for_an_active_profile_and_unhooks_on_disable()
    {
        var native = new Native();
        var service = new Clockwork.Services.KeyboardAssistantService(System.Windows.Threading.Dispatcher.CurrentDispatcher,
            (_, _) => false, (_, _) => { }, native);
        try {
            await service.ConfigureAsync(null);
            await service.ConfigureAsync(new());
            Assert.Empty(native.Installed);
            var settings = new KeyboardAssistantSettings { CapsLayer = true };
            await service.ConfigureAsync(settings);
            Assert.True(native.Pumped.WaitOne(2000));
            await service.ConfigureAsync(settings);
            Assert.Equal(new[] { 13 }, native.Installed);
            await service.ConfigureAsync(null);
            Assert.Equal(native.Installed, native.Removed);
            var library = ActionHotkeyTests.Sample();
            library.HotkeyTriggers[0].Hotkey = "F2+1";
            await service.ConfigureAsync(null, library);
            Assert.Equal(new[] { 13, 13 }, native.Installed);
            await service.ConfigureAsync(null, ConfigStore.DeepClone(library));
            Assert.Equal(2, native.Installed.Count);
            library = ConfigStore.DeepClone(library);
            library.HotkeyTriggers.Clear();
            await service.ConfigureAsync(null, library);
            Assert.Equal(native.Installed, native.Removed);
        } finally { service.Stop(); }
    }

    [Fact]
    public void Real_test_host_cannot_install_a_production_hook()
    {
        using var source = new ActionKeyboardSource(ActionKeyboardWaitTests.Options());
        Assert.Throws<InvalidOperationException>(() => source.Start(new(ActionKeyboardWaitTests.Options())));
    }
    [Theory]
    [InlineData("A", false, 1)] [InlineData("LButton,A", false, 2)] [InlineData("wheel", false, 2)] [InlineData("LButton", true, 1)]
    public void Scope_installs_only_required_hooks_and_removes_them_on_its_own_pump_thread(string keys, bool allUp, int count)
    {
        var native = new Native(); var options = ActionKeyboardWaitTests.Options(keys, operation: allUp ? "waitAllKeyUp" : "waitKeyDown");
        using (var source = new ActionKeyboardSource(options, native))
        {
            source.Start(new(options)); Assert.True(native.Pumped.WaitOne(2000)); Assert.Equal(count, native.Installed.Count);
        }
        Assert.Equal(native.Installed.AsEnumerable().Reverse(), native.Removed);
    }
    [Fact]
    public void Partial_installation_failure_unhooks_the_keyboard_before_start_returns()
    {
        var native = new Native { FailKind = 14 }; var options = ActionKeyboardWaitTests.Options("LButton"); var source = new ActionKeyboardSource(options, native);
        Assert.Throws<InvalidOperationException>(() => source.Start(new(options))); Assert.Equal(new[] { 13 }, native.Removed);
        Assert.Throws<InvalidOperationException>(source.Dispose); source.Dispose();
    }
    [Fact]
    public void Callback_uses_marshaled_event_fields_filters_only_the_matching_press_and_always_passes_negative_codes()
    {
        var native = new Native(); var options = ActionKeyboardWaitTests.Options(); var state = new ActionKeyboardState(options); var results = new List<nint>();
        native.OnPump = () => { results.Add(native.Keyboard(-1, 0x100, 65)); results.Add(native.Keyboard(0, 0x100, 66)); results.Add(native.Keyboard(0, 0x100, 65)); results.Add(native.Keyboard(0, 0x101, 65)); };
        using (var source = new ActionKeyboardSource(options, native)) { source.Start(state); Assert.True(native.Pumped.WaitOne(2000)); }
        Assert.Equal(new nint[] { 123, 123, 1, 123 }, results); Assert.True(state.Complete);
    }
    [Theory]
    [InlineData(16, 0x36, 0, 161)] [InlineData(16, 0x2A, 0, 160)] [InlineData(17, 0, 1, 163)] [InlineData(18, 0, 0, 164)]
    public void Generic_keyboard_codes_are_normalized_to_physical_sides(uint key, uint scan, uint flags, int expected)
    {
        var e = ActionKeyboardSource.KeyboardEvent(0x104, new(key, scan, flags, 0, 0), 17)!.Value;
        Assert.Equal(expected, e.Key); Assert.True(e.Down); Assert.False(e.Injected); Assert.Equal(17, e.Milliseconds);
    }
    [Theory]
    [InlineData(0x201, 0, 1, true)] [InlineData(0x205, 0, 2, false)] [InlineData(0x20B, 65536, 5, true)]
    [InlineData(0x20B, 131072, 6, true)] [InlineData(0x20A, 7864320, -1, true)] [InlineData(0x20A, 4287102976, -1, true)]
    public void Mouse_mapping_preserves_buttons_vertical_wheel_and_injected_flag(int message, uint data, int key, bool down)
    {
        var e = ActionKeyboardSource.MouseEvent(message, new() { Data = data, Flags = 1 }, 99)!.Value;
        Assert.Equal(key, e.Key); Assert.Equal(down, e.Down); Assert.True(e.Injected); Assert.True(e.Mouse);
    }
    [Fact]
    public void Movement_horizontal_wheel_and_unknown_messages_are_not_key_events()
    {
        Assert.Null(ActionKeyboardSource.MouseEvent(0x200, new(), 0)); Assert.Null(ActionKeyboardSource.MouseEvent(0x20E, new() { Data = 7864320 }, 0));
        Assert.Null(ActionKeyboardSource.MouseEvent(0x20A, new(), 0)); Assert.Null(ActionKeyboardSource.KeyboardEvent(0x200, new(), 0));
    }
    [Theory]
    [InlineData(false)] [InlineData(true)]
    public void Pump_and_teardown_errors_end_the_wait_and_still_attempt_both_unhooks(bool failRemove)
    {
        var native = new Native { FailRemove = failRemove ? 14 : 0, OnPump = () => throw new InvalidOperationException("pump failed") };
        var options = ActionKeyboardWaitTests.Options("LButton"); var source = new ActionKeyboardSource(options, native);
        var result = ActionKeyboardWait.Execute(options, _ => source, null, () => false, ms => { Thread.Sleep(ms); return true; }, () => Environment.TickCount64);
        Assert.False(result.Success); Assert.NotNull(source.Error); Assert.Contains("pump failed", result.Error);
        Assert.Equal(new[] { 14, 13 }, native.Removed); if (failRemove) Assert.Contains("remove failed", result.Error);
    }
}
