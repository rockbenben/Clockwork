using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Threading;
using System.Runtime.InteropServices;
using Clockwork.Core;
using Clockwork.I18n;
using Clockwork.Native;
using Button = System.Windows.Controls.Button;

namespace Clockwork.Views;

public sealed class ActionWindowPicker : Window, App.INaturalWidthShot
{
    private readonly Func<int, int, long, long> _select;
    private readonly DispatcherTimer _timer;
    private readonly TextBlock _hint;
    private readonly ScrollViewer _body;
    private sealed record Bounds(int Left, int Top, int Right, int Bottom);
    [StructLayout(LayoutKind.Sequential)] private struct Rect { public int Left, Top, Right, Bottom; }
    [DllImport("user32.dll")] private static extern bool GetWindowRect(nint handle, out Rect rect);
    private Bounds _bounds = new(0, 0, 0, 0);
    private WindowPickInput? _input;
    private Exception? _inputError;
    private bool _done, _modal, _cancelPending;
    internal long SelectedHandle { get; private set; }
    internal ActionWindowPicker(Func<bool> cancelled, bool captureWhenShown = false, Func<int, int, long, long>? select = null)
    {
        _select = select ?? WindowInformationNative.SelectAt;
        Title = Strings.Get("Flow_WindowInfo"); Width = 460; MaxWidth = 600; MaxHeight = 360; SizeToContent = SizeToContent.Height;
        WindowStyle = WindowStyle.ToolWindow; ResizeMode = ResizeMode.NoResize; ShowInTaskbar = false; Topmost = true; WindowStartupLocation = WindowStartupLocation.CenterScreen;
        Background = (System.Windows.Media.Brush)FindResource("BrushInk"); Foreground = (System.Windows.Media.Brush)FindResource("BrushPaper");
        var grid = new Grid { Margin = new Thickness(16) }; grid.RowDefinitions.Add(new()); grid.RowDefinitions.Add(new() { Height = GridLength.Auto });
        _hint = new TextBlock { Text = Strings.Get("Flow_InfoPickHint"), TextWrapping = TextWrapping.Wrap };
        _body = new ScrollViewer { Content = _hint, MaxHeight = 180, VerticalScrollBarVisibility = ScrollBarVisibility.Auto }; grid.Children.Add(_body);
        var cancel = new Button { Content = Strings.Get("Ed_Cancel"), HorizontalAlignment = System.Windows.HorizontalAlignment.Right, Margin = new Thickness(0, 16, 0, 0), IsCancel = true };
        cancel.Click += (_, _) => Complete(0); Grid.SetRow(cancel, 1); grid.Children.Add(cancel); Content = grid;
        DarkWindow.Apply(this); WindowSizing.FitToWorkArea(this, 24);
        Loaded += (_, _) => { double height = WindowSizing.WorkAreaHeight(this); if (height > 140) _body.MaxHeight = Math.Max(30, height - 150); _timer?.Start(); };
        void UpdateBounds()
        {
            if (GetWindowRect(new WindowInteropHelper(this).Handle, out var rect)) Volatile.Write(ref _bounds, new(rect.Left, rect.Top, rect.Right, rect.Bottom));
        }
        LocationChanged += (_, _) => UpdateBounds(); SizeChanged += (_, _) => UpdateBounds();
        ContentRendered += (_, _) =>
        {
            if (!captureWhenShown || _done) return;
            nint handle = new WindowInteropHelper(this).Handle; UpdateBounds();
            _input = new WindowPickInput(callback => Dispatcher.BeginInvoke(callback), SelectPoint,
                () => Win32.GetForegroundWindow() == handle && Win32.IsWindowEnabled(handle), (x, y) => {
                    var bounds = Volatile.Read(ref _bounds); return x >= bounds.Left && x < bounds.Right && y >= bounds.Top && y < bounds.Bottom; });
            try { _input.Start(); } catch (Exception ex) { _inputError = ex; Complete(0); }
        };
        PreviewKeyDown += (_, e) => { if (e.Key == Key.Escape) { e.Handled = true; Complete(0); } };
        _timer = new DispatcherTimer(DispatcherPriority.Normal, Dispatcher) { Interval = TimeSpan.FromMilliseconds(50) };
        _timer.Tick += (_, _) => { if ((_cancelPending || cancelled() || _input?.Error != null) && Win32.IsWindowEnabled(new WindowInteropHelper(this).Handle)) Complete(0); };
        Closing += (_, _) => { _done = true; _timer.Stop(); try { _input?.Dispose(); } catch (Exception ex) { _inputError = ex; } };
    }
    internal void SelectPoint(int x, int y)
    {
        if (_done) return;
        if (!Win32.IsWindowEnabled(new WindowInteropHelper(this).Handle)) { _cancelPending = true; return; }
        long handle = _select(x, y, new WindowInteropHelper(this).Handle.ToInt64());
        if (handle == 0) { _hint.Text = Strings.Get("Flow_InfoNotFound") + " " + Strings.Get("Flow_InfoPickHint"); return; }
        Complete(handle);
    }
    private void Complete(long handle)
    {
        if (_done) return; _done = true; SelectedHandle = handle;
        if (_modal) DialogResult = handle != 0; else Close();
    }
    internal bool? Choose() { _modal = true; return ShowDialog(); }
    public static long Pick(Func<bool> cancelled)
    {
        if (Win32.InTestHost) throw new InvalidOperationException("window picking requires an explicit test replacement");
        if (cancelled()) return 0;
        var picker = new ActionWindowPicker(cancelled, captureWhenShown: true); DialogForeground.Arm(picker);
        bool accepted = picker.Choose() == true;
        if (picker._inputError is { } error) throw new InvalidOperationException(Strings.Get("Flow_InfoPickFailed") + " " + error.Message, error);
        return accepted && !cancelled() ? picker.SelectedHandle : 0;
    }
}
