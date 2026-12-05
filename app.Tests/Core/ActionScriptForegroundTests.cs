using Clockwork.Core;

namespace Clockwork.Tests.Core;

public class ActionScriptForegroundTests
{
    [Theory] [InlineData(false)] [InlineData(true)]
    public async Task Denied_restore_waits_for_a_successful_retry_and_observer_errors_cannot_release_input(bool throws)
    {
        bool allow = false; int calls = 0;
        using var gate = new ActionScriptForegroundGate(() => { calls++; if (throws && !allow) throw new InvalidOperationException(); return allow; });
        gate.Changed += () => throw new InvalidOperationException("observer");
        var task = Task.Run(() => gate.BeforeInput(() => false));
        try
        {
            await Wait(() => gate.Blocked); Assert.False(task.IsCompleted);
            if (throws) Assert.Throws<InvalidOperationException>(() => gate.Retry()); else Assert.False(gate.Retry());
            Assert.True(gate.Blocked); allow = true; Assert.True(gate.Retry()); await task.WaitAsync(TimeSpan.FromSeconds(3)); Assert.False(gate.Blocked); Assert.Equal(3, calls);
        }
        finally { gate.Dispose(); try { await task.WaitAsync(TimeSpan.FromSeconds(3)); } catch (OperationCanceledException) { } }
    }
    [Theory] [InlineData(false)] [InlineData(true)]
    public async Task Cancellation_or_disposal_unblocks_a_denied_input_without_injection(bool dispose)
    {
        bool cancelled = false; int input = 0; using var gate = new ActionScriptForegroundGate(() => false);
        var task = Task.Run(() => { gate.BeforeInput(() => Volatile.Read(ref cancelled)); input++; });
        await Wait(() => gate.Blocked); if (dispose) gate.Dispose(); else Volatile.Write(ref cancelled, true);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => task.WaitAsync(TimeSpan.FromSeconds(3))); Assert.Equal(0, input);
    }
    [Fact]
    public void Normal_runs_do_not_install_the_debug_foreground_boundary()
    {
        var host = new ActionFlowHost { OpenUrl = _ => { }, BeforeScriptForeground = _ => Assert.Fail("normal run") };
        Assert.Same(host, ActionScriptForegroundHosts.Wrap(host));
    }
    [Fact]
    public void Reads_and_session_factories_restore_before_capture_and_cancellation_prevents_the_native_call()
    {
        int restores = 0; bool cancelled = false;
        using var debug = new ActionScriptDebugSession("test", "void Main() {}");
        var host = ActionScriptForegroundHosts.Wrap(new() { OpenUrl = _ => { }, ScriptDebug = debug,
            BeforeScriptForeground = _ => restores++,
            ReadSelectedText = (_, _) => { Assert.Equal(1, restores); return new(true, "selection"); },
            SendKeys = (_, _) => Assert.Equal(2, restores),
            CreateKeyInput = _ => { Assert.Equal(3, restores); return null!; },
            CreateTextOutput = _ => { Assert.Equal(4, restores); return null!; },
            ReadScriptSelectionText = (_, _, _, _) => { Assert.Equal(5, restores); return "text"; } });
        Assert.True(host.ReadSelectedText(new(0, "UnicodeText", false), () => false).Success);
        host.SendKeys!("a", () => false); host.CreateKeyInput!(() => false); host.CreateTextOutput!(() => false);
        host.ReadScriptSelectionText!(new(0, "text"), () => false, () => false, _ => { });
        cancelled = true; Assert.Throws<OperationCanceledException>(() => host.SendKeys("b", () => cancelled)); Assert.Equal(5, restores);
    }
    [Fact]
    public void Queries_and_release_operations_keep_the_cleanup_path_without_reactivating_a_lost_window()
    {
        int restores = 0; var native = new Input(); using var debug = new ActionScriptDebugSession("test", "void Main() {}");
        var host = ActionScriptForegroundHosts.Wrap(new() { OpenUrl = _ => { }, ScriptDebug = debug, BeforeScriptForeground = _ => restores++, CreateMouse = _ => native, CreateKeyOperations = _ => native });
        var mouse = host.CreateMouse!(() => false); var keys = host.CreateKeyOperations!(() => false);
        mouse.Current(); mouse.PrimarySize(); mouse.Window(1); keys.State(1, true);
        mouse.Button("left", false); mouse.Modifier(17, false); keys.SetKey(17, false); keys.SetVirtual(false, 0); Assert.Equal(0, restores);
        mouse.Move(new(1, 2)); mouse.Click("left", 1); mouse.Scroll(0, 1); mouse.Button("left", true); mouse.Modifier(17, true); keys.SetKey(17, true); keys.SetVirtual(true, 1); Assert.Equal(7, restores); Assert.Equal(11, native.Effects);
    }
    [Theory] [InlineData(false)] [InlineData(true)]
    public async Task Actual_runtime_selection_is_held_at_the_source_call_until_retry_or_stop(bool stop)
    {
        const string source = "string Main()\n{\n return qk.Selection.GetText();\n}";
        var action = ActionScriptTests.Script(source); using var debug = new ActionScriptDebugSession(action.Id, source);
        bool allow = false; int reads = 0; using var gate = new ActionScriptForegroundGate(() => allow);
        var task = new ActionRuntime().RunAsync(action, new() { OpenUrl = _ => { }, ScriptDebug = debug, BeforeScriptForeground = gate.BeforeInput,
            ReadScriptSelectionText = (_, _, _, _) => { reads++; return "selected"; } });
        try
        {
            await Wait(() => gate.Blocked); Assert.Equal(3, debug.CurrentPoint?.Line); Assert.Null(debug.State.Pause); Assert.Equal(0, reads);
            if (stop) debug.Stop(); else { allow = true; Assert.True(gate.Retry()); }
            var result = await task.WaitAsync(TimeSpan.FromSeconds(8)); Assert.Equal(stop, result.Cancelled); Assert.Equal(!stop, result.Completed); Assert.Equal(stop ? 0 : 1, reads);
            if (!stop) Assert.Equal("selected", result.ReturnValue); Assert.Null(debug.CurrentPoint);
        }
        finally { debug.Stop(); gate.Dispose(); await task.WaitAsync(TimeSpan.FromSeconds(8)); }
    }
    private static async Task Wait(Func<bool> ready)
    { using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(8)); while (!ready()) await Task.Delay(10, timeout.Token); }
    private sealed class Input : IActionMouse, IActionKeyOperations
    {
        internal int Effects;
        public ActionMouseSnapshot Current() => new(new(0, 0), "");
        public ActionMousePoint PrimarySize() => new(100, 100);
        public ActionWindowRect Window(long handle) => new(0, 0, 100, 100);
        public ActionKeyState State(ushort key, bool actual) => new(false, false);
        public void Move(ActionMousePoint point) => Effects++;
        public void Click(string button, int count) => Effects++;
        public void Scroll(long horizontal, long vertical) => Effects++;
        public void Button(string button, bool down) => Effects++;
        public void Modifier(ushort key, bool down) => Effects++;
        public void SetKey(ushort key, bool down) => Effects++;
        public void SetVirtual(bool down, long keepMs) => Effects++;
    }
}
