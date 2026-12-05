using Clockwork.Core;
using Xunit;

public class UxSummaryTests
{
    [Fact]
    public void Advanced_summary_default_is_fire_once()
        => Assert.Equal("到点触发一次", ReminderDisplay.AdvancedSummary(0, "", 0, ""));

    [Fact]
    public void Advanced_summary_nag()
    {
        Assert.Equal("没确认就每 5 分钟再提醒", ReminderDisplay.AdvancedSummary(5, "", 0, ""));
        Assert.Equal("没确认就每 5 分钟再提醒，最多到 11:00", ReminderDisplay.AdvancedSummary(5, "11:00", 0, ""));
    }

    [Fact]
    public void Advanced_summary_loop()
    {
        Assert.Equal("每 30 分钟跑一轮直到当天结束（确认也不停）", ReminderDisplay.AdvancedSummary(0, "", 30, ""));
        Assert.Equal("每 30 分钟跑一轮直到 18:00（确认也不停）", ReminderDisplay.AdvancedSummary(0, "", 30, "18:00"));
    }

    [Fact]
    public void Advanced_summary_nag_and_loop_join()
        => Assert.Equal("没确认就每 5 分钟再提醒 · 每 30 分钟跑一轮直到 18:00（确认也不停）",
            ReminderDisplay.AdvancedSummary(5, "", 30, "18:00"));
}
