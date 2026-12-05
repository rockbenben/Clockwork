using System;
using System.IO;
using Clockwork.Services;
using Xunit;

// 「这一格的值没变就别再抄一遍」——盯的是日志的**体积**，不是行为。
//
// 有些字段是**机器的属性**，不是事件的属性：「此刻在场的是哪几家会装低级鼠标钩子的程序」
// 只在这台机器启停了某个工具时才变。2026-11-01 那份日志里这一格（69 个字符）在 50 行里出现，
// 而 19 小时内**一次都没变过**——白占掉 13% 的日志体积。
//
// 而日志满了要砍前一半（见 AppDiagnostics.ErrorLogMaxBytes）：白抄的那些格子
// 先把位置占了，被砍掉的反而是「风暴是怎么开始的」那段。
public class LogStickyCellTests
{
    private static AppDiagnostics Diag(string? dir = null)
        => new(() => dir ?? Path.GetTempPath());

    // 第一次写全，之后同一个值只说 "same"。
    [Fact]
    public void The_value_is_written_once_and_then_it_says_same()
    {
        var d = Diag();
        Assert.Equal("AutoHotkey,PowerToys", d.StickyCell("AutoHotkey,PowerToys"));
        Assert.Equal("same", d.StickyCell("AutoHotkey,PowerToys"));
        Assert.Equal("same", d.StickyCell("AutoHotkey,PowerToys"));
    }

    // 变了就重新写全——不然读者手里的名单会过期。
    [Fact]
    public void A_changed_value_is_written_out_again()
    {
        var d = Diag();
        Assert.Equal("A", d.StickyCell("A"));
        Assert.Equal("same", d.StickyCell("A"));
        Assert.Equal("A,B", d.StickyCell("A,B"));
        Assert.Equal("same", d.StickyCell("A,B"));
    }

    // 没采到就写 "-"：与「和上一次一样」是两件事，不能混。
    [Fact]
    public void A_missing_value_is_a_dash_not_a_same()
    {
        var d = Diag();
        Assert.Equal("-", d.StickyCell(null));
        Assert.Equal("-", d.StickyCell(""));
        Assert.Equal("A", d.StickyCell("A"));
        Assert.Equal("-", d.StickyCell(null));      // 采不到也不能把上一格的值顶掉
        Assert.Equal("same", d.StickyCell("A"));
    }

    // **截断必须清掉这一格。**
    //
    // 日志被截断后，「same」指的那一行已经不在文件里了——
    // 悬空引用比多写几十个字符糟得多（一个只在关键场合说谎的字段比没有这个字段更糟）。
    // 所以截断时连它一起清账（同 _dedup.Reset()），下一行自然写全。
    [Fact]
    public void The_sticky_cell_is_reset_when_the_log_is_truncated()
    {
        string dir = Path.Combine(Path.GetTempPath(), "cw-sticky-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            // 先塞一个超上限的日志文件：下一次写入就会触发「砍前一半」。
            File.WriteAllText(Path.Combine(dir, "clockwork.error.log"), new string('x', AppDiagnostics.ErrorLogMaxBytes + 1));
            var d = new AppDiagnostics(() => dir);

            Assert.Equal("A", d.StickyCell("A"));
            Assert.Equal("same", d.StickyCell("A"));

            d.AppendErrorLog("trigger the truncation");
            d.FlushErrorLog();      // 同步排空，别跟写盘线程抢

            // 截断把前一半砍掉了 → 「same」指的那一行已经不在文件里 → 下一行必须写全。
            Assert.Equal("A", d.StickyCell("A"));
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch { }
        }
    }
}
