using System.Globalization;

namespace Clockwork.Core;

public sealed record ActionWaitAppearance(string Title, string Prompt, string ButtonText, string Progress, string Operations);
public sealed record ActionWaitOptions(ActionWaitAppearance Appearance, string Location, double IconSize, double FontSize,
    bool StopActionIfClose, double AutoCloseSeconds, string ActivateMode, string Help);

public interface IActionWaitWindow : IDisposable
{
    bool IsClosed { get; }
    string SelectedOperation { get; }
    void Show(ActionWaitOptions options);
    void Update(ActionWaitAppearance appearance);
    void Close();
}

internal sealed class ActionWaitSession : IDisposable
{
    private readonly Lazy<IActionWaitWindow> _window;
    private int _stopped;
    private int _shown;
    public ActionWaitSession(Func<Func<bool>, Action, IActionWaitWindow>? create, Func<bool> cancelled, Action? stop)
    {
        _window = new(() => (create ?? throw new InvalidOperationException(I18n.Strings.Get("Flow_WaitUnavailable")))(
            () => cancelled() || StopRequested, () => { Interlocked.Exchange(ref _stopped, 1); stop?.Invoke(); }));
    }
    public bool StopRequested => Volatile.Read(ref _stopped) != 0;
    public bool HasBeenShown => Volatile.Read(ref _shown) != 0;
    public bool IsClosed => !_window.IsValueCreated || _window.Value.IsClosed;
    public string SelectedOperation => _window.IsValueCreated ? _window.Value.SelectedOperation : "";
    public void Show(ActionWaitOptions options)
    {
        _window.Value.Show(options); Volatile.Write(ref _shown, 1);
    }
    public void Update(ActionWaitAppearance appearance) { if (_window.IsValueCreated) _window.Value.Update(appearance); }
    public void Close() { if (_window.IsValueCreated) _window.Value.Close(); }
    public void Dispose() { if (_window.IsValueCreated) _window.Value.Dispose(); }
}

public static class ActionWaitWindow
{
    public const string Key = "sys:showWaitWin";
    public static readonly string[] Modes = ["show", "update", "check", "close", "waitClose", "showAndWaitClose"];
    public static readonly string[] Locations = ["WithMouse1", "WithMouse2", "CenterScreen", "TopLeft", "TopCenter", "TopRight", "LeftCenter", "RightCenter", "BottomLeft", "BottomCenter", "BottomRight", "LastPosition"];
    public static readonly string[] ActivationModes = ["NotActivatable", "NotActivated", "AutoActivate"];
    public static readonly ActionModule Module = new(Key, "Flow_WaitWindow",
        [new("mode", ActionValueType.Text, "Flow_WaitMode", "show"), new("title", ActionValueType.Text, "Flow_WaitTitle", "完成后继续"),
         new("prompt", ActionValueType.Text, "Flow_WaitPrompt", "请在完成操作后点下面的按钮"), new("btnText", ActionValueType.Text, "Flow_WaitButton", "完成"),
         new("winLocation", ActionValueType.Text, "Flow_WaitLocation", "BottomRight"), new("progress", ActionValueType.Text, "Flow_WaitProgress"),
         new("operations", ActionValueType.Text, "Flow_WaitOperations"), new("iconSize", ActionValueType.Number, "Flow_WaitIconSize", "16.0"),
         new("fontsize", ActionValueType.Number, "Flow_WaitFontSize", "12.0"), new("stopActionIfClose", ActionValueType.Boolean, "Flow_WaitStopClose", "true"),
         new("autoCloseSeconds", ActionValueType.Number, "Flow_WaitAutoClose", "0.0"), new("activateMode", ActionValueType.Text, "Flow_WaitActivate", "NotActivatable"),
         new("help", ActionValueType.Text, "Flow_WaitHelp")],
        [new("isClosed", ActionValueType.Boolean, "Flow_WaitIsClosed"), new("selectedOperation", ActionValueType.Text, "Flow_WaitSelected")]);

    private static string? FixedMode(ActionProgramStep step)
    {
        var binding = step.Inputs.GetValueOrDefault("mode");
        var mode = binding?.Value ?? "show";
        return (binding == null || binding.Variable.Length == 0) && Modes.Contains(mode) ? mode : null;
    }
    public static bool UsesInput(ActionProgramStep step, string key) => step.Module != Key || FixedMode(step) is not { } mode || key == "mode"
        || (key is "title" or "prompt" or "btnText" or "progress" or "operations" ? mode is "show" or "update" or "showAndWaitClose" : mode is "show" or "showAndWaitClose");
    public static bool UsesOutput(ActionProgramStep step, string key) => step.Module != Key || FixedMode(step) is not { } mode
        || (key == "isClosed" ? mode == "check" : mode is "check" or "waitClose" or "showAndWaitClose");
    public static (string Key, string Label)[] Choices(string key) => (key switch { "mode" => Modes, "winLocation" => Locations, "activateMode" => ActivationModes, _ => [] })
        .Select(value => (value, "Flow_Wait_" + value)).ToArray();
    public static double? ProgressValue(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        var parts = text.Trim().Split('/');
        if (parts.Length != 2 || !double.TryParse(parts[0], NumberStyles.Float, CultureInfo.InvariantCulture, out var current)
            || !double.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out var maximum)
            || !double.IsFinite(current) || !double.IsFinite(maximum) || maximum <= 0) throw ActionModules.Invalid("progress");
        double fraction = Math.Clamp(Math.Abs(current) / maximum, 0, 1);
        return parts[0].TrimStart().StartsWith('-') ? 1 - fraction : fraction;
    }
    public static ActionWaitAppearance Appearance(Func<string, object> input)
    {
        var appearance = new ActionWaitAppearance((string)input("title"), (string)input("prompt"), (string)input("btnText"), (string)input("progress"), (string)input("operations"));
        ProgressValue(appearance.Progress); return appearance;
    }
}
