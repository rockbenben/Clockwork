using Clockwork.I18n;

namespace Clockwork.Core;

public sealed record ActionSoundRequest(string Type, string Source, double Gain, bool Wait);
public sealed class ActionSoundCleanupException(Exception error) : Exception(error.Message, error);

public static class ActionSound
{
    public const string Key = "sys:playSound";
    public static readonly string[] Types = ["LOCAL", "EXTERN", "TTS"];
    public static readonly string[] Sounds = ["info", "snip", "succeed", "warning", "wrong", "dim"];
    public static readonly ActionModule Module = new(Key, "Flow_Sound", [
        new("type", ActionValueType.Text, "Flow_Type", "LOCAL", Required: true),
        new("localSound", ActionValueType.Text, "Flow_SoundLocal", "info"),
        new("uri", ActionValueType.Text, "Flow_SoundUri"), new("text", ActionValueType.Text, "Flow_Text"),
        new("volumeGain", ActionValueType.Number, "Flow_SoundGain", "1.0"),
        new("wait", ActionValueType.Boolean, "Flow_SoundWait"), new("stopIfFail", ActionValueType.Boolean, "Flow_StopIfFail", "true")
    ], [new("isSuccess", ActionValueType.Boolean, "Flow_Success")]);
    public static bool UsesInput(string type, string key) => key is "type" or "wait" or "stopIfFail" || key switch {
        "localSound" => type == "LOCAL", "uri" => type == "EXTERN", "text" => type == "TTS", "volumeGain" => type is "LOCAL" or "EXTERN", _ => false,
    };
    public static bool UsesInput(ActionProgramStep step, string key) => step.Module != Key
        || step.Inputs.GetValueOrDefault("type") is not { Variable.Length: 0 } binding || !Types.Contains(binding.Value) || UsesInput(binding.Value, key);
    public static (string Key, string Label)[] Choices(string key) => key switch {
        "type" => Types.Select(type => (type, "Flow_Sound_" + type)).ToArray(),
        "localSound" => Sounds.Select(sound => (sound, "Flow_Sound_" + sound)).ToArray(), _ => [],
    };
    public static string Type(string type) => Types.Contains(type) ? type : throw ActionModules.Invalid("type");
    public static string Source(string type, string source)
    {
        string field = type == "LOCAL" ? "localSound" : type == "EXTERN" ? "uri" : "text";
        if (source.Length > (type == "EXTERN" ? 32767 : 262144) || source.Contains('\0') || type == "LOCAL" && !Sounds.Contains(source)
            || type != "LOCAL" && string.IsNullOrWhiteSpace(source)) throw ActionModules.Invalid(field);
        return source;
    }
    public static object Gain(object value)
    {
        double gain = value == null || value is string text && string.IsNullOrWhiteSpace(text) ? 1 : (double)ActionParameters.ConvertValue(value, ActionValueType.Number);
        return double.IsFinite(gain) && gain is >= 0 and <= 4 ? gain : throw ActionModules.Invalid("volumeGain");
    }
    public static ActionModuleResult Result(bool success, string? error = null) => new(success, new() { ["isSuccess"] = success }, success ? null : error ?? Strings.Get("Flow_SoundFailed"));
}
