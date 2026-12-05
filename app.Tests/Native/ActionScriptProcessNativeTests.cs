using System.Diagnostics;
using Clockwork.Native;

namespace Clockwork.Tests.Native;

public class ActionScriptProcessNativeTests
{
    [Fact]
    public void Production_factory_refuses_implicit_native_access_from_tests()
        => Assert.Throws<InvalidOperationException>(() => ActionScriptProcessNative.Create(() => false));
    [Fact]
    public void Explicit_owned_process_reads_metadata_and_cpu_without_enumerating_or_modifying_other_processes()
    {
        using var source = ActionScriptProcessNative.CreateForTests(() => false, _ => [Process.GetCurrentProcess()]); var process = Assert.Single(source.Enumerate(null));
        Assert.Equal(Environment.ProcessId, process.Pid); Assert.Equal(source.SessionId, process.SessionId); Assert.True(source.ProcessorCount > 0); Assert.Equal(Environment.ProcessPath, process.ReadPath(), ignoreCase: true);
        Assert.NotNull(process.ReadStartedAt()); var first = process.ReadUsage(); var last = process.ReadUsage(); Assert.True(last.ProcessorTicks >= first.ProcessorTicks); Assert.True(last.MemoryBytes > 0);
        source.Dispose(); Assert.Throws<ObjectDisposedException>(() => process.ReadUsage()); Assert.Throws<ObjectDisposedException>(() => source.Enumerate(null));
    }
    [Fact]
    public void Pre_cancelled_enumeration_never_calls_the_backend()
    {
        int calls = 0; using var source = ActionScriptProcessNative.CreateForTests(() => true, _ => { calls++; return [Process.GetCurrentProcess()]; });
        Assert.Throws<OperationCanceledException>(() => source.Enumerate(null)); Assert.Equal(0, calls);
    }
    [Fact]
    public void Cancellation_after_enumeration_blocks_every_native_read_and_disposal_is_idempotent()
    {
        bool stopped = false; using var source = ActionScriptProcessNative.CreateForTests(() => stopped, _ => [Process.GetCurrentProcess()]); var process = Assert.Single(source.Enumerate(null)); stopped = true;
        Assert.Throws<OperationCanceledException>(() => process.ReadPath()); Assert.Throws<OperationCanceledException>(() => process.ReadUsage()); Assert.Throws<OperationCanceledException>(() => process.ReadStartedAt());
        process.Dispose(); process.Dispose(); Assert.Throws<ObjectDisposedException>(() => process.ReadPath());
    }
}
