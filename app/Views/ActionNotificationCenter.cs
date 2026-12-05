using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;
using Clockwork.Core;
using Clockwork.I18n;
using Clockwork.Native;

namespace Clockwork.Views;

internal sealed class ActionNotificationCenter : IDisposable
{
    private sealed class Entry(ActionNotificationWindow window, string key, string placement, System.Drawing.Rectangle work)
    {
        internal ActionNotificationWindow Window { get; } = window;
        internal string Key { get; } = key;
        internal string Placement { get; } = placement;
        internal System.Drawing.Rectangle Work { get; set; } = work;
    }
    private readonly List<Entry> _entries = [];
    private readonly Func<System.Drawing.Rectangle> _workArea;
    private readonly bool _placeWindows;
    private readonly Func<DateTime> _now;
    private readonly Action<Exception>? _reportFailure;
    private bool _reflowing, _queued, _disposed;
    internal IReadOnlyList<ActionNotificationWindow> Windows => _entries.Select(e => e.Window).ToArray();
    internal ActionNotificationCenter(bool placeWindows = true, Func<System.Drawing.Rectangle>? workArea = null, Func<DateTime>? now = null, Action<Exception>? reportFailure = null)
    {
        if (placeWindows && Win32.InTestHost) throw new InvalidOperationException("Notification tests require an explicit nonactivating center.");
        _reportFailure = reportFailure; _placeWindows = placeWindows; _now = now ?? (() => DateTime.Now); _workArea = workArea ?? (() => {
            var cursor = Win32.CursorPos(); return System.Windows.Forms.Screen.FromPoint(new(cursor.X,cursor.Y)).WorkingArea;
        });
    }
    internal ActionNotificationWindow? Show(ActionNotificationRequest request, string defaultPlacement, int defaultDuration, Action<ActionNotificationRequest,ActionNotificationCommand> execute)
        => ShowAsync(request, defaultPlacement, defaultDuration, (current, command) => { execute(current, command); return Task.CompletedTask; });
    internal ActionNotificationWindow? ShowAsync(ActionNotificationRequest request, string defaultPlacement, int defaultDuration, Func<ActionNotificationRequest,ActionNotificationCommand,Task> execute)
        => ShowCore(request, request.Placement == "BottomCenter" ? defaultPlacement : request.Placement,
            ActionNotification.Milliseconds(request, defaultDuration), execute, null);
    internal ActionNotificationWindow Replay(ActionNotificationSnapshot snapshot, Action<ActionNotificationRequest,ActionNotificationCommand> execute)
        => ReplayAsync(snapshot, (current, command) => { execute(current, command); return Task.CompletedTask; });
    internal ActionNotificationWindow ReplayAsync(ActionNotificationSnapshot snapshot, Func<ActionNotificationRequest,ActionNotificationCommand,Task> execute)
    {
        if (snapshot.DurationMs is < 0 or > 30000 || snapshot.Count < 1) throw ActionModules.Invalid("notification history");
        return ShowCore(snapshot.Request, snapshot.Placement, snapshot.DurationMs, execute, snapshot)!;
    }
    private ActionNotificationWindow? ShowCore(ActionNotificationRequest request, string placement, int milliseconds,
        Func<ActionNotificationRequest,ActionNotificationCommand,Task> execute, ActionNotificationSnapshot? replay)
    {
        if (_disposed) throw new ObjectDisposedException(nameof(ActionNotificationCenter));
        var (mode, key) = ActionNotification.Duplicate(request.Duplicate);
        var same = key.Length > 0 ? _entries.FirstOrDefault(e => e.Key == key) : null;
        if (same != null && mode == "ignore" && replay == null) return null;
        if (!ActionNotification.Placements.Contains(placement) || placement == "BottomCenter") throw ActionModules.Invalid("placement");
        if (same != null)
        {
            // A replacement keeps the original click handler's routing wrapper, but that wrapper reads this request.
            same.Window.Update(request, milliseconds, mode == "count", replay?.At ?? _now(), replay?.Count);
            Reflow(); return same.Window;
        }
        var work = _workArea(); if (work.Width < 80 || work.Height < 184) throw ActionModules.Invalid("work area");
        int count = _entries.Count(e => e.Work == work && e.Placement == placement);
        var dpi = _entries.FirstOrDefault(e => e.Work == work)?.Window is { } sample ? VisualTreeHelper.GetDpi(sample).DpiScaleY : 1;
        if (_entries.Count >= 32 || (count + 1) * (200 * dpi + 8) > work.Height - 16)
            throw new InvalidOperationException(Strings.Get("Flow_NotifyFull"));
        ActionNotificationWindow? window = null;
        window = new ActionNotificationWindow(request, (Func<ActionNotificationCommand,Task>)(command => execute(window!.Request, command)), milliseconds, replay?.At ?? _now(), replay?.Count ?? 1)
            { Left = -10000, Top = -10000, ResolvedPlacement = placement };
        window.DeferredFailure += error => _reportFailure?.Invoke(error);
        var entry = new Entry(window, key, placement, work); _entries.Add(entry);
        window.Closed += (_, _) => { _entries.Remove(entry); QueueReflow(window.Dispatcher); };
        window.LayoutChanged += () => QueueReflow(window.Dispatcher);
        try
        {
            if (_placeWindows) window.SeedMonitor(work);
            if ((count + 1) * (200 * VisualTreeHelper.GetDpi(window).DpiScaleY + 8) > work.Height - 16)
                throw new InvalidOperationException(Strings.Get("Flow_NotifyFull"));
            window.Fit(work, (work.Height - 24) / (count + 1)); window.Show(); window.UpdateLayout(); Reflow(); window.StartTimer();
            return window;
        }
        catch { window.Close(); throw; }
    }
    private void QueueReflow(Dispatcher dispatcher)
    {
        if (_disposed || _queued || _reflowing) return;
        _queued = true;
        dispatcher.BeginInvoke(() => { _queued = false; if (!_disposed) Reflow(); }, DispatcherPriority.Background);
    }
    private void Reflow()
    {
        if (_disposed || _reflowing) return;
        _reflowing = true;
        try
        {
            if (_placeWindows)
                foreach (var entry in _entries)
                    entry.Work = System.Windows.Forms.Screen.FromHandle(new System.Windows.Interop.WindowInteropHelper(entry.Window).Handle).WorkingArea;
            foreach (var group in _entries.GroupBy(e => (e.Work, e.Placement)).ToArray())
            {
                var entries = group.Reverse().ToArray(); int offset = 0;
                int height = Math.Max(80, (group.Key.Work.Height - 24 - (entries.Length - 1) * 8) / entries.Length);
                foreach (var entry in entries)
                {
                    entry.Window.Fit(entry.Work, height); entry.Window.UpdateLayout();
                    if (_placeWindows) entry.Window.Place(entry.Work, entry.Placement, offset);
                    offset += (int)Math.Ceiling(entry.Window.ActualHeight * VisualTreeHelper.GetDpi(entry.Window).DpiScaleY) + 8;
                }
            }
        }
        finally { _reflowing = false; }
    }
    public void Dispose()
    {
        if (_disposed) return; _disposed = true;
        foreach (var entry in _entries.ToArray()) entry.Window.Close();
        _entries.Clear();
    }
}
