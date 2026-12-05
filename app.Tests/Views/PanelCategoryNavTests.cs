using System;
using System.IO;
using System.Linq;
using Xunit;

// 保留快捷面板的分类切换和层级约束。
public class PanelCategoryNavTests
{
    private static string Root()
    {
        var d = new DirectoryInfo(AppContext.BaseDirectory);
        while (d != null && !Directory.Exists(Path.Combine(d.FullName, "app", "Resources"))) d = d.Parent;
        Assert.NotNull(d);   // 找不到就是布局变了，宁可红也别静默跳过
        return d!.FullName;
    }

    private static string Src(params string[] parts)
        => File.ReadAllText(Path.Combine(new[] { Root(), "app" }.Concat(parts).ToArray()));

    // 取某个方法/属性的那段源码。**剥掉注释**：本项目的注释会原样引用被断言的那几行，
    // 不剥的话删掉代码只留注释也照样绿。
    private static string Body(string src, string anchor)
    {
        int at = src.IndexOf(anchor, StringComparison.Ordinal);
        Assert.True(at >= 0, $"源码里找不到 {anchor}：这段守卫要跟着它走");
        int end = src.IndexOf("\n    }", at, StringComparison.Ordinal);
        Assert.True(end > at, $"{anchor} 后面没有收尾");
        var body = src.Substring(at, end - at);
        return string.Join("\n", body.Split('\n').Where(l =>
        {
            var t = l.TrimStart();
            return !t.StartsWith("//") && !t.StartsWith("*") && !t.StartsWith("/*");
        }));
    }

    // 范围选中态和菜单都从当前分组推导。
    [Fact]
    public void The_top_row_does_not_switch_the_category_on_its_own()
    {
        var body = Body(Src("Views", "QuickPanelWindow.xaml.cs"), "void JumpToCategory()");
        Assert.DoesNotContain("_page =", body);
        Assert.Contains("ShowPage(", body);
    }

    [Fact]
    public void The_group_menu_uses_the_scope_of_the_current_page()
    {
        var body = Body(Src("Views", "QuickPanelWindow.xaml.cs"), "private IEnumerable<int> GroupChoices()");
        Assert.Contains("CurrentCategory", body);
        Assert.Contains("SameCategory(CatOf(_pages[i]), category)", body);
    }

    // 面板将空间留给动作；导航层级通过缩进表达。
    [Fact]
    public void The_quick_panel_omits_descriptive_navigation_headers()
    {

        Assert.DoesNotContain("BarHead(", Src("Views", "QuickPanelWindow.xaml.cs"));
        Assert.DoesNotContain("RailHead", Src("Views", "QuickPanelWindow.xaml.cs"));
        Assert.DoesNotContain("RailHead", Src("Views", "QuickPanelWindow.xaml"));
    }

}
