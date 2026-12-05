using System.Diagnostics;
using Clockwork.Engine;
using Clockwork.ViewModels;
using Xunit;

public class PortProjectScanTests(ITestOutputHelper output)
{
    [Fact]
    public async Task Slow_directory_probes_run_once_per_directory_before_ui_filtering()
    {
        var entries = new List<PortEntry> { new() { Port = 3000, Owners = [new() { Pid = 123, WorkingDir = "slow-directory" }] }, new() { Port = 3001, Owners = [new() { Pid = 123, WorkingDir = "slow-directory" }] } };
        int probes = 0;
        var scanning = Stopwatch.StartNew();
        await Task.Run(() => PortReader.ClassifyProjects(entries, _ => { probes++; Thread.Sleep(100); return true; }));
        scanning.Stop();
        var watch = Stopwatch.StartNew();
        for (int i = 0; i < 20; i++) Assert.NotEmpty(PortsVm.Filter(entries, "", true, false));
        watch.Stop();
        output.WriteLine($"Simulated slow directory: scan={scanning.Elapsed.TotalMilliseconds:F1}ms; 20 filters={watch.Elapsed.TotalMilliseconds:F1}ms; probes={probes}");
        Assert.Equal(1, probes);
        Assert.All(entries, e => Assert.True(e.Owners[0].IsProject));
        Assert.True(watch.ElapsedMilliseconds < 1000);
    }
}
