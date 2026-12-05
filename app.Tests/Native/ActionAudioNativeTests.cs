using System.Runtime.CompilerServices;
using Clockwork.Core;
using Clockwork.Native;
using Clockwork.Tests.Core;
using NAudio.CoreAudioApi;

namespace Clockwork.Tests.Native;

public class ActionAudioNativeTests
{
    private sealed class Endpoint : IActionAudioEndpoint
    {
        public string Id { get; init; } = "device";
        public string Name => "Speaker";
        public string State => "Active";
        public string Icon => "audio.dll,0";
        public int ReadsMute, WritesMute, ReadsVolume, WritesVolume, ReadsPeak, Disposals;
        public bool Muted = true;
        public double Level = .5;
        public Action? OnReadMute;
        public bool Mute { get { ReadsMute++; OnReadMute?.Invoke(); return Muted; } set { WritesMute++; Muted = value; } }
        public double Volume { get { ReadsVolume++; return Level; } set { WritesVolume++; Level = value; } }
        public double Peak { get { ReadsPeak++; return .2; } }
        public void Dispose() => Disposals++;
    }
    private sealed class System : IActionAudioSystem
    {
        public readonly Endpoint Endpoint = new();
        public bool Input, All;
        public string? Id, DefaultId;
        public int RawCalls;
        public Action? OnRaw;
        public readonly ActionAudioTests.Owned Owned = new();
        public IReadOnlyList<IActionAudioEndpoint> Devices(bool input, bool all) { Input = input; All = all; return [Endpoint]; }
        public IActionAudioEndpoint Default(bool input) { Input = input; return Endpoint; }
        public IActionAudioEndpoint Device(string id) { Id = id; return Endpoint; }
        public void SetDefault(string id, Action check) { check(); DefaultId = id; }
        public ActionAudioRaw Raw(IReadOnlyList<string> ids, bool list) { RawCalls++; Assert.Equal(new[] { "device" }, ids); Assert.Equal(1, Endpoint.Disposals); OnRaw?.Invoke(); return new(Owned, [Owned]); }
        public void Dispose() { }
    }
    private static ActionAudioRequest Request(string operation, string id = "", params string[] outputs) => new(operation, id, "toggle", .75, true, outputs.ToHashSet());
    [Theory] [InlineData(false)] [InlineData(true)]
    public void Enumeration_reads_metadata_only_and_disposes_temporary_endpoints(bool input)
    {
        var system = new System(); using var result = ActionAudioNative.Run(system, Request(input ? "GetInputDeviceList" : "GetOutputDeviceList"), () => false);
        Assert.True(result.Success); Assert.Equal(input, system.Input); Assert.True(system.All); Assert.Equal("device", Assert.Single(result.Devices).Id);
        Assert.Equal(0, system.Endpoint.ReadsMute + system.Endpoint.ReadsVolume + system.Endpoint.ReadsPeak); Assert.Equal(1, system.Endpoint.Disposals); Assert.Equal(0, system.RawCalls);
    }
    [Theory] [InlineData("GetOutputDefaultDevice", false)] [InlineData("GetInputDefaultDevice", true)] [InlineData("GetDeviceById", false)]
    public void Queries_read_only_requested_properties_and_sample_peak_once(string operation, bool input)
    {
        var system = new System(); using var reply = ActionAudioNative.Run(system, Request(operation, "explicit", "masterPeakValue", "isPlaying"), () => false);
        Assert.Equal(input, system.Input); Assert.Equal(operation == "GetDeviceById" ? "explicit" : null, system.Id); Assert.Equal(1, system.Endpoint.ReadsPeak);
        Assert.Equal(0, system.Endpoint.ReadsMute + system.Endpoint.ReadsVolume); Assert.Equal(.2, Assert.Single(reply.Devices).Peak); Assert.Equal(1, system.Endpoint.Disposals);
    }
    [Theory] [InlineData("true", 0, true)] [InlineData("false", 0, false)] [InlineData("toggle", 1, false)]
    public void Mute_writes_once_and_reads_only_for_toggle(string mute, int reads, bool expected)
    {
        var system = new System(); using var reply = ActionAudioNative.Run(system, Request("SetDeviceMute") with { Mute = mute }, () => false);
        Assert.True(reply.Success); Assert.Null(system.Id); Assert.False(system.Input); Assert.Equal(expected, system.Endpoint.Muted);
        Assert.Equal(reads, system.Endpoint.ReadsMute); Assert.Equal(1, system.Endpoint.WritesMute); Assert.Equal(1, system.Endpoint.Disposals);
    }
    [Fact]
    public void Volume_does_not_implicitly_unmute_and_explicit_input_ids_are_preserved()
    {
        var system = new System(); using var reply = ActionAudioNative.Run(system, Request("SetDeviceVolume", "microphone"), () => false);
        Assert.True(reply.Success); Assert.Equal("microphone", system.Id); Assert.Equal(.75, system.Endpoint.Level); Assert.Equal(1, system.Endpoint.WritesVolume);
        Assert.Equal(0, system.Endpoint.ReadsMute + system.Endpoint.WritesMute); Assert.True(system.Endpoint.Muted);
    }
    [Fact]
    public void Cancellation_after_reading_toggle_prevents_the_write_and_releases_the_endpoint()
    {
        var system = new System(); bool stop = false; system.Endpoint.OnReadMute = () => stop = true;
        Assert.Throws<OperationCanceledException>(() => ActionAudioNative.Run(system, Request("SetDeviceMute"), () => stop));
        Assert.Equal(0, system.Endpoint.WritesMute); Assert.Equal(1, system.Endpoint.Disposals);
    }
    [Fact]
    public void Raw_devices_are_opened_after_temporary_query_cleanup_and_disposed_if_cancelled()
    {
        var system = new System(); bool stop = false; system.OnRaw = () => stop = true;
        Assert.Throws<OperationCanceledException>(() => ActionAudioNative.Run(system, Request("GetOutputDefaultDevice", "", "deviceObject"), () => stop));
        Assert.Equal(1, system.RawCalls); Assert.Equal(1, system.Owned.Disposals);
    }
    [Fact]
    public void Default_setter_uses_the_host_contract_but_real_audio_is_guarded_in_tests()
    {
        var system = new System(); using var reply = ActionAudioNative.Run(system, Request("SetDefaultDeviceById", "chosen"), () => false);
        Assert.Equal("chosen", system.DefaultId); Assert.True(reply.Success);
        Assert.Throws<InvalidOperationException>(() => ActionAudioNative.Execute(Request("SetDeviceVolume"), () => false));
        Assert.Throws<InvalidOperationException>(() => AudioController.Mute(true));
        Assert.Throws<InvalidOperationException>(() => new ActionAudioNative.AudioSystem());
    }
    [Fact]
    public void Raw_outputs_keep_the_real_sdk_type_without_activating_or_inspecting_a_device()
    {
        // An uninitialized wrapper exercises transport without enumerating hardware or registering callbacks.
        var device = (MMDevice)RuntimeHelpers.GetUninitializedObject(typeof(MMDevice));
        var body = ActionAudioTests.Body(); ActionAudioTests.Bind(body, "deviceObject", "raw", ActionValueType.Any);
        var result = ActionFlowRunner.Run(body, ActionAudioTests.Host((_, _) => new(true, [ActionAudioTests.Device], Raw: new(device, [device]))));
        Assert.True(result.Completed, result.Failure?.Error); Assert.Same(device, Assert.IsType<MMDevice>(result.Variables["raw"])); device.Dispose();
    }
}
