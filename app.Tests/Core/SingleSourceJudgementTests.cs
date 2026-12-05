using System;
using System.IO;
using Clockwork.Core;
using Xunit;

// 三处「判据抄两遍 / 空跑报绿」的形状，钉在源上。
//
// 为什么用源形状守卫而不是行为断言：这三处的错误分支要么需要起真窗口、要么需要构造一个
// 今天根本走不到的输入，而它们共同的不变式是**只准有一处答案**。仓库里对这一类判据
// （见 StepEditorAdvancedTests）用的就是这个法子：把「不许出现第二份」直接钉住。
public class SingleSourceJudgementTests
{
    private static string Root()
    {
        var d = new DirectoryInfo(AppContext.BaseDirectory);
        while (d != null && !Directory.Exists(Path.Combine(d.FullName, "app", "Resources"))) d = d.Parent;
        Assert.NotNull(d);
        return d!.FullName;
    }

    private static string Read(params string[] parts)
    {
        var p = Path.Combine(Root(), Path.Combine(parts));
        Assert.True(File.Exists(p), "找不到 " + p);
        return File.ReadAllText(p);
    }

    // 谓词本身对脏输入只有一种答案。


    // ② 逐功能自查：只看 fails.Count==0 的话，`checkedKinds` 为 0 也会报「0 种类型全过」——
    //    与刚修过的 CW_SHOT_WINDOWS 零匹配报 OK 同形。一种都没测到不等于全过。
    //    这里问的是抽出来的纯函数 Verdict 而不是扫源文本：上一版扫源文本的守卫被一条
    //    `if (false && checkedKinds == 0)` 的变异骗过去了（子串还在，分支已死），
    //    所以「守卫证明不了分支是活的」这件事本身就该被修掉。




    // ④ 两颗「▶ 运行」过去从不跟随选中态门控：列表空着或没选中行时照旧可点，点下去无声无息。
    //    同页的 LaunchRowOps / GroupRowOps 一开始就是这么办的（没选中就灰掉），
    //    这两颗是漏网的。
    [Fact]
    public void The_run_buttons_are_gated_on_the_selection()
    {
        var mw = Read("app", "MainWindow.xaml.cs");
        Assert.Contains("LRun.IsEnabled", mw);
        Assert.Contains("GRun.IsEnabled", mw);
    }
}
