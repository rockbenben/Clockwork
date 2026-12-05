using Clockwork.Native;
using Keys = System.Windows.Forms.Keys;

namespace Clockwork.Tests.Native;

public class ActionShortcutRecorderTests
{
    [Theory]
    [InlineData(Keys.F1, Keys.D1, "F1+1")]
    [InlineData(Keys.F2, Keys.NumPad1, "F2+NumPad1")]
    [InlineData(Keys.CapsLock, Keys.J, "CapsLock+J")]
    public void Both_edges_and_repeats_are_suppressed_until_the_chord_is_released(Keys prefix, Keys key, string expected)
    {
        List<string?> previews = [], results = [];
        var recorder = new ActionShortcutRecorder(previews.Add, results.Add, () => Assert.Fail());
        bool Edge(Keys k, bool down) => recorder.Receive((int)k, down);
        Assert.True(Edge(prefix, true));
        Assert.True(Edge(prefix, true));
        Assert.True(Edge(key, true));
        Assert.Equal(expected, previews.Last());
        Assert.True(Edge(key, true));
        Assert.True(Edge(prefix, false));
        Assert.Empty(results);
        Assert.True(Edge(key, false));
        Assert.Equal(expected, Assert.Single(results));
        Assert.False(Edge(prefix, true));
    }

    [Fact]
    public void Tapping_a_prefix_leaves_the_recorder_ready_for_the_next_chord()
    {
        List<string?> previews = [], results = [];
        var recorder = new ActionShortcutRecorder(previews.Add, results.Add, () => Assert.Fail());
        Assert.True(recorder.Receive((int)Keys.F1, true));
        Assert.True(recorder.Receive((int)Keys.F1, false));
        Assert.Equal(new string?[] { "F1+…", null }, previews);
        Assert.Empty(results);
        Assert.True(recorder.Receive((int)Keys.Escape, true));
        Assert.True(recorder.Receive((int)Keys.Escape, false));
        Assert.Null(Assert.Single(results));
    }

    [Fact]
    public void Previously_held_modifiers_contribute_without_swallowing_their_release()
    {
        List<string?> results = [];
        var recorder = new ActionShortcutRecorder(_ => { }, results.Add, () => Assert.Fail());
        recorder.Seed([(int)Keys.RControlKey]);
        Assert.True(recorder.Receive((int)Keys.LShiftKey, true));
        Assert.True(recorder.Receive((int)Keys.F1, true));
        Assert.False(recorder.Receive((int)Keys.RControlKey, false));
        Assert.True(recorder.Receive((int)Keys.LShiftKey, false));
        Assert.True(recorder.Receive((int)Keys.F1, false));
        Assert.Equal("Ctrl+Shift+F1", Assert.Single(results));
    }
}
