using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Clockwork.I18n;
using Clockwork.Views;
using TextBox = System.Windows.Controls.TextBox;

namespace Clockwork.Tests.Views;

[Collection("WPF")]
public class TextInputLayoutTests(WpfHost host)
{
    [Fact]
    public void Long_confirmation_messages_scroll_and_keep_wrapped_actions_inside_the_card() => host.Invoke(() =>
    {
        var window = new BrandDialog("Clockwork", string.Concat(Enumerable.Repeat("这是一段需要完整阅读的确认消息。", 70)), true, ToastLevel.Warn,
            "删除这些选中的项目并应用修改", "保留这些项目并返回继续编辑")
        { Width = 360, ShowActivated = false, WindowStartupLocation = WindowStartupLocation.Manual, Left = -10000, Top = -10000 };
        try
        {
            window.Show(); window.UpdateLayout();
            var scroll = (ScrollViewer)window.FindName("MessageScroll");
            Assert.True(scroll.ScrollableHeight > 0);
            foreach (string name in new[] { "YesBtn", "NoBtn" })
            {
                var button = (System.Windows.Controls.Button)window.FindName(name);
                var bounds = button.TransformToAncestor(window).TransformBounds(new Rect(button.RenderSize));
                Assert.InRange(bounds.Right, 0, window.ActualWidth);
                Assert.InRange(bounds.Bottom, 0, window.ActualHeight);
            }
        }
        finally { window.Close(); }
    });

    [Theory]
    [InlineData("zh-CN", "按网址定位本地文件")]
    [InlineData("en", "Apply changes: gypqj")]
    [InlineData("ar", "تطبيق الإعدادات")]
    [InlineData("hi", "सेटिंग लागू करें")]
    [InlineData("th", "ตั้งค่าการแจ้งเตือน")]
    public void Single_line_inputs_show_the_entire_text_line(string language, string text) => host.Invoke(() =>
    {
        string culture = CultureInfo.CurrentUICulture.Name;
        Strings.ApplyCulture(language);
        TextBox[] inputs = [new() { Text = text, Width = 260, Height = 28 },
            new Wpf.Ui.Controls.TextBox { Text = text, Width = 260, Height = 28 },
            new Wpf.Ui.Controls.TextBox { Text = text, Width = 260, ClearButtonEnabled = true },
            new Wpf.Ui.Controls.TextBox { Text = text, Width = 260, IsReadOnly = true }];
        var panel = new StackPanel();
        foreach (var input in inputs) panel.Children.Add(input);
        var window = new Window { Content = panel, SizeToContent = SizeToContent.WidthAndHeight,
            ShowActivated = false, WindowStartupLocation = WindowStartupLocation.Manual, Left = -10000, Top = -10000 };
        try
        {
            window.Show(); window.UpdateLayout();
            foreach (var input in inputs)
            {
                var scroll = (ScrollViewer)input.Template.FindName("PART_ContentHost", input);
                Assert.True(scroll.ViewportHeight + 0.5 >= scroll.ExtentHeight,
                    $"{language}/{input.GetType().Name}: text line {scroll.ExtentHeight:F1}, viewport {scroll.ViewportHeight:F1}, input {input.ActualHeight:F1}, padding {input.Padding}");
            }
        }
        finally { window.Close(); Strings.ApplyCulture(culture); }
    });
}
