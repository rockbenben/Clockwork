using System;
using System.IO;
using Clockwork.Core;
using Xunit;

// 老配置里 `"time": null` 不该让一条提醒静默失声。
//
// Reminder.Time 的默认值 "09:00" 写在模型属性上，但**反序列化遇到显式 null 时不会走默认值**——
// 它把 null 原样塞进字段。而旧实现当时只给 Reminder 补了 OnYes / RepeatUntil /
// IntervalUntil / OnceDate / UntilDate 五个，偏偏没补 Time。于是 Decide 拼出来的
// "2026-11-02 " 解析失败，直接 return none：列表上那条勾常亮、气泡一条不发，
// 用户只会得到「提醒功能坏了」。Trigger / RecurType 同形，但它们下游有 `?? ""` 防，只是失效不崩。
public class ReminderTimeNullTests
{
    private static string Write(string json)
    {
        var dir = Path.Combine(Path.GetTempPath(), "cw-time-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        var path = Path.Combine(dir, "clockwork.settings.json");
        File.WriteAllText(path, json);
        return path;
    }

    [Fact]
    public void A_null_time_is_normalised_and_the_reminder_fires_again()
    {
        var path = Write("""
            { "reminders": [ { "id": "r1", "trigger": "time", "time": null,
                               "recurType": "daily", "days": [], "message": "喝水", "graceMinutes": 5 } ] }
            """);
        try
        {
            var cfg = ConfigStore.Read(path, out bool normalized);
            var r = Assert.Single(cfg.Reminders);
            Assert.Equal("09:00", r.Time);
            Assert.True(normalized, "补齐应当记一次 normalized，好让写回把这份修好");
            // 修好的判据：到点就能武装，而不是无声永不触发。
            var now = new DateTime(2026, 11, 2, 9, 3, 0);
            Assert.Equal("arm", ReminderEngine.Decide(r, now, now.AddMinutes(-30), new ReminderState()).Action);
        }
        finally { Directory.Delete(Path.GetDirectoryName(path)!, true); }
    }

    [Fact]
    public void A_written_time_is_left_alone()
    {
        var path = Write("""
            { "reminders": [ { "id": "r1", "trigger": "time", "time": "18:33",
                               "recurType": "daily", "days": [], "message": "收工" } ] }
            """);
        try
        {
            var cfg = ConfigStore.Read(path, out _);
            Assert.Equal("18:33", Assert.Single(cfg.Reminders).Time);
        }
        finally { Directory.Delete(Path.GetDirectoryName(path)!, true); }
    }
}
