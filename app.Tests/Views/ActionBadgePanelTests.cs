using System.Reflection;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;
using Clockwork.Core;
using Clockwork.Views;
using Border = System.Windows.Controls.Border;
using Button = System.Windows.Controls.Button;
using Grid = System.Windows.Controls.Grid;
using TextBlock = System.Windows.Controls.TextBlock;

namespace Clockwork.Tests.Views;

[Collection("WPF")]
public class ActionBadgePanelTests(WpfHost host)
{
    private static IEnumerable<T> Children<T>(DependencyObject parent) where T : DependencyObject
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i);
            if (child is T value) yield return value;
            foreach (var nested in Children<T>(child)) yield return nested;
        }
    }
    private static Button Tile(QuickPanelWindow panel, PanelTile tile) => (Button)typeof(QuickPanelWindow).GetMethod("MakeTile", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(panel, [tile])!;
    private static void Pump(Window window) => window.Dispatcher.Invoke(DispatcherPriority.Background, new Action(() => window.UpdateLayout()));
    private static Window Quiet(object body) => new() { Content = body, Width = 600, Height = 400, ShowActivated = false, WindowStartupLocation = WindowStartupLocation.Manual, Left = -10000 };
    private static Border Badge(Button tile) => Children<Border>(tile).Single(border => border.Child is TextBlock && !border.IsHitTestVisible && border.CornerRadius.TopLeft == 6);

    [Theory]
    [InlineData("compact", false)]
    [InlineData("normal", false)]
    [InlineData("roomy", true)]
    [InlineData("compact", true)]
    public void Long_badges_remain_within_the_tile_and_worker_updates_clear_without_replacing_the_button(string size, bool iconOnly)
    {
        host.Invoke(() =>
        {
            var state = new ActionButtonState(); state.SetBadge(new(new string('W', 32), "#123", "#abcdef"));
            var panel = new QuickPanelWindow([], look: new(TileSize: size, IconOnly: iconOnly));
            var tile = Tile(panel, new("action", "\uE774", () => { }) { ButtonState = state, Tip = "full title" });
            var window = Quiet(tile);
            try
            {
                window.Show(); Pump(window); var badge = Badge(tile); var text = Assert.IsType<TextBlock>(badge.Child);
                Assert.Equal(Visibility.Visible, badge.Visibility); Assert.Equal(32, text.Text.Length);
                Assert.Equal(System.Windows.Media.Color.FromRgb(0x11, 0x22, 0x33), Assert.IsType<SolidColorBrush>(badge.Background).Color);
                var bounds = badge.TransformToAncestor(tile).TransformBounds(new System.Windows.Rect(badge.RenderSize));
                Assert.True(bounds.Left >= -1 && bounds.Top >= -1 && bounds.Right <= tile.ActualWidth + 1 && bounds.Bottom <= tile.ActualHeight + 1, bounds.ToString());
                Exception? failure = null;
                var worker = new Thread(() => { try { state.SetBadge(new("updated", "#80112233", "#fff")); } catch (Exception error) { failure = error; } }) { IsBackground = true };
                worker.Start(); Assert.True(worker.Join(TimeSpan.FromSeconds(5))); Assert.Null(failure); Pump(window);
                Assert.Equal("updated", text.Text); Assert.Contains("updated", (string)tile.ToolTip);
                Assert.Equal("updated", System.Windows.Automation.AutomationProperties.GetHelpText(tile));
                state.SetBadge(null); Pump(window); Assert.Equal(Visibility.Collapsed, badge.Visibility);
                Assert.Equal("full title", tile.ToolTip); Assert.Empty(System.Windows.Automation.AutomationProperties.GetHelpText(tile));
            }
            finally { window.Close(); panel.Close(); }
        });
    }

    [Fact]
    public void Unloaded_tiles_stop_painting_and_reload_reads_the_latest_shared_state()
    {
        host.Invoke(() =>
        {
            var state = new ActionButtonState(); state.SetBadge(new("visible", null, null));
            var panel = new QuickPanelWindow([]); var tile = Tile(panel, new("action", "\uE774", () => { }) { ButtonState = state });
            var grid = new Grid(); grid.Children.Add(tile); var window = Quiet(grid);
            try
            {
                window.Show(); Pump(window); var badge = Badge(tile); var text = Assert.IsType<TextBlock>(badge.Child);
                Assert.Equal("visible", text.Text); grid.Children.Clear(); Pump(window); Assert.False(tile.IsLoaded);
                state.SetBadge(new("while hidden", null, null)); Pump(window); Assert.Equal("visible", text.Text);
                grid.Children.Add(tile); Pump(window); Assert.Equal("while hidden", text.Text); Assert.True(tile.IsLoaded);
            }
            finally { window.Close(); panel.Close(); }
        });
    }

    [Fact]
    public void Two_rendered_locations_share_updates_while_the_badge_does_not_take_mouse_or_keyboard_input()
    {
        host.Invoke(() =>
        {
            var state = new ActionButtonState(); var panel = new QuickPanelWindow([]); int runs = 0;
            var first = Tile(panel, new("first", "\uE774", () => runs++) { ButtonState = state });
            var second = Tile(panel, new("second", "\uE774", () => runs++) { ButtonState = state });
            var grid = new System.Windows.Controls.StackPanel(); grid.Children.Add(first); grid.Children.Add(second); var window = Quiet(grid);
            try
            {
                window.Show(); Pump(window); state.SetBadge(new("3", null, null)); Pump(window);
                Assert.Equal("3", ((TextBlock)Badge(first).Child).Text); Assert.Equal("3", ((TextBlock)Badge(second).Child).Text);
                Assert.False(Badge(first).IsHitTestVisible); Assert.False(Badge(first).Focusable);
                Assert.Same(QuickPanelWindow.EnterTarget(first), first.Tag); Assert.Equal(0, runs);
                grid.Children.Remove(first); Pump(window); state.SetBadge(new("4", null, null)); Pump(window);
                Assert.Equal("4", ((TextBlock)Badge(second).Child).Text); Assert.Equal(0, runs);
            }
            finally { window.Close(); panel.Close(); }
        });
    }
}
