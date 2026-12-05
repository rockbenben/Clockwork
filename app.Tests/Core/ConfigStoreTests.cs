using Clockwork.Core;
using Xunit;
using System.IO;

public class ConfigStoreTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "cw_" + Guid.NewGuid().ToString("N"));
    public ConfigStoreTests() => Directory.CreateDirectory(_dir);
    public void Dispose() { try { Directory.Delete(_dir, true); } catch { } }

    [Fact]
    public void Read_missing_file_returns_default()
    {
        var c = ConfigStore.Read(Path.Combine(_dir, "nope.json"));
        Assert.Equal(RootConfig.Default().Reminders.Count, c.Reminders.Count);
    }

    [Fact]
    public void Write_then_read_roundtrips()
    {
        var path = Path.Combine(_dir, "cfg.json");
        var cfg = RootConfig.Default();
        cfg.Reminders[0].Message = "自定义标签";
        cfg.Settings.StartupDelaySeconds = 45;
        ConfigStore.Write(cfg, path);
        var back = ConfigStore.Read(path);
        Assert.Equal("自定义标签", back.Reminders[0].Message);
        Assert.Equal(45, back.Settings.StartupDelaySeconds);
    }

    [Fact]
    public void Write_is_atomic_replace_over_existing()
    {
        var path = Path.Combine(_dir, "cfg.json");
        ConfigStore.Write(RootConfig.Default(), path);
        var cfg = RootConfig.Default();
        cfg.Settings.TickSeconds = 99;
        ConfigStore.Write(cfg, path);                 // 覆盖已存在
        Assert.False(File.Exists(path + ".tmp"));     // 无残留临时文件
        Assert.Equal(99, ConfigStore.Read(path).Settings.TickSeconds);
    }

    [Fact]
    public void Written_json_is_utf8_without_bom_and_camelCase()
    {
        var path = Path.Combine(_dir, "cfg.json");
        var config = RootConfig.Default(); config.Reminders[0].Message = "中文提醒";
        ConfigStore.Write(config, path);
        var bytes = File.ReadAllBytes(path);
        Assert.False(bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF); // 无 BOM
        var text = File.ReadAllText(path);
        Assert.Contains("\"reminders\"", text);      // camelCase 键
        Assert.Contains("中文提醒", text);            // 中文未被转义
    }

    [Fact]
    public void Read_corrupt_json_returns_default()
    {
        var path = Path.Combine(_dir, "bad.json");
        File.WriteAllText(path, "{ this is not json");
        Assert.Equal(RootConfig.Default().Reminders.Count, ConfigStore.Read(path).Reminders.Count);
    }

    [Fact]
    public void Read_regenerates_blank_ids_to_distinct_nonempty()
    {
        var path = Path.Combine(_dir, "blankids.json");
        File.WriteAllText(path, "{\"reminders\":[{\"id\":\"\",\"message\":\"a\"},{\"id\":\"\",\"message\":\"b\"}]}");
        var c = ConfigStore.Read(path);
        Assert.False(string.IsNullOrWhiteSpace(c.Reminders[0].Id)); Assert.False(string.IsNullOrWhiteSpace(c.Reminders[1].Id));
        Assert.NotEqual(c.Reminders[0].Id, c.Reminders[1].Id);
    }

    [Fact]
    public void Read_regenerates_duplicate_reminder_ids()
    {
        // 两条提醒共用同一非空 id（复制粘贴/手改）：运行态按 id 做键会互相压制，应把重复的一条重发 id。
        var path = Path.Combine(_dir, "dupids.json");
        File.WriteAllText(path,
            "{\"reminders\":[{\"id\":\"same\",\"message\":\"a\"},{\"id\":\"same\",\"message\":\"b\"}]}");
        var c = ConfigStore.Read(path);
        Assert.NotEqual(c.Reminders[0].Id, c.Reminders[1].Id);
        Assert.False(string.IsNullOrWhiteSpace(c.Reminders[0].Id));
        Assert.False(string.IsNullOrWhiteSpace(c.Reminders[1].Id));
    }

    [Fact]
    public void Read_reports_normalization_so_caller_can_write_back()
    {
        // 重发的提醒 id 若不写回文件，每次启动都换新 id、运行态永远接不上（被去重那条每次重启都重弹）。
        // Read 须报告「发生了重启后有影响的规范化」，调用方据此写回；写回后的再读应是干净的。
        var path = Path.Combine(_dir, "norm.json");
        File.WriteAllText(path,
            "{\"reminders\":[{\"id\":\"same\",\"message\":\"a\"},{\"id\":\"same\",\"message\":\"b\"},null]}");
        var c = ConfigStore.Read(path, out bool normalized);
        Assert.True(normalized);
        ConfigStore.Write(c, path);                        // 调用方写回
        var c2 = ConfigStore.Read(path, out bool again);
        Assert.False(again);                               // 干净读，不再规范化
        Assert.Equal(c.Reminders[1].Id, c2.Reminders[1].Id);   // 重发的 id 已固化，重启不再变
    }

    [Fact]
    public void Reminder_sound_and_temporary_survive_a_round_trip()
    {
        // 两个都是「悄悄丢了也看不出来」的布尔：sound 丢了只是提醒从此没声音，temporary 丢了
        // 会让快速提醒响完不自删、在列表里堆死行。序列化用的是 camelCase 策略，字段名一改就静默归默认值。
        var path = Path.Combine(_dir, "flags.json");
        var cfg = new RootConfig();
        cfg.Reminders.Add(new Reminder { Message = "m", Sound = true, Temporary = true });
        ConfigStore.Write(cfg, path);
        Assert.Contains("\"sound\": true", File.ReadAllText(path));       // camelCase 落盘，不是 Sound
        var back = ConfigStore.Read(path, out _);
        Assert.True(back.Reminders[0].Sound);
        Assert.True(back.Reminders[0].Temporary);
        // 省略这两个可选键时仍为 false，避免在未选择时发声或变成临时提醒。
        File.WriteAllText(path, "{\"reminders\":[{\"id\":\"x\",\"message\":\"old\"}]}");
        var old = ConfigStore.Read(path, out _);
        Assert.False(old.Reminders[0].Sound);
        Assert.False(old.Reminders[0].Temporary);
    }

    [Fact]
    public void Automatic_task_names_roundtrip_and_older_saved_names_stay_manual()
    {
        var path = Path.Combine(_dir, "names.json");
        File.WriteAllText(path, """{"reminders":[{"id":"old","message":"My task"}]}""");
        var config = ConfigStore.Read(path);
        var old = Assert.Single(config.Reminders);
        Assert.Equal("My task", old.Message);
        Assert.False(old.UseAutomaticName);
        Assert.All(RootConfig.Default().Reminders, reminder => Assert.False(reminder.UseAutomaticName));
        config.Reminders.Add(new Reminder { Message = "example.com", UseAutomaticName = true,
            LibraryAction = new() { ActionId = "website" } });
        ConfigStore.Write(config, path);
        Assert.Equal([false, true], ConfigStore.Read(path).Reminders.Select(reminder => reminder.UseAutomaticName));
    }

    [Fact]
    public void Read_clean_file_reports_no_normalization()
    {
        var path = Path.Combine(_dir, "clean.json");
        ConfigStore.Write(RootConfig.Default(), path);
        ConfigStore.Read(path, out bool normalized);
        Assert.False(normalized);
    }

    [Fact]
    public void Read_corrupt_json_reports_unreadable()
    {
        var path = Path.Combine(_dir, "corrupt.json");
        File.WriteAllText(path, "{\"launchSteps\": [ , ] 这不是 json");
        ConfigStore.Read(path, out _, out bool unreadable);
        Assert.True(unreadable);
    }

    [Fact]
    public void Read_missing_file_is_not_unreadable()   // 首次启动：写默认配置是对的，不该被当成坏文件
    {
        ConfigStore.Read(Path.Combine(_dir, "nope.json"), out _, out bool unreadable);
        Assert.False(unreadable);
    }

    [Fact]
    public void Read_valid_file_is_not_unreadable()
    {
        var path = Path.Combine(_dir, "ok.json");
        ConfigStore.Write(RootConfig.Default(), path);
        ConfigStore.Read(path, out _, out bool unreadable);
        Assert.False(unreadable);
    }

    [Fact]
    public void Read_null_array_elements_are_dropped_not_crashed()
    {
        var path = Path.Combine(_dir, "nulls.json");
        File.WriteAllText(path, "{\"reminders\":[null,{\"message\":\"r\"}],\"sites\":[null,{}]}");
        var config = ConfigStore.Read(path, out var normalized, out var unreadable);
        Assert.False(unreadable); Assert.True(normalized);
        Assert.Equal("r", Assert.Single(config.Reminders).Message); Assert.Single(config.Sites);
    }

    [Fact]
    public void Fresh_defaults_are_omitted_and_nondefault_states_survive()
    {
        var json = System.Text.Json.JsonSerializer.Serialize(new Reminder(), ConfigStore.JsonOptions);
        Assert.DoesNotContain("\"enabled\"", json); Assert.Contains("\"id\"", json);
        var config = new RootConfig { Reminders = [new() { Enabled = false, Sound = false, RepeatMinutes = 0 }] };
        config.Settings.StartupDelaySeconds = 0;
        var path = Path.Combine(_dir, "explicit-defaults.json"); ConfigStore.Write(config, path);
        var restored = ConfigStore.Read(path); var reminder = Assert.Single(restored.Reminders);
        Assert.False(reminder.Enabled); Assert.False(reminder.Sound); Assert.Equal(0, reminder.RepeatMinutes);
        Assert.Equal(0, restored.Settings.StartupDelaySeconds);
    }

    // 普通配置无损往返：先经过必要规范化，再检查第二次读取的结果不变，
    // 再 Write→Read 逐一属性比对——省略规则若吞掉任何字段，这里会点名报出属性路径。
    [Fact]
    public void Whole_config_roundtrip_is_lossless_after_normalization()
    {
        var p1 = Path.Combine(Path.GetTempPath(), "cw_cfg_" + Guid.NewGuid().ToString("N") + ".json");
        var p2 = Path.Combine(Path.GetTempPath(), "cw_cfg_" + Guid.NewGuid().ToString("N") + ".json");
        try
        {
            var seed = new RootConfig();
            seed.Reminders.Add(new Reminder());
            var a = ConfigStore.Read(WriteOnce(seed, p1));
            var b = ConfigStore.Read(WriteOnce(a, p2));
            AssertDeepEqual(a, b, "RootConfig");
        }
        finally { File.Delete(p1); File.Delete(p2); }

        static string WriteOnce(RootConfig cfg, string path) { ConfigStore.Write(cfg, path); return path; }
    }

    private static void AssertDeepEqual(object? a, object? b, string where)
    {
        if (a is null || b is null) { Assert.True(a is null && b is null, $"{where}: null 不对称"); return; }
        if (a.GetType().IsPrimitive || a is string || a is DateTime || a.GetType().IsEnum)
        { Assert.Equal(a, b); return; }
        if (a is System.Collections.IDictionary da && b is System.Collections.IDictionary db)
        {
            Assert.Equal(da.Count, db.Count);
            foreach (var key in da.Keys)
            {
                Assert.True(db.Contains(key));
                AssertDeepEqual(da[key], db[key], $"{where}[{key}]");
            }
            return;
        }
        if (a is System.Collections.IList la && b is System.Collections.IList lb)
        {
            Assert.Equal(la.Count, lb.Count);
            for (int i = 0; i < la.Count; i++) AssertDeepEqual(la[i], lb[i], $"{where}[{i}]");
            return;
        }
        foreach (var p in a.GetType().GetProperties().Where(p => p.CanRead && p.CanWrite))
            AssertDeepEqual(p.GetValue(a), p.GetValue(b), $"{where}.{p.Name}");
    }

    // 快照浅拷贝手抄字段的典型漏项守卫：漏带 Repeat/RepeatDelayMs 时后台运行永远只跑 1 轮。


    [Fact]
    public void Normalize_fills_a_null_gesture_ignore_list()
    {
        var cfg = new RootConfig();
        cfg.Settings.GestureIgnoreApps = null!;          // json 里写 "gestureIgnoreApps": null
        ConfigStore.Normalize(cfg);
        Assert.NotNull(cfg.Settings.GestureIgnoreApps);
        Assert.Empty(cfg.Settings.GestureIgnoreApps);
    }

    // 名单要真的存得下来、读得回去：它存的是设置里的一格，序列化漏了它，
    // 用户填的名单就会在每次重启后消失——而那正是「明明填了却不生效」最难查的一种。
    [Fact]
    public void The_gesture_ignore_list_survives_a_save_and_load()
    {
        var path = Path.Combine(_dir, "ignore.json");
        var cfg = RootConfig.Default();
        cfg.Settings.GestureIgnoreApps = new List<string> { "mstsc", "vmware" };
        ConfigStore.Write(cfg, path);
        var back = ConfigStore.Read(path);
        Assert.Equal(new[] { "mstsc", "vmware" }, back.Settings.GestureIgnoreApps);
    }

    [Fact]
    public void Gesture_settings_roundtrip()
    {
        var path = Path.Combine(_dir, "gesture-settings.json"); var config = RootConfig.Default();
        config.Settings.GestureSensitivity = "high"; config.Settings.GestureTrailWidth = "thick";
        ConfigStore.Write(config, path); var restored = ConfigStore.Read(path);
        Assert.Equal("high", restored.Settings.GestureSensitivity); Assert.Equal("thick", restored.Settings.GestureTrailWidth);
    }
}
