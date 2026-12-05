using System.Diagnostics;
using System.IO;
using Clockwork.Core;
using Clockwork.Engine;

namespace Clockwork.Tests.Engine;

public class ActionScriptProcessExecutorTests
{
    private sealed class PendingReader : TextReader
    {
        public override async ValueTask<int> ReadAsync(Memory<char> buffer, CancellationToken cancellationToken = default)
        { await Task.Delay(Timeout.Infinite, cancellationToken); return 0; }
    }
    private sealed class Child : IActionScriptChild
    {
        internal bool Exited = true, Disposed, FailKill;
        internal int Kills;
        public int Id => 1;
        public bool HasExited => Exited;
        public int ExitCode => 12;
        public TextReader? Stdout { get; init; } = new StringReader("out");
        public TextReader? Stderr { get; init; } = new StringReader("error");
        public void KillTree() { Kills++; if (FailKill) throw new IOException("kill failed"); Exited = true; }
        public void Dispose() { Disposed = true; Stdout?.Dispose(); Stderr?.Dispose(); }
    }
    private static ActionScriptProcessLaunch Launch() => new("owned.exe", new[] { "a b", "", "a\"b", "tail\\" }, "work dir");
    [Fact]
    public void Preparation_keeps_argument_boundaries_and_run_uses_hidden_strict_streams()
    {
        var ordinary = ActionScriptProcessExecutor.Prepare(Launch()); Assert.False(ordinary.UseShellExecute); Assert.Equal(Launch().Arguments, ordinary.ArgumentList); Assert.False(ordinary.RedirectStandardOutput);
        var captured = ActionScriptProcessExecutor.Prepare(Launch(), "utf-8"); Assert.True(captured.CreateNoWindow); Assert.Equal(ProcessWindowStyle.Hidden, captured.WindowStyle); Assert.True(captured.RedirectStandardOutput); Assert.True(captured.RedirectStandardError);
        Assert.Throws<System.Text.DecoderFallbackException>(() => captured.StandardOutputEncoding!.GetString(new byte[] { 255 }));
    }
    [Fact]
    public void A_completed_run_keeps_nonzero_exit_and_both_streams_without_termination()
    {
        var child = new Child(); using var runner = new ActionScriptProcessExecutor(_ => child, _ => { }, () => { });
        var result = runner.Run(new(Launch(), "utf-8", 0), () => false, _ => { }); Assert.Equal(new(12, "out", "error"), result); Assert.Equal(0, child.Kills); Assert.True(child.Disposed);
    }
    [Theory] [InlineData(false)] [InlineData(true)]
    public void Timeout_or_stop_kills_the_owned_tree_and_joins_the_cancelled_readers(bool stop)
    {
        var child = new Child { Exited = false, Stdout = new PendingReader(), Stderr = new PendingReader() }; long time = 0; bool stopped = false;
        using var runner = new ActionScriptProcessExecutor(_ => { stopped = stop; return child; }, _ => { }, () => { }, () => Interlocked.Add(ref time, 10));
        var error = Assert.ThrowsAny<Exception>(() => runner.Run(new(Launch(), "utf-8", stop ? 0 : 10), () => stopped, _ => { }));
        if (stop) Assert.IsType<OperationCanceledException>(error); else Assert.Equal("PROCESS_TIMEOUT", Assert.IsType<ActionScriptProcessException>(error).Code);
        Assert.Equal(1, child.Kills); Assert.True(child.Disposed);
    }
    [Fact]
    public void Kill_failure_is_reported_without_replacing_the_timeout()
    {
        var child = new Child { Exited = false, FailKill = true, Stdout = new PendingReader(), Stderr = new PendingReader() }; long time = 0; var warnings = new List<string>();
        using var runner = new ActionScriptProcessExecutor(_ => child, _ => { }, () => { }, () => Interlocked.Add(ref time, 10)); var error = Assert.Throws<ActionScriptProcessException>(() => runner.Run(new(Launch(), "utf-8", 10), () => false, warnings.Add));
        Assert.Equal("PROCESS_TIMEOUT", error.Code); Assert.Equal("kill failed", Assert.Single(warnings)); Assert.True(child.Disposed);
    }
    [Theory] [InlineData(false)] [InlineData(true)]
    public void Stream_overflow_fails_before_reading_unbounded_data_and_terminates_the_owned_child(bool stderr)
    {
        var child = new Child { Exited = false, Stdout = new StringReader(stderr ? "" : new string('x', 524289)), Stderr = new StringReader(stderr ? new string('x', 524289) : "") };
        using var runner = new ActionScriptProcessExecutor(_ => child, _ => { }, () => { }); var error = Assert.Throws<ActionScriptProcessException>(() => runner.Run(new(Launch(), "utf-8", 0), () => false, _ => { }));
        Assert.Equal("LIMIT_EXCEEDED", error.Code); Assert.Equal(1, child.Kills); Assert.True(child.Disposed);
    }
    [Fact]
    public void Detached_Start_closes_only_our_handle_and_Open_uses_the_association_verb()
    {
        var child = new Child { Exited = false }; ProcessStartInfo? opened = null; using var runner = new ActionScriptProcessExecutor(_ => child, info => opened = info, () => { });
        Assert.Equal(1, runner.Start(Launch(), () => false)); Assert.True(child.Disposed); Assert.Equal(0, child.Kills); runner.Open("literal target", () => false); Assert.True(opened!.UseShellExecute); Assert.Equal("open", opened.Verb); Assert.Equal("literal target", opened.FileName); Assert.Empty(opened.ArgumentList);
    }
    [Fact]
    public void Permission_refusal_prevents_every_start_or_open()
    {
        int effects = 0; using var runner = new ActionScriptProcessExecutor(_ => { effects++; return new Child(); }, _ => effects++, () => throw new UnauthorizedAccessException("normal context unavailable"));
        Assert.Throws<UnauthorizedAccessException>(() => runner.Start(Launch(), () => false)); Assert.Throws<UnauthorizedAccessException>(() => runner.Open("target", () => false)); Assert.Throws<UnauthorizedAccessException>(() => runner.Run(new(Launch(), "utf-8", 0), () => false, _ => { })); Assert.Equal(0, effects);
    }
}
