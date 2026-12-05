using Clockwork.Core;
using Clockwork.I18n;

namespace Clockwork.Native;

internal readonly record struct WindowEdgePoint(int X, int Y);
internal sealed record WindowEdgeMonitor(long Id, ActionWindowRect Bounds, ActionWindowRect Work);
internal sealed record WindowEdgeSnapshot(ActionWindowRect Bounds, ActionWindowRect Frame, WindowEdgeMonitor Monitor)
{
    internal ActionWindowRect NormalBounds { get; init; } = Bounds;
    internal IReadOnlyList<WindowEdgeMonitor> Monitors { get; init; } = [Monitor];
    internal uint Dpi { get; init; } = 96;
    internal WindowEdgePoint? Cursor { get; init; }
    internal bool Visible { get; init; } = true;
    internal bool Minimized { get; init; } internal bool Maximized { get; init; } internal bool Fullscreen { get; init; }
    internal bool Dragging { get; init; } internal bool Topmost { get; init; }
    internal bool Foreground { get; init; }
    internal bool Supported { get; init; } = true;
}
internal interface IWindowEdgeSession
{
    WindowEdgeSnapshot? Read(ActionWindowRect? shownHint);
    void Remember(ActionWindowRect shown, bool hidden);
    void Move(ActionWindowRect bounds, WindowEdgeSnapshot snapshot, ActionWindowRect? clip);
    void Visual(bool docked, ActionWindowBorder border);
    bool Restored(WindowEdgeSnapshot snapshot);
    void Release(bool restored);
}
internal interface IWindowEdgeFactory
{
    bool HasOwner(long handle);
    IWindowEdgeSession Open(long handle);
}

internal sealed class WindowEdgeController
{
    private readonly IWindowEdgeSession _session;
    private ActionWindowEdgeOptions _options;
    private ActionWindowRect _last, _frame;
    private ActionWindowRect? _pending;
    private long _pendingAt, _dockAt;
    private bool _pendingHidden, _hidden, _wasDragging, _paused, _restoreStarted, _refresh;
    private bool _wasForeground;
    private long? _leftAt;
    internal ActionWindowRect Shown { get; private set; }
    internal string? Dock { get; private set; }
    internal bool Stopping { get; private set; }
    internal bool Done { get; private set; }
    internal bool Hidden => _hidden;
    internal WindowEdgeController(IWindowEdgeSession session, ActionWindowEdgeOptions options)
    {
        _session = session; _options = options;
        var first = session.Read(null) ?? throw new InvalidOperationException(Strings.Get("Flow_OpLost"));
        if (!first.Supported || first.Minimized || first.Fullscreen) throw new InvalidOperationException(Strings.Get("Flow_EdgeUnsupported"));
        Shown = first.Maximized ? first.NormalBounds : first.Bounds; _last = first.Bounds; _frame = first.Frame;
        _wasForeground = first.Foreground;
        session.Remember(Shown, false);
    }
    internal void Update(ActionWindowEdgeOptions options)
    {
        bool changed = _options.Edge != options.Edge || _options.RevealDip != options.RevealDip || _options.DelayMs != options.DelayMs || _options.Border != options.Border;
        _options = options; _refresh |= changed;
    }
    internal void Stop() { Stopping = true; }
    internal void Tick(long now)
    {
        if (Done) return;
        var s = _session.Read(_hidden || _pending != null ? Shown : null);
        if (s == null) { Done = true; return; }
        bool activated = s.Foreground && !_wasForeground; _wasForeground = s.Foreground;
        if (!s.Supported) Stopping = true;
        if (Stopping && !_restoreStarted) {
            _restoreStarted = true; _pendingAt = now;
            if (_hidden || _pendingHidden) Queue(Clamp(Shown, s.Monitor.Work), false, s, now);
            _session.Visual(false, _options.Border);
        }
        if (!Stopping && _pendingHidden && (!s.Visible || s.Minimized || s.Maximized || s.Fullscreen || s.Cursor == null)) {
            if (s.Fullscreen) { Shown = s.Bounds; _frame = s.Frame; Dock = null; }
            Queue(Clamp(Shown, s.Monitor.Work), false, s, now); _session.Visual(false, _options.Border); _paused = true;
        }
        if (!Stopping && _pendingHidden && activated) Queue(Shown, false, s, now);
        if (_pending is { } expected) {
            var actual = s.Minimized || s.Maximized ? s.NormalBounds : s.Bounds;
            bool draggedVisible = !_pendingHidden && s.Dragging && Math.Min(s.Frame.Right, s.Monitor.Work.Right) - (long)Math.Max(s.Frame.Left, s.Monitor.Work.Left) > Pixels(_options.RevealDip * 2, s.Dpi)
                && Math.Min(s.Frame.Bottom, s.Monitor.Work.Bottom) - (long)Math.Max(s.Frame.Top, s.Monitor.Work.Top) > Pixels(_options.RevealDip * 2, s.Dpi);
            if (Near(actual, expected) || draggedVisible) {
                _pending = null; _hidden = _pendingHidden; _pendingHidden = false;
                if (!_hidden) { Shown = s.Minimized || s.Maximized ? expected : s.Bounds; _frame = s.Frame; _session.Remember(Shown, false); }
                _last = s.Bounds;
            }
            else if (now - _pendingAt >= 2000) { _restoreStarted = false; throw new InvalidOperationException(Strings.Get("Flow_EdgePending")); }
            else return;
        }
        if (Stopping) {
            _session.Visual(false, _options.Border); Done = _session.Restored(s);
            if (!Done && now - _pendingAt >= 2000) throw new InvalidOperationException(Strings.Get("Flow_EdgePending"));
            return;
        }
        bool paused = !s.Visible || s.Maximized || s.Minimized || s.Fullscreen || s.Cursor == null;
        if (paused || _refresh) {
            if (_hidden) Queue(Clamp(Shown, s.Monitor.Work), false, s, now);
            _session.Visual(false, _options.Border); _paused = true; _leftAt = null;
            if (_refresh) { Dock = null; _refresh = false; }
            _last = s.Bounds; return;
        }
        if (_paused) {
            _paused = false; _last = s.Bounds; Shown = s.Bounds; _frame = s.Frame; _session.Remember(Shown, false);
            if (Dock != null) { _session.Visual(true, _options.Border); _dockAt = now; }
        }
        if (s.Dragging) {
            if (_hidden) Queue(Clamp(Shown, s.Monitor.Work), false, s, now);
            _session.Visual(false, _options.Border); Dock = null; _wasDragging = true; _last = s.Bounds; _leftAt = null; return;
        }
        if (_hidden) {
            // A display/layout change wakes the window before adopting a new coordinate system.
            if (!Near(s.Monitor.Work, _dockedWork) || s.Dpi != _dockedDpi) { Queue(Clamp(Shown, s.Monitor.Work), false, s, now); Dock = null; _session.Visual(false, _options.Border); }
            else if (activated || Inside(Strip(_frame, s.Monitor.Work, Dock!, Pixels(_options.RevealDip, s.Dpi)), s.Cursor!.Value, Pixels(2, s.Dpi))) Queue(Shown, false, s, now);
            return;
        }
        bool moved = !Near(s.Bounds, _last);
        if (moved) { _session.Visual(false, _options.Border); Dock = null; }
        if (Dock == null) {
            if (moved || _wasDragging) {
                Dock = FindEdge(s.Frame, s.Monitor, s.Monitors, _options.Edge, Pixels(8, s.Dpi));
                if (Dock != null) {
                    _dockedWork = s.Monitor.Work; _dockedDpi = s.Dpi; Shown = s.Bounds; _frame = s.Frame;
                    _session.Remember(Shown, false); _session.Visual(true, _options.Border); _dockAt = now;
                }
            }
            _wasDragging = false; _last = s.Bounds; return;
        }
        if (!s.Topmost) {
            if (now - _dockAt >= 2000) throw new InvalidOperationException(Strings.Get("Flow_EdgePending"));
            return;
        }
        if (Inside(s.Frame, s.Cursor!.Value, 0)) _leftAt = null;
        else _leftAt ??= now;
        if (_leftAt is { } left && now - left >= _options.DelayMs) Queue(Hide(Shown, _frame, s.Monitor.Work, Dock, Pixels(_options.RevealDip, s.Dpi)), true, s, now);
        _last = s.Bounds;
    }
    private ActionWindowRect _dockedWork = new(0, 0, 0, 0);
    private uint _dockedDpi;
    private void Queue(ActionWindowRect rect, bool hidden, WindowEdgeSnapshot state, long now)
    {
        _session.Remember(Shown, true); _session.Move(rect, state, hidden ? Strip(_frame, state.Monitor.Work, Dock!, Pixels(_options.RevealDip, state.Dpi)) : null); _pending = rect; _pendingHidden = hidden; _pendingAt = now; _leftAt = null;
    }
    internal static int Pixels(int dip, uint dpi) => Math.Max(1, checked((int)Math.Round(dip * dpi / 96d, MidpointRounding.AwayFromZero)));
    internal static bool Near(ActionWindowRect a, ActionWindowRect b) => Math.Abs((long)a.Left - b.Left) <= 1 && Math.Abs((long)a.Top - b.Top) <= 1 && Math.Abs((long)a.Right - b.Right) <= 1 && Math.Abs((long)a.Bottom - b.Bottom) <= 1;
    private static bool Inside(ActionWindowRect r, WindowEdgePoint p, int margin) => p.X >= (long)r.Left - margin && p.X < (long)r.Right + margin && p.Y >= (long)r.Top - margin && p.Y < (long)r.Bottom + margin;
    internal static string? FindEdge(ActionWindowRect frame, WindowEdgeMonitor monitor, IReadOnlyList<WindowEdgeMonitor> monitors, string edge, int tolerance)
    {
        var work = monitor.Work;
        foreach (string side in edge == "auto" ? new[] { "left", "top", "right", "bottom" } : new[] { edge }) {
            bool near = side switch { "left" => Math.Abs((long)frame.Left - work.Left) <= tolerance, "top" => Math.Abs((long)frame.Top - work.Top) <= tolerance,
                "right" => Math.Abs((long)frame.Right - work.Right) <= tolerance, "bottom" => Math.Abs((long)frame.Bottom - work.Bottom) <= tolerance, _ => false };
            if (!near || (side is "left" or "right" ? frame.Bottom <= work.Top || frame.Top >= work.Bottom : frame.Right <= work.Left || frame.Left >= work.Right)) continue;
            bool neighbor = monitors.Any(m => m.Id != monitor.Id && side switch {
                "left" => m.Bounds.Left < work.Left && m.Bounds.Right >= monitor.Bounds.Left && m.Bounds.Bottom > frame.Top && m.Bounds.Top < frame.Bottom,
                "right" => m.Bounds.Right > work.Right && m.Bounds.Left <= monitor.Bounds.Right && m.Bounds.Bottom > frame.Top && m.Bounds.Top < frame.Bottom,
                "top" => m.Bounds.Top < work.Top && m.Bounds.Bottom >= monitor.Bounds.Top && m.Bounds.Right > frame.Left && m.Bounds.Left < frame.Right,
                _ => m.Bounds.Bottom > work.Bottom && m.Bounds.Top <= monitor.Bounds.Bottom && m.Bounds.Right > frame.Left && m.Bounds.Left < frame.Right });
            if (!neighbor) return side;
        }
        return null;
    }
    internal static ActionWindowRect Hide(ActionWindowRect bounds, ActionWindowRect frame, ActionWindowRect work, string edge, int reveal)
    {
        long dx = edge == "left" ? (long)work.Left + reveal - frame.Right : edge == "right" ? (long)work.Right - reveal - frame.Left : 0;
        long dy = edge == "top" ? (long)work.Top + reveal - frame.Bottom : edge == "bottom" ? (long)work.Bottom - reveal - frame.Top : 0;
        return Offset(bounds, dx, dy);
    }
    internal static ActionWindowRect Strip(ActionWindowRect shownFrame, ActionWindowRect work, string edge, int reveal) => edge switch {
        "left" => new(work.Left, Math.Max(work.Top, shownFrame.Top), checked(work.Left + reveal), Math.Min(work.Bottom, shownFrame.Bottom)),
        "right" => new(checked(work.Right - reveal), Math.Max(work.Top, shownFrame.Top), work.Right, Math.Min(work.Bottom, shownFrame.Bottom)),
        "top" => new(Math.Max(work.Left, shownFrame.Left), work.Top, Math.Min(work.Right, shownFrame.Right), checked(work.Top + reveal)),
        _ => new(Math.Max(work.Left, shownFrame.Left), checked(work.Bottom - reveal), Math.Min(work.Right, shownFrame.Right), work.Bottom) };
    internal static ActionWindowRect Clamp(ActionWindowRect bounds, ActionWindowRect work)
    {
        long x = Math.Clamp((long)bounds.Left, work.Left, Math.Max(work.Left, work.Right - bounds.Width));
        long y = Math.Clamp((long)bounds.Top, work.Top, Math.Max(work.Top, work.Bottom - bounds.Height));
        return Offset(bounds, x - bounds.Left, y - bounds.Top);
    }
    private static ActionWindowRect Offset(ActionWindowRect r, long x, long y) => new(checked((int)(r.Left + x)), checked((int)(r.Top + y)), checked((int)(r.Right + x)), checked((int)(r.Bottom + y)));
}
