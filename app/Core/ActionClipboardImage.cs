using Clockwork.I18n;

namespace Clockwork.Core;

public sealed record ActionClipboardImageData(string Format, byte[] Data, long ElapsedMs = -1);

public static class ActionClipboardImage
{
    public const string Key = "sys:getClipboardImage";
    public static readonly ActionModule Module = new(Key, "Flow_ReadClipboardImage",
        [new("stopIfFail", ActionValueType.Boolean, "Flow_StopIfFail", "true")],
        [new("isSuccess", ActionValueType.Boolean, "Flow_Success"), new("output", ActionValueType.Image, "Flow_Image"),
         new("elapsedMs", ActionValueType.Integer, "Flow_ClipboardAge")]);

    public static ActionModuleResult Execute(Func<Func<bool>, ActionClipboardImageData?> read, Func<bool> cancelled)
    {
        void Check() { if (cancelled()) throw new OperationCanceledException(); }
        Check();
        try
        {
            var data = read(cancelled); Check();
            if (data == null) throw new InvalidOperationException(Strings.Get("Flow_ClipboardNoImage"));
            var image = ActionImageCodec.Decode(data, cancelled); Check();
            return new(true, new() { ["isSuccess"] = true, ["output"] = image, ["elapsedMs"] = Math.Max(-1, data.ElapsedMs) });
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex) { return new(false, new() { ["isSuccess"] = false }, Strings.Get("Flow_ReadClipboardImage") + ": " + ex.Message); }
    }
}
