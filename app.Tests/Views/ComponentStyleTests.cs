using System;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Xunit;

// 组件层的跨窗一致性判据：尺寸、状态、浮层这三类东西只要各窗各写一套，
// 下一次改主题就一定会漂。这里钉住的是「一处定义、处处同高/同状态」的口径。
[Collection("WPF")]
public class ComponentStyleTests(Clockwork.Views.WpfHost host)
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

    private static string NoComments(string xaml)
        => Regex.Replace(xaml, "<!--.*?-->", "", RegexOptions.Singleline);

    private static string StyleBlock(string theme, string key)
    {
        int at = theme.IndexOf($"x:Key=\"{key}\"", StringComparison.Ordinal);
        Assert.True(at >= 0, $"Theme.xaml 找不到样式 {key}");
        int end = theme.IndexOf("</Style>", at, StringComparison.Ordinal);
        Assert.True(end > at, $"Theme.xaml 的 {key} 没有闭合");
        return theme.Substring(at, end - at);
    }

    private static string ImplicitStyleBlock(string theme, string target)
    {
        var match = Regex.Match(theme, $"<Style TargetType=\"{target}\"[^>]*>");
        int at = match.Success ? match.Index : -1;
        Assert.True(at >= 0, $"Theme.xaml 找不到隐式样式 {target}");
        int end = theme.IndexOf("</Style>", at, StringComparison.Ordinal);
        Assert.True(end > at, $"Theme.xaml 的 {target} 没有闭合");
        return theme.Substring(at, end - at);
    }

    [Fact]
    public void Single_line_inputs_use_the_same_28_dip_height()
    {
        foreach (var file in Directory.EnumerateFiles(Path.Combine(Root(), "app"), "*.xaml", SearchOption.AllDirectories)
                                     .Where(p => !p.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}")))
        {
            var xaml = NoComments(File.ReadAllText(file));
            foreach (Match m in Regex.Matches(xaml, @"<(?:ui:)?(TextBox|ComboBox)\b[^>]*>", RegexOptions.Singleline))
            {
                var tag = m.Value;
                if (tag.Contains("AcceptsReturn=\"True\"", StringComparison.Ordinal)) continue;
                var h = Regex.Match(tag, @"\bHeight=""([^""]+)""");
                if (!h.Success) continue;
                Assert.True(h.Groups[1].Value == "28",
                    $"{Path.GetFileName(file)} 的单行输入不是 28 DIP：{Regex.Replace(tag, @"\s+", " ")}");
            }
        }
    }

    [Fact]
    public void Form_controls_get_their_height_from_the_theme()
    {
        var theme = App("Theme.xaml");
        Assert.Matches(@"Property=""MinHeight""\s+Value=""28""", ImplicitStyleBlock(theme, "TextBox"));
        Assert.Matches(@"Property=""MinHeight""\s+Value=""28""", ImplicitStyleBlock(theme, "ComboBox"));
    }

    [Fact]
    public void List_rows_keep_usable_targets_and_consistent_grid_height() => host.Invoke(() =>
    {
        var list = new System.Windows.Controls.ListBox { Width = 220, Items = { "First", "Second" } };
        var window = new System.Windows.Window { Content = list, Width = 300, Height = 200, ShowActivated = false,
            WindowStartupLocation = System.Windows.WindowStartupLocation.Manual, Left = -10000, Top = -10000 };
        try {
            window.Show(); window.UpdateLayout();
            foreach (var row in list.Items.Cast<object>().Select(item => (System.Windows.Controls.ListBoxItem)list.ItemContainerGenerator.ContainerFromItem(item)))
                Assert.True(row.ActualHeight >= 40);
            Assert.Matches(@"Property=""RowHeight""\s+Value=""40""", ImplicitStyleBlock(App("Theme.xaml"), "DataGrid"));
        } finally { window.Close(); }
    });

    [Fact]
    public void Panel_navigation_controls_show_a_keyboard_focus_ring()
    {
        var theme = App("Theme.xaml");
        foreach (var key in new[] { "PanelGroupSelector", "PanelTopTab" })
        {
            var block = StyleBlock(theme, key);
            Assert.Contains("x:Name=\"ring\"", block);
            Assert.Contains("IsKeyboardFocused", block);
        }
    }

    [Fact]
    public void Dropdowns_open_and_keep_the_selected_value() => host.Invoke(() =>
    {
        var combo = new System.Windows.Controls.ComboBox { Width = 180, Items = { "第一项", "Second" }, SelectedIndex = 0 };
        var window = new System.Windows.Window { Content = combo, Width = 300, Height = 200, ShowActivated = false,
            WindowStartupLocation = System.Windows.WindowStartupLocation.Manual, Left = -10000, Top = -10000 };
        try {
            window.Show(); combo.IsDropDownOpen = true; window.UpdateLayout();
            Assert.True(combo.IsDropDownOpen);
            combo.SelectedIndex = 1; combo.IsDropDownOpen = false; window.UpdateLayout();
            Assert.Equal("Second", combo.SelectedItem);
            Assert.True(combo.ActualHeight >= 28);
        } finally { combo.IsDropDownOpen = false; window.Close(); }
    });

    [Fact]
    public void Themed_popups_open_and_keep_menu_actions() => host.Invoke(() =>
    {
        int invoked = 0;
        var item = new System.Windows.Controls.MenuItem { Header = "选择此项" };
        item.Click += (_, _) => invoked++;
        var menu = new System.Windows.Controls.ContextMenu { Items = { item } };
        var tip = new System.Windows.Controls.ToolTip { Content = string.Join(" ", Enumerable.Repeat("说明 Description", 20)), MaxWidth = 320 };
        var window = new System.Windows.Window { Width = 300, Height = 200, ContextMenu = menu, ShowActivated = false,
            WindowStartupLocation = System.Windows.WindowStartupLocation.Manual, Left = -10000, Top = -10000 };
        try {
            window.Show(); menu.PlacementTarget = window; menu.IsOpen = true; menu.UpdateLayout();
            Assert.True(menu.ActualWidth > 0);
            item.RaiseEvent(new System.Windows.RoutedEventArgs(System.Windows.Controls.MenuItem.ClickEvent));
            Assert.Equal(1, invoked);
            menu.IsOpen = false; tip.PlacementTarget = window; tip.IsOpen = true; tip.UpdateLayout();
            Assert.InRange(tip.ActualWidth, 1, 320);
            Assert.True(tip.ActualHeight > 30);
        } finally { menu.IsOpen = false; tip.IsOpen = false; window.Close(); }
    });

    [Fact]
    public void Toast_uses_the_same_card_surface_as_the_other_overlays()
    {
        var toast = App("Views", "NotificationToast.xaml");
        Assert.Contains("CornerRadius=\"12\"", toast);
        Assert.Contains("BlurRadius=\"22\"", toast);
        Assert.Contains("ShadowDepth=\"5\"", toast);
    }

    [Fact]
    public void Radio_buttons_wrap_long_labels_and_text_lists_truncate_with_ellipsis() => host.Invoke(() =>
    {
        var radio = new System.Windows.Controls.RadioButton { Content = string.Join(" ", Enumerable.Repeat("Long option text", 8)), Width = 180 };
        var window = new System.Windows.Window { Content = radio, Width = 300, Height = 240, ShowActivated = false,
            WindowStartupLocation = System.Windows.WindowStartupLocation.Manual, Left = -10000, Top = -10000 };
        try {
            window.Show(); window.UpdateLayout();
            Assert.True(radio.ActualHeight > 40);
            radio.IsChecked = true; Assert.True(radio.IsChecked);
        } finally { window.Close(); }
        Assert.Contains("x:Key=\"ListTextEllipsis\"", App("Theme.xaml"));
        Assert.Contains("ItemTemplate=\"{StaticResource ListTextEllipsis}\"", App("Views", "BrandDialog.xaml"));
        Assert.Contains("ListTextEllipsis", App("Views", "Pickers.cs"));
    });


}
