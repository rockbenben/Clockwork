using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using Xunit;
using ScrollBar = System.Windows.Controls.Primitives.ScrollBar;
using Orientation = System.Windows.Controls.Orientation;
using Size = System.Windows.Size;
using Clockwork.Views;

namespace Clockwork.Tests.Views;

[Collection("WPF")]
public class ScrollBarDragTests(WpfHost host)
{
    private static IEnumerable<T> Descendants<T>(DependencyObject root) where T : DependencyObject
    {
        for (int i = 0; i < System.Windows.Media.VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = System.Windows.Media.VisualTreeHelper.GetChild(root, i);
            if (child is T found) yield return found;
            foreach (var item in Descendants<T>(child)) yield return item;
        }
    }



    [Fact]
    public void Editor_track_maps_a_small_drag_to_a_small_scroll()
    {
        host.Invoke(() =>
        {
            var editor = new ReminderEditorWindow(new Clockwork.Core.Reminder { Message = "Scroll test" });
            editor.MaxHeight = 392;
            editor.ShowActivated = false;
            editor.Left = -10000;
            editor.WindowStartupLocation = WindowStartupLocation.Manual;
            try
            {
                editor.Show();
                ((Expander)editor.FindName("AdvExp")).IsExpanded = true;
                editor.SizeToContent = SizeToContent.Manual;
                editor.MaxHeight = editor.Height = 392;
                editor.UpdateLayout();
                var scroll = ((System.Windows.Controls.Grid)editor.Content).Children.OfType<ScrollViewer>().Single();
                var bar = (ScrollBar)scroll.Template.FindName("PART_VerticalScrollBar", scroll);
                var track = (Track)bar.Template.FindName("PART_Track", bar);
                var delta = track.ValueFromDistance(0, 5);
                Assert.True(delta > 0 && delta < bar.Maximum / 2,
                    $"delta={delta}, max={bar.Maximum}, viewport={bar.ViewportSize}, height={bar.ActualHeight}, track={track.ActualHeight}");
                scroll.ScrollToTop();
                editor.UpdateLayout();
                track.Thumb.RaiseEvent(new DragStartedEventArgs(0, 0));
                track.Thumb.RaiseEvent(new DragDeltaEventArgs(0, 5));
                editor.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
                editor.UpdateLayout();
                Assert.InRange(scroll.VerticalOffset, 1, scroll.ScrollableHeight / 2);
            }
            finally { editor.Close(); }
        });
    }

    [Fact]
    public void Vertical_thumb_movement_is_proportional_to_its_track()
    {
        host.Invoke(() =>
        {
            var bar = new ScrollBar { Orientation = Orientation.Vertical, Width = 10, Height = 200,
                Minimum = 0, Maximum = 1000, ViewportSize = 200 };
            bar.Style = (Style)System.Windows.Application.Current.FindResource(typeof(ScrollBar));
            bar.ApplyTemplate();
            bar.Measure(new Size(10, 200));
            bar.Arrange(new Rect(0, 0, 10, 200));
            bar.UpdateLayout();
            var track = (Track)bar.Template.FindName("PART_Track", bar);
            Assert.Equal(Orientation.Vertical, track.Orientation);
            Assert.InRange(System.Math.Abs(track.ValueFromDistance(0, 5)), 20, 50);
        });
    }
}
