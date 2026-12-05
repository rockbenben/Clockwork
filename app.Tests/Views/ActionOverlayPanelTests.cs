using System.Reflection;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;
using Clockwork.Core;
using Clockwork.Views;
using FontAwesome.Sharp;
using Border = System.Windows.Controls.Border;
using Button = System.Windows.Controls.Button;

namespace Clockwork.Tests.Views;

[Collection("WPF")]
public class ActionOverlayPanelTests(WpfHost host)
{
    private static IEnumerable<T> Children<T>(DependencyObject parent) where T : DependencyObject
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i); if (child is T value) yield return value;
            foreach (var nested in Children<T>(child)) yield return nested;
        }
    }
    private static void Pump(Window window) => window.Dispatcher.Invoke(DispatcherPriority.Background, new Action(window.UpdateLayout));

    [Theory]
    [InlineData("compact", false)]
    [InlineData("normal", false)]
    [InlineData("compact", true)]
    [InlineData("roomy", true)]
    public void Overlay_and_badge_keep_separate_bounds_and_live_updates_preserve_input_and_tooltips(string size, bool iconOnly)
    {
        host.Invoke(() =>
        {
            var state = new ActionButtonState(); state.SetBadge(new("7", null, null)); state.SetOverlay(ActionOverlay.Parse("fa:Solid_Circle:#f00", "ready"));
            var panel = new QuickPanelWindow([], look: new(TileSize: size, IconOnly: iconOnly));
            var tile = (Button)typeof(QuickPanelWindow).GetMethod("MakeTile", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(panel, [new PanelTile("action", "\uE774", () => { }) { ButtonState = state }])!;
            var window = new Window { Content = tile, Width = 600, Height = 400, ShowActivated = false, WindowStartupLocation = WindowStartupLocation.Manual, Left = -10000 };
            try
            {
                window.Show(); Pump(window);
                var overlay = Children<Border>(tile).Single(border => border.Child is IconBlock && border.CornerRadius.TopLeft == 3);
                var badge = Children<Border>(tile).Single(border => border.CornerRadius.TopLeft == 6 && !border.IsHitTestVisible);
                var glyph = Assert.IsType<IconBlock>(overlay.Child); Assert.Equal(IconChar.Circle, glyph.Icon); Assert.Equal(IconFont.Solid, glyph.IconFont);
                Assert.Equal(System.Windows.Media.Colors.Red, Assert.IsType<SolidColorBrush>(glyph.Foreground).Color);
                var rect = overlay.TransformToAncestor(tile).TransformBounds(new System.Windows.Rect(overlay.RenderSize));
                var badgeRect = badge.TransformToAncestor(tile).TransformBounds(new System.Windows.Rect(badge.RenderSize));
                Assert.True(rect.Left >= -1 && rect.Top >= -1 && rect.Right <= tile.ActualWidth + 1 && rect.Bottom <= tile.ActualHeight + 1, rect.ToString());
                Assert.False(rect.IntersectsWith(badgeRect), $"overlay={rect}; badge={badgeRect}"); Assert.False(overlay.IsHitTestVisible); Assert.False(overlay.Focusable);
                Assert.Contains("ready", (string)tile.ToolTip); Assert.Contains("7", System.Windows.Automation.AutomationProperties.GetHelpText(tile));
                state.SetBadge(new(new string('W', 32), null, null)); Pump(window);
                badgeRect = badge.TransformToAncestor(tile).TransformBounds(new System.Windows.Rect(badge.RenderSize));
                rect = overlay.TransformToAncestor(tile).TransformBounds(new System.Windows.Rect(overlay.RenderSize));
                Assert.False(rect.IntersectsWith(badgeRect), $"long badge: overlay={rect}; badge={badgeRect}");
                Exception? failure = null;
                var worker = new Thread(() => { try { state.SetOverlay(ActionOverlay.Parse("fa:Regular_Circle:#123", "updated")); } catch (Exception error) { failure = error; } }) { IsBackground = true };
                worker.Start(); Assert.True(worker.Join(TimeSpan.FromSeconds(5))); Assert.Null(failure); Pump(window);
                Assert.Equal(IconFont.Regular, Assert.IsType<IconBlock>(overlay.Child).IconFont); Assert.Contains("updated", (string)tile.ToolTip);
                state.SetOverlay(null); Pump(window); Assert.Equal(Visibility.Collapsed, overlay.Visibility); Assert.Equal(Visibility.Visible, badge.Visibility);
                Assert.DoesNotContain("updated", (string)tile.ToolTip); Assert.Same(tile.Tag, QuickPanelWindow.EnterTarget(tile));
            }
            finally { window.Close(); panel.Close(); }
        });
    }
}
