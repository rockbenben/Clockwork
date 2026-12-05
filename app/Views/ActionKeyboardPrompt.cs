using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Clockwork.Core;
using Clockwork.Native;
using Brush = System.Windows.Media.Brushes;
using FontFamily = System.Windows.Media.FontFamily;

namespace Clockwork.Views;

// This is a bounded tool window, never a desktop-sized input overlay.
public sealed class ActionKeyboardPrompt : Window, App.INaturalWidthShot
{
    [StructLayout(LayoutKind.Sequential)] private struct Rect { public int Left, Top, Right, Bottom; }
    [DllImport("user32.dll")] private static extern bool GetWindowRect(nint window, out Rect rect);
    [DllImport("user32.dll")] private static extern bool MoveWindow(nint window, int x, int y, int width, int height, bool repaint);
    [DllImport("user32.dll")] private static extern int SetWindowLong(nint window, int index, int value);
    private readonly ScrollViewer _scroll;
    private readonly ActionKeyboardOptions _options;
    private readonly bool _place;
    internal TextBlock PromptText { get; }
    internal ActionKeyboardPrompt(ActionKeyboardOptions options, bool place = true)
    {
        _options = options; _place = place;
        Title = I18n.Strings.Get("Flow_WaitKeyboard"); Width = 420; MaxWidth = 600; MaxHeight = 392;
        SizeToContent = SizeToContent.Height; ResizeMode = ResizeMode.NoResize; WindowStyle = WindowStyle.None;
        ShowInTaskbar = false; ShowActivated = false; Topmost = true; AllowsTransparency = true; Background = Brush.Transparent;
        PromptText = new TextBlock { Text = options.Help, TextWrapping = TextWrapping.Wrap, FontSize = 20 };
        PromptText.SetResourceReference(TextBlock.ForegroundProperty, "BrushPaper");
        if (!string.IsNullOrWhiteSpace(options.FontFamily)) PromptText.FontFamily = new FontFamily(ActionKeyboardWait.FontFamilyNames(options.FontFamily));
        _scroll = new ScrollViewer { Content = PromptText, MaxHeight = 340, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        var frame = new Border { CornerRadius = new CornerRadius(10), BorderThickness = new Thickness(1), Padding = new Thickness(20), Child = _scroll };
        frame.SetResourceReference(Border.BackgroundProperty, "BrushSlate");
        frame.SetResourceReference(Border.BorderBrushProperty, "BrushLine");
        Content = frame;
        SourceInitialized += (_, _) =>
        {
            nint handle = new WindowInteropHelper(this).Handle;
            SetWindowLong(handle, -20, ExtendedStyle(Win32.GetWindowLong(handle, -20), options.MouseThrough));
            HwndSource.FromHwnd(handle)?.AddHook(NoActivate);
        };
        Loaded += (_, _) => Fit(); DpiChanged += (_, _) => Fit();
        SizeChanged += (_, _) => { if (IsLoaded && _place) Fit(); };
    }
    internal static int ExtendedStyle(int original, bool through) => original | 0x08000000 | 0x80 | (through ? 0x20 : 0);
    private static nint NoActivate(nint window, int message, nint wParam, nint lParam, ref bool handled)
    {
        if (message == 0x21) { handled = true; return 3; }
        return 0;
    }
    private void Fit()
    {
        var cursor = Win32.CursorPos(); var work = System.Windows.Forms.Screen.FromPoint(new(cursor.X, cursor.Y)).WorkingArea;
        var dpi = VisualTreeHelper.GetDpi(this);
        FitToWorkArea(_place ? work.Height / dpi.DpiScaleY : WindowSizing.WorkAreaHeight(this), work.Width / dpi.DpiScaleX);
        if (!_place) return;
        nint handle = new WindowInteropHelper(this).Handle;
        if (!GetWindowRect(handle, out var rect)) return;
        var position = ActionWaitWindowView.Position(work, rect.Right - rect.Left, rect.Bottom - rect.Top, _options.Location, new(cursor.X, cursor.Y));
        MoveWindow(handle, position.X, position.Y, rect.Right - rect.Left, rect.Bottom - rect.Top, true);
    }
    internal void FitToWorkArea(double height, double width)
    {
        if (height > 80) { MaxHeight = height - 24; _scroll.MaxHeight = Math.Max(20, height - 64); }
        MaxWidth = Math.Min(600, Math.Max(80, width - 24)); Width = Math.Min(420, MaxWidth);
    }
    public static IDisposable Display(Dispatcher dispatcher, ActionKeyboardOptions options) => dispatcher.Invoke(() =>
    {
        var window = new ActionKeyboardPrompt(options);
        try { window.Show(); return (IDisposable)new Session(dispatcher, window); }
        catch { window.Close(); throw; }
    });
    private sealed class Session(Dispatcher dispatcher, ActionKeyboardPrompt window) : IDisposable
    {
        public void Dispose() => dispatcher.Invoke(window.Close);
    }
}
