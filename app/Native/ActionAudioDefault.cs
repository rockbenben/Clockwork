using Clockwork.Core;
using Clockwork.I18n;
using NAudio.CoreAudioApi;

namespace Clockwork.Native;

internal interface IActionAudioDefaultPolicy : IDisposable
{
    void SetDefault(string id, Role role);
}
internal static class ActionAudioDefault
{
    internal static void Apply(string id, Func<string, IActionAudioEndpoint> open, Func<IActionAudioDefaultPolicy> create, Action check)
    {
        id = ActionAudio.Id(id, "SetDefaultDeviceById"); check();
        using var device = open(id); check();
        if (!string.Equals(device.State, DeviceState.Active.ToString(), StringComparison.Ordinal))
            throw new InvalidOperationException(Strings.Get("Flow_AudioDefaultInactive"));
        string actual = ActionAudio.Id(device.Id, "SetDefaultDeviceById"); check();
        using var policy = create(); check();
        // Match the existing default queries; the target module does not specify a Windows role.
        policy.SetDefault(actual, Role.Multimedia); check();
    }
}
