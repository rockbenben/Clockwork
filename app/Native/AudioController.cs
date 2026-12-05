namespace Clockwork.Native;

public static class AudioController
{
    public const int Render = 0, Capture = 1;

    public static void SetVolume(float level)
    {
        using var system = new ActionAudioNative.AudioSystem();
        using var endpoint = system.TryDefault(false);
        if (endpoint != null) endpoint.Volume = level;
    }
    public static void SetMute(bool mute, int dataFlow = Render)
    {
        using var system = new ActionAudioNative.AudioSystem();
        using var endpoint = system.TryDefault(dataFlow == Capture);
        if (endpoint != null) endpoint.Mute = mute;
    }
    public static void SetVolumePercent(int percent) => SetVolume(Math.Clamp(percent, 0, 100) / 100f);
    public static void Mute(bool mute) => SetMute(mute);
    public static void MuteMic(bool mute) => SetMute(mute, Capture);
}
