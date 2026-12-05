using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Clockwork.Core;
using Clockwork.Engine;
using Clockwork.Native;

namespace Clockwork.Tests.Native;

public class ActionInputScriptNativeTests
{
    internal sealed class Api : IInputScriptPlatform
    {
        internal readonly List<string> Calls = [];
        internal readonly HashSet<ushort> Down = [];
        internal readonly HashSet<int> Buttons = [];
        internal readonly List<(ushort[] Down, ushort[] Up)> Batches = [];
        internal readonly List<(int Delta, bool Horizontal)> Wheels = [];
        internal readonly List<ActionClipboardWriteRequest> Writes = [];
        internal readonly Queue<uint> KeyCounts = [], MouseCounts = [];
        internal readonly Queue<uint> TextCounts = [], UnicodeUpCounts = [];
        internal readonly HashSet<char> UnicodeHeld = [];
        internal readonly List<string> UnicodeReleases = [];
        internal Action? OnWait, OnCapture, OnEnter, OnSendKeys, OnKeyQuery;
        internal bool Acquired = true, Valid = true, Own, Disposed, Clamp, RealGates;
        internal long Foreground = 42, Time;
        internal uint Sequence = 10;
        internal ActionMousePoint Point = new(100, 50);
        internal int OwnerThread, Texts;
        internal bool WorkerBackground;
        internal ApartmentState Apartment;
        internal Api MarkWorker() { OwnerThread = Environment.CurrentManagedThreadId; WorkerBackground = Thread.CurrentThread.IsBackground; Apartment = Thread.CurrentThread.GetApartmentState(); return this; }
        private sealed class Lease(Action dispose) : IDisposable { public void Dispose() => dispose(); }
        public IDisposable Clipboard(Func<bool> cancelled) {
            Calls.Add("clipboard-enter"); var lease = RealGates ? ActionClipboardGate.Enter(cancelled) : null;
            return new Lease(() => { Calls.Add("clipboard-exit"); lease?.Dispose(); });
        }
        public bool Enter(Func<bool> cancelled) { Calls.Add("enter"); OnEnter?.Invoke(); if (cancelled()) throw new OperationCanceledException(); return Acquired && (!RealGates || InjectionLock.Enter(cancelled)); }
        public void Exit() { Calls.Add("exit"); if (RealGates) InjectionLock.Exit(true); }
        public ITextOutputPlatform TextPlatform() => new TextApi(this);
        public ushort[] HeldModifiers() {
            var keys = Down.Where(k => ActionKeyInput.Modifier(k)).ToList();
            if (keys.Any(k => k is 0xa0 or 0xa1)) keys.Add(0x10); if (keys.Any(k => k is 0xa2 or 0xa3)) keys.Add(0x11); if (keys.Any(k => k is 0xa4 or 0xa5)) keys.Add(0x12); return keys.ToArray();
        }
        public bool KeyDown(ushort key) { OnKeyQuery?.Invoke(); return Down.Contains(ActionInputScript.KeyIdentity(key)); }
        public uint Keys(ushort[] down, ushort[] up) {
            Calls.Add("keys"); Batches.Add((down.ToArray(), up.ToArray())); uint count = KeyCounts.TryDequeue(out uint value) ? value : (uint)(down.Length + up.Length);
            foreach (ushort key in down.Take((int)Math.Min(count, (uint)down.Length))) Down.Add(ActionInputScript.KeyIdentity(key));
            foreach (ushort key in up.Take((int)Math.Max(0, (long)count - down.Length))) Down.Remove(ActionInputScript.KeyIdentity(key)); return count;
        }
        public ActionMousePoint Position() => Point;
        public uint UnicodeUp(string text) { UnicodeReleases.Add(text); uint count = UnicodeUpCounts.TryDequeue(out uint value) ? value : (uint)text.Length; foreach (char ch in text.Take((int)count)) UnicodeHeld.Remove(ch); return count; }
        public ActionMousePoint PrimarySize() => new(1920, 1080);
        public void Move(ActionMousePoint point) { Calls.Add("move"); Point = Clamp ? point with { X = point.X + 1 } : point; }
        public bool MouseDown(int button) => Buttons.Contains(button);
        public uint Click(int button, int count) { Calls.Add("click:" + button + ":" + count); uint sent = MouseCounts.TryDequeue(out uint value) ? value : (uint)count * 2; if ((sent & 1) != 0) Buttons.Add(button); return sent; }
        public uint MouseButton(int button, bool down) { Calls.Add("button:" + button + ":" + down); uint count = MouseCounts.TryDequeue(out uint value) ? value : 1; if (count > 0) { if (down) Buttons.Add(button); else Buttons.Remove(button); } return count; }
        public uint Wheel(int delta, bool horizontal) { Calls.Add("wheel"); Wheels.Add((delta, horizontal)); return 1; }
        public void SendKeys(string text) { Calls.Add("send:" + text); OnSendKeys?.Invoke(); }
        public void Wait(int milliseconds) { Calls.Add("wait:" + milliseconds); Time += milliseconds; OnWait?.Invoke(); }
        public void Write(ActionClipboardWriteRequest request, Func<bool> cancelled) { Assert.False(cancelled()); Calls.Add("write:" + request.Type); Writes.Add(request); Sequence++; }
        public ActionClipboardWriteRequest Files(IReadOnlyList<string> paths, bool image, Func<bool> cancelled) {
            Calls.Add("load:" + (image ? "image" : "files")); if (!image) return new("files", Files: paths);
            var bitmap = BitmapSource.Create(1, 1, 96, 96, PixelFormats.Bgra32, null, new byte[] { 1, 2, 3, 255 }, 4); bitmap.Freeze(); return new("image", Image: bitmap);
        }
        public void Dispose() { Calls.Add("dispose"); Disposed = true; }
        private sealed class TextApi(Api api) : ITextOutputPlatform
        {
            public long Foreground() => api.Foreground;
            public bool Own(long handle) => api.Own;
            public void Capture(long handle) { api.Calls.Add("capture:" + handle); api.OnCapture?.Invoke(); }
            public bool Current(long handle) => api.Valid;
            public bool ModifiersHeld() => api.HeldModifiers().Length > 0;
            public uint ClipboardSequence() => api.Sequence;
            public long Milliseconds => api.Time;
            public void Wait(int ms) => api.Wait(ms);
            public bool EnterInjection(Func<bool> cancelled) => throw new Exception("sequence must not acquire the injection lock twice");
            public void ExitInjection() => throw new Exception("sequence must not release the injection lock per row");
            public IDisposable EnterPaste(Func<bool> cancelled) => throw new Exception("sequence must reserve the clipboard gate before injection");
            public uint Text(string scalar) {
                api.Calls.Add("text:" + scalar); api.Texts++; uint count = api.TextCounts.TryDequeue(out uint value) ? value : (uint)scalar.Length * 2;
                for (int i = 0; i < scalar.Length * 2 && i < count; i++) { if ((i & 1) == 0) api.UnicodeHeld.Add(scalar[i / 2]); else api.UnicodeHeld.Remove(scalar[i / 2]); }
                return count;
            }
            public uint Combo(ushort[] modifiers, ushort key) => throw new Exception("held modifiers must not be released by the ordinary combo helper");
            public uint Keys(ushort[] down, ushort[] up) => api.Keys(down, up);
            public bool KeyDown(ushort key) => api.KeyDown(key);
            public void RepairText(string scalar) => api.Calls.Add("repair-text");
            public void RepairCombo(ushort[] modifiers, ushort key) => throw new Exception("sequence tracks its own accepted keys");
            public void Dispose() => api.Calls.Add("target-dispose");
        }
    }
    private static ActionModuleResult Run(string source, Api api, Func<bool>? cancelled = null, Func<bool>? shutdown = null)
    { var plan = ActionInputScript.Parse(source); return ActionInputScript.Execute(plan, () => new ActionInputScriptNative(plan, api, cancelled ?? (() => false), shutdown ?? (() => false)), cancelled ?? (() => false)); }

    [Fact]
    public void Production_runner_and_raw_wheel_refuse_real_input_in_the_test_host()
    {
        Assert.Throws<InvalidOperationException>(() => { _ = ActionInputScriptRunner.RunAsync(ActionInputScript.Parse("input:x"), () => false, () => false); });
        Assert.Equal(0u, Win32.SendWheelDelta(60, true));
        Assert.Equal(0u, Win32.ReleaseUnicodeText("x"));
    }
    [Fact]
    public void Unicode_release_failure_is_fatal_and_still_releases_reservations()
    {
        var api = new Api(); api.TextCounts.Enqueue(1); for (int i = 0; i < 4; i++) api.UnicodeUpCounts.Enqueue(0);
        var error = Assert.Throws<ActionKeyInputCleanupException>(() => Run("input:x", api)); Assert.Contains("data:1", error.Message);
        Assert.Equal(4, api.UnicodeReleases.Count); Assert.Contains('x', api.UnicodeHeld); Assert.Equal(new[] { "exit", "dispose" }, api.Calls.TakeLast(2));
    }
    [Theory] [InlineData(0)] [InlineData(1)] [InlineData(2)] [InlineData(3)]
    public void Partial_emoji_input_releases_only_an_accepted_unpaired_UTF16_unit(int accepted)
    {
        var api = new Api(); api.TextCounts.Enqueue((uint)accepted); var result = Run("input:🙂", api); Assert.False(result.Success); Assert.Empty(api.UnicodeHeld);
        if ((accepted & 1) == 0) Assert.Empty(api.UnicodeReleases); else Assert.Equal("🙂"[(accepted - 1) / 2].ToString(), Assert.Single(api.UnicodeReleases));
    }
    [Fact]
    public void One_sequence_reserves_clipboard_before_injection_and_releases_in_reverse_order()
    {
        var api = new Api(); var result = Run("input:a\npaste:b\nhotkey:Ctrl+S", api); Assert.True(result.Success, result.Error);
        Assert.Equal(new[] { "clipboard-enter", "enter" }, api.Calls.Take(2)); Assert.Equal(new[] { "exit", "clipboard-exit", "dispose" }, api.Calls.TakeLast(3));
        Assert.Equal(1, api.Calls.Count(c => c == "enter")); Assert.Equal(1, api.Calls.Count(c => c == "exit")); Assert.Empty(api.Down);
    }
    [Fact]
    public void Held_control_survives_taps_paste_and_delays_until_its_explicit_release()
    {
        var api = new Api(); int waits = 0; api.OnWait = () => { waits++; Assert.Contains((ushort)0xa2, api.Down); };
        var result = Run("keydown:Ctrl\ndelay:20\nkeypress:S\npaste:x\nkeyup:LControlKey", api);
        Assert.True(result.Success, result.Error); Assert.Equal(3, waits); Assert.Empty(api.Down);
        Assert.Equal(new ushort[] { 0x11 }, api.Batches[0].Down); Assert.Equal(new ushort[] { 0x53 }, api.Batches[1].Down); Assert.Equal(new ushort[] { 0x53 }, api.Batches[1].Up);
        Assert.Equal(new ushort[] { 0x56 }, api.Batches[2].Down); Assert.Equal(new ushort[] { 0x56 }, api.Batches[2].Up); Assert.Equal(new ushort[] { 0x11 }, api.Batches[3].Up);
    }
    [Fact]
    public void Unicode_is_literal_and_tab_return_use_owned_key_batches()
    {
        var api = new Api(); var result = Run(@"input2:$= ^+🙂\t\r\n", api); Assert.True(result.Success, result.Error);
        Assert.Contains("text:$", api.Calls); Assert.Contains("text:🙂", api.Calls); Assert.Equal(new ushort[] { 9 }, api.Batches[0].Down); Assert.Equal(new ushort[] { 13 }, api.Batches[1].Down);
    }
    [Theory] [InlineData(0x11)] [InlineData(0xa2)] [InlineData(0xa3)] [InlineData(0x5b)] [InlineData(0x5c)]
    public void User_held_modifiers_are_not_claimed_or_released(int key)
    {
        var api = new Api(); api.Down.Add(ActionInputScript.KeyIdentity((ushort)key)); var result = Run("input:x", api);
        Assert.False(result.Success); Assert.Empty(api.Batches); Assert.Contains(ActionInputScript.KeyIdentity((ushort)key), api.Down); Assert.Equal(500, api.Time);
    }
    [Fact]
    public void A_user_right_control_is_not_hidden_by_the_sequences_owned_left_control()
    {
        var api = new Api(); api.OnWait = () => api.Down.Add(0xa3); var result = Run("keydown:Ctrl\ndelay:20\ninput:x\nkeyup:Ctrl", api);
        Assert.False(result.Success); Assert.Contains((ushort)0xa3, api.Down); Assert.DoesNotContain((ushort)0xa2, api.Down); Assert.Equal(0, api.Texts);
    }
    [Theory] [InlineData(false)] [InlineData(true)]
    public void Missing_or_own_foreground_fails_without_input(bool own)
    { var api = new Api { Own = own, Foreground = own ? 42 : 0 }; var result = Run("input:x", api); Assert.False(result.Success); Assert.Empty(api.Batches); Assert.Equal(0, api.Texts); Assert.True(api.Disposed); }
    [Fact]
    public void Foreground_loss_after_keydown_releases_only_the_owned_key()
    {
        var api = new Api(); int captures = 0; api.OnCapture = () => { if (++captures == 2) api.Foreground++; };
        var result = Run("keydown:Ctrl\ninput:x\nkeyup:Ctrl", api); Assert.False(result.Success); Assert.Empty(api.Down); Assert.Equal(0, api.Texts); Assert.Equal(new ushort[] { 0x11 }, api.Batches.Last().Up);
    }
    [Theory] [InlineData(0)] [InlineData(1)] [InlineData(2)] [InlineData(3)]
    public void Partial_chords_release_exactly_the_keydowns_that_were_accepted(int accepted)
    {
        var api = new Api(); api.KeyCounts.Enqueue((uint)accepted); var result = Run("hotkey:Ctrl+S", api); Assert.False(result.Success); Assert.Empty(api.Down);
        if (accepted == 0) Assert.Single(api.Batches);
        else Assert.Equal(accepted == 2 ? new ushort[] { 0x53, 0x11 } : new ushort[] { 0x11 }, api.Batches.Last().Up);
    }
    [Fact]
    public void Cleanup_retries_only_still_unreleased_keys_after_a_partial_keyup_batch()
    {
        var api = new Api(); api.KeyCounts.Enqueue(2); api.KeyCounts.Enqueue(1); api.KeyCounts.Enqueue(1);
        var result = Run("hotkey:Ctrl+S", api); Assert.False(result.Success); Assert.Empty(api.Down); Assert.Equal(new ushort[] { 0x53, 0x11 }, api.Batches[1].Up); Assert.Equal(new ushort[] { 0x11 }, api.Batches[2].Up);
    }
    [Fact]
    public void Failed_release_is_fatal_but_still_releases_locks_and_reports_the_down_row()
    {
        var api = new Api(); api.KeyCounts.Enqueue(1); api.KeyCounts.Enqueue(0); api.KeyCounts.Enqueue(0); api.KeyCounts.Enqueue(0);
        var error = Assert.Throws<ActionKeyInputCleanupException>(() => Run("keydown:Ctrl\nkeyup:Ctrl", api));
        Assert.Contains("data:1", error.Message); Assert.Equal(new[] { "exit", "dispose" }, api.Calls.TakeLast(2)); Assert.True(api.Disposed);
    }
    [Fact]
    public void Clipboard_race_detected_during_key_queries_prevents_pasting_the_replacement()
    {
        var api = new Api(); api.OnKeyQuery = () => api.Sequence++; var result = Run("paste:x", api); Assert.False(result.Success); Assert.Single(api.Writes); Assert.Empty(api.Batches);
    }
    [Fact]
    public void All_file_paths_and_images_use_the_shared_typed_clipboard_pipeline()
    {
        var api = new Api(); var result = Run(@"pastefile:C:\a;D:\b" + "\n" + @"pasteimage:C:\photo.png", api); Assert.True(result.Success, result.Error);
        Assert.Equal(new[] { @"C:\a", @"D:\b" }, api.Writes[0].Files); Assert.Equal("image", api.Writes[1].Type); Assert.True(api.Writes[1].Image!.IsFrozen); Assert.Null(api.Writes[1].Files);
    }
    [Fact]
    public void SendKeys_is_dispatched_once_and_restores_explicitly_held_keys_it_released()
    {
        var api = new Api(); api.OnSendKeys = api.Down.Clear; var result = Run("keydown:Ctrl\nsendkeys:{LEFT 2}\nkeyup:Ctrl", api);
        Assert.True(result.Success, result.Error); Assert.Equal(1, api.Calls.Count(c => c == "send:{LEFT 2}")); Assert.Equal(new ushort[] { 0x11 }, api.Batches[1].Down); Assert.Empty(api.Down);
    }
    [Fact]
    public void An_intentional_SendKeys_window_switch_is_followed_by_a_fresh_target_capture()
    {
        var api = new Api(); api.OnSendKeys = () => api.Foreground++;
        var result = Run("sendkeys:%{TAB}\ninput:z", api); Assert.True(result.Success, result.Error);
        Assert.Contains("capture:42", api.Calls); Assert.Contains("capture:43", api.Calls); Assert.Contains("text:z", api.Calls);
    }
    [Fact]
    public void Automatic_chords_preserve_explicit_holds_and_do_not_claim_a_users_letter_key()
    {
        var api = new Api(); var result = Run("keydown:Ctrl\nhotkey:Ctrl+Alt+S\nkeyup:Ctrl", api);
        Assert.True(result.Success, result.Error); Assert.Equal(new ushort[] { 0x12, 0x53 }, api.Batches[1].Down); Assert.Equal(new ushort[] { 0x53, 0x12 }, api.Batches[1].Up); Assert.Empty(api.Down);
        api = new Api(); api.Down.Add(0x53); result = Run("keypress:S", api); Assert.False(result.Success); Assert.Empty(api.Batches); Assert.Contains((ushort)0x53, api.Down);
    }
    [Fact]
    public void Nested_clicks_preserve_an_explicit_mouse_hold_until_the_matching_up()
    {
        var api = new Api(); var result = Run("down:left\nclick:left\ndbclick:left\nup:left", api); Assert.True(result.Success, result.Error);
        Assert.Equal(4, api.Calls.Count(c => c == "button:1:True")); Assert.Equal(1, api.Calls.Count(c => c == "button:1:False")); Assert.Empty(api.Buttons);
    }
    [Fact]
    public void Mouse_absolute_percent_relative_and_raw_wheel_units_stay_distinct()
    {
        var api = new Api(); var result = Run("moveto:50%,25%\nmove:-10,20\nwheel:2\nwheeldelta:-60\nhwheel:-1\nhwheeldelta:1", api);
        Assert.True(result.Success, result.Error); Assert.Equal(new ActionMousePoint(950, 290), api.Point);
        Assert.Equal(new[] { (240, false), (-60, false), (-120, true), (1, true) }, api.Wheels);
    }
    [Theory] [InlineData(int.MaxValue)] [InlineData(int.MinValue)]
    public void Large_wheel_counts_are_split_without_32_bit_delta_overflow(int notches)
    { var api = new Api(); var result = Run("wheel:" + notches.ToString(System.Globalization.CultureInfo.InvariantCulture), api); Assert.True(result.Success); Assert.Equal((long)notches * 120, api.Wheels.Sum(w => (long)w.Delta)); Assert.InRange(api.Wheels.Count, 120, 121); }
    [Theory] [InlineData("left", 1)] [InlineData("right", 2)] [InlineData("middle", 3)] [InlineData("x1", 4)] [InlineData("x2", 5)]
    public void Every_mouse_button_is_held_across_rows_and_released_explicitly(string button, int code)
    {
        var api = new Api(); api.OnWait = () => Assert.Contains(code, api.Buttons); var result = Run("down:" + button + "\ndelay:5\nup:" + button, api); Assert.True(result.Success); Assert.Empty(api.Buttons);
    }
    [Fact]
    public void Partial_double_click_gets_a_release_and_a_preexisting_user_button_is_never_released()
    {
        var api = new Api(); api.MouseCounts.Enqueue(3); var result = Run("dbclick:left", api); Assert.False(result.Success); Assert.Empty(api.Buttons); Assert.Contains("button:1:False", api.Calls);
        api = new Api(); api.Buttons.Add(1); result = Run("click:left", api); Assert.False(result.Success); Assert.DoesNotContain("button:1:False", api.Calls); Assert.Contains(1, api.Buttons);
    }
    [Fact]
    public void A_clipped_move_does_not_fall_through_to_the_click()
    { var api = new Api { Clamp = true }; var result = Run("moveto:20,30\nclick:left", api); Assert.False(result.Success); Assert.DoesNotContain(api.Calls, c => c.StartsWith("click:")); }
    [Fact]
    public void A_failed_injection_admission_releases_the_reserved_clipboard_and_platform()
    { var api = new Api { Acquired = false }; var result = Run("paste:x", api); Assert.False(result.Success); Assert.Equal(new[] { "clipboard-enter", "enter", "clipboard-exit", "dispose" }, api.Calls); }
    [Fact]
    public async Task Worker_is_STA_foreground_and_normal_stopping_is_deferred_until_release()
    {
        var api = new Api(); bool cancelled = false; int lateSamples = 0; api.OnWait = () => cancelled = true;
        var plan = ActionInputScript.Parse("keydown:Ctrl\ndelay:100\nkeypress:S\nkeyup:Ctrl");
        var result = await ActionInputScriptRunner.RunAsync(plan, () => { if (api.Batches.Count > 0) lateSamples++; return cancelled; }, () => false, api.MarkWorker).WaitAsync(TimeSpan.FromSeconds(5));
        Assert.True(result.Success, result.Error); Assert.True(cancelled); Assert.Equal(0, lateSamples); Assert.Equal(ApartmentState.STA, api.Apartment); Assert.False(api.WorkerBackground); Assert.NotEqual(Environment.CurrentManagedThreadId, api.OwnerThread); Assert.Empty(api.Down);
    }
    [Fact]
    public async Task Cancellation_during_native_admission_releases_the_reservations_before_any_input()
    {
        var api = new Api(); bool cancelled = false; api.OnEnter = () => cancelled = true;
        await Assert.ThrowsAsync<OperationCanceledException>(() => ActionInputScriptRunner.RunAsync(ActionInputScript.Parse("paste:x"), () => cancelled, () => false, api.MarkWorker));
        Assert.Empty(api.Batches); Assert.Empty(api.Writes); Assert.Equal(new[] { "clipboard-enter", "enter", "clipboard-exit", "dispose" }, api.Calls);
    }
    [Fact]
    public async Task Shutdown_aborts_a_delay_and_releases_held_mouse_and_keys_on_the_worker()
    {
        var api = new Api(); bool shutdown = false; api.OnWait = () => shutdown = true;
        await Assert.ThrowsAsync<OperationCanceledException>(() => ActionInputScriptRunner.RunAsync(ActionInputScript.Parse("keydown:Ctrl\ndown:left\ndelay:1000\nup:left\nkeyup:Ctrl"), () => false, () => shutdown, api.MarkWorker).WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.Empty(api.Down); Assert.Empty(api.Buttons); Assert.True(api.Disposed); Assert.Equal(50, api.Time);
    }
    [Fact]
    public async Task Real_internal_gates_serialize_two_fake_workers_without_nested_lock_deadlock()
    {
        using var entered = new ManualResetEventSlim(); using var release = new ManualResetEventSlim(); var one = new Api { RealGates = true }; var two = new Api { RealGates = true };
        one.OnWait = () => { entered.Set(); if (!release.Wait(TimeSpan.FromSeconds(3))) throw new TimeoutException("test release"); };
        var first = ActionInputScriptRunner.RunAsync(ActionInputScript.Parse("paste:x"), () => false, () => false, one.MarkWorker);
        try {
            Assert.True(entered.Wait(TimeSpan.FromSeconds(3))); var second = ActionInputScriptRunner.RunAsync(ActionInputScript.Parse("input:y"), () => false, () => false, two.MarkWorker);
            Assert.False(second.IsCompleted); release.Set(); var results = await Task.WhenAll(first, second).WaitAsync(TimeSpan.FromSeconds(5)); Assert.All(results, r => Assert.True(r.Success, r.Error));
        }
        finally { release.Set(); await first.WaitAsync(TimeSpan.FromSeconds(5)); }
    }
}
