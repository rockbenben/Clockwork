using Clockwork.Core;
using Clockwork.Native;

namespace Clockwork.Tests.Native;

public class ActionKeyInputNativeTests
{
    private static readonly ActionKeyboardChord Chord = new([0xa3, 0x5b], [0x48, 0x49]);
    [Theory]
    [InlineData("direct", 42, true)]
    [InlineData("direct", 43, false)]
    [InlineData("builtin", 42, true)]
    [InlineData("builtin", 43, false)]
    [InlineData("preset", 42, true)]
    [InlineData("preset", 43, false)]
    public void A_hotkey_remap_only_sends_to_its_original_window(string kind, long foreground, bool delivered)
    {
        var builtin = new BuiltinActionCall { Key = "keys", Parameters = new() { ["chord"] = "Delete" } };
        var key = "custom." + Guid.NewGuid().ToString("N");
        var catalog = new ActionLibraryDocument { Templates = [new() { Key = key, Definition = new() { Name = "Delete", Content = builtin } }] };
        var action = new ActionDefinition { Name = "Remap", Content = kind switch {
            "direct" => new KeysOperation { Combo = "Delete" }, "builtin" => builtin, _ => new ActionTemplateCall { Key = key } } };
        var platform = new ActionTextOutputNativeTests.Platform { ForegroundHandle = foreground };
        var result = ActionLibrary.Run(action, new() {
            Invocation = new(ActionEntrySource.Hotkey), OpenUrl = _ => Assert.Fail(),
            CreateKeyInput = _ => throw new InvalidOperationException("Unexpected unbound input"),
            CreateHotkeyTargetInput = cancelled => new ActionTextOutputNative(platform, cancelled, expectedTarget: 42)
        }, catalog);
        Assert.Equal(delivered, result.Completed);
        Assert.Equal(delivered, platform.Calls.Any(call => call.StartsWith("keys:")));
        Assert.True(platform.Disposed);
    }

    [Fact]
    public void Real_factory_and_low_level_batch_refuse_test_host_injection()
    {
        Assert.Throws<InvalidOperationException>(() => ActionTextOutputNative.CreateKeyInput(() => false)); Assert.Equal(0u, Win32.SendKeyBatch([72], [72]));
    }
    [Fact]
    public void Zero_hold_sends_all_downs_then_reverse_ups_in_one_checked_batch()
    {
        var api = new ActionTextOutputNativeTests.Platform(); using var session = new ActionTextOutputNative(api, () => false); session.Stroke(Chord, 0, _ => throw new Exception("no hold"));
        Assert.Equal(new[] { "keys:163,91,72,73/73,72,91,163" }, api.Calls.Where(c => c.StartsWith("keys:"))); Assert.Empty(api.DownKeys);
    }
    [Fact]
    public void Modifier_only_chords_have_no_ordinary_key_hold_and_release_in_one_batch()
    {
        var api = new ActionTextOutputNativeTests.Platform(); using var session = new ActionTextOutputNative(api, () => false); session.Stroke(new([0xa3], []), 500, _ => throw new Exception("no ordinary key"));
        Assert.Contains("keys:163/163", api.Calls); Assert.Empty(api.DownKeys);
    }
    [Fact]
    public void Holding_waits_in_cancelable_slices_outside_the_lock_and_releases_in_reverse_order()
    {
        var api = new ActionTextOutputNativeTests.Platform(); using var session = new ActionTextOutputNative(api, () => false); var waits = new List<int>();
        session.Stroke(Chord, 120, ms => { Assert.Equal("exit", api.Calls.Last()); waits.Add(ms); return true; });
        Assert.Equal(new[] { 50, 50, 20 }, waits); Assert.Equal(new[] { "keys:163,91,72,73/", "keys:/73,72,91,163" }, api.Calls.Where(c => c.StartsWith("keys:"))); Assert.Empty(api.DownKeys);
    }
    [Theory] [InlineData(false)] [InlineData(true)]
    public void Cancellation_or_focus_loss_during_hold_still_releases_its_admitted_keys(bool focus)
    {
        bool cancelled = false; var api = new ActionTextOutputNativeTests.Platform(); using var session = new ActionTextOutputNative(api, () => cancelled);
        Assert.ThrowsAny<Exception>(() => session.Stroke(Chord, 50, _ => { if (focus) api.ForegroundHandle++; else cancelled = true; return true; })); Assert.Empty(api.DownKeys); Assert.Contains("keys:/73,72,91,163", api.Calls);
    }
    [Theory] [InlineData(0u)] [InlineData(1u)] [InlineData(3u)] [InlineData(5u)]
    public void Partial_atomic_batches_release_only_the_potentially_admitted_keys_and_report_failure(uint accepted)
    {
        var api = new ActionTextOutputNativeTests.Platform(); api.KeyCounts.Enqueue(accepted); using var session = new ActionTextOutputNative(api, () => false);
        var error = Assert.Throws<InvalidOperationException>(() => session.Stroke(Chord, 0, _ => true)); Assert.Contains($"{accepted}/8", error.Message); Assert.Empty(api.DownKeys); Assert.Equal(accepted == 0 ? 1 : 2, api.Calls.Count(c => c.StartsWith("keys:")));
    }
    [Fact]
    public void A_physically_held_ordinary_key_is_not_pressed_or_released_by_this_step()
    {
        var api = new ActionTextOutputNativeTests.Platform(); api.DownKeys.Add(72); using var session = new ActionTextOutputNative(api, () => false);
        Assert.Throws<InvalidOperationException>(() => session.Stroke(Chord, 0, _ => true)); Assert.DoesNotContain(api.Calls, c => c.StartsWith("keys:")); Assert.Contains((ushort)72, api.DownKeys);
    }
    [Fact]
    public void A_failed_release_retries_once_and_cleanup_failure_is_not_hidden_as_cancellation()
    {
        bool cancelled = false; var api = new ActionTextOutputNativeTests.Platform(); api.KeyCounts.Enqueue(2); api.KeyCounts.Enqueue(0); api.KeyCounts.Enqueue(0);
        var step = Clockwork.Tests.Core.ActionKeyInputTests.Step(hold: "50");
        var result = ActionFlowRunner.Run(new ActionProgram { Steps = [step] }, new() { OpenUrl = _ => { }, IsCancelled = () => cancelled, CreateKeyInput = _ => new ActionTextOutputNative(api, () => cancelled), Wait = _ => { cancelled = true; return true; } });
        Assert.False(result.Completed); Assert.False(result.Cancelled); Assert.False(Assert.Single(result.Events).Success); Assert.True(api.Disposed); Assert.Equal(3, api.Calls.Count(c => c.StartsWith("keys:")));
    }
    [Fact]
    public void A_partial_release_retries_without_repressing_keys()
    {
        var api = new ActionTextOutputNativeTests.Platform(); api.KeyCounts.Enqueue(4); api.KeyCounts.Enqueue(1); api.KeyCounts.Enqueue(4);
        using var session = new ActionTextOutputNative(api, () => false); session.Stroke(Chord, 1, _ => true);
        Assert.Empty(api.DownKeys); Assert.Equal(1, api.Calls.Count(c => c == "keys:163,91,72,73/")); Assert.Equal(2, api.Calls.Count(c => c == "keys:/73,72,91,163"));
    }
    [Fact]
    public void Cleanup_lock_failure_is_reported_without_unlocked_key_events()
    {
        var api = new ActionTextOutputNativeTests.Platform(); using var session = new ActionTextOutputNative(api, () => false);
        Assert.Throws<ActionKeyInputCleanupException>(() => session.Stroke(Chord, 1, _ => { api.Acquired = false; return true; }));
        Assert.Single(api.Calls, c => c.StartsWith("keys:")); Assert.NotEmpty(api.DownKeys);
    }
}
