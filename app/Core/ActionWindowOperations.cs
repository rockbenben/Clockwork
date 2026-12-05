using System.Globalization;
using Clockwork.I18n;

namespace Clockwork.Core;

public readonly record struct ActionWindowCoordinate(double Value, bool Percent);
public readonly record struct ActionWindowAlpha(long Value, bool Relative);
public readonly record struct ActionWindowBorder(uint Value, string Text);
public sealed record ActionWindowOperationCommand(string Type, long Handle)
{
    public int X { get; init; } public int Y { get; init; }
    public long Width { get; init; } public long Height { get; init; }
    public ActionWindowCoordinate[] Area { get; init; } = [];
    public string ShowCommand { get; init; } = "3";
    public ActionWindowAlpha Alpha { get; init; }
    public ActionWindowBorder Border { get; init; }
    public bool KeepCurrent { get; init; }
    public string Direction { get; init; } = "next";
    public ActionWindowEdgeOptions? EdgeOptions { get; init; }
}
public interface IActionWindowOperations
{
    ActionModuleResult Execute(ActionWindowOperationCommand command, Func<bool> cancelled);
}

public static class ActionWindowOperations
{
    public const string Key = "sys:windowOperations";
    // The catalog does not define test semantics.
    public static readonly string[] Modes = ["move", "move_ex", "setTopmost", "toggleTopMost", "removeTopmost", "setBottom", "show", "SET_FOREGROUND", "close", "switchSimilar", "closeSimilar", "minimizeSimilar", "restoreSimilar", "edgeAutoHide", "kill", "set_trans", "setBorderColor"];
    public static readonly string[] ShowCommands = ["3", "6", "9", "0", "5", "TOGGLE_MAXIMIZE"];
    public static readonly ActionModule Module = new(Key, "Flow_WindowOperations",
        [new("type", ActionValueType.Text, "Flow_Type", "move"), new("hWnd", ActionValueType.Integer, "Flow_WindowHandle"),
         new("x", ActionValueType.Integer, "Flow_OpX", "100"), new("y", ActionValueType.Integer, "Flow_OpY", "100"),
         new("width", ActionValueType.Integer, "Flow_OpWidth", "500"), new("height", ActionValueType.Integer, "Flow_OpHeight", "500"),
         new("area", ActionValueType.Text, "Flow_OpArea", "25%,25%,75%,75%"), new("showCmd", ActionValueType.Text, "Flow_InfoShowState", "3"),
         new("alpha", ActionValueType.Text, "Flow_InfoAlpha", "128"), new("borderColor", ActionValueType.Text, "Flow_InfoBorderColor"),
         new("edgeAutoHideAction", ActionValueType.Text, "Flow_EdgeAction", "toggle"),
         new("edgeAutoHideEdge", ActionValueType.Text, "Flow_EdgeSide", "auto"),
         new("edgeAutoHideRevealDip", ActionValueType.Integer, "Flow_EdgeReveal", "4"),
         new("edgeAutoHideDelayMs", ActionValueType.Integer, "Flow_EdgeDelay", "600"),
         new("closeSimilarKeepCurrent", ActionValueType.Boolean, "Flow_OpKeepCurrent", "false"),
         new("switchSimilarDirection", ActionValueType.Text, "Flow_OpDirection", "next"),
         new("stopIfFail", ActionValueType.Boolean, "Flow_StopIfFail", "true")],
        [new("isSuccess", ActionValueType.Boolean, "Flow_Success"), new("isTopmost", ActionValueType.Boolean, "Flow_InfoTopmost"),
         new("isEdgeAutoHideEnabled", ActionValueType.Boolean, "Flow_EdgeEnabled"),
         new("matchedCount", ActionValueType.Integer, "Flow_WindowCount"), new("requestedCount", ActionValueType.Integer, "Flow_OpRequested"),
         new("requestFailedCount", ActionValueType.Integer, "Flow_OpRequestFailed"), new("permissionDeniedCount", ActionValueType.Integer, "Flow_OpDenied"),
         new("skippedCount", ActionValueType.Integer, "Flow_OpSkipped"), new("affectedCount", ActionValueType.Integer, "Flow_OpAffected"), new("failedCount", ActionValueType.Integer, "Flow_OpFailedCount")]);
    public static bool IsSimilar(string mode) => mode is "switchSimilar" or "closeSimilar" or "minimizeSimilar" or "restoreSimilar";
    public static bool Uses(string mode, string key, bool output = false) => output ? key switch {
        "isTopmost" => mode == "toggleTopMost", "isEdgeAutoHideEnabled" => mode == "edgeAutoHide", "matchedCount" or "skippedCount" => IsSimilar(mode),
        "requestedCount" or "requestFailedCount" or "permissionDeniedCount" => mode == "closeSimilar", "affectedCount" or "failedCount" => mode is "minimizeSimilar" or "restoreSimilar", _ => true }
        : key switch { "x" or "y" or "width" or "height" => mode == "move", "area" => mode == "move_ex", "showCmd" => mode == "show",
        "alpha" => mode == "set_trans", "borderColor" => mode is "setBorderColor" or "edgeAutoHide",
        "edgeAutoHideAction" or "edgeAutoHideEdge" or "edgeAutoHideRevealDip" or "edgeAutoHideDelayMs" => mode == "edgeAutoHide", "closeSimilarKeepCurrent" => mode == "closeSimilar", "switchSimilarDirection" => mode == "switchSimilar", _ => true };
    private static string? FixedMode(ActionProgramStep step) => !step.Inputs.TryGetValue("type", out var p) ? "move" : p.Variable.Length == 0 && Modes.Contains(p.Value) ? p.Value : null;
    public static bool UsesInput(ActionProgramStep step, string key) => step.Module != Key || FixedMode(step) is not { } mode || Uses(mode, key);
    public static bool UsesOutput(ActionProgramStep step, string key) => step.Module != Key || FixedMode(step) is not { } mode || Uses(mode, key, true);
    private static readonly string[] ModeLabels = ["Flow_OpMove", "Flow_OpMoveEx", "Flow_OpTop", "Win_topmost", "Flow_OpUntop", "Flow_OpBottom", "Flow_InfoShowState", "Flow_Window_foreground", "Win_close", "Flow_OpSwitchSimilar", "Flow_OpCloseSimilar", "Flow_OpMinimizeSimilar", "Flow_OpRestoreSimilar", "Flow_EdgeAutoHide", "Flow_OpKill", "Flow_OpTransparency", "Flow_InfoBorderColor"];
    private static readonly string[] ShowLabels = ["Win_maximize", "Win_minimize", "Tpl_Restore", "Flow_OpHide", "Flow_OpShow", "Flow_OpToggleMax"];
    public static (string Key, string Label)[] Choices(string key) => key == "type" ? Modes.Select((m, i) => (m, Strings.Get(ModeLabels[i]))).ToArray()
        : key == "showCmd" ? ShowCommands.Select((m, i) => (m, Strings.Get(ShowLabels[i]))).ToArray() : key == "switchSimilarDirection" ? new[] { ("next", Strings.Get("Flow_OpNext")), ("previous", Strings.Get("Flow_OpPrevious")) } : key == "edgeAutoHideAction" ? ActionWindowEdge.Actions.Select((v, i) => (v, Strings.Get(new[] { "Flow_EdgeToggle", "Col_Enabled", "Flow_EdgeDisable" }[i]))).ToArray()
        : key == "edgeAutoHideEdge" ? ActionWindowEdge.Edges.Select((v, i) => (v, Strings.Get(new[] { "Flow_EdgeAuto", "Flow_EdgeLeft", "Flow_EdgeTop", "Flow_EdgeRight", "Flow_EdgeBottom" }[i]))).ToArray() : [];
    public static string Mode(string text) => Modes.Contains(text) ? text : throw new InvalidOperationException(Strings.Get("Flow_OpUnsupported") + " " + text);
    public static string Show(string text) => ShowCommands.Contains(text) ? text : throw ActionModules.Invalid("showCmd");
    public static string Direction(string text) => text is "next" or "previous" ? text : throw ActionModules.Invalid("switchSimilarDirection");
    public static int Position(long value) => checked((int)value);
    public static long Dimension(long value) => value < 0 ? -1 : value <= int.MaxValue ? value : throw ActionModules.Invalid("width/height");
    public static ActionWindowCoordinate[] ParseArea(string text)
    {
        var parts = text.Split(','); if (parts.Length != 4) throw ActionModules.Invalid("area");
        return parts.Select(p => {
            string s = p.Trim(); bool percent = s.EndsWith('%'); if (percent) s = s[..^1].Trim();
            if (!double.TryParse(s, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out double n) || !double.IsFinite(n)) throw ActionModules.Invalid("area");
            return new ActionWindowCoordinate(n, percent);
        }).ToArray();
    }
    public static ActionWindowRect AreaRect(ActionWindowCoordinate[] area, ActionWindowRect work)
    {
        if (area.Length != 4) throw ActionModules.Invalid("area");
        int Edge(int i) {
            var c = area[i]; double n = c.Percent ? (i % 2 == 0 ? work.Left + work.Width * c.Value / 100 : work.Top + work.Height * c.Value / 100) : c.Value;
            return checked((int)Math.Round(n, MidpointRounding.AwayFromZero));
        }
        var rect = new ActionWindowRect(Edge(0), Edge(1), Edge(2), Edge(3)); ValidateRect(rect); return rect;
    }
    public static ActionWindowRect MoveRect(ActionWindowOperationCommand command, ActionWindowRect current)
    {
        long w = command.Width < 0 ? current.Width : command.Width, h = command.Height < 0 ? current.Height : command.Height;
        var rect = new ActionWindowRect(command.X, command.Y, checked((int)(command.X + w)), checked((int)(command.Y + h))); ValidateRect(rect); return rect;
    }
    private static void ValidateRect(ActionWindowRect rect) { if (rect.Width < 0 || rect.Height < 0 || rect.Width > int.MaxValue || rect.Height > int.MaxValue) throw ActionModules.Invalid("area/width/height"); }
    public static ActionWindowAlpha ParseAlpha(string text)
    {
        string s = text.Trim(); bool relative = s.StartsWith('+') || s.StartsWith('-');
        if (!long.TryParse(s, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out long n) || !relative && n is < 0 or > 255) throw ActionModules.Invalid("alpha");
        return new(n, relative);
    }
    public static byte Alpha(ActionWindowAlpha change, byte current) => (byte)(change.Relative
        ? change.Value > 255 ? 255 : change.Value < -255 ? 0 : Math.Clamp(current + change.Value, 0, 255) : change.Value);
    public static ActionWindowBorder ParseBorder(string text)
    {
        string s = text.Trim(); if (s.Length == 0) return new(0xffffffff, ""); if (s.Equals("none", StringComparison.OrdinalIgnoreCase)) return new(0xfffffffe, "none");
        if (s.Length is not (7 or 9) || s[0] != '#' || !uint.TryParse(s.AsSpan(1), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out uint n)) throw ActionModules.Invalid("borderColor");
        uint rgb = n & 0xffffff; return new(((rgb & 255) << 16) | (rgb & 0xff00) | (rgb >> 16), "#" + rgb.ToString("X6", CultureInfo.InvariantCulture));
    }
    public static ActionModuleResult Execute(ActionWindowOperationCommand command, Func<IActionWindowOperations>? create, Func<bool> cancelled)
    {
        if (cancelled()) throw new OperationCanceledException();
        try {
            Mode(command.Type); if (create == null) throw new InvalidOperationException(Strings.Get("Flow_OpUnavailable"));
            var result = create().Execute(command, cancelled);
            if (cancelled()) throw new OperationCanceledException(); result.Outputs["isSuccess"] = result.Success; return result;
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex) { return new(false, new() { ["isSuccess"] = false }, ex.Message); }
    }
}
