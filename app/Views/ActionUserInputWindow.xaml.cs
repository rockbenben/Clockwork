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
using FontFamily = System.Windows.Media.FontFamily;
using FlowDirection = System.Windows.FlowDirection;

namespace Clockwork.Views;

public partial class ActionUserInputWindow : Window
{
    [StructLayout(LayoutKind.Sequential)] private struct WindowRect { public int Left, Top, Right, Bottom; }
    [DllImport("user32.dll")] private static extern bool GetWindowRect(nint window, out WindowRect rect);
    [DllImport("user32.dll")] private static extern bool MoveWindow(nint window, int x, int y, int width, int height, bool repaint);
    private readonly ActionUserInputRequest _request;
    private readonly Func<bool> _cancelled;
    private readonly bool _placeWindow;
    private readonly System.Drawing.Point _cursor;
    private readonly ActionTextToolOptions _tools;
    private readonly Func<ActionTextToolSelection, Func<bool>, string?> _pickTool;
    private bool _placing, _syncDate, _closing, _usingTool, _toolMenuOpen;
    private readonly CancellationTokenSource _toolStop = new();
    private bool _customRunning, _closeRequested;
    public ActionUserInputReply Reply { get; private set; } = new(false);

    public ActionUserInputWindow(ActionUserInputRequest request, Func<bool> cancelled, bool placeWindow = true,
        Func<ActionTextToolSelection, Func<bool>, string?>? pickTool = null)
    {
        _request = request; _cancelled = cancelled; _placeWindow = placeWindow;
        if (placeWindow) { var point = Win32.CursorPos(); _cursor = new(point.X, point.Y); }
        InitializeComponent(); WindowSizing.FitToWorkArea(this, 24); DarkWindow.Apply(this);
        _tools = request.Type is "text" or "multiline" ? ActionTextTools.Parse(request.TextTools, request.ExtraSettings) : new([]);
        _pickTool = pickTool ?? ((selection, cancel) => ActionTextToolPicker.Pick(this, selection, cancel, request.SelectableActions));
        foreach (var tool in _tools.Tools)
        {
            var button = new Button { Tag = tool.Key, ToolTip = tool.Title + (tool.Tooltip.Length > 0 ? "\n" + tool.Tooltip : ""), Width = 28, Height = 28, Margin = new Thickness(0,0,4,0),
                Style = (Style)FindResource("IconButton"), Content = ActionMessageContent.Icon(tool.Icon, 16, Foreground) };
            System.Windows.Automation.AutomationProperties.SetName(button, tool.Title);
            button.Click += (_, _) => { if (tool.Key == "ExtraSelectMenu") ShowToolMenu(button); else UseTool(tool.Key); };
            ToolBar.Children.Add(button);
        }
        ToolHost.MouseEnter += (_, _) => RefreshTools(); ToolHost.MouseLeave += (_, _) => RefreshTools();
        ToolHost.IsKeyboardFocusWithinChanged += (_, _) => RefreshTools();
        Title = request.Title; PromptText.Text = request.Prompt; ValueBox.Text = request.DefaultValue;
        Language = System.Windows.Markup.XmlLanguage.GetLanguage(request.Culture.Name.Length > 0 ? request.Culture.IetfLanguageTag : "en-US");
        Topmost = request.TopMost;
        Height = request.Type == "multiline" ? 420 : request.Type == "date_time" ? 320 : 270;
        ValueBox.AcceptsReturn = request.Type == "multiline";
        if (request.Type == "multiline") { ValueBox.Height = 180; ValueBox.VerticalContentAlignment = VerticalAlignment.Top; }
        ValueBox.TextWrapping = request.Type == "multiline" ? TextWrapping.Wrap : TextWrapping.NoWrap;
        if (request.Type != "date_time")
        {
            ValueBox.FontSize = request.FontSize;
            if (request.FontFamily.Length > 0) ValueBox.FontFamily = new FontFamily(request.FontFamily);
        }
        if (request.Type is "number" or "date_time") ValueBox.FlowDirection = FlowDirection.LeftToRight;
        if (request.Type is "text" or "multiline" && request.ImeState != "NO_CONTROL")
            InputMethod.SetPreferredImeState(ValueBox, request.ImeState == "ON" ? InputMethodState.On : InputMethodState.Off);
        HelpButton.Visibility = request.Help.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        System.Windows.Automation.AutomationProperties.SetName(ValueBox, request.Prompt);
        System.Windows.Automation.AutomationProperties.SetName(Calendar, Strings.Get("Flow_DateTime"));
        System.Windows.Automation.AutomationProperties.SetName(HelpButton, Strings.Get("Btn_Help"));
        if (request.Type == "date_time")
        {
            Calendar.Visibility = Visibility.Visible;
            if (ActionUserInput.TryDate(ValueBox.Text, request.Culture, out var initial))
            { _syncDate = true; Calendar.SelectedDate = initial.Date; _syncDate = false; }
        }
        ValueBox.TextChanged += (_, _) => {
            ErrorText.Text = "";
            if (request.Type != "date_time") return;
            _syncDate = true;
            try
            {
                if (ValueBox.Text.Length == 0) Calendar.SelectedDate = null;
                else if (ActionUserInput.TryDate(ValueBox.Text, request.Culture, out var date)) Calendar.SelectedDate = date.Date;
            }
            finally { _syncDate = false; }
        };
        FocusManager.SetFocusedElement(this, ValueBox);
        Loaded += (_, _) => { Place(); if (_placeWindow) ValueBox.SelectAll(); };
        DpiChanged += (_, _) => Dispatcher.BeginInvoke(Place, DispatcherPriority.Loaded);
        SizeChanged += (_, _) => { if (request.Type == "multiline") ValueBox.Height = Math.Max(80, ActualHeight * 0.45); if (IsLoaded) Place(); };
        Deactivated += (_, _) => CloseIfDeactivated();
        Closing += (_, e) => {
            if (e.Cancel) return;
            _closing = true;
            if (_customRunning) { _closeRequested = true; _toolStop.Cancel(); e.Cancel = true; }
        };
        Closed += (_, _) => _toolStop.Dispose();
    }
    private void InputKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (ShouldSubmit(_request, e.Key, Keyboard.Modifiers))
        { e.Handled = true; Accept(sender, e); }
    }
    internal static bool ShouldSubmit(ActionUserInputRequest request, Key key, ModifierKeys modifiers)
        => request.Type == "multiline" && request.SubmitWithReturn && key == Key.Return && !modifiers.HasFlag(ModifierKeys.Shift);
    private void RefreshTools() => ToolBar.Visibility = _tools.Tools.Count > 0 && (ToolHost.IsMouseOver || ToolHost.IsKeyboardFocusWithin || _toolMenuOpen || _usingTool)
        ? Visibility.Visible : Visibility.Collapsed;
    private void ShowToolMenu(Button source)
    {
        if (_closing || _usingTool || _cancelled()) return;
        var menu = CreateToolMenu(source);
        _toolMenuOpen = true; menu.Closed += (_, _) => {
            _toolMenuOpen = false; RefreshTools(); if (_placeWindow) Dispatcher.BeginInvoke(CloseIfDeactivated, DispatcherPriority.Background);
        };
        RefreshTools(); source.ContextMenu = menu; menu.IsOpen = true;
    }
    internal ContextMenu CreateToolMenu(Button source)
    {
        var menu = new ContextMenu { PlacementTarget = source, Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom, FlowDirection = FlowDirection };
        foreach (var tool in ActionTextTools.Supported.Where(t => t.Key != "ExtraSelectMenu"))
        {
            var item = ActionMenuView.Command(Strings.Get(tool.Label), () => { menu.IsOpen = false; UseTool(tool.Key); });
            item.Icon = ActionMessageContent.Icon(tool.Icon, 16, Foreground); menu.Items.Add(item);
        }
        return menu;
    }
    internal void UseTool(string tool)
    {
        if (_closing || _usingTool || _cancelled()) return;
        var selection = new ActionTextToolSelection(tool, ValueBox.Text, ValueBox.SelectionStart, ValueBox.SelectionLength);
        if (_tools.Tools.FirstOrDefault(t => t.Key == tool) is { IsCustom: true } custom)
        { RunCustomTool(custom, selection); return; }
        var picker = selection;
        if (tool == "EditInCodeWindow" && _tools.Replace != "all") picker = selection with {
            Text = _tools.Replace == "selected" ? ValueBox.SelectedText : "", SelectionStart = 0, SelectionLength = 0 };
        _usingTool = true; RefreshTools();
        try
        {
            string? value = _pickTool(picker, _cancelled);
            if (_closing || _cancelled() || !IsVisible || value == null) return;
            if (ValueBox.Text != selection.Text) throw new InvalidOperationException(Strings.Get("Flow_ToolContentChanged"));
            ValueBox.Text = ActionTextTools.Apply(selection, value, _tools);
            if (_placeWindow && IsActive) ValueBox.Focus();
        }
        catch (OperationCanceledException) when (_cancelled()) { if (IsVisible && Win32.IsWindowEnabled(new WindowInteropHelper(this).Handle)) Close(); }
        catch (Exception error) { ErrorText.Text = error.Message; }
        finally { _usingTool = false; RefreshTools(); if (_placeWindow) Dispatcher.BeginInvoke(CloseIfDeactivated, DispatcherPriority.Background); }
    }
    private async void RunCustomTool(ActionTextTool tool, ActionTextToolSelection selection)
    {
        _customRunning = _usingTool = true; RefreshTools();
        ValueBox.IsEnabled = AcceptButton.IsEnabled = HelpButton.IsEnabled = ToolBar.IsEnabled = false;
        bool Cancelled() => _toolStop.IsCancellationRequested || _cancelled();
        try
        {
            var call = new ActionTextToolCall(tool, selection.Text, selection.Text.Substring(selection.SelectionStart, selection.SelectionLength), this);
            var run = _request.RunTool ?? throw new InvalidOperationException(Strings.Get("Flow_OpUnavailable"));
            var result = await Task.Run(() => run(call, Cancelled));
            if (_closing || Cancelled() || !IsVisible) return;
            if (result.Failure is { } failure)
            {
                ErrorText.Text = failure.Error + (failure.ExpressionError is { } expression ? "\n" + expression.StepId + " · " + expression.Field : "\n" + failure.StepId);
                return;
            }
            if (result.Output == null) return;
            if (ValueBox.Text != selection.Text) throw new InvalidOperationException(Strings.Get("Flow_ToolContentChanged"));
            ValueBox.Text = ActionTextTools.Apply(selection, result.Output, _tools);
        }
        catch (OperationCanceledException) when (Cancelled()) { _closeRequested = true; }
        catch (Exception error) { if (!_closing && !Cancelled()) ErrorText.Text = error.Message; }
        finally
        {
            _customRunning = _usingTool = false;
            ValueBox.IsEnabled = AcceptButton.IsEnabled = HelpButton.IsEnabled = ToolBar.IsEnabled = true;
            RefreshTools();
            if (_closeRequested || _cancelled()) { if (IsVisible) Close(); }
            else if (_placeWindow) _ = Dispatcher.BeginInvoke(CloseIfDeactivated, DispatcherPriority.Background);
        }
    }
    private void Accept(object sender, RoutedEventArgs e)
    {
        if (_usingTool || _closing) return;
        if (_cancelled()) { Close(); return; }
        if (ActionUserInput.Validate(_request, ValueBox.Text) is { } error) { ErrorText.Text = error; if (_placeWindow) ValueBox.Focus(); return; }
        Reply = new(true, ValueBox.Text); Close();
    }
    private void DateChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_syncDate) return;
        if (Calendar.SelectedDate is not { } selected) { ValueBox.Text = ""; return; }
        bool hasPrevious = ActionUserInput.TryDate(ValueBox.Text, _request.Culture, out var previous);
        var changed = selected.Date.Add(hasPrevious ? previous.TimeOfDay : TimeSpan.Zero);
        if (hasPrevious) changed = DateTime.SpecifyKind(changed, previous.Kind);
        ValueBox.Text = changed.ToString("O", System.Globalization.CultureInfo.InvariantCulture);
    }
    internal void CloseIfDeactivated()
    {
        if (_request.CloseOnDeactivated && !_closing && !_usingTool && !_toolMenuOpen && IsVisible && !IsActive && Win32.IsWindowEnabled(new WindowInteropHelper(this).Handle)
            && !OwnedWindows.Cast<Window>().Any(w => w.IsActive)) Close();
    }
    private void ShowHelp(object sender, RoutedEventArgs e)
    {
        var buttons = ActionMessageBox.StandardButtons("OK");
        var request = new ActionMessageBoxRequest("custom", "MD:" + _request.Help, Strings.Get("Btn_Help"), "", buttons, "OK", false, "");
        try { ActionMessageBoxWindow.Prompt(request, _cancelled, this, manageForeground: !Win32.InTestHost); }
        catch (OperationCanceledException) when (_cancelled()) { if (Win32.IsWindowEnabled(new WindowInteropHelper(this).Handle)) Close(); }
        catch (Exception error) { ErrorText.Text = error.Message; }
    }
    private void Place()
    {
        if (!_placeWindow || _placing) return;
        _placing = true;
        try
        {
            var work = System.Windows.Forms.Screen.FromPoint(_cursor).WorkingArea;
            var dpi = VisualTreeHelper.GetDpi(this);
            double cap = work.Height / dpi.DpiScaleY - 24, width = work.Width / dpi.DpiScaleX - 24;
            if (cap > 80) { if (MinHeight > cap) MinHeight = cap; MaxHeight = cap; if (Height > cap) Height = cap; }
            if (width > 80) { if (MinWidth > width) MinWidth = width; MaxWidth = width; if (Width > width) Width = width; }
            nint handle = new WindowInteropHelper(this).Handle;
            if (!GetWindowRect(handle, out var rect)) return;
            var point = ActionWaitWindowView.Position(work, rect.Right - rect.Left, rect.Bottom - rect.Top, _request.Location, _cursor);
            MoveWindow(handle, point.X, point.Y, rect.Right - rect.Left, rect.Bottom - rect.Top, true);
        }
        finally { _placing = false; }
    }
    public static ActionUserInputReply Prompt(ActionUserInputRequest request, Func<bool> cancelled, Window? owner = null, bool manageForeground = true)
    {
        if (cancelled()) throw new OperationCanceledException();
        if (manageForeground && Win32.InTestHost) throw new InvalidOperationException("User input tests require an explicit nonactivating presenter.");
        using var focus = manageForeground && request.RestoreFocus ? ActionDialogFocus.Capture() : null;
        var window = new ActionUserInputWindow(request, cancelled, placeWindow: manageForeground);
        if (cancelled()) { window.Close(); throw new OperationCanceledException(); }
        owner ??= System.Windows.Application.Current?.Windows.Cast<Window>().LastOrDefault(w => w != window && w.IsActive && w.IsEnabled && w.WindowState != WindowState.Minimized);
        if (owner?.IsVisible == true) { window.Owner = owner; window.ShowInTaskbar = false; window.ShowActivated = owner.ShowActivated; }
        else if (manageForeground) window.WindowStartupLocation = WindowStartupLocation.CenterScreen;
        if (manageForeground) DialogForeground.Arm(window, cancelled);
        if (!manageForeground) { window.ShowActivated = false; window.WindowStartupLocation = WindowStartupLocation.Manual; window.Left = -10000; window.Top = -10000; }
        bool restore = false;
        window.Closing += (_, _) => restore = manageForeground && Win32.GetForegroundWindow() == new WindowInteropHelper(window).Handle;
        var timer = new DispatcherTimer(DispatcherPriority.Normal, window.Dispatcher) { Interval = TimeSpan.FromMilliseconds(100) };
        timer.Tick += (_, _) => { if (cancelled() && Win32.IsWindowEnabled(new WindowInteropHelper(window).Handle)) window.Close(); };
        timer.Start();
        try { window.ShowDialog(); if (cancelled()) throw new OperationCanceledException(); return window.Reply; }
        finally { timer.Stop(); if (restore) focus?.Restore(new WindowInteropHelper(window).Handle, owner == null ? 0 : new WindowInteropHelper(owner).Handle); }
    }
}
