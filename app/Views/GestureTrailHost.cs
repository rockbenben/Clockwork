using System.Windows.Threading;
using Clockwork.Core;
using Clockwork.Native;
using Application = System.Windows.Application;
using Brush = System.Windows.Media.Brush;
using FontFamily = System.Windows.Media.FontFamily;

namespace Clockwork.Views;

// Layered window placement can block inside Windows. Own the window and its timers
// on a separate STA so the tray, settings and action dispatcher stay responsive.
internal sealed class GestureTrailHost : IDisposable
{
    private const long MaxFeedbackAgeMs = 1000;
    private readonly object _gate = new();
    private readonly Queue<Action<GestureTrailWindow>> _startup = new();
    private readonly Action<string> _log;
    private Dispatcher? _dispatcher;
    private GestureTrailWindow? _window;
    private PendingPoint? _pendingPoint;
    private bool _closed;
    private bool _startOfStroke = true;
    private int _pending;
    private int _visible;
    private int _wasVisible;

    private sealed class PendingPoint
    {
        public (int X, int Y, bool Armed, GestureMatch? Hit, long At) Sample;
    }

    public GestureTrailHost(Action<string> log) : this(CaptureWindowFactory(), log) { }

    internal GestureTrailHost(Func<GestureTrailWindow> createWindow, Action<string> log)
    {
        _log = log;
        var thread = new Thread(() => Run(createWindow))
        { IsBackground = true, Name = "Clockwork.GestureTrail" };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
    }

    private static Func<GestureTrailWindow> CaptureWindowFactory()
    {
        // Snapshot resources on the application's dispatcher. Only a frozen
        // brush and font names cross to the overlay dispatcher.
        var app = Application.Current;
        var brush = (app.TryFindResource("BrushAccentText") as Brush)?.CloneCurrentValue();
        if (brush?.CanFreeze == true) brush.Freeze();
        else brush = null;
        string? monoFont = (app.TryFindResource("FontMono") as FontFamily)?.Source;
        string? bodyFont = (app.TryFindResource("FontBody") as FontFamily)?.Source;
        return () =>
        {
            // A ghost of a full-screen click-through window can intercept
            // clicks while the real window is blocked in Windows.
            Win32.DisableWindowGhosting();
            return new GestureTrailWindow(brush,
                monoFont == null ? null : new FontFamily(monoFont),
                bodyFont == null ? null : new FontFamily(bodyFont)) { Style = null };
        };
    }

    public bool IsBusy => Volatile.Read(ref _pending) != 0 || Volatile.Read(ref _visible) != 0;

    public bool TakeWasVisible() =>
        (Interlocked.Exchange(ref _wasVisible, 0) | Volatile.Read(ref _visible)) != 0;

    private void Run(Func<GestureTrailWindow> createWindow)
    {
        try
        {
            var dispatcher = Dispatcher.CurrentDispatcher;
            // A close or shutdown can race startup. Publish the dispatcher
            // only after the window can accept work.
            lock (_gate) { if (_closed) return; }
            var window = createWindow();
            _window = window;
            dispatcher.ShutdownStarted += (_, _) => window.Close();
            window.IsVisibleChanged += (_, _) =>
            {
                bool visible = window.IsVisible;
                Volatile.Write(ref _visible, visible ? 1 : 0);
                if (visible) Interlocked.Exchange(ref _wasVisible, 1);
            };
            lock (_gate)
            {
                _dispatcher = dispatcher;
                if (_closed) dispatcher.BeginInvokeShutdown(DispatcherPriority.Send);
                else while (_startup.TryDequeue(out var work)) Schedule(work);
            }
            Dispatcher.Run();
        }
        catch (Exception ex)
        {
            _log($"gesture trail dispatcher failed: {ex}");
        }
        finally
        {
            lock (_gate)
            {
                _closed = true;
                _startup.Clear();
                _pendingPoint = null;
                _dispatcher = null;
                Volatile.Write(ref _pending, 0);
                Volatile.Write(ref _visible, 0);
            }
        }
    }

    // Caller holds _gate. The lock only protects publishing work, and is
    // released before every operation that can touch the window.
    private void Enqueue(Action<GestureTrailWindow> work)
    {
        Interlocked.Increment(ref _pending);
        if (_dispatcher == null) _startup.Enqueue(work);
        else Schedule(work);
    }

    private void Schedule(Action<GestureTrailWindow> work)
    {
        _dispatcher!.InvokeAsync(() =>
        {
            try
            {
                lock (_gate) { if (_closed) return; }
                work(_window!);
            }
            catch (Exception ex) { _log($"gesture trail update failed: {ex}"); }
            finally { Interlocked.Decrement(ref _pending); }
        }, DispatcherPriority.Normal);
    }

    public void Point(int x, int y, bool armed, GestureMatch? hit)
    {
        lock (_gate)
        {
            if (_closed) return;
            long at = Environment.TickCount64;
            if (_pendingPoint != null)
            {
                _pendingPoint.Sample = (x, y, armed, hit, at);
                return;
            }
            var next = new PendingPoint { Sample = (x, y, armed, hit, at) };
            // Retain the first sample so a fast cross-monitor stroke is
            // still placed on its starting display.
            if (!_startOfStroke) _pendingPoint = next;
            _startOfStroke = false;
            Enqueue(window =>
            {
                (int X, int Y, bool Armed, GestureMatch? Hit, long At) latest;
                lock (_gate)
                {
                    if (ReferenceEquals(_pendingPoint, next)) _pendingPoint = null;
                    latest = next.Sample;
                }
                if (Environment.TickCount64 - latest.At > MaxFeedbackAgeMs) return;
                long t0 = UiStallWatch.Begin();
                try { window.Point(latest.X, latest.Y, latest.Armed, latest.Hit); }
                finally { UiStallWatch.End("trail-point", t0); }
            });
        }
    }

    private void Post(Action<GestureTrailWindow> work, bool endsStroke = false)
    {
        lock (_gate)
        {
            if (_closed) return;
            // A point may only replace another point within the same stroke.
            _pendingPoint = null;
            if (endsStroke) _startOfStroke = true;
            Enqueue(work);
        }
    }

    public void ApplyLook(string? width, string? style, bool fade, bool showLabel) =>
        Post(window =>
        {
            window.ApplyLook(width, style, fade);
            window.ShowActionLabel(showLabel);
        });

    public void Finish() => Post(window =>
    {
        long t0 = UiStallWatch.Begin();
        try { window.Finish(); }
        finally { UiStallWatch.End("trail-finish", t0); }
    }, endsStroke: true);

    public void Note(string text)
    {
        long at = Environment.TickCount64;
        Post(window =>
        {
            if (Environment.TickCount64 - at <= MaxFeedbackAgeMs) window.Note(text);
        });
    }

    public void Dispose()
    {
        lock (_gate)
        {
            _closed = true;
            _startup.Clear();
            _pendingPoint = null;
            _dispatcher?.BeginInvokeShutdown(DispatcherPriority.Send);
        }
    }
}
