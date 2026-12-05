using System.IO;
using Clockwork.Core;
using Clockwork.Native;
using Clockwork.Tests.Core;

namespace Clockwork.Tests.Native;

public class ActionMonitorNativeTests
{
    private sealed class Platform : IActionMonitorPlatform
    {
        public ActionMonitorCatalog Snapshot = new([new(ActionMonitorTests.Primary, 99, true)], "DISPLAY1");
        public long Opened; public Action? OnCapture, OnOpen;
        public readonly ActionMonitorTests.Brightness Brightness = new();
        public ActionMonitorCatalog Capture() { OnCapture?.Invoke(); return Snapshot; }
        public IActionMonitorBrightness Open(long handle, Func<bool> cancelled) { Opened = handle; OnOpen?.Invoke(); return Brightness; }
    }
    [Fact]
    public void Catalog_capture_never_opens_hardware_and_open_revalidates_the_device_identity()
    {
        var platform = new Platform(); using var source = new ActionMonitorNative.Source(platform, () => false);
        Assert.Single(source.Devices); Assert.Equal(0, platform.Opened);
        platform.Snapshot = new([new(ActionMonitorTests.Primary, 101, true)], "DISPLAY2");
        using (var brightness = source.Open(source.Devices[0])) Assert.Equal(40, brightness.Read());
        Assert.Equal(101, platform.Opened); Assert.Equal(1, platform.Brightness.Disposals); Assert.Equal("DISPLAY1", source.MouseLogicalName);
    }
    [Theory] [InlineData("missing")] [InlineData("clone")] [InlineData("logical")]
    public void Missing_ambiguous_or_nonphysical_identity_is_never_sent_to_the_brightness_backend(string kind)
    {
        var platform = new Platform(); using var source = new ActionMonitorNative.Source(platform, () => false);
        platform.Snapshot = kind switch {
            "missing" => new([], null), "logical" => new([new(ActionMonitorTests.Primary, 99, false)], "DISPLAY1"),
            _ => new([new(ActionMonitorTests.Primary, 99, true), new(ActionMonitorTests.Other, 99, true)], "DISPLAY1"),
        };
        Assert.Throws<InvalidOperationException>(() => source.Open(source.Devices[0])); Assert.Equal(0, platform.Opened);
    }
    [Fact]
    public void Stop_after_open_releases_the_lease_before_returning_to_the_runner()
    {
        var platform = new Platform(); bool stop = false; using var source = new ActionMonitorNative.Source(platform, () => stop);
        platform.OnOpen = () => stop = true;
        Assert.Throws<OperationCanceledException>(() => source.Open(source.Devices[0])); Assert.Equal(1, platform.Brightness.Disposals); Assert.Equal(0, platform.Brightness.Reads);
    }
    [Fact]
    public void Stop_during_identity_revalidation_prevents_open_and_a_closed_source_stays_closed()
    {
        var platform = new Platform(); bool stop = false; var source = new ActionMonitorNative.Source(platform, () => stop); platform.OnCapture = () => stop = true;
        Assert.Throws<OperationCanceledException>(() => source.Open(source.Devices[0])); Assert.Equal(0, platform.Opened);
        source.Dispose(); stop = false; Assert.Throws<ObjectDisposedException>(() => source.Open(source.Devices[0]));
        Assert.Throws<InvalidOperationException>(() => ActionMonitorNative.Create(() => false));
    }
    [Theory] [InlineData(10, 50, 90, 50)] [InlineData(20, 20, 40, 0)] [InlineData(20, 40, 40, 100)]
    public void Device_units_are_normalized_using_the_reported_range(uint minimum, uint current, uint maximum, double expected)
        => Assert.Equal(expected, ActionMonitorNative.Normalize(minimum, current, maximum));
    [Theory] [InlineData(-10, 20)] [InlineData(160, 40)] [InlineData(53, 31)] [InlineData(52.5, 31)]
    public void Percentages_are_clamped_and_rounded_to_the_nearest_device_step(double percentage, uint expected)
        => Assert.Equal(expected, ActionMonitorNative.Raw(20, 40, percentage));
    [Fact]
    public void Unusable_or_nonfinite_ranges_are_not_fabricated_as_zero_brightness()
    {
        Assert.Throws<InvalidDataException>(() => ActionMonitorNative.Normalize(0, 0, 0)); Assert.Throws<InvalidDataException>(() => ActionMonitorNative.Normalize(20, 10, 80));
        Assert.Throws<InvalidDataException>(() => ActionMonitorNative.Raw(0, 0, 50)); Assert.Throws<InvalidDataException>(() => ActionMonitorNative.Raw(0, 100, double.NaN));
    }
}
