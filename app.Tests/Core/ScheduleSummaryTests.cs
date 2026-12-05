using System.Linq;
using Clockwork.Core;
using Clockwork.I18n;
using Clockwork.Views;
using Xunit;

// 「定时」那一行（动作组编辑器）与人见人懂的读法：**「什么时候发生」一句话**。
//
// 它服务的是「建一个每天九点跑的动作」这件事——动作与时间本来分居两个编辑器，
// 这一行把两者摆到同一扇窗里。那一行上写的必须是**一句话**，不是两个字段的拼接：
//   · 事件触发 —— 周期就是「这件事每发生一次」，说事件本身即可；写了「每次发生」是废话。
//   · 登录时   —— 周期就是「每次登录」，而那一句「登录时」是同一个意思的另一种说法，
//                  两个都写出来就成了「每次登录 登录时」。
//   · 按时间   —— 周期与时刻两个都要（「工作日 09:00」）。
public class ScheduleSummaryTests
{
    [Fact]
    public void A_daily_reminder_reads_as_period_and_time()
    {
        var r = new Reminder { Trigger = "time", Time = "09:00", RecurType = "daily" };
        Assert.Equal("Every day 09:00", Strings.InEnglish(() => ReminderDisplay.ScheduleSummary(r)));
    }

    [Fact]
    public void A_weekday_reminder_keeps_the_weekdays()
    {
        var r = new Reminder { Trigger = "time", Time = "09:00", RecurType = "daily", Days = new() { 1, 2, 3, 4, 5 } };
        var s = Strings.InEnglish(() => ReminderDisplay.ScheduleSummary(r));
        Assert.Contains("09:00", s);
        Assert.DoesNotContain("Every day", s);   // 「每天」那句会把工作日说成每天
    }

    [Fact]
    public void A_login_triggered_reminder_says_login_once()
    {
        var r = new Reminder { Trigger = "startup", StartupHourMode = "any" };
        var s = Strings.InEnglish(() => ReminderDisplay.ScheduleSummary(r));
        Assert.Equal("Every login", s);
        Assert.DoesNotContain("At login", s);    // 同一个意思的两种说法不并列
    }

    [Fact]
    public void An_event_reminder_says_the_event_itself()
    {
        var r = new Reminder { Trigger = "unlock" };
        var s = Strings.InEnglish(() => ReminderDisplay.ScheduleSummary(r));
        Assert.Equal("On unlock", s);
        Assert.DoesNotContain("Every time", s);  // 「每次发生」在事件语境里是废话
    }

    [Fact]
    public void An_event_reminder_with_weekdays_says_both()
    {
        var r = new Reminder { Trigger = "unlock", Days = new() { 1, 2, 3, 4, 5 } };
        var s = Strings.InEnglish(() => ReminderDisplay.ScheduleSummary(r));
        Assert.Contains("On unlock", s);
        Assert.DoesNotContain("Every time", s);
    }

}
