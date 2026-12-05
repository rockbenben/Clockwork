using System.IO;
using System.Linq;
using Clockwork.Views;
using Xunit;

// 「选一个程序」的清单与进程名推导。
//
// 进程名那一项是**为了让「已经在跑就把它叫到前面来」生效**：目标是 .lnk 时
// LaunchTarget.TargetProcessName 推不出进程名（它对 .lnk 一律返回空串），
// 而定时场景要的就是「到点把已经在跑的程序叫到前面来」——
// 不另记一份进程名，那一步就落空了。
public class InstalledProgramsTests
{
    // 清单与开始菜单那一份同源：不多不少。
    [Fact]
    public void The_installed_list_covers_the_same_ground_as_the_start_menu()
    {
        var entries = Pickers.StartMenuEntries();
        if (entries.Count == 0) return;   // 精简 / 容器环境里开始菜单可能真是空的，无从判断
        var installed = Pickers.ScanInstalledPrograms();
        Assert.Equal(entries.Count, installed.Count);
        Assert.All(installed, e => Assert.False(string.IsNullOrWhiteSpace(e.Name)));
    }

    // 进程名必须是**裸名**（不带路径、不带 .exe）——它要被拿去跟运行中的进程比。
    // 解析不出来是允许的（目标仍是那个 .lnk，照常能启动），但**推错**不行：
    // 拿一个带路径的串去比，永远比不中，「已在运行则激活」就静默失效了。
    [Fact]
    public void A_resolved_process_name_is_a_bare_name()
    {
        foreach (var e in Pickers.ScanInstalledPrograms().Take(40))
        {
            var p = e.ProcessName();
            if (p.Length == 0) continue;   // 解析不出来：允许
            Assert.DoesNotContain(Path.DirectorySeparatorChar, p);
            Assert.DoesNotContain(Path.AltDirectorySeparatorChar, p);
            Assert.DoesNotContain(".exe", p.ToLowerInvariant());
            Assert.False(string.IsNullOrWhiteSpace(p));
        }
    }

    // 解析不出来的快捷方式不能变成一个**假进程名**——
    // 那会让「已在运行则激活」去激活一个压根不存在的东西。
    [Fact]
    public void An_unresolvable_shortcut_yields_no_process_name()
        => Assert.Equal("", Pickers.ShortcutProcessName("C:/definitely/not/here.lnk"));

    // **只对确实存在的文件调用 CreateShortcut**：它对不存在的路径会造一个新的快捷方式对象，
    // 弄不好就在用户目录里留下一个空壳文件。
    [Fact]
    public void Asking_for_a_missing_shortcut_creates_nothing()
    {
        var missing = Path.Combine(Path.GetTempPath(), "cw-no-such-shortcut.lnk");
        if (File.Exists(missing)) File.Delete(missing);
        Pickers.ShortcutProcessName(missing);
        Assert.False(File.Exists(missing));
    }
}
