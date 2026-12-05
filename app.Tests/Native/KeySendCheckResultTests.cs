using Clockwork;
using Xunit;

public class KeySendCheckResultTests
{
    [Fact]
    public void A_lost_foreground_scenario_cannot_be_reported_as_all_passed()
    {
        Assert.False(KeySendChecks.Summarize(["Enter received"], [], ["Alt lost foreground"], out var log, out var skipped));
        Assert.True(skipped);
        Assert.Contains("Alt lost foreground", log);
        Assert.DoesNotContain("发键全对", log);
    }

    [Fact]
    public void A_later_environment_skip_cannot_hide_an_earlier_injection_failure()
    {
        Assert.False(KeySendChecks.Summarize([], ["Wrong modifiers"], ["Text lost foreground"], out var log, out var skipped));
        Assert.False(skipped);
        Assert.Contains("Wrong modifiers", log);
        Assert.Contains("Text lost foreground", log);
    }

    [Fact]
    public void Only_a_complete_success_reports_all_passed()
    {
        Assert.True(KeySendChecks.Summarize(["Enter", "Alt"], [], [], out var log, out var skipped));
        Assert.False(skipped);
        Assert.Contains("2 种场景", log);
        Assert.Contains("发键全对", log);
    }
}
