using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Clockwork.Core;
using Clockwork.I18n;
using Clockwork.Native;
using Point = System.Windows.Point;
using Brush = System.Windows.Media.Brush;
using Color = System.Windows.Media.Color;
using MouseEventArgs = System.Windows.Input.MouseEventArgs;
using Grid = System.Windows.Controls.Grid;

namespace Clockwork.Views;

// Global preferences commit independently; shapes, scenes and rules remain a cancellable catalog draft.
public sealed record GestureEditorHost(RootConfig Configuration, Action Save,
    Func<GestureWatchState> Watch, Action Rehook);

public partial class ActionGesturesWindow
{
    private GestureEditorHost? _host;
    private GestureGate? _draw;
    private GestureTrailRenderer _trail = null!;
    private GestureTrailRenderer _ruleTrail = null!;
    private bool _drawingRule;
    private GestureTrailRenderer CurrentTrail => _drawingRule ? _ruleTrail : _trail;
    private readonly RootConfig _previewDefaults = new();
    private RootConfig Preferences => _host?.Configuration ?? _previewDefaults;
    private Brush Accent => GestureTrailRenderer.BrushFromHex(GestureTrailStyles.Resolve(Preferences.Settings.GestureTrailStyle).Accent)
        ?? (Brush)FindResource("BrushAccentText");
    private static Brush Armed => new SolidColorBrush(Color.FromRgb(0xE6, 0xEF, 0xFF));

    private void InitializeDrawing(GestureEditorHost? host)
    {
        _host = host;
        GestureTrailRenderer MakeTrail() => new(GestureTrailStyles.Resolve(Preferences.Settings.GestureTrailStyle),
            GestureTrailWidths.Resolve(Preferences.Settings.GestureTrailWidth), Accent, Armed, Preferences.Settings.GestureTrailFade);
        _trail = MakeTrail();
        _ruleTrail = MakeTrail();
        GestureTrailHost.Children.Add(_trail.Surface);
        RuleTrailHost.Children.Add(_ruleTrail.Surface);
        GlobalControls.Visibility = host == null ? Visibility.Collapsed : Visibility.Visible;
        SettingsBtn.Content = Strings.Get("Gesture_Settings") + "…";
        GesturesOnChk.IsChecked = Preferences.Settings.GesturesEnabled;
        PaintWatchState();
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
        timer.Tick += (_, _) => PaintWatchState();
        RootContent.Loaded += (_, _) => { PaintWatchState(); if (host != null && !timer.IsEnabled) timer.Start(); };
        RootContent.Unloaded += (_, _) => { timer.Stop(); CancelStroke(); };
        Closed += (_, _) => { timer.Stop(); CancelStroke(); };
    }

    private void PaintWatchState()
    {
        var state = _host?.Watch() ?? GestureWatchState.Off;
        WatchState.Text = Strings.Get(state switch {
            GestureWatchState.Live => "Gesture_WatchLive", GestureWatchState.Failed => "Gesture_WatchFailed",
            GestureWatchState.Stale => "Gesture_WatchStale", GestureWatchState.Deaf => "Gesture_WatchDeaf",
            GestureWatchState.Blocked => "Gesture_WatchBlocked", GestureWatchState.Yielding => "Gesture_WatchYielding",
            _ => "Gesture_WatchOff" });
        bool trouble = state is GestureWatchState.Failed or GestureWatchState.Stale or GestureWatchState.Deaf or GestureWatchState.Blocked;
        WatchState.Foreground = (Brush)FindResource(trouble ? "BrushDanger" : state == GestureWatchState.Yielding ? "BrushAccentText"
            : state == GestureWatchState.Live ? "BrushMuted" : "BrushFaint");
        RehookBtn.Visibility = trouble ? Visibility.Visible : Visibility.Collapsed;
    }

    private void GesturesOnChanged(object sender, RoutedEventArgs e)
    {
        if (_refreshing || _host == null) return;
        var previous = Preferences.Settings.GesturesEnabled;
        Preferences.Settings.GesturesEnabled = GesturesOnChk.IsChecked == true;
        try { _host.Save(); }
        catch (Exception error) {
            Preferences.Settings.GesturesEnabled = previous;
            _refreshing = true; GesturesOnChk.IsChecked = previous; _refreshing = false;
            BrandDialog.Warn(DialogOwner, Title, error.Message);
        }
        PaintWatchState();
    }
    private void RehookClick(object sender, RoutedEventArgs e) { _host?.Rehook(); PaintWatchState(); }
    private void SettingsClick(object sender, RoutedEventArgs e)
    {
        if (_host == null) return;
        new GestureSettingsWindow(Preferences, _host.Save) { Owner = DialogOwner }.ShowDialog();
        foreach (var trail in new[] { _trail, _ruleTrail })
            trail.SetStyle(GestureTrailStyles.Resolve(Preferences.Settings.GestureTrailStyle),
                GestureTrailWidths.Resolve(Preferences.Settings.GestureTrailWidth), Preferences.Settings.GestureTrailFade);
        PaintShape(); PaintRule(); PaintWatchState();
    }
    private void PaintShape()
    {
        if (_trail == null) return;
        GestureShape.Content = PreviewPath(_shape?.Path, Math.Clamp(GestureCanvas.Height - 12, 24, 118));
        GestureShape.Visibility = GestureShape.Content == null ? Visibility.Collapsed : Visibility.Visible;
        GestureWatermark.Visibility = GestureShape.Content == null ? Visibility.Visible : Visibility.Collapsed;
    }

    private void PaintRule()
    {
        if (_ruleTrail == null) return;
        var path = (ShapePicker.SelectedItem as ActionGestureShape)?.Path;
        RuleShape.Content = PreviewPath(path, RuleCanvas.Height - 16);
        RuleShape.Visibility = RuleShape.Content == null ? Visibility.Collapsed : Visibility.Visible;
        RuleArrows.Text = GestureGate.Arrows(GestureGate.Normalize(path));
        RuleArrows.Visibility = RuleArrows.Text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
    }

    private FrameworkElement? PreviewPath(string? path, double height)
        => GestureTrailPreview.MakePath(path ?? "",
            GestureTrailStyles.Resolve(Preferences.Settings.GestureTrailStyle),
            GestureTrailWidths.Resolve(Preferences.Settings.GestureTrailWidth), Preferences.Settings.GestureTrailFade,
            140, height, Accent, Armed);

    internal void BeginStroke(Point point)
    {
        if (_shape == null) return;
        _drawingRule = false;
        GestureShape.Visibility = GestureWatermark.Visibility = Visibility.Collapsed;
        StartStroke(point);
    }
    internal void BeginRuleStroke(Point point)
    {
        if (_rule == null) return;
        _drawingRule = true;
        RuleShape.Visibility = RuleArrows.Visibility = Visibility.Collapsed;
        RuleFeedback.Text = "";
        StartStroke(point);
    }

    private (int X, int Y) StrokePixels(Point point)
    {
        var canvas = _drawingRule ? RuleCanvas : GestureCanvas;
        if (PresentationSource.FromVisual(canvas) != null)
            point = canvas.PointToScreen(point);
        return ((int)Math.Round(point.X), (int)Math.Round(point.Y));
    }

    private void StartStroke(Point point)
    {
        // Re-read sensitivity and screen width at the start of each stroke, just as on hook reconfiguration.
        int width = _host == null ? 0 : Win32.PrimaryScreenWidth();
        _draw = new(_ => true, GestureGate.MinLegForScreen(width, Preferences.Settings.GestureSensitivity));
        var (x, y) = StrokePixels(point);
        _draw.OnRightDown(x, y);
        CurrentTrail.Clear(); CurrentTrail.Add(point);
    }
    internal void MoveStroke(Point point)
    {
        if (_draw is not { Pending: true } draw) return;
        var (x, y) = StrokePixels(point);
        draw.OnMove(x, y);
        CurrentTrail.Add(point);
    }
    internal void EndStroke(Point point)
    {
        if (_draw is not { Pending: true } draw) return;
        var (x, y) = StrokePixels(point);
        var verdict = draw.OnRightUp(x, y);
        var path = draw.Path;
        bool recordingRule = _drawingRule;
        CurrentTrail.Clear();
        if (System.Windows.Input.Mouse.Captured == (recordingRule ? RuleCanvas : GestureCanvas))
            System.Windows.Input.Mouse.Capture(null);
        if (verdict == PressVerdict.Fire)
        {
            if (recordingRule) AssignRulePath(path);
            else if (_shape != null)
            {
                if (Document.GestureShapes.FirstOrDefault(shape => shape != _shape && GestureGate.Normalize(shape.Path) == path) is { } duplicate)
                    BrandDialog.Warn(this, Title, Strings.Lf("Val_GestureDup", GestureGate.Arrows(path), duplicate.ToString()));
                else { PathBox.Text = path; Capture(); RefreshAll(); }
            }
        }
        else if (recordingRule) RuleFeedback.Text = Strings.Get("Gesture_RetryStroke");
        if (recordingRule) PaintRule(); else PaintShape();
    }
    private void AssignRulePath(string path)
    {
        Capture();
        if (_rule is not { } row) return;
        var shape = Document.GestureShapes.FirstOrDefault(shape => GestureGate.Normalize(shape.Path) == path);
        if (shape != null && FindRuleConflict(row, shape.Id) is { } conflict)
        {
            RuleFeedback.Text = Strings.Lf("Val_GestureDup", GestureGate.Arrows(path), conflict.ActionName);
            return;
        }
        if (shape == null)
        {
            shape = new() { Path = path };
            Document.GestureShapes.Add(shape);
        }
        row.Rule.ShapeId = shape.Id;
        RevealRule(row);
        if (row.Rule.ActionId.Length == 0 && row.Rule.Snapshot == null)
            ChooseActionButton.Focus();
    }
    internal void CancelStroke()
    {
        _draw = null;
        CurrentTrail?.Clear();
        if (_drawingRule) PaintRule(); else PaintShape();
    }
    private void CanvasDown(object sender, MouseButtonEventArgs e)
    {
        if (sender is not Grid canvas || (canvas == RuleCanvas ? _rule == null : _shape == null) || !canvas.CaptureMouse()) return;
        if (canvas == RuleCanvas) BeginRuleStroke(e.GetPosition(canvas));
        else BeginStroke(e.GetPosition(canvas));
        e.Handled = true;
    }
    private void CanvasMove(object sender, MouseEventArgs e)
    {
        if (sender == (_drawingRule ? RuleCanvas : GestureCanvas)) MoveStroke(e.GetPosition((Grid)sender));
    }
    private void CanvasUp(object sender, MouseButtonEventArgs e)
    {
        if (sender != (_drawingRule ? RuleCanvas : GestureCanvas) || _draw is not { Pending: true }) return;
        EndStroke(e.GetPosition((Grid)sender)); e.Handled = true;
    }
    private void CanvasCaptureLost(object sender, MouseEventArgs e) => CancelStroke();
    private void ShapeViewportChanged(object sender, System.Windows.Controls.ScrollChangedEventArgs e)
    {
        if (ShapeScroll.ViewportHeight <= 0) return;
        // Keep the whole recording area visible on short work areas, including wrapped direction help.
        double height = Math.Clamp(ShapeScroll.ViewportHeight - ShapePathFields.ActualHeight - 14, 40, 150);
        if (Math.Abs(GestureCanvas.Height - height) < 0.5) return;
        CancelStroke(); GestureCanvas.Height = height; PaintShape();
    }
}
