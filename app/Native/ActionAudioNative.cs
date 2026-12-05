using Clockwork.Core;
using Clockwork.I18n;
using NAudio.CoreAudioApi;
using DeviceEnumerator = NAudio.CoreAudioApi.MMDeviceEnumerator;

namespace Clockwork.Native;

internal interface IActionAudioEndpoint : IDisposable
{
    string Id { get; }
    string Name { get; }
    string State { get; }
    string Icon { get; }
    bool Mute { get; set; }
    double Volume { get; set; }
    double Peak { get; }
}
internal interface IActionAudioSystem : IDisposable
{
    IReadOnlyList<IActionAudioEndpoint> Devices(bool input, bool all);
    IActionAudioEndpoint Default(bool input);
    IActionAudioEndpoint Device(string id);
    void SetDefault(string id, Action check);
    ActionAudioRaw Raw(IReadOnlyList<string> ids, bool list);
}

internal static class ActionAudioNative
{
    internal static ActionAudioReply Execute(ActionAudioRequest request, Func<bool> cancelled)
    {
        if (Win32.InTestHost) throw new InvalidOperationException("native audio requires an explicit test replacement");
        if (cancelled()) throw new OperationCanceledException();
        using var system = new AudioSystem();
        return Run(system, request, cancelled);
    }
    internal static ActionAudioReply Run(IActionAudioSystem system, ActionAudioRequest request, Func<bool> cancelled)
    {
        void Check() { if (cancelled()) throw new OperationCanceledException(); }
        Check(); ActionAudioRaw? raw = null;
        var devices = new List<ActionAudioDevice>();
        try
        {
            if (ActionAudio.IsList(request.Operation))
            {
                var endpoints = system.Devices(request.Operation == "GetInputDeviceList", request.ReturnAll);
                using var lease = new ActionAudioRaw(endpoints, endpoints);
                foreach (var endpoint in endpoints) { Check(); devices.Add(new(endpoint.Id, endpoint.Name, endpoint.State, endpoint.Icon)); }
            }
            else if (request.Operation == "SetDefaultDeviceById") { Check(); system.SetDefault(request.Id, Check); }
            else
            {
                using var endpoint = request.Operation == "GetInputDefaultDevice" ? system.Default(true)
                    : request.Operation == "GetOutputDefaultDevice" || request.Id.Length == 0 ? system.Default(false) : system.Device(request.Id);
                Check();
                if (request.Operation == "SetDeviceMute") {
                    bool mute = request.Mute == "toggle" ? !endpoint.Mute : bool.Parse(request.Mute); Check(); endpoint.Mute = mute;
                } else if (request.Operation == "SetDeviceVolume") { Check(); endpoint.Volume = request.Volume; }
                else {
                    bool? mute = request.Wants("mute") ? endpoint.Mute : null; Check();
                    double? volume = request.Wants("volume") ? endpoint.Volume : null; Check();
                    double? peak = request.Wants("masterPeakValue") || request.Wants("isPlaying") ? endpoint.Peak : null; Check();
                    devices.Add(new(endpoint.Id, endpoint.Name, endpoint.State, Mute: mute, Volume: volume, Peak: peak));
                }
            }
            Check();
            // Raw outputs use fresh wrappers, not the temporary query's volume-notification objects.
            if (request.WantsRaw) { raw = system.Raw(devices.Select(device => device.Id).ToArray(), ActionAudio.IsList(request.Operation)); Check(); }
            return new(true, devices, Raw: raw);
        }
        catch { raw?.Dispose(); throw; }
    }

    internal sealed class AudioSystem : IActionAudioSystem
    {
        private readonly DeviceEnumerator _enumerator;
        internal AudioSystem()
        {
            if (Win32.InTestHost) throw new InvalidOperationException("native audio enumeration requires an explicit test replacement");
            _enumerator = new();
        }
        public IReadOnlyList<IActionAudioEndpoint> Devices(bool input, bool all)
        {
            var devices = new List<IActionAudioEndpoint>();
            try {
                using var collection = _enumerator.EnumerateAudioEndPoints(input ? DataFlow.Capture : DataFlow.Render, all ? DeviceState.All : DeviceState.Active);
                foreach (var device in collection) devices.Add(new Endpoint(device));
                return devices;
            } catch { foreach (var device in devices) device.Dispose(); throw; }
        }
        internal IActionAudioEndpoint? TryDefault(bool input) => _enumerator.TryGetDefaultAudioEndpoint(input ? DataFlow.Capture : DataFlow.Render, Role.Multimedia, out var device) ? new Endpoint(device) : null;
        public IActionAudioEndpoint Default(bool input) => TryDefault(input) ?? throw new InvalidOperationException(Strings.Get("Flow_AudioNoDevice"));
        public IActionAudioEndpoint Device(string id) => new Endpoint(_enumerator.GetDevice(id));
        public void SetDefault(string id, Action check) => ActionAudioDefault.Apply(id, Device, ActionAudioDefaultPolicy.Create, check);
        public ActionAudioRaw Raw(IReadOnlyList<string> ids, bool list)
        {
            var devices = new List<MMDevice>();
            try {
                foreach (string id in ids) devices.Add(_enumerator.GetDevice(id));
                return new(list ? devices : devices.Single(), devices);
            } catch { foreach (var device in devices) device.Dispose(); throw; }
        }
        public void Dispose() => _enumerator.Dispose();
    }
    private sealed class Endpoint(MMDevice device) : IActionAudioEndpoint
    {
        public string Id => device.ID;
        public string Name => device.FriendlyName;
        public string State => device.State.ToString();
        public string Icon => device.IconPath;
        public bool Mute { get => device.AudioEndpointVolume.Mute; set => device.AudioEndpointVolume.Mute = value; }
        public double Volume { get => device.AudioEndpointVolume.MasterVolumeLevelScalar; set => device.AudioEndpointVolume.MasterVolumeLevelScalar = (float)value; }
        public double Peak => device.AudioMeterInformation.MasterPeakValue;
        public void Dispose() => device.Dispose();
    }
}
