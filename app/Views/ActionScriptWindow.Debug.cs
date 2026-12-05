using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using Clockwork.Core;
using Clockwork.I18n;
using ICSharpCode.AvalonEdit.Document;
using KeyEventArgs = System.Windows.Input.KeyEventArgs;
using Brushes = System.Windows.Media.Brushes;
using Pen = System.Windows.Media.Pen;
using Cursors = System.Windows.Input.Cursors;

namespace Clockwork.Views;

public partial class ActionScriptWindow
{
    private readonly List<TextAnchor> _sourceBreakpoints = [];
    private IActionScriptDebugDesktop _debugDesktop = null!;
    private ActionScriptDebugSession? _sourceDebug;
    private ActionScriptForegroundGate? _foregroundGate;
    private Action? _debugChanged, _foregroundChanged;
    private SourceDebugMargin _debugMargin = null!;
    private int? _debugLine;
    private HashSet<int>? _boundSourceLines;
    private ActionScriptSequencePoint? _foregroundPoint;
    private bool _debugTransition;
    private int _needsForeground;
    private WindowState? _debugWindowState, _debugOwnerState;
    private IReadOnlyList<int> BreakpointLines => _sourceBreakpoints.Where(anchor => !anchor.IsDeleted).Select(anchor => anchor.Line).Distinct().Order().ToArray();
    private bool CanRunOrContinue => !_debugTransition && (!_running || _sourceDebug?.State.Status == ActionDebugStatus.Paused || _foregroundGate?.Blocked == true);
    private sealed record DebugVariableRow(string Name, string Type, string Value);

    private void InitializeDebugging(IActionScriptDebugDesktop? desktop)
    {
        _debugDesktop = desktop ?? new ActionScriptDebugDesktop();
        _debugMargin = new(this); SourceBox.TextArea.LeftMargins.Insert(0, _debugMargin);
        SourceBox.Document.Changing += (_, change) =>
        {
            // Removing a complete source line removes its breakpoint; insertion moves the anchor with the code.
            _sourceBreakpoints.RemoveAll(anchor => !anchor.IsDeleted && change.RemovalLength > 0
                && SourceBox.Document.GetLineByNumber(anchor.Line) is var line
                && change.Offset <= line.Offset && change.Offset + change.RemovalLength >= line.Offset + line.TotalLength);
        };
        SourceBox.TextChanged += (_, _) =>
        {
            _sourceBreakpoints.RemoveAll(anchor => anchor.IsDeleted);
            foreach (var anchor in _sourceBreakpointOptions.Keys.Where(anchor => !_sourceBreakpoints.Contains(anchor)).ToArray()) _sourceBreakpointOptions.Remove(anchor);
            if (!_running) { _debugLine = null; _boundSourceLines = null; DebugVariables.ItemsSource = null; DebugStack.ItemsSource = null; }
            _debugMargin.InvalidateVisual(); UpdateDebugControls();
        };
        SourceBox.TextArea.Caret.PositionChanged += (_, _) => UpdateDebugControls();
        PreviewKeyDown += SourceDebugKeyDown;
        BreakpointButton.ContextMenuOpening += (_, _) => BreakpointButton.ContextMenu = SourceBreakpointMenu(SourceBox.TextArea.Caret.Line);
        BreakpointButton.ContextMenu = SourceBreakpointMenu(1);
        UpdateDebugControls();
    }
    private void ToggleSourceBreakpoint(object sender, RoutedEventArgs e) => ToggleBreakpoint(SourceBox.TextArea.Caret.Line);
    private void ToggleBreakpoint(int line)
    {
        var existing = _sourceBreakpoints.Where(anchor => !anchor.IsDeleted && anchor.Line == line).ToArray();
        if (existing.Length > 0)
        {
            _sourceBreakpoints.RemoveAll(anchor => existing.Contains(anchor));
            foreach (var anchor in existing) _sourceBreakpointOptions.Remove(anchor);
        }
        else
        {
            var anchor = SourceBox.Document.CreateAnchor(SourceBox.Document.GetLineByNumber(line).Offset);
            anchor.MovementType = AnchorMovementType.AfterInsertion; _sourceBreakpoints.Add(anchor);
        }
        _sourceDebug?.SetBreakpoint(line, existing.Length == 0); _debugMargin.InvalidateVisual();
    }
    private void SourceDebugKeyDown(object sender, KeyEventArgs e)
    {
        var modifiers = Keyboard.Modifiers;
        if (e.Key == Key.F9 && modifiers == ModifierKeys.None) ToggleBreakpoint(SourceBox.TextArea.Caret.Line);
        else if (e.Key == Key.F5 && modifiers == ModifierKeys.Shift && _running) StopDebugging();
        else if (e.Key == Key.F10 && modifiers == ModifierKeys.None) StepSource(ActionDebugCommand.Over);
        else if (e.Key == Key.F11 && modifiers == ModifierKeys.None) StepSource(ActionDebugCommand.Into);
        else if (e.Key == Key.F11 && modifiers == ModifierKeys.Shift) StepSource(ActionDebugCommand.Out);
        else if (e.Key == Key.F10 && modifiers == ModifierKeys.Control) RunToSource(this, e);
        else return;
        e.Handled = true;
    }
    private void DebugSource(object sender, RoutedEventArgs e) => StartRun(true);
    private async void RunOrContinue()
    {
        if (!CanRunOrContinue) return;
        if (!_running) { StartRun(); return; }
        if (_foregroundGate?.Blocked == true) { await RetryForeground(); return; }
        var session = _sourceDebug;
        if (session?.State.Pause is not { } pause) return;
        _debugTransition = true; UpdateDebugControls(); HideDebugWindows();
        try
        {
            await Task.Delay(200);
            bool restored = !_stop && await Task.Run(() => _debugDesktop.RestoreTarget(false));
            if (session == _sourceDebug && session.State.Pause?.Id == pause.Id)
            {
                if (!restored) { ShowDebugWindow(); StatusText.Text = Strings.Get("Script_ForegroundBlocked"); }
                else { Interlocked.Exchange(ref _needsForeground, 0); session.Resume(ActionDebugCommand.Continue, () => !_stop); }
            }
        }
        catch (Exception error) { ShowDebugWindow(); ShowError(error); }
        finally { _debugTransition = false; UpdateDebugControls(); }
    }
    private async Task BeginSourceDebug(ActionDefinition action)
    {
        var session = new ActionScriptDebugSession(action.Id, ((ScriptOperation)action.Content).Source);
        _sourceDebug = session;
        foreach (int line in BreakpointLines) session.ConfigureBreakpoint(line, SourceBreakpointOptions(line));
        if (BreakpointLines.Count == 0) session.Pause();
        DebugVariables.ItemsSource = null; DebugStack.ItemsSource = null; _debugLine = null; _boundSourceLines = null;
        _foregroundGate = new(() =>
        {
            _foregroundPoint = session.ThreadPoint;
            if (_stop) return false;
            if (Volatile.Read(ref _needsForeground) == 0) return true;
            Dispatcher.Invoke(HideDebugWindows);
            bool restored = _debugDesktop.RestoreTarget(true);
            if (restored) Interlocked.Exchange(ref _needsForeground, 0);
            return restored;
        });
        void QueueUpdate() => Dispatcher.BeginInvoke(() => { if (!_closed && _sourceDebug == session) UpdateSourceDebug(); });
        _debugChanged = QueueUpdate; _foregroundChanged = QueueUpdate;
        session.Changed += _debugChanged; _foregroundGate.Changed += _foregroundChanged;
        HideDebugWindows(); await Task.Delay(200);
        if (_stop) return;
        _debugDesktop.CaptureTarget(); Interlocked.Exchange(ref _needsForeground, 0); UpdateDebugControls();
    }
    private void UpdateSourceDebug()
    {
        var session = _sourceDebug; if (session == null) return;
        var state = session.State;
        if (session.Points.Count > 0) _boundSourceLines = session.Points.Select(point => point.Line).ToHashSet();
        _debugLine = state.Pause?.Point.Line;
        if (_foregroundGate?.Blocked == true)
        {
            DebugVariables.ItemsSource = null; DebugStack.ItemsSource = null;
            _debugLine = _foregroundPoint?.Line; ShowDebugWindow(); StatusText.Text = Strings.Get("Script_ForegroundBlocked");
        }
        else if (state.Pause is { } pause)
        {
            Exception? captureError = null;
            try { _debugDesktop.CaptureTarget(); } catch (Exception error) { captureError = error; }
            DebugVariables.ItemsSource = pause.Variables.Select(variable => new DebugVariableRow(variable.Name, variable.Type,
                variable.Unavailable == ActionScriptDebugUnavailable.None ? variable.Value?.Preview ?? "null" : Strings.Get("Script_ValueUnavailable"))).ToArray();
            DebugStack.ItemsSource = pause.Stack.Select(frame => $"{frame.Method} ({frame.Line}, {frame.Column})").ToArray();
            ShowDebugWindow();
            if (captureError != null) ShowError(captureError); else StatusText.Text = Strings.Get("Script_SourcePaused");
        }
        else { DebugVariables.ItemsSource = null; DebugStack.ItemsSource = null; }
        if (_debugLine is { } line)
        {
            Tabs.SelectedIndex = 0;
            var sourceLine = SourceBox.Document.GetLineByNumber(Math.Min(line, SourceBox.Document.LineCount));
            RevealSource(sourceLine.Offset, sourceLine.Length); SourceBox.ScrollToLine(line);
        }
        _debugMargin.InvalidateVisual(); UpdateDebugControls();
        if (_debugLine is { } currentLine) Dispatcher.BeginInvoke(() =>
        {
            if (!_closed && _sourceDebug == session && _debugLine == currentLine && Tabs.SelectedIndex == 0) SourceBox.ScrollToLine(currentLine);
        }, System.Windows.Threading.DispatcherPriority.Loaded);
    }
    private void UpdateDebugControls()
    {
        bool paused = !_debugTransition && _sourceDebug?.State.Status == ActionDebugStatus.Paused;
        ScriptMetadata.Visibility = _sourceDebug == null ? Visibility.Visible : Visibility.Collapsed;
        foreach (var button in new[] { StepOverButton, StepIntoButton, StepOutButton, RunToButton }) button.Visibility = _sourceDebug?.State.Status == ActionDebugStatus.Paused ? Visibility.Visible : Visibility.Collapsed;
        StepOverButton.IsEnabled = StepIntoButton.IsEnabled = paused;
        StepOutButton.IsEnabled = paused && _sourceDebug?.State.Pause?.Stack.Count > 1;
        RunToButton.IsEnabled = paused && _sourceDebug!.Points.Any(point => point.Line == SourceBox.TextArea.Caret.Line);
        RunButton.IsEnabled = CanRunOrContinue; DebugButton.IsEnabled = !_running;
        RetryForegroundButton.Visibility = _foregroundGate?.Blocked == true ? Visibility.Visible : Visibility.Collapsed;
        RetryForegroundButton.IsEnabled = !_debugTransition;
        CommandManager.InvalidateRequerySuggested();
    }
    private void StepOverSource(object sender, RoutedEventArgs e) => StepSource(ActionDebugCommand.Over);
    private void StepIntoSource(object sender, RoutedEventArgs e) => StepSource(ActionDebugCommand.Into);
    private void StepOutSource(object sender, RoutedEventArgs e) => StepSource(ActionDebugCommand.Out);
    private void StepSource(ActionDebugCommand command) { if (!_debugTransition && _foregroundGate?.Blocked != true) _sourceDebug?.Resume(command); }
    private void RunToSource(object sender, RoutedEventArgs e) { if (!_debugTransition && _foregroundGate?.Blocked != true) _sourceDebug?.RunToLine(SourceBox.TextArea.Caret.Line); }
    private async void RetrySourceForeground(object sender, RoutedEventArgs e) => await RetryForeground();
    private async Task RetryForeground()
    {
        if (_debugTransition || _foregroundGate is not { Blocked: true } gate) return;
        _debugTransition = true; UpdateDebugControls(); HideDebugWindows();
        try
        {
            await Task.Delay(200);
            if (!_stop && !await Task.Run(gate.Retry)) { ShowDebugWindow(); StatusText.Text = Strings.Get("Script_ForegroundBlocked"); }
        }
        catch (Exception error) { ShowDebugWindow(); ShowError(error); }
        finally { _debugTransition = false; UpdateDebugControls(); }
    }
    private void HideDebugWindows()
    {
        _debugWindowState ??= WindowState; WindowState = WindowState.Minimized;
        if (Owner is { } owner) { _debugOwnerState ??= owner.WindowState; owner.WindowState = WindowState.Minimized; }
    }
    private void ShowDebugWindow()
    {
        if (_closed) return;
        Interlocked.Exchange(ref _needsForeground, 1);
        if (_debugOwnerState is { } ownerState && Owner is { } owner) owner.WindowState = ownerState;
        if (_debugWindowState is { } state) WindowState = state;
        _debugDesktop.ShowEditor(this);
    }
    private void StopDebugging() { _stop = true; _sourceDebug?.Stop(); _foregroundGate?.Dispose(); }
    private void FinishSourceDebug()
    {
        if (_sourceDebug == null) return;
        if (_debugChanged != null) _sourceDebug.Changed -= _debugChanged;
        if (_foregroundGate != null && _foregroundChanged != null) _foregroundGate.Changed -= _foregroundChanged;
        _sourceDebug.Dispose(); _foregroundGate?.Dispose(); _sourceDebug = null; _foregroundGate = null;
        _debugLine = null; DebugVariables.ItemsSource = null; DebugStack.ItemsSource = null; _debugMargin.InvalidateVisual();
        if (!_closed)
        {
            if (_debugWindowState is { } state) WindowState = state;
            if (_debugOwnerState is { } ownerState && Owner is { } owner) owner.WindowState = ownerState;
        }
        _debugWindowState = _debugOwnerState = null; Interlocked.Exchange(ref _needsForeground, 0); _debugDesktop.Dispose();
    }
    private void DisposeDebugging() { StopDebugging(); FinishSourceDebug(); _debugDesktop.Dispose(); }

    private sealed class SourceDebugMargin : FrameworkElement
    {
        private readonly ActionScriptWindow _editor;
        internal SourceDebugMargin(ActionScriptWindow editor)
        {
            _editor = editor; Width = 18; Cursor = Cursors.Hand; ToolTip = Strings.Get("Debug_Breakpoint") + " (F9)";
            editor.SourceBox.TextArea.TextView.VisualLinesChanged += (_, _) => InvalidateVisual();
            editor.SourceBox.TextArea.TextView.ScrollOffsetChanged += (_, _) => InvalidateVisual();
        }
        protected override void OnRender(DrawingContext drawing)
        {
            drawing.DrawRectangle(Brushes.Transparent, null, new System.Windows.Rect(RenderSize));
            var view = _editor.SourceBox.TextArea.TextView;
            if (!view.VisualLinesValid) return;
            var breakpoints = _editor.BreakpointLines;
            foreach (var line in view.VisualLines)
            {
                int number = line.FirstDocumentLine.LineNumber;
                double y = line.VisualTop - view.VerticalOffset + line.Height / 2;
                if (breakpoints.Contains(number))
                {
                    bool bound = _editor._boundSourceLines?.Contains(number) == true;
                    var brush = _editor.SourceBreakpointOptions(number).LogMessage == null ? Brushes.IndianRed : Brushes.MediumSeaGreen;
                    drawing.DrawEllipse(bound ? brush : null, new Pen(brush, 1.5), new System.Windows.Point(8, y), 5, 5);
                    if (_editor.SourceBreakpointOptions(number).Condition.Length > 0) drawing.DrawLine(new Pen(bound ? Brushes.White : brush, 1.5), new System.Windows.Point(4, y), new System.Windows.Point(12, y));
                }
                if (_editor._debugLine == number)
                {
                    var geometry = new StreamGeometry();
                    using (var context = geometry.Open())
                    {
                        context.BeginFigure(new System.Windows.Point(1, y - 5), true, true);
                        context.LineTo(new System.Windows.Point(15, y), true, false);
                        context.LineTo(new System.Windows.Point(1, y + 5), true, false);
                    }
                    drawing.DrawGeometry(Brushes.Gold, null, geometry);
                }
            }
        }
        protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
        {
            var view = _editor.SourceBox.TextArea.TextView;
            if (!view.VisualLinesValid) return;
            double y = e.GetPosition(this).Y + view.VerticalOffset;
            var line = view.VisualLines.FirstOrDefault(item => y >= item.VisualTop && y < item.VisualTop + item.Height);
            if (line != null) { _editor.ToggleBreakpoint(line.FirstDocumentLine.LineNumber); e.Handled = true; }
        }
        protected override void OnMouseRightButtonDown(MouseButtonEventArgs e)
        {
            var view = _editor.SourceBox.TextArea.TextView;
            if (!view.VisualLinesValid) return;
            double y = e.GetPosition(this).Y + view.VerticalOffset;
            var line = view.VisualLines.FirstOrDefault(item => y >= item.VisualTop && y < item.VisualTop + item.Height);
            if (line == null) return;
            ContextMenu = _editor.SourceBreakpointMenu(line.FirstDocumentLine.LineNumber); ContextMenu.IsOpen = true; e.Handled = true;
        }
    }
}
