using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Threading;
using Clockwork.Core;
using Clockwork.Native;
using Clockwork.Views;
using System.Windows.Documents;
using System.Windows.Media;
using FontAwesome.Sharp;
using ProgressBar = System.Windows.Controls.ProgressBar;
using Button = System.Windows.Controls.Button;
using Point = System.Drawing.Point;
using Rectangle = System.Drawing.Rectangle;

namespace Clockwork.Tests.Views;

[Collection("WPF")]
public class ActionWaitWindowTests(WpfHost host)
{
    private static IEnumerable<DependencyObject> Logical(DependencyObject root)
    {
        yield return root;
        foreach (object child in LogicalTreeHelper.GetChildren(root))
            if (child is DependencyObject dependency) foreach (var item in Logical(dependency)) yield return item;
    }

    private static IEnumerable<DependencyObject> Visual(DependencyObject root)
    {
        yield return root;
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
            foreach (var item in Visual(VisualTreeHelper.GetChild(root, i))) yield return item;
    }

    [Fact]
    public void Rich_help_uses_the_owner_theme_direction_and_a_bounded_scrolling_view()
    {
        host.Invoke(() =>
        {
            var options = Options() with { Help = "# عنوان / Hilfe\n\n**strong**\n\n```csharp\nif (!flag) return;\n```\n\n" + string.Join("\n\n", Enumerable.Repeat("A long paragraph / 一段文字 / رسالة طويلة", 80)) };
            var window = Make(options);
            try
            {
                window.FlowDirection = System.Windows.FlowDirection.RightToLeft;
                window.Foreground = new SolidColorBrush(Colors.Coral);
                ((Button)window.FindName("HelpButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                var help = Assert.Single(window.OwnedWindows.Cast<Window>());
                help.MaxHeight = 260; help.Height = 240; help.UpdateLayout();
                var viewer = Assert.IsType<FlowDocumentScrollViewer>(help.Content);
                Assert.Same(window.Foreground, viewer.Document.Foreground);
                Assert.Equal(System.Windows.FlowDirection.RightToLeft, viewer.Document.FlowDirection);
                Assert.Contains(Visual(viewer).OfType<ScrollViewer>(), scroll => scroll.ScrollableHeight > 0);
                Assert.InRange(help.ActualHeight, 100, 260);
                var codes = Logical(viewer.Document).OfType<ICSharpCode.AvalonEdit.TextEditor>().ToArray();
                Assert.NotEmpty(codes);
                foreach (var code in codes)
                    Assert.Equal(System.Windows.FlowDirection.LeftToRight, code.FlowDirection);
            }
            finally { window.Dismiss(); }
        });
    }

    [Fact]
    public void Help_renders_emphasis_tables_and_code_without_creating_image_loaders()
    {
        host.Invoke(() =>
        {
            var document = ActionWaitWindowView.HelpDocument("# Heading\n\n**strong** !important! `!flag`\n\n| One | Two |\n| --- | --- |\n| a | b |\n\n```csharp\nif (!flag) return;\n```\n\n![remote](https://example.invalid/missing.png)\n\n![local][image]\n\n[image]: file:///C:/missing.png");
            var elements = Logical(document).ToArray();
            Assert.Contains(elements, element => element is Bold); Assert.Contains(elements, element => element is Table);
            Assert.Contains(elements.OfType<ICSharpCode.AvalonEdit.TextEditor>(), code => code.Text.Contains("!flag", StringComparison.Ordinal));
            Assert.DoesNotContain(elements, element => element is System.Windows.Controls.Image);
            var text = new TextRange(document.ContentStart, document.ContentEnd).Text;
            Assert.Contains("!important!", text); Assert.DoesNotContain("CWBANG", text);
        });
    }

    [Fact]
    public void Buttons_use_free_font_icons_beyond_the_old_small_glyph_list_and_keep_their_receipts()
    {
        host.Invoke(() =>
        {
            var options = Options();
            options = options with { IconSize = 22, Appearance = options.Appearance with {
                ButtonText = "[fa:Solid_Heart:#112233]Continue(hover)", Operations = "[fa:Brands_Github:#abcdef]Code|go" } };
            var window = Make(options);
            try
            {
                var primary = (Button)window.FindName("DefaultButton");
                var heart = Assert.Single(Logical(primary).OfType<IconBlock>());
                Assert.Equal(IconChar.Heart, heart.Icon); Assert.Equal(IconFont.Solid, heart.IconFont); Assert.Equal(22, heart.FontSize);
                Assert.Equal(System.Windows.Media.Color.FromRgb(0x11, 0x22, 0x33), Assert.IsType<SolidColorBrush>(heart.Foreground).Color);
                Assert.Equal("hover", primary.ToolTip);
                var operation = (Button)((WrapPanel)window.FindName("OperationButtons")).Children[0];
                var brand = Assert.Single(Logical(operation).OfType<IconBlock>());
                Assert.Equal(IconChar.Github, brand.Icon); Assert.Equal(IconFont.Brands, brand.IconFont);
                operation.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); PumpUntil(() => !window.IsVisible);
                Assert.Equal("go", window.SelectedOperation);
            }
            finally { window.Dismiss(); }
        });
    }

    internal static ActionWaitOptions Options(bool stopOnClose = false, double autoClose = 0) => new(
        new("wait", "prompt", "continue", "-10/100", "continue|go\ncancel|cancel"), "BottomRight", 16, 12, stopOnClose, autoClose, "NotActivatable", "# Help\n- one\n```\nraw <html>\n```");
    private static ActionWaitWindowView Make(ActionWaitOptions options, Func<bool>? cancelled = null, Action? stop = null)
    {
        var window = new ActionWaitWindowView(options, cancelled ?? (() => false), stop ?? (() => Assert.Fail("unexpected stop")), placeWindow: false)
            { Left = -10000, Top = -10000, ShowActivated = false };
        window.Show(); return window;
    }
    private static void PumpUntil(Func<bool> predicate)
    {
        var deadline = Environment.TickCount64 + 3000;
        var frame = new DispatcherFrame(); var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(5) };
        timer.Tick += (_, _) => { if (predicate() || Environment.TickCount64 > deadline) frame.Continue = false; };
        timer.Start(); try { Dispatcher.PushFrame(frame); Assert.True(predicate()); } finally { timer.Stop(); }
    }
    [Fact]
    public void Real_buttons_update_close_and_return_the_declared_value_without_stopping()
    {
        host.Invoke(() =>
        {
            var window = Make(Options());
            try
            {
                Assert.Equal(.9, ((ProgressBar)window.FindName("Progress")).Value);
                var buttons = (WrapPanel)window.FindName("OperationButtons"); var second = (Button)buttons.Children[1];
                Assert.Null(second.ContentTemplate);
                Assert.Equal("cancel", Assert.Single(Assert.IsAssignableFrom<System.Windows.Controls.Panel>(second.Content).Children.OfType<TextBlock>()).Text);
                Assert.Null(((Button)window.FindName("DefaultButton")).ContentTemplate);
                second.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); PumpUntil(() => !window.IsVisible); Assert.Equal("cancel", window.SelectedOperation);
            }
            finally { window.Dismiss(); }
        });
    }
    [Theory]
    [InlineData(false)] [InlineData(true)]
    public void Auto_close_and_action_cancellation_close_real_windows_without_stop_confirmation(bool cancellation)
    {
        host.Invoke(() =>
        {
            bool cancel = false; var window = Make(Options(stopOnClose: true, autoClose: cancellation ? 0 : .01), () => cancel);
            try { cancel = cancellation; PumpUntil(() => !window.IsVisible); Assert.Empty(window.OwnedWindows.Cast<Window>()); }
            finally { window.Dismiss(); }
        });
    }
    [Fact]
    public void Cancel_unwinds_its_own_confirmation_without_stopping_or_leaving_windows_alive()
    {
        host.Invoke(() =>
        {
            bool cancel = false; var window = Make(Options(stopOnClose: true), () => cancel);
            var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(20) };
            timer.Tick += (_, _) => { if (window.OwnedWindows.Count > 0) cancel = true; };
            timer.Start();
            try { window.Close(); PumpUntil(() => !window.IsVisible); Assert.True(cancel); }
            finally { timer.Stop(); window.Dismiss(); }
        });
    }
    [Fact]
    public void Cancellation_does_not_close_another_invocations_modal_dialog()
    {
        host.Invoke(() =>
        {
            bool cancel = false; var window = Make(Options(stopOnClose: true), () => cancel);
            var unrelated = new Window { Width = 120, Height = 100, Left = -10000, Top = -10000, ShowActivated = false };
            var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(70) }; int ticks = 0;
            timer.Tick += (_, _) =>
            {
                if (++ticks == 1) cancel = true;
                if (ticks == 3) { Assert.True(window.IsVisible); Assert.True(unrelated.IsVisible); unrelated.DialogResult = false; }
            };
            timer.Start();
            try { unrelated.ShowDialog(); Assert.Equal(3, ticks); PumpUntil(() => !window.IsVisible); }
            finally { timer.Stop(); unrelated.Close(); window.Dismiss(); }
        });
    }
    [Fact]
    public void Nonactivatable_mode_sets_noactivate_without_making_the_window_click_through()
    {
        host.Invoke(() =>
        {
            var window = Make(Options());
            try
            {
                int style = Win32.GetWindowLong(new WindowInteropHelper(window).Handle, -20);
                Assert.NotEqual(0, style & 0x08000000); Assert.Equal(0, style & 0x20); Assert.False(window.ShowActivated);
            }
            finally { window.Close(); }
        });
    }
    [Fact]
    public void Long_content_scrolls_and_keeps_the_default_button_inside_a_small_window()
    {
        host.Invoke(() =>
        {
            var options = Options() with { Appearance = new("long", string.Join('\n', Enumerable.Repeat("long translated paragraph العربية Deutsch", 100)), "Continue", "5/10",
                "[fa:Light_Pen:#99AAFF]Eine lange übersetzte Schaltflächenbeschriftung|long\n" + string.Join('\n', Enumerable.Repeat("operation|value", 100))) };
            var window = Make(options);
            try
            {
                window.MaxHeight = 440; window.UpdateLayout(); var button = (Button)window.FindName("DefaultButton");
                var position = button.TransformToAncestor(window).Transform(new System.Windows.Point());
                Assert.InRange(position.Y + button.ActualHeight, 1, window.ActualHeight);
                Assert.True(((ScrollViewer)window.FindName("PromptScroll")).ScrollableHeight > 0);
                Assert.True(((WrapPanel)window.FindName("OperationButtons")).ActualHeight > 96);
                var operation = (Button)((WrapPanel)window.FindName("OperationButtons")).Children[0];
                var caption = Assert.IsAssignableFrom<System.Windows.Controls.Panel>(operation.Content).Children.OfType<TextBlock>().Last();
                var captionPosition = caption.TransformToAncestor(operation).Transform(new System.Windows.Point());
                Assert.InRange(captionPosition.X + caption.ActualWidth, 1, operation.ActualWidth);
            }
            finally { window.Close(); }
        });
    }
    [Theory]
    [InlineData("TopLeft", -1908, 12)] [InlineData("TopRight", -432, 12)] [InlineData("BottomCenter", -1170, 676)]
    [InlineData("CenterScreen", -1170, 344)] [InlineData("LastPosition", -1700, 100)]
    public void Placement_uses_physical_work_area_coordinates_including_negative_monitors(string location, int x, int y)
        => Assert.Equal(new Point(x, y), ActionWaitWindowView.Position(new Rectangle(-1920, 0, 1920, 888), 420, 200, location, new(-1000, 50), new(-1700, 100)));
    [Fact]
    public void Pointer_placement_and_last_position_are_clamped_into_the_current_work_area()
    {
        Assert.Equal(new Point(0, 0), ActionWaitWindowView.Position(new(0, 0, 1366, 728), 420, 200, "WithMouse1", new(1, 1)));
        Assert.Equal(new Point(946, 528), ActionWaitWindowView.Position(new(0, 0, 1366, 728), 420, 200, "WithMouse2", new(1360, 720)));
    }
    [Fact]
    public void Button_syntax_preserves_value_and_separates_visual_icon_tooltip()
    {
        Assert.Equal(("Edit", "tip", "Light_Pen", "#99AAFF"), ActionWaitWindowView.ButtonLabel("[fa:Light_Pen:#99AAFF]Edit(tip)"));
        host.Invoke(() =>
        {
            var doc = ActionWaitWindowView.HelpDocument("# Heading\n\n- text\n\n```html\n<html>\n```\n\n![image](https://example.com/image.png)");
            var text = new System.Windows.Documents.TextRange(doc.ContentStart, doc.ContentEnd).Text;
            Assert.Contains("Heading", text); Assert.Contains("text", text);
            var elements = Logical(doc).ToArray();
            Assert.Contains(elements, element => element is System.Windows.Documents.List);
            Assert.Contains(elements.OfType<ICSharpCode.AvalonEdit.TextEditor>(), code => code.Text.Contains("<html>", StringComparison.Ordinal));
            Assert.Equal("https://example.com/image.png", Assert.Single(elements.OfType<Hyperlink>()).CommandParameter);
        });
    }

    [Theory]
    [InlineData(false)] [InlineData(true)]
    public void Closing_with_x_stops_only_after_yes_and_no_keeps_the_window_open(bool yes)
    {
        host.Invoke(() =>
        {
            bool stopped = false, answered = false; var window = Make(Options(stopOnClose: true), stop: () => stopped = true);
            var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(30) }; long since = 0;
            timer.Tick += (_, _) =>
            {
                var dialog = window.OwnedWindows.OfType<BrandDialog>().FirstOrDefault();
                if (dialog == null) return;
                if (since == 0) since = Environment.TickCount64;
                if (Environment.TickCount64 - since < 650) return;
                timer.Stop(); answered = true;
                ((Button)dialog.FindName(yes ? "YesBtn" : "NoBtn")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            };
            timer.Start();
            try
            {
                window.Close(); PumpUntil(() => answered);
                if (yes) PumpUntil(() => !window.IsVisible);
                else Assert.True(window.IsVisible);
                Assert.Equal(yes, stopped);
            }
            finally { timer.Stop(); window.Dismiss(); PumpUntil(() => !window.IsVisible); }
        });
    }
    [Fact]
    public void Help_is_owned_and_is_closed_before_its_cancelled_wait_window()
    {
        host.Invoke(() =>
        {
            bool cancelled = false; var window = Make(Options(), () => cancelled);
            try
            {
                ((Button)window.FindName("HelpButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                var help = Assert.Single(window.OwnedWindows.Cast<Window>()); Assert.True(help.IsVisible);
                cancelled = true; PumpUntil(() => !window.IsVisible); Assert.False(help.IsVisible);
            }
            finally { window.Dismiss(); }
        });
    }
}
