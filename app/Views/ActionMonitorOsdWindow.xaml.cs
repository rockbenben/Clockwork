using System.Globalization;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Clockwork.Core;
using Clockwork.Native;
using Slider = System.Windows.Controls.Slider;
using Brush = System.Windows.Media.Brush;

namespace Clockwork.Views;

public partial class ActionMonitorOsdWindow : Window, App.INaturalWidthShot
{
    private sealed class Row(ActionMonitorOsdItem item, Slider slider, TextBlock value, TextBlock error)
    {
        internal ActionMonitorOsdItem Item = item;
        internal Slider Slider = slider;
        internal TextBlock Value = value, Error = error;
        internal double? Actual = item.Brightness, Desired;
        internal bool Writing;
        internal Task Worker = Task.CompletedTask;
    }
    private sealed record WriteResult(double? Value, string? Error = null);
    [DllImport("user32.dll")] private static extern bool MoveWindow(nint window, int x, int y, int width, int height, bool repaint);
    [DllImport("user32.dll")] private static extern int SetWindowLong(nint window, int index, int value);
    private readonly List<Row> _rows = [];
    private readonly Func<string, double, Func<bool>, double> _write;
    private readonly Action<string>? _lateError;
    private readonly ActionMonitorOsdRequest _request;
    private readonly ActionMonitorOsdIdle _idle;
    private readonly DispatcherTimer _timer;
    private readonly bool _place;
    private bool _rendering, _interacting, _fitting;
    private volatile bool _closed;
    internal Task WritesComplete => Task.WhenAll(_rows.Select(row => row.Worker));
    internal ActionMonitorOsdWindow(ActionMonitorOsdRequest request, Func<string, double, Func<bool>, double> write,
        bool placeWindow = true, Func<long>? clock = null, Action<string>? lateError = null)
    {
        if (placeWindow && Win32.InTestHost) throw new InvalidOperationException("OSD tests require an explicit offscreen window");
        _request = request; _write = write; _place = placeWindow; _lateError = lateError; _idle = new(clock ?? (() => Environment.TickCount64));
        InitializeComponent(); DarkWindow.Apply(this); WindowSizing.FitToWorkArea(this, 24); Topmost = placeWindow;
        _timer = new(DispatcherPriority.Background, Dispatcher) { Interval = TimeSpan.FromMilliseconds(100) }; _timer.Tick += (_, _) => TickIdle();
        SourceInitialized += (_, _) => { nint handle = new WindowInteropHelper(this).Handle; SetWindowLong(handle, -20, Win32.GetWindowLong(handle, -20) | 0x08000080); HwndSource.FromHwnd(handle)?.AddHook(NoActivate); };
        PreviewMouseDown += (_, _) => _idle.Touch(); PreviewMouseUp += (_, _) => _idle.Touch(); LostMouseCapture += (_, _) => Interaction(false);
        PreviewMouseWheel += (_, _) => _idle.Touch(); PreviewKeyDown += (_, _) => _idle.Touch();
        AddHandler(Thumb.DragStartedEvent, new DragStartedEventHandler((_, _) => Interaction(true)));
        AddHandler(Thumb.DragCompletedEvent, new DragCompletedEventHandler((_, _) => Interaction(false)));
        foreach (var item in request.Items) AddRow(item);
        Loaded += (_, _) => { Fit(); _idle.Touch(); _timer.Start(); };
        SizeChanged += (_, _) => { if (IsLoaded) Fit(); }; DpiChanged += (_, _) => Fit();
        Closed += (_, _) => { _closed = true; foreach (var row in _rows) row.Desired = null; _timer.Stop(); };
    }
    private void AddRow(ActionMonitorOsdItem item)
    {
        var panel = new StackPanel { Margin = new Thickness(0, 0, 0, 12) };
        panel.Children.Add(new TextBlock { Text = item.Device.Name + " · " + item.Device.LogicalName, TextWrapping = TextWrapping.Wrap, ToolTip = item.Device.Id });
        var value = new TextBlock { FlowDirection = System.Windows.FlowDirection.LeftToRight, HorizontalAlignment = System.Windows.HorizontalAlignment.Right };
        var error = new TextBlock { Text = item.Error, TextWrapping = TextWrapping.Wrap, Foreground = (Brush)FindResource("BrushDanger") };
        var slider = new Slider { Minimum = 0, Maximum = 100, Value = item.Brightness ?? 0, IsEnabled = item.Brightness != null, Tag = item.Device.Id, FlowDirection = System.Windows.FlowDirection.LeftToRight, Margin = new Thickness(0, 4, 0, 0) };
        System.Windows.Automation.AutomationProperties.SetName(slider, item.Device.Name);
        var row = new Row(item, slider, value, error); _rows.Add(row); Render(row);
        slider.ValueChanged += (_, _) => { if (!_rendering && !_closed) { row.Desired = slider.Value; _idle.Touch(); if (!row.Writing) row.Worker = Write(row); } };
        panel.Children.Add(value); panel.Children.Add(slider); panel.Children.Add(error); RowsPanel.Children.Add(panel);
    }
    private void Render(Row row)
    {
        row.Value.Text = row.Actual is { } actual ? actual.ToString("0.#", CultureInfo.CurrentCulture) + " %" : "—";
        if (row.Actual is { } current && row.Desired == null && !_interacting && !IsMouseCaptureWithin) { _rendering = true; try { row.Slider.Value = current; } finally { _rendering = false; } }
    }
    private async Task Write(Row row)
    {
        row.Writing = true;
        try {
            while (!_closed && row.Desired is { } requested) {
                row.Desired = null;
                var result = await Task.Run(() => {
                    try { return new WriteResult(_write(row.Item.Device.Id, requested, () => _closed)); }
                    catch (OperationCanceledException) when (_closed) { return new WriteResult(null); }
                    catch (Exception error) { return new WriteResult(null, error.Message); }
                });
                if (_closed) { if (result.Error != null) _lateError?.Invoke(result.Error); return; }
                if (result.Value is { } actual && double.IsFinite(actual) && actual is >= 0 and <= 100) { row.Actual = actual; row.Error.Text = ""; }
                else row.Error.Text = result.Error ?? I18n.Strings.Get("Flow_MonitorFailed");
                Render(row);
            }
        } finally { row.Writing = false; _idle.Touch(); }
    }
    private static nint NoActivate(nint window, int message, nint wParam, nint lParam, ref bool handled)
    { if (message == 0x21) { handled = true; return 3; } return 0; }
    internal void Interaction(bool active) { _interacting = active; _idle.Touch(); if (!active) foreach (var row in _rows) Render(row); }
    internal void TickIdle() { if (!_closed && _idle.Elapsed(_interacting || IsMouseCaptureWithin || _rows.Any(row => row.Writing))) Close(); }
    private void Dismiss(object sender, RoutedEventArgs e) => Close();
    internal void SeedMonitor()
    {
        if (!_place) return; var work = Work(); MoveWindow(new WindowInteropHelper(this).EnsureHandle(), work.Left + 12, work.Top + 12, 420, 160, false);
    }
    private System.Drawing.Rectangle Work()
    {
        var device = _request.Placement;
        if (device.WorkX is not { } x || device.WorkY is not { } y || device.WorkWidth is not > 0 || device.WorkHeight is not > 0) throw ActionModules.Invalid("OSD work area");
        return new(x, y, device.WorkWidth.Value, device.WorkHeight.Value);
    }
    private void Fit()
    {
        if (_fitting || _closed) return; _fitting = true;
        try {
            if (_place) {
                var work = Work(); var dpi = VisualTreeHelper.GetDpi(this); MaxWidth = Math.Max(80, work.Width / dpi.DpiScaleX - 24); if (MinWidth > MaxWidth) MinWidth = MaxWidth;
                Width = Math.Min(420, MaxWidth); MaxHeight = Math.Max(80, work.Height / dpi.DpiScaleY - 24);
                RowsScroll.MaxHeight = Math.Max(24, MaxHeight - 90); UpdateLayout();
                var size = new System.Drawing.Size((int)Math.Ceiling(ActualWidth * dpi.DpiScaleX), (int)Math.Ceiling(ActualHeight * dpi.DpiScaleY));
                var point = ActionNotificationWindow.Position(work, size, "FixedBottomCenter", 0); MoveWindow(new WindowInteropHelper(this).Handle, point.X, point.Y, size.Width, size.Height, true);
            } else RowsScroll.MaxHeight = Math.Max(24, MaxHeight - 90);
        } finally { _fitting = false; }
    }
}
