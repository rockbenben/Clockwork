using System;
using System.IO;
using System.Linq;
using Xunit;

// 面板右键菜单的持有和失焦清理，避免独立浮层滞留。
public class PanelAddMenuTests
{
    private static string Src(params string[] parts)
    {
        var d = new DirectoryInfo(AppContext.BaseDirectory);
        while (d != null && !Directory.Exists(Path.Combine(d.FullName, "app", "Resources"))) d = d.Parent;
        Assert.NotNull(d);   // 找不到就是布局变了，宁可红也别静默跳过
        return File.ReadAllText(Path.Combine(new[] { d!.FullName, "app" }.Concat(parts).ToArray()));
    }


    // 面板在菜单开着的时候不许自己关掉（失焦即关）——否则菜单刚出来面板就没了，
    // 菜单项点下去指向的是一个已经关掉的窗口。与右键菜单同一条理由。
    [Fact]
    public void The_panel_suspends_its_dismiss_rule_while_the_menu_is_open()
    {
        var src = Src("Views", "QuickPanelWindow.xaml.cs");
        Assert.Contains("internal void HoldMenu(ContextMenu menu)", src);
        Assert.Contains("private bool AnyMenuOpen => _menuOpen || _heldMenu?.IsOpen == true;", src);
        // 关窗的那道门要看「有没有菜单开着」。
        Assert.Contains("if (!AnyMenuOpen && _everActivated) Dismiss();", src);
    }

    // 失焦即关：程序退到后台时把菜单收掉。判据问 OS「现在谁在前台」——
    // 菜单弹出的那一瞬锚点窗口会失焦，而那一记失焦不是「程序没了前台」。
    [Fact]
    public void The_menu_closes_when_the_app_leaves_the_foreground()
    {
        var src = Src("Views", "EditorUi.cs");
        Assert.Contains("app.Deactivated += onDeactivated;", src);
        Assert.Contains("!Native.Win32.ForegroundIsOurs()", src);
        Assert.Contains("menu.IsOpen = false;", src);
        // 退订也要有：菜单关了就别再挂着那个处理器（每次开菜单都加一个的话会越挂越多）。
        Assert.Contains("app.Deactivated -= onDeactivated;", src);
    }
}
