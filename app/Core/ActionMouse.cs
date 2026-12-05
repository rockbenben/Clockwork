using System.Globalization;
using Clockwork.I18n;

namespace Clockwork.Core;

public sealed record ActionMouseSnapshot(ActionMousePoint Position, string CursorType);
public sealed record ActionMouseRequest(string Type, long X = 0, long Y = 0, string Xy = "", bool SlowMove = false,
    string ExtAction = "none", bool RestoreMousePos = false, string Button = "left", long Handle = 0, string WindowXy = "");
public readonly record struct ActionMouseCoordinate(double Value, bool Percent);
public interface IActionMouse
{
    ActionMouseSnapshot Current();
    ActionMousePoint PrimarySize();
    void Move(ActionMousePoint position);
    void Click(string button, int count);
    void Button(string button, bool down);
    void Scroll(long horizontal, long vertical);
    ActionWindowRect Window(long handle);
    void Modifier(ushort key, bool down);
}

public static class ActionMouse
{
    public const string Key = "sys:mouse";
    // The remaining catalog modes are deliberately not advertised until their hosts exist.
    public static readonly string[] Modes = ["restore", "move", "moveTo", "moveToXy", "click", "dbclick", "down", "up", "scroll",
        "ctrlDown", "ctrlUp", "shiftDown", "shiftUp", "toWinTL", "toWinTR", "toWinBL", "toWinBR", "toWinCenter", "moveToWinXy",
        "getMouseOriginPosition", "getMouseCurrentPosition"];
    public static readonly ActionModule Module = new(Key, "Kind_mouse", [
        new("type", ActionValueType.Text, "Flow_Type", "restore"), new("hWnd", ActionValueType.Integer, "Flow_WindowHandle"),
        new("btn", ActionValueType.Text, "Flow_MouseButton", "left"), new("x", ActionValueType.Integer, "Flow_MouseX", "0"),
        new("y", ActionValueType.Integer, "Flow_MouseY", "0"), new("xy", ActionValueType.Text, "Flow_MouseXy"),
        new("xyForWin", ActionValueType.Text, "Flow_MouseWindowXy"), new("slowMove", ActionValueType.Boolean, "Flow_MouseSlow", "false"), new("extAction", ActionValueType.Text, "Flow_MouseAfter", "none"),
        new("restoreMousePos", ActionValueType.Boolean, "Flow_MouseReturn", "false"), new("stopIfFail", ActionValueType.Boolean, "Flow_StopIfFail", "true")
    ], [new("mouseLocation", ActionValueType.Text, "Flow_MouseXy"), new("mouseX", ActionValueType.Integer, "Flow_MouseX"),
        new("mouseY", ActionValueType.Integer, "Flow_MouseY"), new("cursorType", ActionValueType.Text, "Flow_MouseCursor")]);
    public static string Mode(string value) => Modes.Contains(value) ? value : throw ActionModules.Invalid("type");
    public static string After(string value) => value is "none" or "left" or "leftDbClick" or "right" or "middle" ? value : throw ActionModules.Invalid("extAction");
    public static string Button(string value) => value is "left" or "right" or "middle" or "x1" or "x2" ? value : throw ActionModules.Invalid("btn");
    public static bool WindowMode(string mode) => mode is "toWinTL" or "toWinTR" or "toWinBL" or "toWinBR" or "toWinCenter" or "moveToWinXy";
    private static string? FixedMode(ActionProgramStep step)
    {
        var binding = step.Inputs.GetValueOrDefault("type"); string value = binding?.Value ?? "restore";
        return (binding == null || binding.Variable.Length == 0) && Modes.Contains(value) ? value : null;
    }
    public static bool Uses(string mode, string key, bool output = false) => output
        ? key == "cursorType" ? mode == "getMouseCurrentPosition" : mode is "getMouseCurrentPosition" or "getMouseOriginPosition"
        : key switch {
            "btn" => mode is "click" or "dbclick" or "down" or "up",
            "hWnd" => WindowMode(mode), "xyForWin" => mode == "moveToWinXy",
            "x" or "y" => mode is "move" or "moveTo" or "scroll" || WindowMode(mode) && mode != "moveToWinXy", "xy" => mode == "moveToXy",
            "slowMove" or "extAction" => mode is "restore" or "move" or "moveTo" or "moveToXy" || WindowMode(mode),
            "restoreMousePos" => mode is "move" or "moveTo" or "moveToXy" || WindowMode(mode), _ => true,
        };
    public static bool UsesInput(ActionProgramStep step, string key) => step.Module != Key || FixedMode(step) is not { } mode || Uses(mode, key);
    public static bool UsesOutput(ActionProgramStep step, string key) => step.Module != Key || FixedMode(step) is not { } mode || Uses(mode, key, true);
    public static (string Key, string Label)[] Choices(string key) => key == "type" ? Modes.Select(m => (m, "Flow_Mouse_" + m)).ToArray()
        : key == "extAction" ? [("none", "Ed_OnYes_None"), ("left", "Mouse_leftClick"), ("leftDbClick", "Mouse_doubleClick"), ("right", "Mouse_rightClick"), ("middle", "Mouse_middleClick")]
        : key == "btn" ? new[] { "left", "right", "middle", "x1", "x2" }.Select(b => (b, "Flow_MouseButton_" + b)).ToArray() : [];
    public static ActionMouseCoordinate[] Coordinates(string value)
    {
        var fields = value.Split(','); if (fields.Length != 2) throw ActionModules.Invalid("xy");
        return fields.Select(field => {
            string text = field.Trim(); bool percent = text.EndsWith('%'); if (percent) text = text[..^1].Trim();
            if (!double.TryParse(text, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out double number) || !double.IsFinite(number)) throw ActionModules.Invalid("xy");
            return new ActionMouseCoordinate(number, percent);
        }).ToArray();
    }
    public static ActionMousePoint Absolute(ActionMouseCoordinate[] coordinates, ActionMousePoint primarySize)
    {
        if (coordinates.Length != 2 || primarySize.X <= 0 || primarySize.Y <= 0) throw ActionModules.Invalid("xy");
        int Value(int i, int length) => checked((int)Math.Round(coordinates[i].Percent ? coordinates[i].Value * length / 100 : coordinates[i].Value, MidpointRounding.AwayFromZero));
        return new(Value(0, primarySize.X), Value(1, primarySize.Y));
    }
    public static ActionMousePoint WindowPoint(ActionMouseRequest request, ActionWindowRect rect)
    {
        if (!WindowMode(request.Type)) throw ActionModules.Invalid("type");
        if (rect.Width < 0 || rect.Height < 0) throw ActionModules.Invalid("hWnd");
        double x, y;
        if (request.Type == "moveToWinXy") {
            var values = Coordinates(request.WindowXy);
            x = rect.Left + (values[0].Percent ? rect.Width * values[0].Value / 100 : values[0].Value);
            y = rect.Top + (values[1].Percent ? rect.Height * values[1].Value / 100 : values[1].Value);
        }
        else {
            x = request.Type is "toWinTR" or "toWinBR" ? rect.Right : request.Type == "toWinCenter" ? rect.Left + rect.Width / 2d : rect.Left;
            y = request.Type is "toWinBL" or "toWinBR" ? rect.Bottom : request.Type == "toWinCenter" ? rect.Top + rect.Height / 2d : rect.Top;
            x += request.X; y += request.Y;
        }
        return new(checked((int)Math.Round(x, MidpointRounding.AwayFromZero)), checked((int)Math.Round(y, MidpointRounding.AwayFromZero)));
    }
    public static ActionModuleResult Execute(ActionMouseRequest request, ActionMousePoint? origin, Func<IActionMouse>? create,
        Func<int, bool> wait, Func<bool> cancelled)
    {
        void Check() { if (cancelled()) throw new OperationCanceledException(); }
        Dictionary<string, object> Position(ActionMousePoint point) => new() {
            ["mouseLocation"] = point.X.ToString(CultureInfo.InvariantCulture) + "," + point.Y.ToString(CultureInfo.InvariantCulture),
            ["mouseX"] = (long)point.X, ["mouseY"] = (long)point.Y,
        };
        Check();
        try {
            Mode(request.Type);
            if (request.Type is "restore" or "getMouseOriginPosition" && origin == null) throw new InvalidOperationException(Strings.Get("Flow_MouseNoOrigin"));
            if (request.Type == "getMouseOriginPosition") return new(true, Position(origin!.Value));
            if (Uses(request.Type, "extAction")) After(request.ExtAction);
            var api = create?.Invoke() ?? throw new InvalidOperationException(Strings.Get("Flow_OpUnavailable")); Check();
            if (request.Type is "ctrlDown" or "ctrlUp" or "shiftDown" or "shiftUp") {
                api.Modifier(request.Type.StartsWith("ctrl", StringComparison.Ordinal) ? (ushort)0x11 : (ushort)0x10, request.Type.EndsWith("Down", StringComparison.Ordinal));
                Check(); return new(true, new());
            }
            if (request.Type is "click" or "dbclick" or "down" or "up" or "scroll")
            {
                if (request.Type == "scroll") api.Scroll(request.X, request.Y);
                else if (request.Type is "click" or "dbclick") api.Click(Button(request.Button), request.Type == "dbclick" ? 2 : 1);
                else api.Button(Button(request.Button), request.Type == "down");
                Check(); return new(true, new());
            }
            var before = api.Current(); Check();
            if (request.Type == "getMouseCurrentPosition") {
                var outputs = Position(before.Position); outputs["cursorType"] = before.CursorType; return new(true, outputs);
            }
            var target = request.Type switch {
                "restore" => origin!.Value,
                "move" => new ActionMousePoint(checked((int)(before.Position.X + request.X)), checked((int)(before.Position.Y + request.Y))),
                "moveTo" => new ActionMousePoint(checked((int)request.X), checked((int)request.Y)),
                "moveToXy" => Absolute(Coordinates(request.Xy), api.PrimarySize()),
                _ when WindowMode(request.Type) => WindowPoint(request, api.Window(request.Handle)),
                _ => throw ActionModules.Invalid("type"),
            };
            void Move(ActionMousePoint to, bool slow)
            {
                var from = before.Position;
                // The target defines gradual movement, not its timing; keep the local path bounded and cancellable.
                int count = slow ? 12 : 1;
                for (int i = 1; i <= count; i++) {
                    Check();
                    api.Move(new(checked((int)Math.Round(from.X + ((double)to.X - from.X) * i / count)), checked((int)Math.Round(from.Y + ((double)to.Y - from.Y) * i / count))));
                    Check(); if (i < count && !wait(10)) throw new OperationCanceledException();
                }
            }
            Move(target, request.SlowMove); Check();
            if (request.ExtAction != "none") api.Click(request.ExtAction == "leftDbClick" ? "left" : request.ExtAction, request.ExtAction == "leftDbClick" ? 2 : 1);
            Check();
            if (request.RestoreMousePos && Uses(request.Type, "restoreMousePos")) { api.Move(before.Position); Check(); }
            return new(true, new());
        }
        catch (OperationCanceledException) { throw; }
        catch (ActionKeyInputCleanupException) { throw; }
        catch (Exception ex) { return new(false, new(), Strings.Get("Kind_mouse") + ": " + ex.Message); }
    }
}
