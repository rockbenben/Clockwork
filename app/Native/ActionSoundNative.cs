using System.IO;
using System.Runtime.InteropServices;
using Clockwork.Core;
using Clockwork.I18n;
using NAudio.CoreAudioApi;
using NAudio.Wave;
using NAudio.Wave.SampleProviders;

namespace Clockwork.Native;

internal interface IActionSoundPlayback : IDisposable
{
    void Start();
    bool Wait(int milliseconds);
}

internal static class ActionSoundNative
{
    internal static Task Start(ActionSoundRequest request, Func<bool> cancelled)
    {
        if (Win32.InTestHost) throw new InvalidOperationException("native sound playback requires an explicit test replacement");
        return StartWith(request, cancelled, value => value.Type == "TTS" ? new Speech(value.Source) : new Audio(value));
    }
    internal static Task StartWith(ActionSoundRequest request, Func<bool> cancelled, Func<ActionSoundRequest, IActionSoundPlayback> create)
    {
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var finished = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        void Check() { if (cancelled()) throw new OperationCanceledException(); }
        var thread = new Thread(() => {
            Exception? failure = null; IActionSoundPlayback? playback = null;
            try {
                Check(); playback = create(request); Check(); playback.Start(); Check(); started.SetResult();
                while (!playback.Wait(20)) Check();
                Check();
            } catch (Exception error) { failure = error; }
            finally {
                try { playback?.Dispose(); }
                catch (Exception cleanup) { failure = new ActionSoundCleanupException(failure == null ? cleanup : new AggregateException(failure, cleanup)); }
            }
            if (failure == null) { finished.SetResult(); started.TrySetResult(); }
            else { finished.SetException(failure); started.TrySetException(failure); }
        }) { IsBackground = true, Name = "Clockwork.ActionSound" };
        thread.SetApartmentState(ApartmentState.STA); thread.Start();
        try { started.Task.GetAwaiter().GetResult(); }
        catch { try { finished.Task.GetAwaiter().GetResult(); } catch { } throw; }
        return finished.Task;
    }
    internal static ISampleProvider Samples(ActionSoundRequest request, out IDisposable? source)
    {
        source = null; ISampleProvider samples;
        if (request.Type == "LOCAL") samples = new Tone(request.Source);
        else {
            // No implicit network source: Clockwork's offline invariant applies to audio decoders too.
            string path = LocalPath(request.Source);
            var reader = new MediaFoundationReader(path); source = reader; samples = reader.ToSampleProvider();
        }
        return new VolumeSampleProvider(samples) { Volume = (float)request.Gain };
    }
    internal static string LocalPath(string source)
    {
        if (source.Contains("://", StringComparison.Ordinal) || source.StartsWith(@"\\", StringComparison.Ordinal)) throw new NotSupportedException(Strings.Get("Flow_SoundOffline"));
        string path = Path.GetFullPath(source);
        if (path.StartsWith(@"\\", StringComparison.Ordinal)) throw new NotSupportedException(Strings.Get("Flow_SoundOffline"));
        return path;
    }
    internal sealed class Tone(string sound) : ISampleProvider
    {
        private readonly double[] _notes = sound switch {
            "info" => [660, 880], "snip" => [1200], "succeed" => [523, 659, 784], "warning" => [660, 440], "wrong" => [330, 220], "dim" => [440], _ => throw ActionModules.Invalid("localSound"),
        };
        private int _position;
        public WaveFormat WaveFormat { get; } = WaveFormat.CreateIeeeFloatWaveFormat(24000, 1);
        public int Read(Span<float> buffer)
        {
            const int noteSamples = 2880;
            int count = Math.Min(buffer.Length, _notes.Length * noteSamples - _position);
            for (int i = 0; i < count; i++, _position++) {
                int offset = _position % noteSamples;
                double envelope = Math.Min(1, offset / 240d) * Math.Min(1, (noteSamples - offset) / 480d);
                buffer[i] = (float)(.18 * envelope * Math.Sin(2 * Math.PI * _notes[_position / noteSamples] * offset / 24000));
            }
            return count;
        }
    }
    private sealed class Audio : IActionSoundPlayback
    {
        private readonly WasapiPlayer _player;
        private readonly MMDevice _device;
        private readonly IDisposable? _source;
        private readonly ManualResetEventSlim _done = new();
        private Exception? _error;
        internal Audio(ActionSoundRequest request)
        {
            IDisposable? source = null; WasapiPlayer? player = null; MMDevice? device = null;
            try {
                var samples = Samples(request, out source);
                using var enumerator = new MMDeviceEnumerator(); device = enumerator.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia);
                player = new WasapiPlayerBuilder().WithDevice(device).Build();
                player.PlaybackStopped += (_, result) => { _error = result.Exception; _done.Set(); };
                player.Init(new SampleToWaveProvider(samples)); _player = player; _source = source; _device = device;
            } catch (Exception error) {
                var failures = new List<Exception> { error };
                foreach (var owned in new IDisposable?[] { player, device, source, _done })
                    try { owned?.Dispose(); } catch (Exception cleanup) { failures.Add(cleanup); }
                if (failures.Count > 1) throw new ActionSoundCleanupException(new AggregateException(failures));
                throw;
            }
        }
        public void Start() => _player.Play();
        public bool Wait(int milliseconds) { if (!_done.Wait(milliseconds)) return false; if (_error != null) throw _error; return true; }
        public void Dispose()
        {
            List<Exception>? failures = null;
            foreach (var owned in new IDisposable?[] { _player, _device, _source, _done })
                try { owned?.Dispose(); } catch (Exception error) { (failures ??= []).Add(error); }
            if (failures != null) throw new AggregateException(failures);
        }
    }
    private sealed class Speech : IActionSoundPlayback
    {
        private readonly object _voice;
        private readonly string _text;
        internal Speech(string text)
        {
            _text = text; var type = System.Type.GetTypeFromProgID("SAPI.SpVoice");
            _voice = type == null ? throw new NotSupportedException(Strings.Get("Flow_SoundSpeech")) : Activator.CreateInstance(type) ?? throw new NotSupportedException(Strings.Get("Flow_SoundSpeech"));
        }
        public void Start() => ((dynamic)_voice).Speak(_text, 17); // Async + IsNotXML keeps text literal and permits cooperative stop.
        public bool Wait(int milliseconds) => ((dynamic)_voice).WaitUntilDone(milliseconds);
        public void Dispose() { try { ((dynamic)_voice).Speak("", 3); } finally { Marshal.FinalReleaseComObject(_voice); } }
    }
}
