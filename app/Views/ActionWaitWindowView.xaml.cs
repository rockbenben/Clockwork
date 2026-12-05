using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Clockwork.Core;
using Clockwork.I18n;
using Clockwork.Native;
using Color = System.Windows.Media.Color;
using ColorConverter = System.Windows.Media.ColorConverter;
using Button = System.Windows.Controls.Button;
using Rectangle = System.Drawing.Rectangle;

namespace Clockwork.Views;

public partial class ActionWaitWindowView : Window
{
    [StructLayout(LayoutKind.Sequential)] private struct Rect { public int Left, Top, Right, Bottom; }
    [DllImport("user32.dll")] private static extern bool GetWindowRect(nint h, out Rect rect);
    [DllImport("user32.dll")] private static extern bool MoveWindow(nint h, int x, int y, int width, int height, bool repaint);
    [DllImport("user32.dll")] private static extern int SetWindowLong(nint h, int index, int value);
    private readonly ActionWaitOptions _options;
    private readonly Func<bool> _cancelled;
    private readonly Action _stop;
    private readonly DispatcherTimer _timer;
    private readonly long _started = Environment.TickCount64;
    private readonly (int X, int Y) _cursor = Win32.CursorPos();
    private bool _requested, _confirming;
    private readonly bool _placeWindow;
    internal (int X, int Y)? LastPosition { get; set; }
    internal (int X, int Y)? PhysicalPosition { get; private set; }
    internal string SelectedOperation { get; private set; } = "";

    public ActionWaitWindowView(ActionWaitOptions options, Func<bool> cancelled, Action stop, bool placeWindow = true)
    {
        _options = options; _cancelled = cancelled; _stop = stop; _placeWindow = placeWindow;
        InitializeComponent();
        DarkWindow.Apply(this);
        ShowActivated = options.ActivateMode == "AutoActivate";
        WindowSizing.FitToWorkArea(this, 24);
        Apply(options.Appearance);
        HelpButton.Visibility = options.Help.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        HelpButton.ToolTip = Strings.Get("Btn_Help");
        HelpButton.Click += (_, _) => ShowHelp();
        DefaultButton.Click += (_, _) => Dismiss();
        SourceInitialized += (_, _) =>
        {
            var handle = new WindowInteropHelper(this).Handle;
            if (options.ActivateMode == "NotActivatable")
            {
                SetWindowLong(handle, -20, Win32.GetWindowLong(handle, -20) | 0x08000000);
                HwndSource.FromHwnd(handle)?.AddHook(NoActivate);
            }
            Place();
        };
        Loaded += (_, _) => { CapBody(); Place(); _timer?.Start(); };
        DpiChanged += (_, _) => { CapBody(); };
        Closing += OnClosing;
        Closed += (_, _) => _timer?.Stop();
        _timer = new DispatcherTimer(DispatcherPriority.Normal, Dispatcher) { Interval = TimeSpan.FromMilliseconds(50) };
        _timer.Tick += (_, _) =>
        {
            if (_cancelled()) _requested = true;
            if (_options.AutoCloseSeconds > 0 && Environment.TickCount64 - _started >= _options.AutoCloseSeconds * 1000) _requested = true;
            if (_requested) TryDismiss();
        };
    }
    private static nint NoActivate(nint hwnd, int message, nint wParam, nint lParam, ref bool handled)
    {
        if (message == 0x21) { handled = true; return 3; } // MA_NOACTIVATE still delivers mouse clicks.
        return 0;
    }
    internal void Apply(ActionWaitAppearance appearance)
    {
        double? progress = ActionWaitWindow.ProgressValue(appearance.Progress);
        Title = appearance.Title; PromptText.Text = appearance.Prompt;
        Progress.Visibility = progress.HasValue ? Visibility.Visible : Visibility.Collapsed;
        Progress.Value = progress ?? 0;
        Decorate(DefaultButton, appearance.ButtonText);
        DefaultButton.Visibility = appearance.ButtonText.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        OperationButtons.Children.Clear();
        foreach (string line in appearance.Operations.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n').Where(s => !string.IsNullOrWhiteSpace(s)))
        {
            int separator = line.IndexOf('|');
            string label = separator < 0 ? line : line[..separator], value = separator < 0 ? line : line[(separator + 1)..];
            var button = new Button { FontSize = _options.FontSize,
                MaxWidth = 180, Margin = new Thickness(3), Tag = value };
            Decorate(button, label);
            button.Click += (_, _) => { SelectedOperation = value; Dismiss(); };
            OperationButtons.Children.Add(button);
        }
    }
    private void Decorate(Button button, string label)
    {
        var (text, tooltip, icon, color) = ButtonLabel(label);
        button.FontSize = _options.FontSize; button.ToolTip = tooltip;
        // The application button style templates string content; this content already has its own visual tree.
        button.ContentTemplate = null;
        System.Windows.Automation.AutomationProperties.SetName(button, text);
        var panel = new Grid();
        panel.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        panel.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        if (icon.Length > 0)
        {
            System.Windows.Media.Brush foreground = Foreground;
            if (color.Length > 0)
                try { foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString(color)); }
                catch (Exception ex) when (ex is FormatException or NotSupportedException) { }
            if (ActionMessageContent.Icon("fa:" + icon, _options.IconSize, foreground) is { } symbol)
            {
                symbol.Margin = new Thickness(0, 0, 6, 0); symbol.VerticalAlignment = VerticalAlignment.Center;
                panel.Children.Add(symbol);
            }
        }
        var caption = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, MaxWidth = 140, VerticalAlignment = VerticalAlignment.Center };
        Grid.SetColumn(caption, 1); panel.Children.Add(caption);
        button.Content = panel;
    }
    internal static (string Text, string? Tooltip, string Icon, string Color) ButtonLabel(string source)
    {
        string icon = "", color = ""; string? tooltip = null;
        if (source.StartsWith("[fa:", StringComparison.Ordinal) && source.IndexOf(']') is var end && end > 4)
        {
            var parts = source[4..end].Split(':', 2); icon = parts[0]; if (parts.Length == 2) color = parts[1]; source = source[(end + 1)..];
        }
        int start = source.LastIndexOf('(');
        if (source.EndsWith(')') && start > 0) { tooltip = source[(start + 1)..^1]; source = source[..start]; }
        return (source, tooltip, icon, color);
    }
    private void CapBody()
    {
        double height = WindowSizing.WorkAreaHeight(this);
        if (height > 160) { MaxHeight = height - 24; PromptScroll.MaxHeight = Math.Max(32, height - 230); }
    }
    internal static System.Drawing.Point Position(Rectangle work, int width, int height, string location, System.Drawing.Point cursor, System.Drawing.Point? last = null)
    {
        int x = location.Contains("Left") ? work.Left + 12 : location.Contains("Right") || location == "LastPosition" ? work.Right - width - 12 : work.Left + (work.Width - width) / 2;
        int y = location.StartsWith("Top", StringComparison.Ordinal) ? work.Top + 12 : location.StartsWith("Bottom", StringComparison.Ordinal) || location == "LastPosition" ? work.Bottom - height - 12 : work.Top + (work.Height - height) / 2;
        if (location == "WithMouse1") { x = cursor.X - width / 2; y = cursor.Y - height / 2; }
        if (location == "WithMouse2") { x = cursor.X + 12; y = cursor.Y + 12; }
        if (location == "LastPosition" && last.HasValue) { x = last.Value.X; y = last.Value.Y; }
        return new(Math.Clamp(x, work.Left, Math.Max(work.Left, work.Right - width)), Math.Clamp(y, work.Top, Math.Max(work.Top, work.Bottom - height)));
    }
    private void Place()
    {
        if (!_placeWindow) return;
        var handle = new WindowInteropHelper(this).Handle;
        var anchor = _options.Location == "LastPosition" && LastPosition.HasValue ? LastPosition.Value : _cursor;
        var work = System.Windows.Forms.Screen.FromPoint(new(anchor.X, anchor.Y)).WorkingArea;
        if (!GetWindowRect(handle, out var rect)) return;
        // MoveWindow takes physical coordinates and does not change topmost state or activate the window.
        var point = Position(work, rect.Right - rect.Left, rect.Bottom - rect.Top, _options.Location, new(_cursor.X, _cursor.Y),
            LastPosition is { } last ? new(last.X, last.Y) : null);
        MoveWindow(handle, point.X, point.Y, rect.Right - rect.Left, rect.Bottom - rect.Top, true);
        CapBody();
    }
    internal void Dismiss()
    {
        _requested = true;
        CapturePosition();
        Dispatcher.BeginInvoke(TryDismiss);
    }
    private void CapturePosition()
    {
        if (GetWindowRect(new WindowInteropHelper(this).Handle, out var rect)) PhysicalPosition = (rect.Left, rect.Top);
    }
    private void TryDismiss()
    {
        if (!IsVisible) return;
        if (CloseEnabledChild(this)) return;
        if (Win32.IsWindowEnabled(new WindowInteropHelper(this).Handle)) Close();
    }
    private static bool CloseEnabledChild(Window window)
    {
        foreach (var child in window.OwnedWindows.Cast<Window>().ToArray())
        {
            if (CloseEnabledChild(child)) return true;
            if (child.IsVisible && Win32.IsWindowEnabled(new WindowInteropHelper(child).Handle)) { child.Close(); return true; }
        }
        return false;
    }
    private void OnClosing(object? sender, CancelEventArgs e)
    {
        if (_requested || !_options.StopActionIfClose) { CapturePosition(); return; }
        e.Cancel = true;
        if (_confirming) return;
        _confirming = true;
        Dispatcher.BeginInvoke(() =>
        {
            if (!IsVisible) { _confirming = false; return; }
            try
            {
                var dialog = new BrandDialog(Title, Strings.Get("Flow_WaitStopQuestion"), true, ToastLevel.Warn) { Owner = this };
                dialog.ShowDialog();
                if (dialog.Result && !_cancelled()) { _stop(); Dismiss(); }
            }
            finally { _confirming = false; }
        });
    }

    private void ShowHelp()
    {
        var document = HelpDocument(_options.Help);
        document.FontFamily = FontFamily; document.Foreground = Foreground;
        var viewer = new FlowDocumentScrollViewer { Document = document, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        var help = new Window { Owner = this, Title = Strings.Get("Btn_Help"), Width = 440, Height = 320, MaxHeight = 392,
            Background = Background, Foreground = Foreground, FlowDirection = FlowDirection,
            Content = viewer, WindowStartupLocation = WindowStartupLocation.CenterOwner };
        document.SetBinding(FlowDocument.FlowDirectionProperty, new System.Windows.Data.Binding(nameof(FlowDirection)) { Source = help });
        DarkWindow.Apply(help); WindowSizing.FitToWorkArea(help); help.Show();
    }
    internal static FlowDocument HelpDocument(string source)
    {
        var document = ActionMessageContent.Markdown(source);
        document.PagePadding = new Thickness(16); document.FontSize = 14;
        return document;
    }
}
