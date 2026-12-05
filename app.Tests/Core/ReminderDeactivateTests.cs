using System;
using Clockwork.Core;
using Xunit;

// 「这条已经不会再响了」的总判据（ShouldDeactivate）。
//
// 一条提醒再也不会产生新的触发时，那个勾就该撤掉——否则列表上留着一行勾着的、
// 和活提醒长得一模一样、却永远不会响的死行，用户只能靠猜。
//
// 这一族以前只有「到期」一条路（「仅一次」的日期过了没人管），而且两处各判各的。
// 现在收成一个判据 + 一个动作点：到期、「仅一次」的日期已过，走同一条路。
//
// 「响过之后」是同一状态但**另一个时刻**的判定：由 ShouldDisableAfterOnce 在响完那一刻就地处理
// （立刻撤勾，而不是等明天「日期已过」才撤——中间那一整天它都勾着，像一条还能响的提醒）。
public class ReminderDeactivateTests
{
    // 2026-07-15 是周三
    private static DateTime D(int d, int h = 10, int m = 0) => new DateTime(2026, 7, d, h, m, 0);

    private static Reminder Once(string onceDate) => new()
    {
        Trigger = "time", RecurType = "once", OnceDate = onceDate,
        Time = "10:00", GraceMinutes = 5, Days = new(),
    };

    // —— 「仅一次」的日期过去了：那天没赶上，就再也不会响了 ——

    [Fact]
    public void A_one_off_whose_date_has_passed_is_dead()
        => Assert.True(ReminderEngine.ShouldDeactivate(Once("2026-07-14"), D(15), new ReminderState()));

    // 当天还要响：不是死行。
    [Fact]
    public void A_one_off_for_today_is_still_alive()
        => Assert.False(ReminderEngine.ShouldDeactivate(Once("2026-07-15"), D(15), new ReminderState()));

    // 还没到：更不是死行。
    [Fact]
    public void A_one_off_for_a_future_day_is_still_alive()
        => Assert.False(ReminderEngine.ShouldDeactivate(Once("2026-07-16"), D(15), new ReminderState()));

    // 没定日子 ≠ 过期：空日期的 once 仍按「今天」触发（见 IsRecurrenceDueToday），
    // 把它当过期会在用户还没填日期时就把这条撤勾。
    [Fact]
    public void A_one_off_without_a_date_is_not_dead()
        => Assert.False(ReminderEngine.ShouldDeactivate(Once(""), D(15), new ReminderState()));

    // 坏日期同理：运行期不该因为一个手改坏的字段把一条好提醒掐死。
    [Fact]
    public void A_one_off_with_an_unreadable_date_is_not_dead()
        => Assert.False(ReminderEngine.ShouldDeactivate(Once("2026-02-30"), D(15), new ReminderState()));

    // 事件与「登录时」不看周期：recurType="once" 在它们身上只是编辑器为往返保真留着的历史值，
    // 按它撤勾等于替用户悄悄关掉一条还想要的事件提醒。
    [Theory]
    [InlineData("unlock")]
    [InlineData("startup")]
    public void An_event_or_startup_reminder_ignores_a_leftover_once(string trigger)
    {
        var r = Once("2026-07-14");
        r.Trigger = trigger;
        Assert.False(ReminderEngine.ShouldDeactivate(r, D(15), new ReminderState()));
    }

    // 那条一次性的完整经过：当天 10:03 会武装；过了宽限期（10:05）还没赶上就作罢；
    // 次日起周期过滤直接判它不在周期上——从此永远不响，也因此该被撤勾。
    // 「没赶上」是真实场景：机器关着、程序没跑、或者人在外地。
    [Fact]
    public void A_one_off_missed_in_its_grace_window_never_fires_again()
    {
        var r = Once("2026-07-15");
        Assert.Equal("arm", ReminderEngine.Decide(r, D(15, 10, 3), D(9, 0), new ReminderState()).Action);
        Assert.Equal("none", ReminderEngine.Decide(r, D(15, 11, 0), D(9, 0), new ReminderState()).Action);
        Assert.Equal("none", ReminderEngine.Decide(r, D(16, 10, 0), D(9, 0), new ReminderState()).Action);
        Assert.True(ReminderEngine.ShouldDeactivate(r, D(16), new ReminderState()));
    }

    // —— 到期那条路没变（详细口径见 ReminderUntilDateTests）——

    [Fact]
    public void An_expired_reminder_is_dead()
        => Assert.True(ReminderEngine.ShouldDeactivate(
            new Reminder { Enabled = true, UntilDate = "2026-07-14" }, D(15), new ReminderState()));

    // 已经停用的不再判一次：否则每 30 秒一轮的扫会把「停用」重复写盘、重复弹 toast。
    [Fact]
    public void An_already_stopped_reminder_is_not_deactivated_again()
        => Assert.False(ReminderEngine.ShouldDeactivate(
            new Reminder { Enabled = false, UntilDate = "2026-07-14" }, D(15), new ReminderState()));

    // 尾巴没走完就先别停：停用会被 Decide 开头那道 !Enabled 早退读成「这条不要了」，
    // 连带把当天排下的「稍后 / 催促 / 循环」一起吞掉。等它送完再停（与 ShouldDisableAfterOnce 同一条件）。
    [Fact]
    public void An_in_flight_tail_delays_the_stop()
    {
        var r = Once("2026-07-14");
        Assert.False(ReminderEngine.ShouldDeactivate(r, D(15), new ReminderState { SnoozeUntil = D(15, 23, 0) }));
        Assert.False(ReminderEngine.ShouldDeactivate(r, D(15), new ReminderState { NextRepeatAt = D(15, 23, 0) }));
        Assert.False(ReminderEngine.ShouldDeactivate(r, D(15), new ReminderState { NextIntervalAt = D(15, 23, 0) }));
        Assert.True(ReminderEngine.ShouldDeactivate(r, D(15), new ReminderState()));
    }

    // 没有运行态（查不到）时也照常判：尾巴不存在，不构成推迟停用的理由。
    [Fact]
    public void A_reminder_without_a_state_is_judged_on_its_own()
        => Assert.True(ReminderEngine.ShouldDeactivate(Once("2026-07-14"), D(15), null));

    // 「响过之后」由另一条判据就地处理（响完那一刻撤勾），不在这里等：
    // 等明天「日期已过」才撤，中间那一整天它都勾着，像一条还能响的提醒。
    [Fact]
    public void A_one_off_that_fired_today_is_still_alive_until_its_date_passes()
    {
        var r = Once("2026-07-15");
        var st = new ReminderState { LastFiredDate = ReminderEngine.DateKey(D(15)) };
        Assert.False(ReminderEngine.ShouldDeactivate(r, D(15), st));    // 当天：撤勾由 ShouldDisableAfterOnce 负责
        Assert.True(ReminderEngine.ShouldDeactivate(r, D(16), st));     // 次日：它已经不会再响了
    }
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Delayed_delivery_survives_midnight_and_disables_only_after_delivery(bool expired)
    {
        var r = Once("2026-07-14");
        r.Time = "23:59";
        r.DelaySeconds = 120;
        if (expired) r.UntilDate = "2026-07-14";
        var start = D(14, 20);
        var st = new ReminderState();
        Assert.Equal("arm", ReminderEngine.Decide(r, D(14, 23, 59), start, st).Action);
        st.PendingFireAt = D(15, 0, 1);
        Assert.Equal("none", ReminderEngine.Decide(r, D(15, 0, 0), start, st).Action);
        Assert.False(ReminderEngine.ShouldDeactivate(r, D(15, 0, 0), st));
        Assert.Equal("fire", ReminderEngine.Decide(r, D(15, 0, 1), start, st).Action);
        Assert.Equal("2026-07-14", st.LastFiredDate);
        ReminderEngine.UpdateAfterFire(r, D(15, 0, 1), "ok", st);
        Assert.True(ReminderEngine.ShouldDisableAfterOnce(r, st));
        r.Enabled = false;
        Assert.Equal("none", ReminderEngine.Decide(r, D(15, 0, 2), start, st).Action);
    }
}
