using System.Data;
using System.IO;
using Clockwork.Core;
using static Clockwork.Tests.Core.ActionMonitorTests;

namespace Clockwork.Tests.Core;

public class ActionMonitorOsdTests
{
    [Fact]
    public void Initial_set_shows_actual_readback_and_later_drag_cannot_rewrite_the_step_outputs()
    {
        var source = new Source(); var body = Body("set"); body.Steps[0].Inputs["targetBrightness"].Value = "53"; body.Steps[0].Inputs["showOsd"].Value = "true";
        ActionMonitorOsdRequest? request = null;
        var result = ActionFlowRunner.Run(body, Host(source) with { ShowMonitorOsd = (value, _) => request = value });
        Assert.True(result.Completed, result.Failure?.Error); Assert.NotNull(request); Assert.Equal(Primary, request.Placement);
        var item = Assert.Single(request.Items); Assert.Equal(55d, item.Brightness); Assert.Equal("", item.Error);
        var later = new Source(); Assert.Equal(80d, ActionMonitorOsd.Write(item.Device.Id, 79, () => later, () => false));
        Assert.Equal(55d, result.Variables["value"]); Assert.Equal(55d, Assert.IsType<DataTable>(result.Variables["results"]).Rows[0]["brightness"]);
        Assert.Equal(55d, item.Brightness); Assert.Equal(1, later.Disposals); Assert.Equal(1, later.Levels[Primary.Id].Disposals);
    }
    [Fact]
    public void Explicit_osd_only_reads_initial_brightness_and_combines_all_devices_on_the_pointer_monitor()
    {
        var source = new Source(); source.Levels[Primary.Id].Error = new IOException("disconnected"); ActionMonitorOsdRequest? request = null;
        var result = ActionMonitor.Execute(new("showBrightnessOsd", "all", "", 50, 5, false), () => source, () => false, value => request = value);
        Assert.False(result.Success); Assert.NotNull(request); Assert.Equal(Other, request.Placement); Assert.Equal(2, request.Items.Count);
        Assert.Null(request.Items[0].Brightness); Assert.Equal("disconnected", request.Items[0].Error); Assert.Equal(95d, request.Items[1].Brightness);
        Assert.All(source.Levels.Values, level => { Assert.Equal(0, level.Writes); Assert.Equal(1, level.Disposals); });
    }
    [Fact]
    public void An_unresolved_combined_placement_fails_before_any_device_is_written()
    {
        var source = new Source { MouseLogicalName = null }; bool shown = false;
        var result = ActionMonitor.Execute(new("set", "all", "", 50, 5, true), () => source, () => false, _ => shown = true);
        Assert.False(result.Success); Assert.False(shown); Assert.Equal(0, source.Opens); Assert.Equal(1, source.Disposals);
    }
    [Fact]
    public void Later_writes_revalidate_the_original_id_and_release_resources_on_failure_or_cancellation()
    {
        var missing = new Source(Other); Assert.Throws<InvalidOperationException>(() => ActionMonitorOsd.Write(Primary.Id, 70, () => missing, () => false));
        Assert.Equal(0, missing.Opens); Assert.Equal(1, missing.Disposals);
        var source = new Source(); source.Levels[Primary.Id].Error = new IOException("device rejected request");
        Assert.Contains("device rejected request", Assert.Throws<InvalidOperationException>(() => ActionMonitorOsd.Write(Primary.Id, 70, () => source, () => false)).Message);
        Assert.Equal(1, source.Disposals); Assert.Equal(1, source.Levels[Primary.Id].Disposals);
        var cancelled = new Source(); bool stop = false; cancelled.Levels[Primary.Id].OnWrite = () => stop = true;
        Assert.Throws<OperationCanceledException>(() => ActionMonitorOsd.Write(Primary.Id, 70, () => cancelled, () => stop));
        Assert.Equal(1, cancelled.Disposals); Assert.Equal(1, cancelled.Levels[Primary.Id].Disposals);
    }
    [Fact]
    public void Idle_clock_requires_two_uninterrupted_seconds_after_interaction_or_a_write()
    {
        long now = 100; var idle = new ActionMonitorOsdIdle(() => now);
        now = 2099; Assert.False(idle.Elapsed(false)); now = 2100; Assert.True(idle.Elapsed(false));
        idle.Touch(); now = 10000; Assert.False(idle.Elapsed(true)); now = 11999; Assert.False(idle.Elapsed(false)); now = 12000; Assert.True(idle.Elapsed(false));
        now = 10; Assert.False(idle.Elapsed(false)); now = 2009; Assert.False(idle.Elapsed(false)); now = 2010; Assert.True(idle.Elapsed(false));
    }
}
