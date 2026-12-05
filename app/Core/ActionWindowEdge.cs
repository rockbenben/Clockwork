using Clockwork.I18n;

namespace Clockwork.Core;

public sealed record ActionWindowEdgeOptions(string Action, string Edge, int RevealDip, int DelayMs, ActionWindowBorder Border);
public interface IActionWindowEdgeControl { ActionModuleResult Configure(long handle, ActionWindowEdgeOptions options, Func<bool> cancelled); }
public static class ActionWindowEdge
{
    public static readonly string[] Actions = ["toggle", "enable", "disable"];
    public static readonly string[] Edges = ["auto", "left", "top", "right", "bottom"];
    public static string Action(string value) => Actions.Contains(value) ? value : throw ActionModules.Invalid("edgeAutoHideAction");
    public static string Edge(string value) => Edges.Contains(value) ? value : throw ActionModules.Invalid("edgeAutoHideEdge");
    public static int Reveal(long value) => value is >= 2 and <= 16 ? (int)value : throw ActionModules.Invalid("edgeAutoHideRevealDip");
    public static int Delay(long value) => value is >= 100 and <= 5000 ? (int)value : throw ActionModules.Invalid("edgeAutoHideDelayMs");
    public static ActionWindowBorder Border(string value) => ActionWindowOperations.ParseBorder(value.Trim().Length == 0 ? "#468FFC" : value);
    public static ActionModuleResult Result(bool success, bool enabled, string? error = null) => new(success, new() { ["isEdgeAutoHideEnabled"] = enabled }, error);
}
