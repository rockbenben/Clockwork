using Clockwork.Native;
using Clockwork.Engine;
using Clockwork.Core;

namespace Clockwork.Tests.Core;

public class ActionClipboardGateTests
{
    [Fact]
    public async Task Paste_and_ordinary_writes_serialize_but_the_same_thread_can_enter_the_writer()
    {
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously); var admitted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var api = new Clockwork.Tests.Native.ActionClipboardWriterTests.Api(); Task worker;
        using (ActionClipboardGate.Enter(() => false)) {
            ActionClipboardWriter.Execute(new("text", "nested"), () => false, new Clockwork.Tests.Native.ActionClipboardWriterTests.Api(), _ => true);
            worker = Task.Factory.StartNew(() => { started.SetResult(); ActionClipboardWriter.Execute(new("text", "other"), () => false, api, _ => true); admitted.SetResult(); }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
            // Do not await while holding a thread-affine monitor.
            Assert.True(SpinWait.SpinUntil(() => started.Task.IsCompleted, 3000)); Assert.False(admitted.Task.IsCompleted); Assert.Empty(api.Calls);
        }
        await worker.WaitAsync(TimeSpan.FromSeconds(3)); Assert.True(admitted.Task.IsCompleted); Assert.Contains("empty", api.Calls);
    }
    [Fact]
    public async Task A_waiting_clipboard_write_can_cancel_without_releasing_the_current_owner()
    {
        bool cancelled = false; Task task;
        using (ActionClipboardGate.Enter(() => false)) {
            task = Task.Run(() => Assert.Throws<OperationCanceledException>(() => ActionClipboardGate.Enter(() => Volatile.Read(ref cancelled))));
            Volatile.Write(ref cancelled, true); using var nested = ActionClipboardGate.Enter(() => false);
        }
        await task.WaitAsync(TimeSpan.FromSeconds(3));
    }
}
