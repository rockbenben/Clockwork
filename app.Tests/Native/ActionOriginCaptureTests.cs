using Clockwork.Core;
using Clockwork.Native;

namespace Clockwork.Tests.Native;

public class ActionOriginCaptureTests
{
    [Fact]
    public void Native_cursor_capture_refuses_test_host_reads() => Assert.Throws<InvalidOperationException>(() => ActionOriginCapture.CurrentPosition());
    [Theory]
    [InlineData(ActionEntrySource.Panel)] [InlineData(ActionEntrySource.Gesture)] [InlineData(ActionEntrySource.CommandLine)]
    public void Entry_captured_origins_are_not_resampled_when_missing(ActionEntrySource source)
    {
        var invocation = new ActionInvocation(source, "entry") { Pointer = new(11, 22) };
        Assert.Same(invocation, ActionOriginCapture.ForHost(invocation, () => throw new Exception("must not sample late"))); Assert.Null(invocation.MouseOrigin);
    }
    [Theory]
    [InlineData(ActionEntrySource.Direct)] [InlineData(ActionEntrySource.Preview)] [InlineData(ActionEntrySource.Hotkey)]
    [InlineData(ActionEntrySource.Startup)] [InlineData(ActionEntrySource.Schedule)] [InlineData(ActionEntrySource.ReminderConfirmation)]
    public void Other_entries_capture_at_host_creation_and_preserve_the_value_afterwards(ActionEntrySource source)
    {
        int reads = 0; var original = new ActionInvocation(source, "entry"); var point = new ActionMousePoint(-1920, 300);
        var captured = ActionOriginCapture.ForHost(original, () => { reads++; return point; }); point = new(2000, -700);
        Assert.Null(original.MouseOrigin); Assert.Equal(new(-1920, 300), captured.MouseOrigin); Assert.Equal(source, captured.Source); Assert.Equal("entry", captured.SourceId);
        Assert.Same(captured, ActionOriginCapture.ForHost(captured, () => { reads++; return point; })); Assert.Equal(1, reads);
    }
    [Fact]
    public void A_real_zero_position_is_not_treated_as_missing_and_capture_failure_is_not_fabricated_as_zero()
    {
        var zero = new ActionInvocation { MouseOrigin = new(0, 0) }; Assert.Same(zero, ActionOriginCapture.ForHost(zero, () => throw new Exception("already captured")));
        Assert.Null(ActionOriginCapture.ForHost(new(), () => null).MouseOrigin);
    }
}
