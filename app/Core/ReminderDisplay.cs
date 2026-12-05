using System.Text.RegularExpressions;
using Clockwork.I18n;

namespace Clockwork.Core;

// 提醒行的显示文案。文案取自 resx，随 UI 文化中/英切换。
public static class ReminderDisplay
{
    // 事件触发在「时间」列显示的是事件本身（解锁时 / 唤醒时…）——那一列问的是「什么时候」，
    // 对事件型任务，答案就是那个事件。空闲 / 低电量还带一个阈值，一并写出来，否则两条「空闲时」分不清谁是谁。
    public static string EventLabel(Reminder r) => r.Trigger switch
    {
        "idle" => Strings.Lf("Time_Idle", r.IdleMinutes),
        "busy" => Strings.Lf("Time_Busy", r.BusyMinutes),
        "lowBattery" => Strings.Lf("Time_LowBattery", r.BatteryPercent),
        _ => Strings.Get("Ed_Trig_" + char.ToUpperInvariant(r.Trigger[0]) + r.Trigger.Substring(1)),
    };

    public static string TimeLabel(Reminder r)
    {
        string baseLabel;
        if (ReminderEvent.IsEvent(r.Trigger)) baseLabel = EventLabel(r);
        else if (r.Trigger == "startup")
        {
            baseLabel = r.StartupHourMode switch
            {
                "before" => Strings.Lf("Time_Startup_Before", r.StartupHour),
                "after" => Strings.Lf("Time_Startup_After", r.StartupHour),
                _ => Strings.Get("Time_Startup"),
            };
        }
        else baseLabel = r.Time;
        // 循环运行后缀：一眼看出这条不是一天一响。三种基础文案（事件 / 登录时短语 / 原始 HH:mm）都要追加。
        if (r.IntervalMinutes > 0)
        {
            baseLabel += " " + Strings.Lf("Time_LoopEvery", r.IntervalMinutes);
            if (!string.IsNullOrWhiteSpace(r.IntervalUntil)) baseLabel += " " + Strings.Lf("Time_LoopUntil", r.IntervalUntil);
        }
        return baseLabel;
    }

    public static string PeriodLabel(Reminder r)
    {
        // 登录时触发不走周期判定（recurType/days 对它无效），照兜底分支返回「每天」是在陈述一件
        // 不成立的事。本列回答的是「多久一次」，对它的真实答案就是「每次登录」——具体限制
        // （仅 N 点前 / 开机 N 分钟内）已由 TimeLabel 那一列说清。
        if (r.Trigger == "startup") return Strings.Get("Period_EachLogin");
        // 事件触发同理不看 recurType：它的「多久一次」就是「这件事每发生一次」。
        // 但星期限制仍然有效，所以限了星期就照实显示星期，没限才显示「每次发生」。
        if (ReminderEvent.IsEvent(r.Trigger))
        {
            var d = r.Days ?? new();
            return d.Count is > 0 and < 7 ? Weekdays.Label(d) : Strings.Get("Period_OnEvent");
        }
        return r.RecurType switch
        {
            // 每 1 天就是每天。「每1天」在每种语言里都别扭，英文更直接错成 "Every 1 days"；
            // 而这一档确实走得到：编辑器里那个间隔是自由输入框，引擎侧只把 <1 夹到 1（ReminderEngine）。
            // 在这里收口而不是去改 18 份译文：措辞问题的根子是「1 不该走这个模板」。
            "everyNDays" => r.IntervalDays <= 1
                ? Strings.Get("Days_EveryDay")
                : Strings.Lf("Period_EveryNDays", r.IntervalDays),
            "monthly" => Strings.Lf("Period_Monthly", r.MonthlyDay),
            "once" => Strings.Lf("Period_Once", r.OnceDate ?? "").Trim(),   // 无日期=今天：只显示「仅一次」
            _ => Weekdays.Label(r.Days),
        };
    }

    // 提醒编辑器「进阶」折叠条的标题句：把催促 / 循环这两个最容易混的字段翻译成一句行为描述。
    // 「循环 vs 催促」是全应用最需要一段文档才能讲清的区别（催促=没人理才再喊、确认就停；
    // 循环=到点就跑、确认了下一轮照跑）——与其让新用户读文档，不如让他直接读结果。
    // 参数收原始值而不是 Reminder：编辑器要在用户敲字的当下实时重算，那时对象还没构出来。
    public static string AdvancedSummary(int repeatMinutes, string? repeatUntil, int intervalMinutes, string? intervalUntil)
    {
        var parts = new List<string>();
        if (repeatMinutes > 0)
            parts.Add(string.IsNullOrWhiteSpace(repeatUntil)
                ? Strings.Lf("Adv_Nag", repeatMinutes)
                : Strings.Lf("Adv_NagUntil", repeatMinutes, repeatUntil));
        if (intervalMinutes > 0)
            parts.Add(string.IsNullOrWhiteSpace(intervalUntil)
                ? Strings.Lf("Adv_Loop", intervalMinutes)
                : Strings.Lf("Adv_LoopUntil", intervalMinutes, intervalUntil));
        return parts.Count == 0 ? Strings.Get("Adv_Once") : string.Join(" · ", parts);
    }

    /// <summary>一行摘要：这个提醒「什么时候发生」。</summary>
    // 提醒列表和删除确认使用相同时间摘要。**拼法按触发方式分三种**，
    // 因为这三类的「周期」与「时刻」本就是两回事，硬拼成一句会读不通：
    //   · 事件触发 —— 周期就是「这件事每发生一次」，只说事件本身；限了星期才把星期补上。
    //   · 登录时   —— 周期就是「每次登录」，而 TimeLabel 那句「登录时」是同一个意思的另一种说法，
    //                  两个都写出来就成了「每次登录 登录时」。
    //   · 按时间   —— 周期与时刻两个都要（「工作日 09:00」）。
    public static string ScheduleSummary(Reminder r)
    {
        if (ReminderEvent.IsEvent(r.Trigger))
        {
            var d = r.Days ?? new();
            string days = d.Count is > 0 and < 7 ? Weekdays.Label(d) : "";
            return string.IsNullOrEmpty(days) ? EventLabel(r) : days + " " + EventLabel(r);
        }
        if (r.Trigger == "startup") return Strings.Get("Period_EachLogin");
        return (PeriodLabel(r) + " " + TimeLabel(r)).Trim();
    }

    // A custom reminder message wins; unnamed references follow the current library name.
    public static string TextSummary(Reminder r, ActionLibraryDocument? actions = null)
    {
        var message = r.Message;
        if (string.IsNullOrWhiteSpace(message) && r.LibraryAction is { } reference)
            message = reference.Snapshot?.Name
                ?? actions?.Actions.FirstOrDefault(action => action.Id == reference.ActionId)?.Name
                ?? Strings.Lf("Flow_ActionMissing", reference.ActionId);
        var text = StepHelpers.Ellipsis(Regex.Replace(message ?? "", @"\r?\n", " "));
        return string.IsNullOrWhiteSpace(text) ? Strings.Get("Sum_Unset") : text;
    }
}
