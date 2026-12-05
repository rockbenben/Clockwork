using Clockwork.Core;
using Clockwork.I18n;

namespace Clockwork.Tests.Core;

public class LaunchPreviewTests
{
    [Theory] [InlineData(0)] [InlineData(-1)] [InlineData(2)] [InlineData(10)]
    public void The_preview_caps_reference_names_and_reports_the_exact_remainder(int limit)
    {
        var names = new[] { "first", "second", "third" }; var preview = LaunchPreview.Build(names, limit);
        int shown = Math.Clamp(limit, 0, names.Length); Assert.Equal(names.Length, preview.total); Assert.Equal(shown, preview.lines.Count); Assert.Equal(names.Length - shown, preview.more);
        Assert.Equal(names.Take(shown).Select(name => "· " + name), preview.lines);
    }
    [Fact]
    public void Confirmation_text_lists_the_same_names_and_only_adds_a_remainder_when_needed()
    {
        var preview = LaunchPreview.Build(new[] { "shared action", "another action" }, 1);
        string message = LaunchPreview.Message(preview.lines, preview.more);
        Assert.StartsWith(Strings.Get("Confirm_RerunLaunchList"), message); Assert.Contains("· shared action", message); Assert.Contains(Strings.Lf("Confirm_RerunLaunchListMore", 1), message);
        Assert.Equal(Strings.Get("Confirm_RerunLaunchList"), LaunchPreview.Message([], 0));
    }
}
