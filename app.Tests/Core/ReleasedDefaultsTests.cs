using System;
using System.IO;
using Clockwork.Core;
using Xunit;

// **这两个默认值看着像违规，其实是不能搬的——搬了才是那次「升级悄悄改了别人的电脑」。**
//
// AGENTS §3 说：首启默认放 `RootConfig.Default()`，不要放在老配置依赖的模型属性上；
// 老配置缺某个字段时，必须保持**它以前的行为**。
// 按前半句读，`QuickOpenHotkey = "Ctrl+Oem3"` 与 `GestureShowActionLabel = true`
// 都该搬进 `RootConfig.Default()`、模型属性留中性值（空串 / false）。
// 但这两条字段**早就随版本发出去了**（一键直达 2026-09-12，笔迹旁那句 2026-10-20，
// 最近一个 tag 是 v3.3.0），于是后半句判的是另一件事：
// 对老配置来说，「以前的行为」已经是「热键绑着、那行字显示着」。
//
// 而且序列化器只写**与新鲜实例不同**的值（`SkipValuesEqualToFreshInstance`），
// 所以从没动过这两项的人，他的 json 里根本没有这两个键——
// 把模型默认改掉，下次他开机就发现 Ctrl+` 不响应了、笔迹旁边那行字没了，
// 而他什么都没做过。这不是纠正违规，这是制造一次静默的行为翻转。
//
// 真要改的规矩是两步：先发一版把当前值**显式写进**老配置（需要能区分「没写过」，
// 即把字段改成可空并补一次迁移），再在下一版动默认值。单改默认值不行。
//
// 下面钉的是「缺字段读出来是什么」——不是断言模型属性等于它自己：
// 走的是启动时同一条 `ConfigStore.Read` 路径，改默认值会当场红在这里。
public class ReleasedDefaultsTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "cw-reldef-" + Guid.NewGuid().ToString("N"));

    public ReleasedDefaultsTests() => Directory.CreateDirectory(_dir);

    public void Dispose() { try { Directory.Delete(_dir, true); } catch { } }

    // 一份「这两个键压根没出现过」的配置：正是从没碰过这两项的用户盘上那个样子。
    private RootConfig ReadWithoutTheFields()
    {
        var path = Path.Combine(_dir, "clockwork.settings.json");
        File.WriteAllText(path, """
            { "settings": { "tickSeconds": 30 } }
            """);
        return ConfigStore.Read(path);
    }

    [Fact]
    public void A_config_that_never_mentioned_the_hotkey_still_binds_it()
    {
        var cfg = ReadWithoutTheFields();
        Assert.Equal("Ctrl+Oem3", cfg.Settings.QuickOpenHotkey);
        // 空串 = 不绑定（见字段注释）：默认值要是被搬走，这条就从「绑着」变成「不绑」。
        Assert.False(string.IsNullOrWhiteSpace(cfg.Settings.QuickOpenHotkey));
    }

    [Fact]
    public void A_config_that_never_mentioned_the_action_label_still_shows_it()
        => Assert.True(ReadWithoutTheFields().Settings.GestureShowActionLabel);

    // 首启与老配置读出来必须一模一样：这两条路要是能各给一个值，
    // 「新用户看到的默认」和「老用户升级后的默认」就会悄悄分家。
    [Fact]
    public void A_fresh_install_and_an_old_config_agree_on_both()
    {
        var fresh = RootConfig.Default().Settings;
        var old = ReadWithoutTheFields().Settings;
        Assert.Equal(fresh.QuickOpenHotkey, old.QuickOpenHotkey);
        Assert.Equal(fresh.GestureShowActionLabel, old.GestureShowActionLabel);
    }

    // 显式关掉的人不能被默认值带回来：值与新鲜实例不同 → 一定会落盘。
    [Fact]
    public void Deliberately_off_survives_the_round_trip()
    {
        var cfg = ReadWithoutTheFields();
        cfg.Settings.QuickOpenHotkey = "";
        cfg.Settings.GestureShowActionLabel = false;

        var path = Path.Combine(_dir, "off.json");
        ConfigStore.Write(cfg, path);
        var back = ConfigStore.Read(path);

        Assert.Equal("", back.Settings.QuickOpenHotkey);
        Assert.False(back.Settings.GestureShowActionLabel);
    }
}
