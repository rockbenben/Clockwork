using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Clockwork.Core;
using Clockwork.I18n;
using Clockwork.Native;
using Button = System.Windows.Controls.Button;
using Brush = System.Windows.Media.Brush;
using Color = System.Windows.Media.Color;
using ColorConverter = System.Windows.Media.ColorConverter;

namespace Clockwork.Views;

public partial class ActionNotificationWindow : Window
{
    [DllImport("user32.dll")] private static extern int SetWindowLong(nint window, int index, int value);
    [DllImport("user32.dll")] private static extern bool MoveWindow(nint window, int x, int y, int width, int height, bool repaint);
    private readonly Func<ActionNotificationCommand, Task> _execute;
    private readonly DispatcherTimer _timer;
    private ActionNotificationRequest _request;
    private bool _executing, _closed;
    private int _revision;
    internal event Action<Exception>? DeferredFailure;
    internal int Count { get; private set; } = 1;
    internal ActionNotificationRequest Request => _request;
    internal int DurationMilliseconds { get; private set; }
    internal DateTime IssuedAt { get; private set; }
    internal string ResolvedPlacement { get; set; } = "FixedBottomCenter";
    internal ActionNotificationSnapshot Snapshot() => ActionNotificationSnapshot.Capture(_request, IssuedAt, DurationMilliseconds, ResolvedPlacement, Count);
    internal event Action? LayoutChanged;

    public ActionNotificationWindow(ActionNotificationRequest request, Action<ActionNotificationCommand> execute, int milliseconds, DateTime? issuedAt = null, int count = 1)
        : this(request, command => { execute(command); return Task.CompletedTask; }, milliseconds, issuedAt, count) { }
    internal ActionNotificationWindow(ActionNotificationRequest request, Func<ActionNotificationCommand, Task> execute, int milliseconds, DateTime? issuedAt = null, int count = 1)
    {
        _request = request; _execute = execute; InitializeComponent(); WindowSizing.FitToWorkArea(this, 24); DarkWindow.Apply(this);
        _timer = new DispatcherTimer(DispatcherPriority.Background, Dispatcher) { Interval = TimeSpan.FromSeconds(1) };
        _timer.Tick += (_, _) => { if (!_closed) Close(); };
        SourceInitialized += (_, _) => {
            nint handle = new WindowInteropHelper(this).Handle;
            SetWindowLong(handle, -20, Win32.GetWindowLong(handle, -20) | 0x08000000);
            HwndSource.FromHwnd(handle)?.AddHook(NoActivate);
        };
        SizeChanged += (_, _) => { LimitBody(); LayoutChanged?.Invoke(); };
        // Once WPF applies the new DPI, the center refits the stack using the monitor's work area.
        DpiChanged += (_, _) => Dispatcher.BeginInvoke(() =>
        {
            if (_closed) return;
            LimitBody();
            LayoutChanged?.Invoke();
        }, DispatcherPriority.Loaded);
        Closed += (_, _) => { _closed = true; _timer.Stop(); };
        Update(request, milliseconds, false, issuedAt, count);
    }
    internal void Update(ActionNotificationRequest request, int milliseconds, bool count, DateTime? issuedAt = null, int? restoredCount = null)
    {
        _revision++; _request = request; Count = restoredCount ?? (count ? checked(Count + 1) : 1); IssuedAt = issuedAt ?? DateTime.Now;
        Heading.Text = request.Title + (Count > 1 ? " ×" + Count : "");
        Header.Visibility = request.Title.Length > 0 || Count > 1 ? Visibility.Visible : Visibility.Collapsed;
        TimeText.Text = IssuedAt.ToString("HH:mm"); TimeText.Visibility = request.ShowTime && request.Title.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        MessageText.Text = ActionNotification.VisibleMessage(request.Message, request.MaxLines);
        ErrorText.Text = "";
        CardBorder.BorderBrush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(request.Type switch {
            "Success" => "#4CAF50", "Warning" => "#E5A84B", "Error" => "#E16767", _ => "#63A3D8" }));
        Buttons.Children.Clear(); Buttons.Visibility = request.Click.Buttons.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        foreach (var item in request.Click.Buttons)
        {
            var button = new Button { Content = item.Title, Margin = new Thickness(6,0,0,0), Style = (Style)FindResource("DialogButton"), MaxWidth = 300 };
            button.Click += (_, _) => Execute([item.Command]); Buttons.Children.Add(button);
        }
        System.Windows.Automation.AutomationProperties.SetName(MessageText, request.Message);
        DurationMilliseconds = milliseconds; _timer.Stop();
        if (milliseconds > 0) { _timer.Interval = TimeSpan.FromMilliseconds(milliseconds); if (IsLoaded && !_executing) _timer.Start(); }
        LimitBody();
    }
    internal void StartTimer() { if (!_executing && DurationMilliseconds > 0) _timer.Start(); }
    private void LimitBody()
    {
        foreach (Button button in Buttons.Children) button.MaxWidth = Math.Max(40, ActualWidth - 44);
        MessageScroll.MaxHeight = Math.Max(32, MaxHeight - (Header.Visibility == Visibility.Visible ? 52 : 0)
            - (Buttons.Visibility == Visibility.Visible ? Math.Max(52, Buttons.ActualHeight + 20) : 0) - 36);
    }
    internal void SeedMonitor(System.Drawing.Rectangle work)
        => MoveWindow(new WindowInteropHelper(this).EnsureHandle(), work.Left + 12, work.Top + 12, 380, 160, false);
    internal void Fit(System.Drawing.Rectangle work, int maxPixels)
    {
        var dpi = VisualTreeHelper.GetDpi(this);
        MaxWidth = Math.Max(80, work.Width / dpi.DpiScaleX - 24); if (MinWidth > MaxWidth) MinWidth = MaxWidth;
        Width = Math.Min(380, MaxWidth); MaxHeight = Math.Max(80, Math.Min(maxPixels, work.Height - 24) / dpi.DpiScaleY); LimitBody();
    }
    internal static System.Drawing.Point Position(System.Drawing.Rectangle work, System.Drawing.Size size, string placement, int offset)
    {
        int x = placement.EndsWith("Left", StringComparison.Ordinal) ? work.Left + 12
            : placement.EndsWith("Right", StringComparison.Ordinal) ? work.Right - size.Width - 12 : work.Left + (work.Width - size.Width) / 2;
        int y = placement.StartsWith("Top", StringComparison.Ordinal) ? work.Top + 12 + offset : work.Bottom - size.Height - 12 - offset;
        return new(Math.Clamp(x, work.Left, Math.Max(work.Left, work.Right - size.Width)), Math.Clamp(y, work.Top, Math.Max(work.Top, work.Bottom - size.Height)));
    }
    internal void Place(System.Drawing.Rectangle work, string placement, int offset)
    {
        var dpi = VisualTreeHelper.GetDpi(this); var size = new System.Drawing.Size((int)Math.Ceiling(ActualWidth * dpi.DpiScaleX), (int)Math.Ceiling(ActualHeight * dpi.DpiScaleY));
        var point = Position(work, size, placement, offset);
        MoveWindow(new WindowInteropHelper(this).Handle, point.X, point.Y, size.Width, size.Height, true);
    }
    private void Dismiss(object sender, RoutedEventArgs e) { e.Handled = true; Close(); }
    private void CardClick(object sender, MouseButtonEventArgs e)
    {
        for (DependencyObject? node = e.OriginalSource as DependencyObject; node != null; node = node is Visual ? VisualTreeHelper.GetParent(node) : LogicalTreeHelper.GetParent(node))
            if (node is System.Windows.Controls.Primitives.ScrollBar or Button) return;
        e.Handled = true; if (_request.Click.Buttons.Count == 0) Execute(_request.Click.Card);
    }
    private static nint NoActivate(nint hwnd, int message, nint wparam, nint lparam, ref bool handled)
    { if (message == 0x21) { handled = true; return 3; } return 0; }
    internal void Execute(IReadOnlyList<ActionNotificationCommand> commands) => _ = ExecuteAsync(commands);
    internal async Task ExecuteAsync(IReadOnlyList<ActionNotificationCommand> commands)
    {
        if (_executing || _closed || commands.Count == 0) return;
        _executing = true;
        int revision = _revision; Buttons.IsEnabled = false;
        _timer.Stop();
        try { foreach (var command in commands) await _execute(command); if (!_closed && revision == _revision) Close(); }
        catch (Exception error)
        {
            if (!_closed && revision == _revision) { _timer.Stop(); ErrorText.Text = error is OperationCanceledException ? Strings.Get("Run_Cancelled") : error.Message; }
            else if (error is not OperationCanceledException) {
                try { DeferredFailure?.Invoke(error); } catch (Exception observer) { System.Diagnostics.Trace.TraceError(observer.ToString()); }
            }
        }
        finally { _executing = false; if (!_closed) { Buttons.IsEnabled = true; if (revision != _revision) StartTimer(); } }
    }
}
