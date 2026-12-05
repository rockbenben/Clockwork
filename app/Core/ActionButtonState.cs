namespace Clockwork.Core;

internal sealed record ActionBadge(string Text, string? Color, string? TextColor)
{
    public static ActionBadge? Parse(string? text, string? color, string? textColor)
    {
        if (string.IsNullOrEmpty(text)) return null;
        if (text.Length > 32) throw new ArgumentOutOfRangeException(nameof(text));
        if (text.IndexOfAny(['\r', '\n', '\v', '\f', '\u0085', '\u2028', '\u2029']) >= 0)
            throw new ArgumentException(nameof(text));
        if (!ActionButtonColor.IsValid(color) || !ActionButtonColor.IsValid(textColor)) throw new ArgumentException(nameof(color));
        return new(text, color, textColor);
    }
}

internal static class ActionButtonColor
{
    public static bool IsValid(string? value) => value == null || value.Length is 4 or 7 or 9 && value[0] == '#'
        && value.AsSpan(1).IndexOfAnyExcept("0123456789abcdefABCDEF") < 0;
}

internal sealed class ActionButtonState
{
    private readonly object _gate = new();
    private ActionBadge? _badge;
    private ActionOverlay? _overlay;
    private ActionScriptMenu? _contextMenu;
    public ActionBadge? Badge => Volatile.Read(ref _badge);
    public ActionOverlay? Overlay => Volatile.Read(ref _overlay);
    public ActionScriptMenu? ContextMenu => Volatile.Read(ref _contextMenu);
    public event Action? Changed;
    public void SetBadge(ActionBadge? badge)
    {
        lock (_gate)
        {
            if (_badge == badge) return;
            Volatile.Write(ref _badge, badge);
        }
        Changed?.Invoke();
    }
    internal Action? PublishOverlay(ActionOverlay? overlay)
    {
        lock (_gate)
        {
            if (_overlay == overlay) return null;
            Volatile.Write(ref _overlay, overlay);
            return Changed;
        }
    }
    public void SetOverlay(ActionOverlay? overlay) => PublishOverlay(overlay)?.Invoke();
    internal Action? PublishContextMenu(ActionScriptMenu? menu)
    {
        lock (_gate)
        {
            if (_contextMenu?.Definition == menu?.Definition) return null;
            Volatile.Write(ref _contextMenu, menu); return Changed;
        }
    }
}

internal sealed partial class ActionButtonStates
{
    private readonly object _gate = new();
    private readonly Dictionary<string, ActionButtonState> _states = new(StringComparer.Ordinal);
    public ActionButtonState For(string actionId)
    {
        lock (_gate)
        {
            if (!_states.TryGetValue(actionId, out var state)) _states.Add(actionId, state = new());
            return state;
        }
    }
}
