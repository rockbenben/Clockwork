using Clockwork.Core;
using Clockwork.Native;
using Clockwork.Tests.Core;

namespace Clockwork.Tests.Native;

public class ActionTextOutputNativeTests
{
    internal sealed class Platform : ITextOutputPlatform
    {
        internal long ForegroundHandle = 42, Time;
        internal uint Sequence = 10;
        internal bool Owned, Valid = true, Held, Acquired = true, Disposed;
        internal uint? Count;
        internal Action? OnEnter;
        internal readonly List<string> Calls = [];
        internal readonly Queue<uint> KeyCounts = [];
        internal readonly HashSet<ushort> DownKeys = [];
        public long Foreground() => ForegroundHandle;
        public bool Own(long handle) => Owned;
        public void Capture(long handle) => Calls.Add("capture:" + handle);
        public bool Current(long handle) => Valid;
        public bool ModifiersHeld() => Held || DownKeys.Any(k => ActionKeyInput.Modifier(k));
        public uint ClipboardSequence() => Sequence;
        public long Milliseconds => Time;
        public void Wait(int ms) { Time += ms; Calls.Add("wait"); }
        public bool EnterInjection(Func<bool> cancelled) { Calls.Add("enter"); OnEnter?.Invoke(); return Acquired; }
        public void ExitInjection() => Calls.Add("exit");
        public IDisposable EnterPaste(Func<bool> cancelled) => new ActionOutputTextTests.Session.Gate(Calls);
        public uint Text(string scalar) { Calls.Add("text:" + scalar); return Count ?? (uint)scalar.Length * 2; }
        public uint Combo(ushort[] modifiers, ushort key) { Calls.Add("combo:" + key); return Count ?? (uint)(modifiers.Length * 2 + 2); }
        public uint Keys(ushort[] down, ushort[] up) {
            Calls.Add("keys:" + string.Join(',', down) + "/" + string.Join(',', up)); uint sent = KeyCounts.TryDequeue(out uint count) ? count : (uint)(down.Length + up.Length);
            foreach (var key in down.Take((int)sent)) DownKeys.Add(key);
            foreach (var key in up.Take(Math.Max(0, (int)sent - down.Length))) DownKeys.Remove(key);
            return sent;
        }
        public bool KeyDown(ushort key) => DownKeys.Contains(key);
        public void RepairText(string scalar) => Calls.Add("repair-text");
        public void RepairCombo(ushort[] modifiers, ushort key) => Calls.Add("repair-combo");
        public void Dispose() { Disposed = true; Calls.Add("dispose"); }
    }
    [Fact]
    public void Production_factory_refuses_all_real_input_in_the_test_host() => Assert.Throws<InvalidOperationException>(() => ActionTextOutputNative.Create(() => false));
    [Theory]
    [InlineData(true)] [InlineData(false)]
    public void Missing_or_owned_foreground_is_rejected_before_capture_and_disposes_the_platform(bool own)
    {
        var api = new Platform { Owned = own, ForegroundHandle = own ? 42 : 0 }; Assert.Throws<InvalidOperationException>(() => new ActionTextOutputNative(api, () => false)); Assert.True(api.Disposed); Assert.DoesNotContain(api.Calls, s => s.StartsWith("capture:"));
    }
    [Fact]
    public void Target_changes_while_waiting_for_the_injection_lock_do_not_receive_input()
    {
        var api = new Platform(); using var session = new ActionTextOutputNative(api, () => false); api.OnEnter = () => api.ForegroundHandle = 43;
        Assert.Throws<InvalidOperationException>(() => session.Text("x")); Assert.DoesNotContain("text:x", api.Calls); Assert.Contains("exit", api.Calls);
    }
    [Fact]
    public void A_lost_identity_never_injects_into_a_reused_numeric_handle()
    {
        var api = new Platform(); using var session = new ActionTextOutputNative(api, () => false); api.Valid = false;
        Assert.Throws<InvalidOperationException>(() => session.Return()); Assert.DoesNotContain("enter", api.Calls);
    }
    [Fact]
    public void Held_modifiers_wait_briefly_then_fail_without_releasing_the_users_keys()
    {
        var api = new Platform { Held = true }; using var session = new ActionTextOutputNative(api, () => false);
        Assert.Throws<InvalidOperationException>(() => session.Prepare()); Assert.Equal(500, api.Time); Assert.DoesNotContain("enter", api.Calls); Assert.DoesNotContain("repair-combo", api.Calls);
    }
    [Fact]
    public void A_busy_injection_channel_never_falls_through_to_unlocked_input()
    {
        var api = new Platform { Acquired = false }; using var session = new ActionTextOutputNative(api, () => false);
        Assert.Throws<InvalidOperationException>(() => session.Text("x")); Assert.DoesNotContain("text:x", api.Calls); Assert.DoesNotContain("exit", api.Calls);
    }
    [Fact]
    public void Modifiers_pressed_after_preparation_also_prevent_input()
    {
        var api = new Platform(); using var session = new ActionTextOutputNative(api, () => false); session.Prepare(); api.Held = true;
        Assert.Throws<InvalidOperationException>(() => session.Return()); Assert.DoesNotContain("combo:13", api.Calls); Assert.Contains("exit", api.Calls);
    }
    [Fact]
    public void Clipboard_changes_during_the_paste_delay_prevent_a_foreign_paste()
    {
        var api = new Platform(); using var session = new ActionTextOutputNative(api, () => false); session.ClipboardReady(); api.Sequence++;
        Assert.Throws<InvalidOperationException>(() => session.Paste()); Assert.DoesNotContain("combo:86", api.Calls); Assert.Contains("exit", api.Calls);
    }
    [Theory]
    [InlineData(false)] [InlineData(true)]
    public void Partial_injection_attempts_release_and_always_unlocks(bool paste)
    {
        var api = new Platform { Count = 1 }; using var session = new ActionTextOutputNative(api, () => false); session.ClipboardReady();
        Assert.Throws<InvalidOperationException>(() => { if (paste) session.Paste(); else session.Text("🙂"); });
        Assert.Contains(paste ? "repair-combo" : "repair-text", api.Calls); Assert.Contains("exit", api.Calls);
    }
    [Fact]
    public void Complete_unicode_and_paste_batches_report_acceptance_without_repair()
    {
        var api = new Platform(); using var session = new ActionTextOutputNative(api, () => false); session.Prepare(); session.Text("🙂"); session.ClipboardReady(); session.Paste(); session.Return();
        Assert.Equal(new[] { "text:🙂", "combo:86", "combo:13" }, api.Calls.Where(c => c.StartsWith("text:") || c.StartsWith("combo:"))); Assert.DoesNotContain("repair-text", api.Calls); Assert.Equal(3, api.Calls.Count(c => c == "exit"));
    }
    [Fact]
    public void Cancellation_during_modifier_wait_does_not_inject_or_force_release()
    {
        var api = new Platform { Held = true }; using var session = new ActionTextOutputNative(api, () => api.Time > 0);
        Assert.Throws<OperationCanceledException>(() => session.Prepare()); Assert.DoesNotContain("enter", api.Calls);
    }
}
