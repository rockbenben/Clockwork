using System.IO;
using Clockwork.Core;

namespace Clockwork.Tests.Core;

public class ActionInputScriptTests
{
    internal sealed class Session : IActionInputScriptSession
    {
        internal readonly List<ActionInputScriptInstruction> Rows = [];
        internal readonly HashSet<ushort> HeldKeys = [];
        internal readonly HashSet<string> HeldButtons = [];
        internal Action<ActionInputScriptInstruction>? OnRow;
        internal Exception? CleanupFailure;
        internal int Disposals;
        public void Execute(ActionInputScriptInstruction instruction) {
            Rows.Add(instruction);
            switch (instruction.Kind) {
                case ActionInputScriptKind.KeyDown: HeldKeys.Add(ActionInputScript.KeyIdentity((ushort)instruction.Number)); break;
                case ActionInputScriptKind.KeyUp: HeldKeys.Remove(ActionInputScript.KeyIdentity((ushort)instruction.Number)); break;
                case ActionInputScriptKind.Down: HeldButtons.Add(instruction.Button); break;
                case ActionInputScriptKind.Up: HeldButtons.Remove(instruction.Button); break;
            }
            OnRow?.Invoke(instruction);
        }
        public void Dispose() { Disposals++; HeldKeys.Clear(); HeldButtons.Clear(); if (CleanupFailure != null) throw CleanupFailure; }
    }
    [Fact]
    public void A_normal_stop_requested_after_admission_does_not_interrupt_the_sequence_or_skip_cleanup()
    {
        bool cancelled = false; var session = new Session { OnRow = _ => cancelled = true };
        var plan = ActionInputScript.Parse("keydown:Ctrl\ndelay:200\nkeypress:S\nkeyup:Ctrl\ninput:done");
        var result = ActionInputScript.Execute(plan, () => session, () => cancelled);
        Assert.True(result.Success); Assert.Equal(true, result.Outputs["isSuccess"]); Assert.Equal(plan.Instructions, session.Rows); Assert.Equal(1, session.Disposals); Assert.True(cancelled);
    }
    [Theory] [InlineData(false)] [InlineData(true)]
    public void Cancellation_before_the_first_instruction_has_no_input_effects(bool duringFactory)
    {
        bool cancelled = !duringFactory; int creates = 0; var session = new Session();
        Assert.Throws<OperationCanceledException>(() => ActionInputScript.Execute(ActionInputScript.Parse("input:one"), () => { creates++; cancelled = true; return session; }, () => cancelled));
        Assert.Empty(session.Rows); Assert.Equal(duringFactory ? 1 : 0, creates); Assert.Equal(duringFactory ? 1 : 0, session.Disposals);
    }
    [Theory] [InlineData("")] [InlineData("// only comments\r\n ;;\n")]
    public void Empty_sequences_do_not_require_a_native_session(string source)
    { var result = ActionInputScript.Execute(ActionInputScript.Parse(source), null, () => false); Assert.True(result.Success); Assert.Equal(true, result.Outputs["isSuccess"]); }
    [Fact]
    public void A_backend_failure_stops_later_instructions_and_keeps_its_line_and_cleanup()
    {
        var cause = new IOException("injected failure"); var session = new Session { OnRow = row => { if (row.Kind == ActionInputScriptKind.Delay) throw cause; } };
        var result = ActionInputScript.Execute(ActionInputScript.Parse("input:first\n// note\ndelay:20\ninput:never"), () => session, () => false);
        Assert.False(result.Success); Assert.Equal(false, result.Outputs["isSuccess"]); Assert.Contains("data:3", result.Error); Assert.Contains(cause.Message, result.Error);
        Assert.NotNull(result.ExpressionError); Assert.Equal(ActionExpressionStage.Runtime, result.ExpressionError.Stage); Assert.Equal("delay:20", result.ExpressionError.Fragment);
        var located = Assert.IsType<ActionInputScriptException>(result.ExpressionError.InnerException); Assert.Equal(3, located.Line); Assert.Same(cause, located.InnerException);
        Assert.Equal(2, session.Rows.Count); Assert.Equal(1, session.Disposals);
    }
    [Fact]
    public void An_emergency_backend_abort_propagates_after_releasing_the_session()
    {
        var stopped = new OperationCanceledException("backend shutdown"); var session = new Session { OnRow = _ => throw stopped };
        Assert.Same(stopped, Assert.Throws<OperationCanceledException>(() => ActionInputScript.Execute(ActionInputScript.Parse("keydown:Ctrl\nkeypress:S\nkeyup:Ctrl"), () => session, () => false)));
        Assert.Single(session.Rows); Assert.Equal(1, session.Disposals); Assert.Empty(session.HeldKeys);
    }
    [Theory] [InlineData(false)] [InlineData(true)]
    public void Cleanup_failure_is_fatal_and_preserves_an_earlier_failure(bool executionFailure)
    {
        var first = new IOException("step failed"); var cleanup = new IOException("release failed");
        var session = new Session { CleanupFailure = cleanup, OnRow = executionFailure ? _ => throw first : null };
        var error = Assert.Throws<ActionKeyInputCleanupException>(() => ActionInputScript.Execute(ActionInputScript.Parse("input:x"), () => session, () => false));
        if (executionFailure) Assert.Equal(new Exception[] { first, cleanup }, Assert.IsType<AggregateException>(error.InnerException).InnerExceptions);
        else Assert.Same(cleanup, error.InnerException); Assert.Equal(1, session.Disposals);
    }
    [Fact]
    public void Critical_input_failure_cannot_be_downgraded_to_a_false_success_output()
    {
        var critical = new ActionKeyInputCleanupException(new IOException("release failed")); var session = new Session { OnRow = _ => throw critical };
        Assert.Same(critical, Assert.Throws<ActionKeyInputCleanupException>(() => ActionInputScript.Execute(ActionInputScript.Parse("input:x"), () => session, () => false))); Assert.Equal(1, session.Disposals);
    }
    [Fact]
    public void Missing_or_failed_factory_is_an_explicit_failure_and_never_an_input_fallback()
    {
        var plan = ActionInputScript.Parse("input:x"); var missing = ActionInputScript.Execute(plan, null, () => false); Assert.False(missing.Success); Assert.Equal(false, missing.Outputs["isSuccess"]);
        var failed = ActionInputScript.Execute(plan, () => throw new IOException("create failed"), () => false); Assert.False(failed.Success); Assert.Contains("create failed", failed.Error);
    }
}
