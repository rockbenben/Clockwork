using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Clockwork.Core;
using Clockwork.Views;
using Xunit;

// 站点规则的启用入口及存储。
//
// 「这个开关到底有没有一条路能让用户拨到它」是一类反复踩到的缺陷：字段在模型里、判定在引擎里、
// 文档里还写着「可以逐个取消勾选」，而三扇窗里就是没有一个控件写它。于是那条分支只能靠手改
// config.json 走到——测试钉不住、用户看不见、注释说的和盘上做的两回事。
//
// 这里钉的是**入口**：列表里每一条都有它自己的复选框，勾与不勾当场写回那一条，并走窗口原本的存盘。
[Collection("WPF")]   // 全套测试共用一个 WPF 宿主：AppDomain 里只许有一个 Application
public class EnabledToggleEntryPointsTests
{
    private readonly WpfHost _host;
    public EnabledToggleEntryPointsTests(WpfHost host) => _host = host;

    private static void Pump() => System.Windows.Threading.Dispatcher.CurrentDispatcher.Invoke(
        () => { }, System.Windows.Threading.DispatcherPriority.ContextIdle);

    // WPF 与 WinForms 的 CheckBox 同名，测试工程两边都引了，一律写全。
    private static List<System.Windows.Controls.CheckBox> Boxes(DependencyObject root)
    {
        var found = new List<System.Windows.Controls.CheckBox>();
        void Walk(DependencyObject d)
        {
            for (int i = 0; i < VisualTreeHelper.GetChildrenCount(d); i++)
            {
                var c = VisualTreeHelper.GetChild(d, i);
                if (c is System.Windows.Controls.CheckBox t) found.Add(t);
                Walk(c);
            }
        }
        Walk(root);
        return found;
    }

    private SiteMapEditorWindow ShowSites(List<SiteEntry> sites)
    {
        var w = new SiteMapEditorWindow(sites)
        {
            WindowStartupLocation = WindowStartupLocation.Manual,
            Left = -32000,
            Top = -32000,
            ShowActivated = false,
        };
        w.Show();
        Pump();
        w.UpdateLayout();
        return w;
    }

    // —— 站点改写规则 ——

    private static List<SiteEntry> OneSite() => new()
    {
        new SiteEntry
        {
            Name = "s",
            Hosts = { "a.com" },
            PathRules =
            {
                new SitePathRule { Match = "^x/", Replace = "y/" },
                new SitePathRule { Match = "^p/", Replace = "q/", Enabled = false },
            },
        }
    };

    [Fact]
    public void Every_site_rule_row_carries_its_own_enable_box()
        => _host.Invoke(() =>
        {
            var w = ShowSites(OneSite());
            try
            {
                var rules = w.Rules.Items.Cast<SitePathRule>().ToList();
                var boxes = Boxes(w.Rules);
                Assert.Equal(2, boxes.Count);
                Assert.Equal(new[] { true, false }, boxes.Select(b => b.IsChecked == true).ToArray());
                Assert.Equal(new[] { true, false }, rules.Select(r => r.On).ToArray());
            }
            finally { try { w.Close(); } catch { } }
        });

    [Fact]
    public void Unchecking_a_rule_row_turns_that_rule_off()
        => _host.Invoke(() =>
        {
            var w = ShowSites(OneSite());
            try
            {
                var rules = w.Rules.Items.Cast<SitePathRule>().ToList();
                Boxes(w.Rules)[0].IsChecked = false;
                Pump();
                Assert.False(rules[0].On);
                Assert.False(rules[0].Enabled);
                Assert.False(rules[1].Enabled);      // 另一条本来就是关的，没被连带改动
            }
            finally { try { w.Close(); } catch { } }
        });

    // 编辑框拿到的是工作副本（DeepClone 一份，取消不留下半截改动）。
    // 停用状态必须在这一遭里活下来，否则「打开表看到的全是勾着」。
    [Fact]
    public void The_editors_working_copy_keeps_a_parked_rule()
    {
        var sites = new List<SiteEntry>
        {
            new SiteEntry
            {
                Name = "LearnData",
                Hosts = new() { "newzone.top", "localhost:8080" },
                SourceRoot = @"D:\Backup\Projects\LearnData\src",
                IndexFile = "README.md",
                PathRules = new()
                {
                    new SitePathRule { Match = "^posts/", Replace = "_posts/" },
                    new SitePathRule { Match = "^blog\\.html$", Replace = "blog.md", Enabled = false },
                },
            }
        };

        var cloned = ConfigStore.DeepClone(sites);

        Assert.True(cloned[0].PathRules[0].On);
        Assert.False(cloned[0].PathRules[1].On);
    }

    // 「关掉但留着想清楚再开」这个状态得能过配置文件这一遭——它正是注释里承诺 bool? 的理由。
    [Fact]
    public void A_disabled_rule_survives_the_config_round_trip()
    {
        var cfg = new RootConfig { Sites = OneSite() };
        cfg.Sites[0].PathRules[0].On = false;
        cfg.Sites[0].PathRules[1] = new SitePathRule { Match = "^a/", Replace = "b/" };   // 这条没关，作对照

        var json = JsonSerializer.Serialize(cfg, ConfigStore.JsonOptions);
        // 复选框绑的是 On，它只是 Enabled 的另一种写法；两个键都进文件就会在读回来时打架
        // （反序列化按属性出现的顺序赋值，谁覆盖谁看运气）。
        Assert.DoesNotContain("\"on\"", json);
        Assert.Contains("\"enabled\": false", json);

        var back = JsonSerializer.Deserialize<RootConfig>(json, ConfigStore.JsonOptions)!;
        Assert.False(back.Sites[0].PathRules[0].On);
        Assert.True(back.Sites[0].PathRules[1].On);
    }

    // On 的 setter 不许把 null 当成「关」：没写过 enabled 的旧规则读回来是 null，仍然是生效的。
    [Fact]
    public void Checking_a_never_written_rule_keeps_the_field_unset()
    {
        var rule = new SitePathRule { Match = "^x/", Replace = "y/" };
        Assert.True(rule.On);
        rule.On = true;
        Assert.Null(rule.Enabled);
        rule.On = false;
        Assert.False(rule.Enabled);
        rule.On = true;
        Assert.True(rule.On);
    }
}
