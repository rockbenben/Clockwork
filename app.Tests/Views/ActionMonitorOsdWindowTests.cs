using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using Clockwork.Core;
using Clockwork.Native;
using Clockwork.Views;
using static Clockwork.Tests.Core.ActionMonitorTests;
using Slider = System.Windows.Controls.Slider;
using Button = System.Windows.Controls.Button;

namespace Clockwork.Tests.Views;

[Collection("WPF")]
public class ActionMonitorOsdWindowTests(WpfHost host)
{
    private static ActionMonitorOsdRequest Request(params ActionMonitorOsdItem[] items) => new(items.Length == 0 ? [new(Primary, 40, "")] : items, Primary);
    private static ActionMonitorOsdWindow Window(ActionMonitorOsdRequest request, Func<string, double, Func<bool>, double> write, Func<long>? clock = null, Action<string>? lateError = null)
        => new(request, write, placeWindow: false, clock: clock ?? (() => 0), lateError: lateError) { Left = -10000, Top = -10000 };
    private static Slider[] Sliders(ActionMonitorOsdWindow window) => ((StackPanel)window.FindName("RowsPanel")).Children.OfType<StackPanel>().SelectMany(panel => panel.Children.OfType<Slider>()).ToArray();
    private static TextBlock Error(ActionMonitorOsdWindow window) => ((StackPanel)((StackPanel)window.FindName("RowsPanel")).Children[0]).Children.OfType<TextBlock>().Last();
    private async Task Wait(Func<bool> condition)
    {
        var deadline = DateTime.UtcNow.AddSeconds(8); bool done = false;
        while (DateTime.UtcNow < deadline) { host.Invoke(() => done = condition()); if (done) return; await Task.Delay(10); }
        Assert.True(done, "OSD operation did not complete");
    }
    [Fact]
    public void Initial_render_does_not_write_and_unreadable_devices_are_disabled_without_stealing_foreground() => host.Invoke(() => {
        int writes = 0; nint foreground = Win32.GetForegroundWindow();
        var window = Window(Request(new(Primary, 40, ""), new(Other, null, "read failed")), (_, value, _) => { writes++; return value; });
        try {
            window.Show(); var sliders = Sliders(window); Assert.Equal(0, writes); Assert.Equal(40d, sliders[0].Value); Assert.False(sliders[1].IsEnabled);
            Assert.False(window.Topmost); Assert.False(window.ShowActivated); Assert.False(window.ShowInTaskbar); DesktopForegroundChecks.AssertUnchanged(foreground, Win32.GetForegroundWindow());
            Assert.Equal(0x08000000, Win32.GetWindowLong(new WindowInteropHelper(window).Handle, -20) & 0x08000000);
        } finally { window.Close(); }
    });
    [Fact]
    public async Task Rapid_drag_values_are_serialized_and_coalesced_to_the_latest_readback()
    {
        using var entered = new ManualResetEventSlim(); using var release = new ManualResetEventSlim(); var values = new List<double>(); ActionMonitorOsdWindow? window = null;
        int active = 0, maximum = 0;
        try {
            host.Invoke(() => { window = Window(Request(), (_, value, _) => { int count = Interlocked.Increment(ref active); maximum = Math.Max(maximum, count); lock (values) values.Add(value); if (value == 50) { entered.Set(); release.Wait(TimeSpan.FromSeconds(8)); } Interlocked.Decrement(ref active); return value + 1; }); window.Show(); Sliders(window)[0].Value = 50; });
            Assert.True(entered.Wait(TimeSpan.FromSeconds(8)));
            host.Invoke(() => { Sliders(window!)[0].Value = 60; Sliders(window!)[0].Value = 70; }); release.Set();
            await Wait(() => window!.WritesComplete.IsCompleted); host.Invoke(() => { window!.WritesComplete.GetAwaiter().GetResult(); Assert.Equal(71, Sliders(window)[0].Value); });
            Assert.Equal(new double[] { 50, 70 }, values); Assert.Equal(1, maximum);
        } finally { release.Set(); host.Invoke(() => window?.Close()); }
    }
    [Fact]
    public async Task Write_and_interaction_pause_idle_and_failure_restores_actual_value_without_retry()
    {
        using var entered = new ManualResetEventSlim(); using var release = new ManualResetEventSlim(); ActionMonitorOsdWindow? window = null; long now = 0; int calls = 0;
        try {
            host.Invoke(() => { window = Window(Request(), (_, _, _) => { Interlocked.Increment(ref calls); entered.Set(); release.Wait(TimeSpan.FromSeconds(8)); throw new InvalidOperationException("hardware rejected write"); }, () => now); window.Show(); Sliders(window)[0].Value = 80; });
            Assert.True(entered.Wait(TimeSpan.FromSeconds(8)));
            host.Invoke(() => { now = 10000; window!.TickIdle(); Assert.True(window.IsVisible); }); release.Set(); await Wait(() => window!.WritesComplete.IsCompleted);
            host.Invoke(() => {
                window!.WritesComplete.GetAwaiter().GetResult(); Assert.Equal("hardware rejected write", Error(window).Text); Assert.Equal(40, Sliders(window)[0].Value);
                window.Interaction(true); now = 20000; window.TickIdle(); Assert.True(window.IsVisible); window.Interaction(false);
                now = 21999; window.TickIdle(); Assert.True(window.IsVisible); now = 22000; window.TickIdle(); Assert.False(window.IsVisible);
            }); Assert.Equal(1, calls);
        } finally { release.Set(); host.Invoke(() => window?.Close()); }
    }
    [Theory] [InlineData(false)] [InlineData(true)]
    public async Task Closing_cancels_pending_values_and_reports_only_genuine_late_errors(bool fail)
    {
        using var entered = new ManualResetEventSlim(); using var release = new ManualResetEventSlim(); ActionMonitorOsdWindow? window = null; int calls = 0; bool cancelled = false; var errors = new List<string>();
        try {
            host.Invoke(() => { window = Window(Request(), (_, value, stopped) => { Interlocked.Increment(ref calls); entered.Set(); release.Wait(TimeSpan.FromSeconds(8)); cancelled = stopped(); if (fail) throw new InvalidOperationException("late native failure"); if (cancelled) throw new OperationCanceledException(); return value; }, lateError: errors.Add); window.Show(); Sliders(window)[0].Value = 60; });
            Assert.True(entered.Wait(TimeSpan.FromSeconds(8))); host.Invoke(() => { Sliders(window!)[0].Value = 90; window!.Close(); }); release.Set();
            await Wait(() => window!.WritesComplete.IsCompleted); host.Invoke(() => window!.WritesComplete.GetAwaiter().GetResult());
            Assert.True(cancelled); Assert.Equal(1, calls); Assert.Equal(fail ? new[] { "late native failure" } : [], errors);
        } finally { release.Set(); host.Invoke(() => window?.Close()); }
    }
    [Fact]
    public void Replacing_or_disposing_the_app_owned_osd_closes_the_previous_window() => host.Invoke(() => {
        using var center = new ActionMonitorOsdCenter(placeWindows: false);
        center.Show(Request(), (_, value, _) => value, _ => { }); var first = center.Window; Assert.NotNull(first);
        center.Show(Request(new ActionMonitorOsdItem(Other, 95, "")), (_, value, _) => value, _ => { }); var second = center.Window;
        Assert.NotNull(second); Assert.NotSame(first, second); Assert.False(first.IsVisible); Assert.True(second.IsVisible);
        center.Dispose(); Assert.False(second.IsVisible); Assert.Null(center.Window);
        Assert.Throws<ObjectDisposedException>(() => center.Show(Request(), (_, value, _) => value, _ => { }));
    });
    [Fact]
    public void Many_long_rows_scroll_with_the_close_button_inside_the_small_window_and_numeric_sliders_remain_ltr() => host.Invoke(() => {
        var request = Request(Enumerable.Range(0, 15).Select(i => new ActionMonitorOsdItem(Primary with { Id = "id-" + i, Name = new string('W', 160) }, i, new string('e', 180))).ToArray());
        var window = Window(request, (_, value, _) => value); window.FlowDirection = System.Windows.FlowDirection.RightToLeft;
        try {
            window.Show(); window.MaxHeight = 392; window.Width = 280; window.UpdateLayout(); var scroll = (ScrollViewer)window.FindName("RowsScroll");
            Assert.True(scroll.ScrollableHeight > 0); Assert.InRange(window.ActualHeight, 1, 392); Assert.All(Sliders(window), slider => Assert.Equal(System.Windows.FlowDirection.LeftToRight, slider.FlowDirection));
            var button = (Button)window.FindName("CloseButton"); var bounds = button.TransformToAncestor(window).TransformBounds(new System.Windows.Rect(0, 0, button.ActualWidth, button.ActualHeight));
            Assert.InRange(bounds.Top, 0, window.ActualHeight); Assert.InRange(bounds.Bottom, 1, window.ActualHeight); Assert.InRange(bounds.Right, 1, window.ActualWidth);
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); Assert.False(window.IsVisible);
        } finally { window.Close(); }
    });
}
