using System.IO;
using System.Diagnostics;
using Clockwork.Engine;
using Clockwork.I18n;
using Xunit;

public class PortReleaseTests
{
    [Theory]
    [InlineData(true, true, true, true)]
    [InlineData(false, true, true, false)]
    [InlineData(true, false, true, false)]
    [InlineData(true, true, false, true)]
    public void Release_checks_identity_listener_and_exit_result(bool sameIdentity, bool listening, bool exits, bool expectedKill)
    {
        using var current = Process.GetCurrentProcess();
        var owner = new PortOwner { Pid = current.Id, StartTimeUtcTicks = current.StartTime.ToUniversalTime().Ticks + (sameIdentity ? 0 : 1) };
        bool killed = false;
        Process? opened = null;
        var result = PortReader.ReleaseOwner(owner, 12345,
            pid => opened = Process.GetProcessById(pid),
            (pid, port) => { Assert.Equal(owner.Pid, pid); Assert.Equal(12345, port); return listening; },
            process => { Assert.Same(opened, process); killed = true; },
            process => { Assert.Same(opened, process); Assert.True(killed); return exits; });
        Assert.Equal(expectedKill, killed);
        Assert.Equal(!sameIdentity ? Strings.Get("Ports_OwnerChanged") : expectedKill && !exits ? Strings.Get("Ports_ExitTimeout") : "", result);
    }

    [Fact]
    public void Missing_identity_never_opens_or_terminates_a_process()
    {
        var error = PortReader.ReleaseOwner(new PortOwner { Pid = 123 }, 12345,
            _ => throw new Exception("must not open"), (_, _) => throw new Exception("must not query"),
            _ => throw new Exception("must not kill"), _ => throw new Exception("must not wait"));
        Assert.Equal(Strings.Get("Ports_IdentityUnavailable"), error);
    }

    [Fact]
    public void Listener_query_failure_never_terminates_a_process()
    {
        using var current = Process.GetCurrentProcess();
        bool killed = false;
        var owner = new PortOwner { Pid = current.Id, StartTimeUtcTicks = current.StartTime.ToUniversalTime().Ticks };
        var error = PortReader.ReleaseOwner(owner, 12345, Process.GetProcessById,
            (_, _) => throw new IOException("query failed"), _ => killed = true, _ => true);
        Assert.False(killed);
        Assert.Equal("query failed", error);
    }
    [Fact]
    public async Task FreePort_terminates_only_its_isolated_listener()
    {
        var start = new ProcessStartInfo("powershell.exe")
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true,
        };
        start.ArgumentList.Add("-NoProfile");
        start.ArgumentList.Add("-NonInteractive");
        start.ArgumentList.Add("-Command");
        start.ArgumentList.Add("$listener=[Net.Sockets.TcpListener]::new([Net.IPAddress]::Loopback,0); $listener.Start(); [Console]::WriteLine($listener.LocalEndpoint.Port); Start-Sleep -Seconds 60");
        using var child = Process.Start(start)!;
        try
        {
            var line = await child.StandardOutput.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(20));
            Assert.True(int.TryParse(line, out var port), line);
            var entry = Assert.Single(PortReader.GetEntries(), e => e.Port == port);
            Assert.Equal(child.Id, Assert.Single(entry.Owners).Pid);
            Assert.NotNull(entry.Owners[0].StartTimeUtcTicks);
            Assert.Equal("", PortReader.FreePort(entry));
            Assert.True(child.WaitForExit(2000));
        }
        finally
        {
            if (!child.HasExited) { child.Kill(entireProcessTree: true); child.WaitForExit(2000); }
        }
    }
}
