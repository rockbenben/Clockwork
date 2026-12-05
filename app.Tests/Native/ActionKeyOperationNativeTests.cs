using System.Runtime.InteropServices;
using Clockwork.Native;

namespace Clockwork.Tests.Native;

public class ActionKeyOperationNativeTests
{
    private sealed class Api : IKeyOperationPlatform
    {
        internal short LogicalValue, ActualValue;
        internal bool Acquired = true;
        internal uint Count = 1;
        internal Action? OnEnter;
        internal readonly List<string> Calls = [];
        public short Logical(ushort key) { Calls.Add("logical"); return LogicalValue; }
        public short Actual(ushort key) { Calls.Add("actual"); return ActualValue; }
        public void Press(ushort key, Func<bool> cancelled) { Calls.Add("down:" + key); }
        public bool Enter(Func<bool> cancelled) { Calls.Add("enter"); OnEnter?.Invoke(); return Acquired; }
        public void Exit() => Calls.Add("exit");
        public uint Release(ushort key) { Calls.Add("up:" + key); return Count; }
    }
    [Fact]
    public void Native_factory_refuses_test_host_reads_and_sends() => Assert.Throws<InvalidOperationException>(() => ActionKeyOperationNative.Create(() => false));
    [Theory] [InlineData(false)] [InlineData(true)]
    public void Actual_low_bit_is_never_used_as_toggle_or_as_a_down_state(bool actual)
    {
        var api = new Api { LogicalValue = unchecked((short)0x8001), ActualValue = 1 }; var source = new ActionKeyOperationNative(api, () => false); var state = source.State(0x14, actual);
        Assert.Equal(!actual, state.IsDown); Assert.True(state.IsToggled); Assert.Equal(actual ? new[] { "logical", "actual" } : new[] { "logical" }, api.Calls);
    }
    [Theory] [InlineData(0x14)] [InlineData(0x15)] [InlineData(0x90)] [InlineData(0x91)]
    public void Toggle_state_is_exposed_for_lock_keys_and_ordinary_keys_have_no_toggle_output_meaning(int key)
    {
        var source = new ActionKeyOperationNative(new Api { LogicalValue = 1 }, () => false); Assert.True(source.State((ushort)key, false).IsToggled); Assert.False(source.State(65, false).IsToggled);
    }
    [Fact]
    public void Explicit_key_up_does_not_depend_on_foreground_and_always_unlocks()
    {
        var api = new Api(); new ActionKeyOperationNative(api, () => false).SetKey(17, false); Assert.Equal(new[] { "enter", "up:17", "exit" }, api.Calls);
    }
    [Fact]
    public void Canceled_lock_admission_and_busy_or_failed_release_do_not_report_success()
    {
        var busy = new Api { Acquired = false }; Assert.Throws<InvalidOperationException>(() => new ActionKeyOperationNative(busy, () => false).SetKey(17, false)); Assert.Equal(new[] { "enter" }, busy.Calls);
        bool cancel = false; var api = new Api { OnEnter = () => cancel = true }; Assert.Throws<OperationCanceledException>(() => new ActionKeyOperationNative(api, () => cancel).SetKey(17, false)); Assert.Equal(new[] { "enter", "exit" }, api.Calls);
        var partial = new Api { Count = 0 }; Assert.Throws<InvalidOperationException>(() => new ActionKeyOperationNative(partial, () => false).SetKey(17, false)); Assert.Equal("exit", partial.Calls.Last());
    }
    [Fact]
    public void Separate_key_down_preserves_intentionally_held_modifiers()
    {
        var api = new ActionTextOutputNativeTests.Platform { Held = true }; using var source = new ActionTextOutputNative(api, () => false); source.PressKey(72); Assert.Contains("keys:72/", api.Calls); Assert.Contains((ushort)72, api.DownKeys);
    }
    [Fact]
    public void Undocumented_V1_encoding_is_not_guessed_or_sent_as_another_key()
    {
        var api = new Api(); var source = new ActionKeyOperationNative(api, () => false); Assert.Throws<NotSupportedException>(() => source.SetVirtual(true, 1000)); Assert.Throws<NotSupportedException>(() => source.SetVirtual(false, 0)); Assert.Empty(api.Calls);
    }
    [Fact]
    public void Real_logical_reader_matches_the_dedicated_threads_observed_state_table()
    {
        Exception? error = null;
        var thread = new Thread(() => {
            try {
                var before = new byte[256]; Assert.True(GetKeyboardState(before));
                try {
                    var down = new HashSet<bool>(); var toggled = new HashSet<bool>();
                    foreach (byte state in new byte[] { 0, 0x81, 1 }) {
                        // Ordinary synthetic down bits are not retained on every host; compare the actual table.
                        var own = new byte[256]; own[0x14] = state; own[65] = own[0x87] = state == 0x81 ? (byte)0x81 : (byte)0;
                        Assert.True(SetKeyboardState(own)); var written = new byte[256]; Assert.True(GetKeyboardState(written));
                        foreach (int key in new[] { 0x14, 65, 0x87 }) {
                            int mask = key == 0x14 ? 0x8001 : 0x8000;
                            int expected = ((written[key] & 0x80) << 8) | (key == 0x14 ? written[key] & 1 : 0);
                            Assert.Equal(expected, ActionKeyOperationNative.ReadThreadState((ushort)key) & mask);
                            if (key == 0x14) down.Add((expected & 0x8000) != 0);
                        }
                        toggled.Add((written[0x14] & 1) != 0);
                    }
                    Assert.Contains(true, down); Assert.Contains(false, down);
                    Assert.Contains(true, toggled); Assert.Contains(false, toggled);
                } finally { Assert.True(SetKeyboardState(before)); }
            } catch (Exception ex) { error = ex; }
        }) { IsBackground = true };
        thread.Start(); Assert.True(thread.Join(5000)); Assert.Null(error);
    }
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool GetKeyboardState(byte[] values);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool SetKeyboardState(byte[] values);
}
