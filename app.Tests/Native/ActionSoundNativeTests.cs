using System.IO;
using Clockwork.Core;
using Clockwork.Native;

namespace Clockwork.Tests.Native;

public class ActionSoundNativeTests
{
    private sealed class Playback : IActionSoundPlayback
    {
        public int CreatedThread, StartedThread, WaitThread, DisposedThread, Waits, Disposals;
        public ApartmentState Apartment;
        public Action? OnStart, OnWait;
        public Exception? StartError, WaitError, DisposeError;
        public bool Complete = true;
        public void Start() { StartedThread = Environment.CurrentManagedThreadId; Apartment = Thread.CurrentThread.GetApartmentState(); OnStart?.Invoke(); if (StartError != null) throw StartError; }
        public bool Wait(int milliseconds) { Assert.Equal(20, milliseconds); Waits++; WaitThread = Environment.CurrentManagedThreadId; OnWait?.Invoke(); if (WaitError != null) throw WaitError; return Complete; }
        public void Dispose() { Disposals++; DisposedThread = Environment.CurrentManagedThreadId; if (DisposeError != null) throw DisposeError; }
    }
    private static ActionSoundRequest Request => new("LOCAL", "info", 1, false);
    [Fact]
    public async Task Playback_is_created_started_polled_and_released_on_one_dedicated_sta()
    {
        var playback = new Playback(); int caller = Environment.CurrentManagedThreadId;
        var pending = ActionSoundNative.StartWith(Request, () => false, _ => { playback.CreatedThread = Environment.CurrentManagedThreadId; return playback; });
        await pending.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.NotEqual(caller, playback.CreatedThread); Assert.Equal(ApartmentState.STA, playback.Apartment); Assert.Equal(playback.CreatedThread, playback.StartedThread);
        Assert.Equal(playback.CreatedThread, playback.WaitThread); Assert.Equal(playback.CreatedThread, playback.DisposedThread); Assert.Equal(1, playback.Disposals);
    }
    [Fact]
    public void A_failed_start_is_not_reported_as_admitted_and_releases_the_backend()
    {
        var playback = new Playback { StartError = new IOException("start failed") };
        var error = Assert.Throws<IOException>(() => { _ = ActionSoundNative.StartWith(Request, () => false, _ => playback); });
        Assert.Equal("start failed", error.Message); Assert.Equal(0, playback.Waits); Assert.Equal(1, playback.Disposals);
    }
    [Fact]
    public async Task A_playback_fault_remains_observable_after_start_returns()
    {
        var playback = new Playback { WaitError = new IOException("device lost") };
        var pending = ActionSoundNative.StartWith(Request, () => false, _ => playback);
        var error = await Assert.ThrowsAsync<IOException>(async () => await pending.WaitAsync(TimeSpan.FromSeconds(10)));
        Assert.Equal("device lost", error.Message); Assert.Equal(1, playback.Disposals);
    }
    [Fact]
    public async Task Cancellation_between_polls_stops_and_disposes_the_playback()
    {
        int stop = 0; var playback = new Playback { Complete = false }; playback.OnWait = () => Volatile.Write(ref stop, 1);
        var pending = ActionSoundNative.StartWith(Request, () => Volatile.Read(ref stop) != 0, _ => playback);
        await Assert.ThrowsAsync<OperationCanceledException>(async () => await pending.WaitAsync(TimeSpan.FromSeconds(10)));
        Assert.Equal(1, playback.Waits); Assert.Equal(1, playback.Disposals);
    }
    [Fact]
    public void Cancellation_before_admission_prevents_backend_creation()
    {
        bool created = false;
        Assert.Throws<OperationCanceledException>(() => { _ = ActionSoundNative.StartWith(Request, () => true, _ => { created = true; return new Playback(); }); });
        Assert.False(created);
    }
    [Fact]
    public async Task Cleanup_failure_keeps_the_original_error_and_is_marked_operational()
    {
        var playback = new Playback { WaitError = new IOException("read failed"), DisposeError = new IOException("release failed") };
        var pending = ActionSoundNative.StartWith(Request, () => false, _ => playback);
        var error = await Assert.ThrowsAsync<ActionSoundCleanupException>(async () => await pending.WaitAsync(TimeSpan.FromSeconds(10)));
        var aggregate = Assert.IsType<AggregateException>(error.InnerException); Assert.Equal(new[] { "read failed", "release failed" }, aggregate.InnerExceptions.Select(e => e.Message)); Assert.Equal(1, playback.Disposals);
    }
    [Theory] [InlineData("https://example.com/audio.wav")] [InlineData("file://server/share/a.wav")] [InlineData("\\\\server\\share\\a.wav")]
    public void Offline_policy_rejects_network_sources_before_opening_any_decoder(string source)
    {
        Assert.Throws<NotSupportedException>(() => ActionSoundNative.LocalPath(source));
        Assert.Throws<InvalidOperationException>(() => { _ = ActionSoundNative.Start(Request with { Source = source }, () => false); });
    }
    [Theory] [InlineData("info")] [InlineData("snip")] [InlineData("succeed")] [InlineData("warning")] [InlineData("wrong")] [InlineData("dim")]
    public void Each_local_sound_is_finite_and_software_gain_can_mute_or_amplify_it(string sound)
    {
        var request = Request with { Source = sound, Gain = 4 };
        var samples = ActionSoundNative.Samples(request, out var source); Assert.Null(source); Assert.Equal(24000, samples.WaveFormat.SampleRate); Assert.Equal(1, samples.WaveFormat.Channels);
        var buffer = new float[1024]; int total = 0; float peak = 0; int count;
        while ((count = samples.Read(buffer)) > 0) { total += count; Assert.True(total <= 8640); foreach (float value in buffer.Take(count)) { Assert.True(float.IsFinite(value)); peak = Math.Max(peak, Math.Abs(value)); } }
        Assert.True(total >= 2880); Assert.InRange(peak, .5f, .73f);
        samples = ActionSoundNative.Samples(request with { Gain = 0 }, out _); Assert.True(samples.Read(buffer) > 0); Assert.All(buffer, value => Assert.Equal(0, value));
    }
    [Fact]
    public void Cancellation_during_start_releases_the_backend_before_returning_to_the_caller()
    {
        int stop = 0; var playback = new Playback { OnStart = () => Volatile.Write(ref stop, 1) };
        Assert.Throws<OperationCanceledException>(() => { _ = ActionSoundNative.StartWith(Request, () => Volatile.Read(ref stop) != 0, _ => playback); });
        Assert.Equal(0, playback.Waits); Assert.Equal(1, playback.Disposals);
    }
}
