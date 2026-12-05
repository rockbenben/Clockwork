using System;
using System.IO;
using Clockwork.Core;
using Xunit;

// 「宽限」与「错过必补」这两行给谁看，必须与运行期认不认它们同源。
//
// 一手读过的运行期事实（本仓库只有一个读点，别处再写一份就是下一次分家）：
//   · GraceMinutes 只被 ReminderEngine 的时间分支读（到点后那几分钟的窗口）——
//     「登录时」没有「到点」这件事，事件触发是发生即触发，两者都谈不上宽限。
//   · CatchUpIfMissed 有两族读点：时间分支里那条，以及「跨天的陈旧稍后补发一次」那条
//     （用的是 !IsEvent，**包含「登录时」**）。
// 于是原来的界面把两行都按 `trigger == "time"` 藏了：一条「登录时」提醒身上那个看不见的
// 勾选仍然在决定「昨天的稍后今天要不要补响」，用户既看不见也关不掉。
public class ReminderCatchUpScopeTests
{
    private static string EditorCode()
    {
        var d = new DirectoryInfo(AppContext.BaseDirectory);
        while (d != null && !Directory.Exists(Path.Combine(d.FullName, "app", "Resources"))) d = d.Parent;
        Assert.NotNull(d);
        return File.ReadAllText(Path.Combine(d!.FullName, "app", "Views", "ReminderEditorWindow.xaml.cs"));
    }

    [Theory]
    [InlineData("time", true)]
    [InlineData("startup", false)]     // 登录没有「迟到了几分钟」这回事
    [InlineData("unlock", false)]
    [InlineData("idle", false)]
    public void Grace_is_only_about_a_clock_time(string trigger, bool want)
        => Assert.Equal(want, ReminderEvent.HonoursGrace(trigger));

    [Theory]
    [InlineData("time", true)]
    [InlineData("startup", true)]      // 陈旧稍后的补发那条路认它，而这条路包含「登录时」
    [InlineData("unlock", false)]
    [InlineData("idle", false)]
    [InlineData("lowBattery", false)]
    public void Catch_up_applies_to_everything_but_events(string trigger, bool want)
        => Assert.Equal(want, ReminderEvent.HonoursCatchUp(trigger));

    // 事件那一侧的口径不能漂：错过必补对事件型一律不认（与 Decide / 陈旧稍后清理同一条）。
    [Fact]
    public void Every_event_trigger_is_outside_both_scopes()
    {
        foreach (var ev in ReminderEvent.All)
        {
            Assert.False(ReminderEvent.HonoursCatchUp(ev), ev);
            Assert.False(ReminderEvent.HonoursGrace(ev), ev);
        }
    }

    // 两行都必须**调用**谓词；运行期那两处 `!IsEvent` 也要换成同一个谓词。
    [Fact]
    public void Editor_and_runtime_read_the_same_predicates()
    {
        var editor = EditorCode();
        Assert.Contains("Vis(GraceRow, ReminderEvent.HonoursGrace(t))", editor);
        Assert.Contains("Vis(CatchUpRow, ReminderEvent.HonoursCatchUp(t))", editor);

        var engine = File.ReadAllText(Path.Combine(Root(), "app", "Core", "ReminderEngine.cs"));
        Assert.Contains("r.CatchUpIfMissed && ReminderEvent.HonoursCatchUp(r.Trigger)", engine);
        var sched = File.ReadAllText(Path.Combine(Root(), "app", "Services", "ReminderScheduler.cs"));
        Assert.Contains("HonoursCatchUp(owner.Trigger)", sched);
    }

    private static string Root()
    {
        var d = new DirectoryInfo(AppContext.BaseDirectory);
        while (d != null && !Directory.Exists(Path.Combine(d.FullName, "app", "Resources"))) d = d.Parent;
        Assert.NotNull(d);
        return d!.FullName;
    }
}
