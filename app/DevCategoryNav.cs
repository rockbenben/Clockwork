using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using Clockwork.Core;
using Clockwork.I18n;
using Clockwork.Views;
// UseWindowsForms 把 WinForms 也加进了隐式全局 using，这个名字两边都有（同别处那几行）。
using Button = System.Windows.Controls.Button;
using TextBlock = System.Windows.Controls.TextBlock;

namespace Clockwork;

// 验证快捷面板的范围切换和分组导航。
internal static class CategoryNavChecks
{
    /// <summary>跑一遍两条导航栏的自查。返回是否全过；<paramref name="log"/> 是给人看的那份账。</summary>
    public static bool Run(out string log)
    {
        var fails = new List<string>();
        var notes = new List<string>();

        PanelCategorySwitch(fails, notes);
        PageDivider(fails, notes);

        log = string.Join("；", notes) + (fails.Count > 0 ? "｜失手：" + string.Join("；", fails) : "");
        return fails.Count == 0;
    }

    // 一块有两类、每类两页的面板。
    private static PanelTilePage[] SamplePages() => new[]
    {
        new PanelTilePage("甲一", new[] { new PanelTile("甲", "1", () => { }) }, Tab: "写代码"),
        new PanelTilePage("甲二", new[] { new PanelTile("甲", "1", () => { }) }, Tab: "写代码"),
        new PanelTilePage("乙一", new[] { new PanelTile("乙", "1", () => { }) }, Tab: "下班"),
        new PanelTilePage("乙二", new[] { new PanelTile("乙", "1", () => { }) }, Tab: "下班"),
    };

    private static string[] GroupNames(QuickPanelWindow w)
        => w.BuildGroupMenu().Items.OfType<MenuItem>()
            .Select(System.Windows.Automation.AutomationProperties.GetName)
            .ToArray();

    // 切换范围后，分组菜单显示该范围的选项。
    private static void PanelCategorySwitch(List<string> fails, List<string> notes)
    {
        try
        {
            var w = new QuickPanelWindow(SamplePages(), look: new PanelLook());
            try
            {
                var before = GroupNames(w);
                var tab = w.TopTabBar.Children.OfType<Button>()
                    .FirstOrDefault(b => System.Windows.Automation.AutomationProperties.GetName(b) == "下班");
                if (tab == null)
                {
                    fails.Add("快捷面板·切类：顶栏上找不到「下班」那一格");
                    return;
                }
                tab.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                var after = GroupNames(w);
                if (!before.SequenceEqual(new[] { "甲一", "甲二" }))
                    fails.Add($"快捷面板·切类：切换前的菜单与当前范围不符（[{string.Join(",", before)}]）");
                if (!after.SequenceEqual(new[] { "乙一", "乙二" }))
                    fails.Add($"快捷面板·切类：点了「下班」，菜单还是 [{string.Join(",", after)}]，应当换成「下班」那两条");
                notes.Add($"快捷面板·切类 [{string.Join(",", before)}]→[{string.Join(",", after)}]");
            }
            finally { try { w.Close(); } catch { } }
        }
        catch (Exception ex) { fails.Add("快捷面板·切类：自查抛了 " + ex.Message); }
    }

    private static void PageDivider(List<string> fails, List<string> notes)
    {
        try
        {
            var w = new QuickPanelWindow(SamplePages(), look: new PanelLook());
            try
            {
                if (w.TopTabBar.Children.OfType<TextBlock>().Any())
                    fails.Add("快捷面板·顶栏上出现了说明词（「分类」/「页」那样的）——面板上不摆这些");
                if (w.GroupSelector.Visibility != Visibility.Visible
                    || Grid.GetRow(w.GroupBar) <= Grid.GetRow(w.GlobalBand)
                    || Grid.GetRow(w.GroupBar) >= Grid.GetRow(w.PanelBody))
                    fails.Add("快捷面板·分组选择器应在全局区和当前分组之间");
                notes.Add("快捷面板·分组选择器位于上下区之间");
            }
            finally { try { w.Close(); } catch { } }
        }
        catch (Exception ex) { fails.Add("快捷面板·页签位置：自查抛了 " + ex.Message); }

    }
}
