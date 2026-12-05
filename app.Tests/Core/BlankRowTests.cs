using System.Collections.Generic;
using Clockwork.Core;
using Xunit;

public class BlankRowTests
{
    [Fact]
    public void An_empty_reminder_still_says_something()
        => Assert.False(string.IsNullOrWhiteSpace(ReminderDisplay.TextSummary(new Reminder { Message = "" })));

    [Fact]
    public void A_silent_reminder_still_has_something_to_name_when_deleting()
    {
        // 没有正文、只绑了一个动作的提醒——列表与确认框都靠这一句认它
        var r = new Reminder { Message = "", LibraryAction = new() { ActionId = "a1" } };
        var actions = new ActionLibraryDocument { Actions = [new() { Id = "a1", Name = "专注" }] };
        var label = ReminderDisplay.TextSummary(r, actions);
        Assert.False(string.IsNullOrWhiteSpace(label), "删除确认会变成「确定删除「」吗？」");
        Assert.Contains("专注", label);   // 而且要认得出是哪一条：点名得点到东西
    }
}
