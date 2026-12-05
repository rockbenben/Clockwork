using System;
using System.IO;
using System.Linq;
using Xunit;

// 站点映射表只有一个使用者：siteMap 步骤。入口必须留在那个步骤里，
// 不要再回到设置页——设置页是全局旋钮，一张只服务一类动作的表放在那里既难找又抢版面。
public class SiteMapPlacementTests
{
    private static string Root()
    {
        var d = new DirectoryInfo(AppContext.BaseDirectory);
        while (d != null && !Directory.Exists(Path.Combine(d.FullName, "app", "Resources"))) d = d.Parent;
        Assert.NotNull(d);
        return d!.FullName;
    }

    private static string App(params string[] parts)
        => File.ReadAllText(Path.Combine(new[] { Root(), "app" }.Concat(parts).ToArray()));



    [Fact]
    public void Settings_no_longer_offers_the_site_map_section()
    {
        var xaml = App("MainWindow.xaml");
        Assert.DoesNotContain("SiteMapBtn", xaml);
        Assert.DoesNotContain("SiteMap_Click", xaml);
        Assert.DoesNotContain("SiteMap_Click", App("MainWindow.xaml.cs"));
    }



    // 运行时报「域名不在站点表里」时，用户手上是那条步骤；让他去改 JSON 等于把他送回旧路。
    [Fact]
    public void The_missing_site_warning_points_at_the_step_not_the_json()
    {
        foreach (var file in Directory.EnumerateFiles(Path.Combine(Root(), "app", "Resources"), "Strings*.resx"))
        {
            var text = File.ReadAllText(file);
            int at = text.IndexOf("name=\"Warn_SiteMapNoMatch\"", StringComparison.Ordinal);
            Assert.True(at >= 0, $"{Path.GetFileName(file)} 找不到 Warn_SiteMapNoMatch");
            int end = text.IndexOf("</data>", at, StringComparison.Ordinal);
            var block = text.Substring(at, end - at);
            Assert.DoesNotContain("clockwork.settings.json", block);
        }
    }
}
