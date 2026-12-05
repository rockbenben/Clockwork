using System.Diagnostics;
using Clockwork.Core;
using Clockwork.Native;

namespace Clockwork.Tests.Native;

public class ActionProcessNativeTests
{
    [Fact]
    public void Production_factory_rejects_test_hosts()
        => Assert.Throws<InvalidOperationException>(() => ActionProcessNative.Create(() => false));
    [Fact]
    public void Explicit_self_query_reads_path_and_start_time_from_one_owned_handle()
    {
        using var self = Process.GetCurrentProcess(); using var lease = ActionProcessNative.Open(self.Id, self.ProcessName, () => false);
        Assert.Equal(self.Id, lease.Id); Assert.Equal(Environment.ProcessPath, lease.ReadPath(), ignoreCase: true);
        Assert.InRange((lease.ReadStartTime() - self.StartTime).Duration(), TimeSpan.Zero, TimeSpan.FromMilliseconds(1));
    }
    [Fact]
    public void Explicit_self_enumeration_by_name_and_pid_returns_the_owned_process()
    {
        using var self = Process.GetCurrentProcess(); Assert.Contains(self.Id, ActionProcessNative.Find(ActionProcessInformation.Query(self.ProcessName), () => false));
        Assert.Equal(new[] { self.Id }, ActionProcessNative.Find(new("", self.Id), () => false));
        Assert.Empty(ActionProcessNative.Find(new("cw-test-" + Guid.NewGuid().ToString("N")), () => false));
    }
    [Fact]
    public void Cancelling_a_query_does_not_terminate_an_owned_child_and_its_exit_invalidates_the_retained_lease()
    {
        string executable = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "cmd.exe");
        var info = new ProcessStartInfo(executable) { UseShellExecute = false, CreateNoWindow = true, WindowStyle = ProcessWindowStyle.Hidden, RedirectStandardInput = true };
        info.ArgumentList.Add("/d"); info.ArgumentList.Add("/q"); info.ArgumentList.Add("/c"); info.ArgumentList.Add("set /p cw_process_probe= & exit /b 0");
        using var child = Process.Start(info); Assert.NotNull(child);
        try {
            bool stop = false; using var lease = ActionProcessNative.Open(child.Id, "cmd", () => stop);
            Assert.Equal(executable, lease.ReadPath(), ignoreCase: true);
            stop = true; Assert.Throws<OperationCanceledException>(() => lease.ReadPath()); Assert.False(child.HasExited); stop = false;
            child.StandardInput.WriteLine("done"); child.StandardInput.Close(); Assert.True(child.WaitForExit(5000)); Assert.Equal(0, child.ExitCode);
            Assert.Throws<InvalidOperationException>(() => lease.ReadStartTime());
        } finally {
            child.StandardInput.Close(); if (!child.WaitForExit(3000)) { child.Kill(); Assert.True(child.WaitForExit(3000)); }
        }
    }
    [Fact]
    public void A_different_name_cannot_adopt_the_owned_pid()
    {
        using var self = Process.GetCurrentProcess(); Assert.Throws<InvalidOperationException>(() => ActionProcessNative.Open(self.Id, "not-this-process", () => false));
    }
    [Fact]
    public void Cancelling_or_disposing_the_owned_handle_prevents_later_reads()
    {
        bool stop = false; var lease = ActionProcessNative.Open(Environment.ProcessId, "", () => stop);
        try { stop = true; Assert.Throws<OperationCanceledException>(() => lease.ReadPath()); stop = false; }
        finally { lease.Dispose(); }
        Assert.Throws<ObjectDisposedException>(() => lease.ReadStartTime()); lease.Dispose();
        Assert.Throws<OperationCanceledException>(() => ActionProcessNative.Open(Environment.ProcessId, "", () => true));
    }
    [Theory] [InlineData("")] [InlineData(".exe")] [InlineData("*")]
    public void Invalid_names_are_never_expanded_to_all_processes(string name)
        => Assert.Throws<System.IO.InvalidDataException>(() => ActionProcessNative.Find(new(name), () => false));
}
