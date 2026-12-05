using System.Globalization;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using Clockwork.I18n;

namespace Clockwork.Core;

// The scheduling contract contains timing only; actions and delivery state belong elsewhere.
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed class ActionAppointmentTiming
{
    public string Trigger { get; set; } = "time";
    public string Time { get; set; } = Reminder.DefaultTime;
    public List<int> Days { get; set; } = new();
    public string RecurType { get; set; } = "daily";
    public int IntervalDays { get; set; } = 1;
    public int MonthlyDay { get; set; } = 1;
    public string AnchorDate { get; set; } = "";
    public string OnceDate { get; set; } = "";
    public string UntilDate { get; set; } = "";
    public string StartupHourMode { get; set; } = "any";
    public int StartupHour { get; set; } = 9;
    public int StartupWithinMinutes { get; set; } = 10;
    public int IdleMinutes { get; set; } = 10;
    public int BusyMinutes { get; set; } = 30;
    public int BatteryPercent { get; set; } = 20;
    public int IntervalMinutes { get; set; } = 0;
    public string IntervalUntil { get; set; } = "";
    public int GraceMinutes { get; set; } = 5;
    public bool CatchUpIfMissed { get; set; } = false;
    public int DelaySeconds { get; set; } = 0;
    public int RandomDelaySeconds { get; set; } = 0;
    public DateTime? ScheduledAt { get; set; } = null;

    public Reminder ToReminder() => new()
    {
        Trigger = Trigger,
        Time = Time,
        Days = Days.ToList(),
        RecurType = RecurType,
        IntervalDays = IntervalDays,
        MonthlyDay = MonthlyDay,
        AnchorDate = AnchorDate,
        OnceDate = OnceDate,
        UntilDate = UntilDate,
        StartupHourMode = StartupHourMode,
        StartupHour = StartupHour,
        StartupWithinMinutes = StartupWithinMinutes,
        IdleMinutes = IdleMinutes,
        BusyMinutes = BusyMinutes,
        BatteryPercent = BatteryPercent,
        IntervalMinutes = IntervalMinutes,
        IntervalUntil = IntervalUntil,
        GraceMinutes = GraceMinutes,
        CatchUpIfMissed = CatchUpIfMissed,
        DelaySeconds = DelaySeconds,
        RandomDelaySeconds = RandomDelaySeconds,
        ScheduledAt = ScheduledAt,
    };

    public static ActionAppointmentTiming FromReminder(Reminder reminder) => new()
    {
        Trigger = reminder.Trigger,
        Time = reminder.Time,
        Days = reminder.Days.ToList(),
        RecurType = reminder.RecurType,
        IntervalDays = reminder.IntervalDays,
        MonthlyDay = reminder.MonthlyDay,
        AnchorDate = reminder.AnchorDate,
        OnceDate = reminder.OnceDate,
        UntilDate = reminder.UntilDate,
        StartupHourMode = reminder.StartupHourMode,
        StartupHour = reminder.StartupHour,
        StartupWithinMinutes = reminder.StartupWithinMinutes,
        IdleMinutes = reminder.IdleMinutes,
        BusyMinutes = reminder.BusyMinutes,
        BatteryPercent = reminder.BatteryPercent,
        IntervalMinutes = reminder.IntervalMinutes,
        IntervalUntil = reminder.IntervalUntil,
        GraceMinutes = reminder.GraceMinutes,
        CatchUpIfMissed = reminder.CatchUpIfMissed,
        DelaySeconds = reminder.DelaySeconds,
        RandomDelaySeconds = reminder.RandomDelaySeconds,
        ScheduledAt = reminder.ScheduledAt is { } at && reminder.Trigger == "time" && reminder.RecurType == "once" ? at : null,
    };

    public static ActionAppointmentTiming NewSeed(DateTime now)
    {
        var due = now.AddHours(1);
        return new() { RecurType = "once", OnceDate = ReminderEngine.DateKey(due), Time = due.ToString("HH:mm", CultureInfo.InvariantCulture) };
    }

    public void Validate(DateTime? now = null)
    {
        bool Clock(string value) => value != null && Regex.IsMatch(value, ReminderEngine.HhmmPattern);
        bool Date(string value) => value != null && (value.Length == 0 || DurationText.TryParseDate(value, out _));
        void Require(bool valid) { if (!valid) throw ActionModules.Invalid(Strings.Get("Flow_ScheduleRule")); }
        Require(Trigger is "time" or "startup" || ReminderEvent.IsEvent(Trigger));
        Require(Days != null && Days.All(day => day is >= 1 and <= 7));
        Require(Date(UntilDate));
        Require(GraceMinutes >= 0 && DelaySeconds >= 0 && RandomDelaySeconds >= 0 && IntervalMinutes >= 0);
        Require(IntervalMinutes == 0 || IntervalUntil == "" || Clock(IntervalUntil));
        if (Trigger == "startup") Require(StartupHourMode is "any" or "before" or "after" && StartupHour is >= 0 and <= 23 && StartupWithinMinutes >= 0);
        if (Trigger == "idle") Require(IdleMinutes >= 1);
        if (Trigger == "busy") Require(BusyMinutes >= 1);
        if (Trigger == "lowBattery") Require(BatteryPercent is >= 1 and <= 100);
        bool once = Trigger == "time" && RecurType == "once";
        Require(ScheduledAt == null || once);
        if (Trigger != "time") return;
        Require(Clock(Time) && RecurType is "once" or "daily" or "everyNDays" or "monthly");
        if (RecurType == "everyNDays") Require(IntervalDays >= 1 && Date(AnchorDate));
        if (RecurType == "monthly") Require(MonthlyDay is >= 1 and <= 31);
        if (!once) return;
        Require(Date(OnceDate) && IntervalMinutes == 0);
        if (ScheduledAt is { } at)
            Require((OnceDate == "" || OnceDate == ReminderEngine.DateKey(at)) && Time == at.ToString("HH:mm", CultureInfo.InvariantCulture));
        if (now is not { } current) return;
        var date = OnceDate.Length == 0 ? ReminderEngine.DateKey(current) : OnceDate;
        Require(DateTime.TryParseExact(date + " " + Time, "yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out var due)
            && (ScheduledAt ?? due) > current);
    }
}
