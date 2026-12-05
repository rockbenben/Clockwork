using System;
using System.IO;
using System.Linq;
using Clockwork.Core;
using Xunit;

// 「到期日期」：一条提醒跑到某一天为止，之后不再产生**新的**触发。
//
// 参考的是 GitHub 自动化那一栏的形状（「设置到期日期」+ 一句「到期后自动暂停，
// 不再创建新的执行」）。这里的口径：
//   · 到期**当天仍然触发**，次日起才算到期——与「仅一次」的 OnceDate「那天算」对称；
//   · 到期之后这条**自动停用**（沿用「仅一次」响完自动取消勾选那条先例），
//     所以列表上它就是一行没勾着的，看得见、改得回来；
//   · 光靠自动停用挡不住：用户在列表里把它重新勾上就又是一条活提醒，
//     所以运行期两条入口（计时器那条 Decide、事件那条 ShouldFire）都必须各自有这道门；
//   · **在途的尾巴照发**。到期那一刻还挂着的「稍后」「催促」「已武装的延迟」不算新的执行，
//     它们是到期当天欠下的一次投递。这条与 Decide 里那几支排在周期过滤之前的理由同源
//     （延迟把引爆推过午夜不该被次日的过滤抹掉）。也因此自动停用要等尾巴走完——
//     提前停用会被 Decide 开头那道 `!Enabled` 早退连尾巴一起吞掉。
public class ReminderUntilDateTests
{
    // 2026-07-15 是周三
    private static DateTime D(int d, int h = 10, int m = 0) => new DateTime(2026, 7, d, h, m, 0);

    private static Reminder TimeRem(string until) => new()
    {
        Trigger = "time", Time = "10:00", GraceMinutes = 5, Days = new(), UntilDate = until,
    };

    // —— 判据本身 ——

    [Fact]
    public void No_until_date_never_expires()
        => Assert.False(ReminderEngine.IsExpired(new Reminder { UntilDate = "" }, D(15)));

    [Fact]
    public void The_expiry_day_is_still_live()
        => Assert.False(ReminderEngine.IsExpired(new Reminder { UntilDate = "2026-07-15" }, D(15)));

    [Fact]
    public void The_day_after_the_expiry_date_is_expired()
        => Assert.True(ReminderEngine.IsExpired(new Reminder { UntilDate = "2026-07-15" }, D(16)));

    // 解析不了的日期按「不到期」——与 AnchorDate / OnceDate 的宽容兜底同一条口径。
    // 拦在输入处的是编辑器，运行期不该因为一个手改坏的字段就把一条好提醒掐死。
    [Fact]
    public void An_unparseable_until_date_is_not_treated_as_expired()
    {
        Assert.False(ReminderEngine.IsExpired(new Reminder { UntilDate = "2026-02-30" }, D(15)));
        Assert.False(ReminderEngine.IsExpired(new Reminder { UntilDate = "next friday" }, D(15)));
        Assert.False(ReminderEngine.IsExpired(new Reminder { UntilDate = null! }, D(15)));
    }

    // —— 入口①：计时器那条（Decide）——

    [Fact]
    public void Time_reminder_arms_on_its_expiry_day()
        => Assert.Equal("arm", ReminderEngine.Decide(TimeRem("2026-07-15"), D(15, 10, 3), D(9, 0), new ReminderState()).Action);

    [Fact]
    public void Time_reminder_past_its_expiry_day_does_not_arm()
        => Assert.Equal("none", ReminderEngine.Decide(TimeRem("2026-07-14"), D(15, 10, 3), D(9, 0), new ReminderState()).Action);

    // 「登录时」不受周期约束（残留的 recurType 不该钉死它），但受到期约束：
    // 「这周五之前每次登录都同步一次」是这条字段存在的理由之一。
    [Fact]
    public void Startup_ignores_recurrence_but_honours_the_expiry()
    {
        var live = new Reminder { Trigger = "startup", RecurType = "monthly", MonthlyDay = 1, Days = new(), UntilDate = "2026-07-15" };
        Assert.Equal("arm", ReminderEngine.Decide(live, D(15, 10, 0), D(15, 9, 55), new ReminderState()).Action);
        var dead = new Reminder { Trigger = "startup", RecurType = "monthly", MonthlyDay = 1, Days = new(), UntilDate = "2026-07-14" };
        Assert.Equal("none", ReminderEngine.Decide(dead, D(15, 10, 0), D(15, 9, 55), new ReminderState()).Action);
    }

    // 在途的「稍后」是到期当天欠下的一次投递，不是新的执行——次日起照常送到，然后收口。
    // （反过来做成「到期即掐掉尾巴」也讲得通，但那就与 Decide 里「延迟把引爆推过午夜
    //   不该被次日的周期过滤抹掉」那条既定口径打架了，而丢投递是这套引擎最不肯犯的错。）
    [Fact]
    public void A_snoozed_tail_from_the_expiry_day_still_fires()
    {
        var st = new ReminderState { SnoozeUntil = D(16, 9, 30) };
        Assert.Equal("fire", ReminderEngine.Decide(TimeRem("2026-07-15"), D(16, 10, 0), D(9, 0), st).Action);
    }

    // 尾巴走完之后就真的收口了：第二天的下一次到点不再响。
    [Fact]
    public void Nothing_new_starts_after_the_expiry_day()
        => Assert.Equal("none", ReminderEngine.Decide(TimeRem("2026-07-15"), D(16, 10, 3), D(9, 0), new ReminderState()).Action);

    // —— 入口②：事件那条（ShouldFire）——

    [Fact]
    public void Event_reminder_fires_on_its_expiry_day()
        => Assert.True(ReminderEvent.ShouldFire(new Reminder { Trigger = "unlock", UntilDate = "2026-07-15" },
                                                "unlock", D(15), null));

    [Fact]
    public void Event_reminder_past_its_expiry_day_does_not_fire()
        => Assert.False(ReminderEvent.ShouldFire(new Reminder { Trigger = "unlock", UntilDate = "2026-07-14" },
                                                 "unlock", D(15), null));

    // 轮询三件套走的是同一个 ShouldFire，这里点一条证明没有旁路。
    [Fact]
    public void Polled_event_reminder_past_its_expiry_day_does_not_fire()
        => Assert.False(ReminderEvent.ShouldFire(new Reminder { Trigger = "idle", UntilDate = "2026-07-14" },
                                                 "idle", D(15), null));

    // —— 自动停用 ——

    [Fact]
    public void An_enabled_reminder_past_its_expiry_should_auto_pause()
        => Assert.True(ReminderEngine.ShouldDeactivate(
            new Reminder { Enabled = true, UntilDate = "2026-07-14" }, D(15), new ReminderState()));

    // 已经停用的不再判一次：否则每 30 秒一轮的扫会把「停用」重复写盘、重复弹 toast。
    [Fact]
    public void An_already_paused_reminder_is_not_re_paused()
        => Assert.False(ReminderEngine.ShouldDeactivate(
            new Reminder { Enabled = false, UntilDate = "2026-07-14" }, D(15), new ReminderState()));

    [Fact]
    public void A_reminder_without_expiry_is_not_paused()
        => Assert.False(ReminderEngine.ShouldDeactivate(
            new Reminder { Enabled = true, UntilDate = "" }, D(15), new ReminderState()));

    [Fact]
    public void A_reminder_is_not_paused_on_its_expiry_day()
        => Assert.False(ReminderEngine.ShouldDeactivate(
            new Reminder { Enabled = true, UntilDate = "2026-07-15" }, D(15), new ReminderState()));

    // 尾巴没走完就先别停：停用会被 Decide 开头那道 `!Enabled` 早退读成「这条不要了」，
    // 连带把到期当天排下的「稍后」一起吞掉。等它送完再停（与 ShouldDisableAfterOnce 同一条件）。
    [Fact]
    public void An_in_flight_snooze_delays_the_auto_pause()
    {
        var r = new Reminder { Enabled = true, UntilDate = "2026-07-14" };
        Assert.False(ReminderEngine.ShouldDeactivate(r, D(15), new ReminderState { SnoozeUntil = D(15, 23, 0) }));
        Assert.False(ReminderEngine.ShouldDeactivate(r, D(15), new ReminderState { NextRepeatAt = D(15, 23, 0) }));
        Assert.False(ReminderEngine.ShouldDeactivate(r, D(15), new ReminderState { NextIntervalAt = D(15, 23, 0) }));
        Assert.True(ReminderEngine.ShouldDeactivate(r, D(15), new ReminderState()));
    }

    // —— 老配置：缺这个字段的必须保持原行为（永不到期）——

    [Fact]
    public void A_config_without_the_field_reads_as_no_expiry()
    {
        var dir = Path.Combine(Path.GetTempPath(), "cw-until-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var path = Path.Combine(dir, "clockwork.settings.json");
            File.WriteAllText(path, """
                { "reminders": [ { "id": "r1", "trigger": "time", "time": "10:00",
                                   "recurType": "daily", "days": [], "message": "喝水", "graceMinutes": 5 } ] }
                """);
            var cfg = ConfigStore.Read(path);
            var r = Assert.Single(cfg.Reminders);
            Assert.Equal("", r.UntilDate);
            Assert.False(ReminderEngine.IsExpired(r, D(15)));
            Assert.Equal("arm", ReminderEngine.Decide(r, D(15, 10, 3), D(9, 0), new ReminderState()).Action);
        }
        finally { Directory.Delete(dir, true); }
    }

    // 手改出 "untilDate": null → 补齐成空串，与 RepeatUntil / OnceDate 同一条底线。
    [Fact]
    public void An_explicit_null_until_date_is_normalised_to_empty()
    {
        var cfg = RootConfig.Default();
        cfg.Reminders.Clear();
        cfg.Reminders.Add(new Reminder { UntilDate = null! });
        ConfigStore.Normalize(cfg);
        Assert.Equal("", cfg.Reminders.Single().UntilDate);
    }
}
