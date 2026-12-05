using System.Diagnostics;
using System.IO;
using Clockwork.Core;
using Clockwork.Engine;

namespace Clockwork.Tests.Engine;

public class ActionProcessRunnerNativeTests
{
    private static string Cmd => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "cmd.exe");
    private static ActionRunProcessRequest Request(string arguments) => new(Cmd, arguments, WindowStyle: "1", OutputEncoding: "utf8") { Outputs = new HashSet<string> { "stdoutOnly", "stderr", "exitCode" } };
    [Fact]
    public async Task An_owned_console_can_fill_both_pipes_and_exit_nonzero_without_deadlock_or_a_false_start_failure()
    {
        var request = Request("/d /q /c \"echo %CW_RUN_CHILD_VALUE% & (for /l %i in (1,1,5000) do @echo out%i) & (for /l %i in (1,1,5000) do @echo err%i 1>&2) & exit /b 7\"") with { Environment = "CW_RUN_CHILD_VALUE=child-only" };
        var runner = new ActionProcessRunner(Path.Combine(Path.GetTempPath(), "Clockwork.exe"), ActionProcessRunner.StartNative);
        using var cancel = new CancellationTokenSource(TimeSpan.FromSeconds(15)); var result = await runner.Run(request, () => cancel.IsCancellationRequested);
        Assert.True(result.Success, result.Error); Assert.Equal(7L, result.Outputs["exitCode"]);
        Assert.Contains("child-only", (string)result.Outputs["stdoutOnly"]); Assert.Contains("out5000", (string)result.Outputs["stdoutOnly"]); Assert.Contains("err5000", (string)result.Outputs["stderr"]);
    }
    [Fact]
    public async Task Cancelling_blocked_native_pipe_reads_returns_without_killing_the_owned_process()
    {
        Process? owner = null; var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var cancel = new CancellationTokenSource();
        var runner = new ActionProcessRunner(Path.Combine(Path.GetTempPath(), "Clockwork.exe"), info => {
            var child = Process.Start(info)!;
            try { owner = Process.GetProcessById(child.Id); _ = owner.SafeHandle; var wrapped = new ActionProcessRunner.NativeProcess(child, true); started.TrySetResult(); return wrapped; }
            catch { child.Dispose(); throw; }
        });
        var pending = runner.Run(Request("/d /q /c \"for /l %i in (1,1,1000000000) do @rem\""), () => cancel.IsCancellationRequested);
        bool completed = false, alive = false;
        try {
            await started.Task; cancel.Cancel(); completed = await Task.WhenAny(pending, Task.Delay(2500)) == pending;
            alive = !owner!.HasExited;
        } finally {
            if (owner != null) { try { if (!owner.HasExited) { owner.Kill(); Assert.True(owner.WaitForExit(5000)); } } finally { owner.Dispose(); } }
            cancel.Cancel(); try { await pending; } catch (OperationCanceledException) { }
        }
        Assert.True(completed, "Native capture cancellation left a reader blocked"); Assert.True(alive, "Cancelling capture terminated the owned child");
        await Assert.ThrowsAsync<OperationCanceledException>(() => pending);
    }
}
