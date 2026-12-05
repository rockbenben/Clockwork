using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Interop;
using System.Windows.Threading;
using Clockwork.Core;
using Clockwork.Native;
using Clockwork.Tests.Core;
using Clockwork.Views;
using Button = System.Windows.Controls.Button;
using ComboBox = System.Windows.Controls.ComboBox;
using Image = System.Windows.Controls.Image;
using Panel = System.Windows.Controls.Panel;
using TextBox = System.Windows.Controls.TextBox;
using FlowDirection = System.Windows.FlowDirection;

namespace Clockwork.Tests.Views;

[Collection("WPF")]
public class ActionMessageBoxWindowTests(WpfHost host)
{
    private static ActionMessageBoxRequest Request(string operation = "custom", string message = "Message", string set = "OKCancel")
        => new(operation, message, "Title", "Information", operation == "default" ? ActionMessageBox.StandardButtons(set)
            : ActionMessageBox.ParseButtons("[fa:Regular_Check:#008800]Accept(_A)(Confirm)|yes\n[text:&#x2716;:#aa0000]Cancel(_C)|cancel"),
            operation == "default" ? set == "YesNo" ? "Yes" : "OK" : "yes", true,
            operation == "default" ? set == "YesNo" ? "" : set == "OK" ? "OK" : "Cancel" : "");
    private static ActionMessageBoxWindow Window(ActionMessageBoxRequest request) => new(request)
        { ShowActivated = false, WindowStartupLocation = WindowStartupLocation.Manual, Left = -10000, Top = -10000 };
    private static Button[] Buttons(ActionMessageBoxWindow window) => ((Panel)window.FindName("ButtonsPanel")).Children.Cast<Button>().ToArray();

    [Fact]
    public void Long_custom_button_captions_wrap_inside_a_narrow_dialog() => host.Invoke(() =>
    {
        var request = Request() with { Buttons = ActionMessageBox.ParseButtons("[text:&#x2714;:#008800]" + string.Concat(Enumerable.Repeat("Apply these changes ", 8)) + "|yes") };
        var window = Window(request); window.Width = 320;
        try
        {
            window.Show(); window.UpdateLayout();
            var button = Buttons(window).Single();
            var caption = Descendants(button).OfType<AccessText>().Single();
            Assert.True(caption.ActualWidth < button.ActualWidth,
                $"Caption {caption.ActualWidth:F1} exceeds button {button.ActualWidth:F1}");
            Assert.True(caption.ActualHeight > window.FontSize * 2);
            var bounds = button.TransformToAncestor(window).TransformBounds(new System.Windows.Rect(button.RenderSize));
            Assert.InRange(bounds.Right, 0, window.ActualWidth);
        }
        finally { window.Stop(); }
    });

    private static IEnumerable<DependencyObject> Descendants(DependencyObject root)
    {
        for (int i = 0; i < System.Windows.Media.VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = System.Windows.Media.VisualTreeHelper.GetChild(root, i);
            yield return child;
            foreach (var nested in Descendants(child)) yield return nested;
        }
    }

    [Fact]
    public void Test_host_refuses_the_production_foreground_path_before_creating_a_window() => host.Invoke(() =>
    {
        Assert.Throws<InvalidOperationException>(() => ActionMessageBoxWindow.Prompt(Request(), () => false));
        Assert.Empty(System.Windows.Application.Current.Windows.OfType<ActionMessageBoxWindow>());
    });

    [Theory] [InlineData("default")] [InlineData("custom")]
    public void Owned_modal_answer_returns_the_actual_value_without_changing_foreground(string mode) => host.Invoke(() =>
    {
        var owner = new System.Windows.Window { ShowActivated = false, WindowStartupLocation = WindowStartupLocation.Manual, Left = -10000, Top = -10000, Width = 200, Height = 200 };
        nint foreground = Win32.GetForegroundWindow(); owner.Show();
        try
        {
            owner.Dispatcher.BeginInvoke(() => {
                var dialog = System.Windows.Application.Current.Windows.OfType<ActionMessageBoxWindow>().Single();
                Assert.Same(owner, dialog.Owner); Assert.False(dialog.ShowActivated);
                Assert.True(Buttons(dialog)[0].IsDefault); Buttons(dialog)[1].RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            }, DispatcherPriority.ContextIdle);
            Assert.Equal(mode == "default" ? "Cancel" : "cancel", ActionMessageBoxWindow.Prompt(Request(mode), () => false, owner, manageForeground: false));
            DesktopForegroundChecks.AssertUnchanged(foreground, Win32.GetForegroundWindow());
        }
        finally { owner.Close(); }
    });
    [Theory] [InlineData("OK", "OK")] [InlineData("OKCancel", "Cancel")] [InlineData("custom", "")]
    public void Close_without_selecting_has_the_mode_specific_receipt(string set, string expected) => host.Invoke(() =>
    {
        var window = Window(Request(set == "custom" ? "custom" : "default", set: set)); window.Show(); window.Close();
        Assert.Equal(expected, window.Result); Assert.False(window.IsVisible);
    });
    [Fact]
    public void YesNo_rejects_close_until_answered_or_stopped() => host.Invoke(() =>
    {
        var window = Window(Request("default", set: "YesNo"));
        try { window.Show(); window.Close(); Assert.True(window.IsVisible); window.Stop(); Assert.False(window.IsVisible); }
        finally { if (window.IsVisible) window.Stop(); }
    });
    [Fact]
    public void Cancellation_closes_the_owned_modal_and_never_returns_an_answer() => host.Invoke(() =>
    {
        var owner = new System.Windows.Window { ShowActivated = false, Left = -10000, Top = -10000, Width = 200, Height = 200 };
        owner.Show(); bool cancelled = false;
        owner.Dispatcher.BeginInvoke(() => cancelled = true, DispatcherPriority.ContextIdle);
        try { Assert.Throws<OperationCanceledException>(() => ActionMessageBoxWindow.Prompt(Request("default", set: "YesNo"), () => cancelled, owner, manageForeground: false)); }
        finally { owner.Close(); }
        Assert.Empty(System.Windows.Application.Current.Windows.OfType<ActionMessageBoxWindow>());
    });
    [Fact]
    public void Parent_cancellation_waits_for_an_unrelated_nested_modal_to_unwind() => host.Invoke(() =>
    {
        bool cancelled = false; Exception? failure = null;
        var owner = new System.Windows.Window { ShowActivated = false, Left = -10000, Top = -10000, Width = 200, Height = 200 }; owner.Show();
        owner.Dispatcher.BeginInvoke(() => {
            try
            {
                var parent = System.Windows.Application.Current.Windows.OfType<ActionMessageBoxWindow>().Single();
                var child = new System.Windows.Window { Owner = parent, ShowActivated = false, Left = -10000, Top = -10000, Width = 100, Height = 100 };
                var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
                timer.Tick += (_, _) => { timer.Stop(); try { Assert.True(parent.IsVisible); Assert.False(Win32.IsWindowEnabled(new WindowInteropHelper(parent).Handle)); } catch (Exception error) { failure = error; } finally { child.Close(); } };
                cancelled = true; timer.Start();
                try { child.ShowDialog(); } finally { timer.Stop(); if (child.IsVisible) child.Close(); }
            }
            catch (Exception error) { failure = error; cancelled = true; }
        }, DispatcherPriority.ContextIdle);
        try { Assert.Throws<OperationCanceledException>(() => ActionMessageBoxWindow.Prompt(Request("default", set: "YesNo"), () => cancelled, owner, manageForeground: false)); }
        finally { owner.Close(); }
        Assert.Null(failure); Assert.Empty(System.Windows.Application.Current.Windows.OfType<ActionMessageBoxWindow>());
    });
    [Fact]
    public void Default_matches_the_value_once_and_is_not_an_implicit_first_button() => host.Invoke(() =>
    {
        foreach (string selected in new[] { "yes", "cancel", "", "missing" })
        {
            var window = Window(Request() with { DefaultButton = selected });
            try
            {
                window.Show(); window.UpdateLayout(); Assert.Equal(selected is "yes" or "cancel" ? 1 : 0, Buttons(window).Count(b => b.IsDefault));
                foreach (var button in Buttons(window))
                {
                    var content = Assert.IsAssignableFrom<Panel>(button.Content);
                    Assert.True(content.ActualWidth > 0); Assert.True(content.ActualHeight > 0);
                    Assert.NotNull(System.Windows.Media.VisualTreeHelper.GetParent(content));
                    Assert.Contains(content.Children.OfType<AccessText>(), label => label.Text.Contains(button.Tag is "yes" ? "Accept" : "Cancel", StringComparison.Ordinal));
                }
                if (selected.Length > 0 && selected != "missing") Assert.Equal(selected, Buttons(window).Single(b => b.IsDefault).Tag);
                Assert.Equal("Accept (_A)", ActionMessageBoxWindow.AccessTextFor(Request().Buttons[0]));
                Assert.Equal("Confirm", Buttons(window)[0].ToolTip);
            }
            finally { window.Close(); }
        }
    });
    [Theory] [InlineData(FlowDirection.LeftToRight)] [InlineData(FlowDirection.RightToLeft)]
    public void Long_body_and_many_buttons_remain_bounded_with_the_footer_outside_the_body(FlowDirection direction) => host.Invoke(() =>
    {
        var request = Request(message: string.Join('\n', Enumerable.Repeat("A long message / 一条很长的消息 / رسالة طويلة", 600)))
            with { Buttons = Enumerable.Range(0, 64).Select(i => new ActionMessageButton("Sehr lange Schaltfläche / رسالة " + i, i.ToString())).ToArray() };
        var window = Window(request); window.FlowDirection = direction;
        try
        {
            window.Show(); window.MaxHeight = 432; window.Height = 420; window.UpdateLayout();
            Assert.InRange(window.ActualHeight, 180, 432);
            var body = (FrameworkElement)window.FindName("MessageView"); var footer = (FrameworkElement)window.FindName("ButtonsPanel");
            Assert.True(body.ActualHeight > 0); Assert.True(body.ActualHeight < window.ActualHeight);
            var scroll = Assert.IsType<ScrollViewer>(footer.Parent);
            Assert.InRange(scroll.TranslatePoint(new System.Windows.Point(0, scroll.ActualHeight), window).Y, 0, window.ActualHeight);
            Assert.Equal(64, Buttons(window).Length); Assert.True(scroll.ActualHeight <= 150);
            Assert.True(new WindowInteropHelper(window).Handle != 0);
            var last = Buttons(window)[^1]; last.BringIntoView(); window.UpdateLayout();
            window.Dispatcher.Invoke(() => { }, DispatcherPriority.Background); window.UpdateLayout();
            Assert.True(scroll.VerticalOffset > 0);
            Assert.InRange(last.TranslatePoint(new System.Windows.Point(0, last.ActualHeight), scroll).Y, 0, scroll.ActualHeight + 1);
        }
        finally { window.Close(); }
    });
    [Fact]
    public void Markdown_keeps_formatting_code_and_bangs_but_does_not_create_image_loaders() => host.Invoke(() =>
    {
        var document = ActionMessageContent.Markdown("# Heading\n\n**bold** and !important! `!flag`\n\n| One | Two |\n| --- | --- |\n| a | b |\n\n```csharp\nif (!flag) return;\n```\n\n![image](file:///C:/missing.png)\n\n![reference][image]\n\n[image]: file:///C:/missing.png");
        var elements = Logical(document).ToArray();
        Assert.Contains(elements, x => x is Bold); Assert.Contains(elements, x => x is Table);
        Assert.Contains(elements.OfType<Paragraph>(), p => p.FontSize == 24);
        Assert.DoesNotContain(elements, x => x is Image);
        string text = new TextRange(document.ContentStart, document.ContentEnd).Text;
        Assert.Contains("!important!", text); Assert.Contains("!flag", text);
        Assert.DoesNotContain("CWBANG", text);
        foreach (var code in elements.OfType<ICSharpCode.AvalonEdit.TextEditor>())
        {
            Assert.Contains("!flag", code.Text); Assert.DoesNotContain("CWBANG", code.Text);
            Assert.Same(System.Windows.Application.Current.FindResource("BrushSlate"), code.Background);
            Assert.Same(System.Windows.Application.Current.FindResource("BrushPaper"), code.Foreground);
        }
    });
    private static IEnumerable<DependencyObject> Logical(DependencyObject root)
    {
        yield return root;
        foreach (object child in LogicalTreeHelper.GetChildren(root))
            if (child is DependencyObject dependency) foreach (var item in Logical(dependency)) yield return item;
    }
    [Fact]
    public void Plain_and_standard_messages_do_not_treat_MD_as_markup_and_icons_are_offline() => host.Invoke(() =>
    {
        var window = Window(Request("default", "MD:**literal**"));
        try
        {
            window.Show(); var view = (FlowDocumentScrollViewer)window.FindName("MessageView");
            Assert.Contains("MD:**literal**", new TextRange(view.Document.ContentStart, view.Document.ContentEnd).Text);
            Assert.Null(ActionMessageContent.Icon("", 16, System.Windows.Media.Brushes.White));
            Assert.IsType<FontAwesome.Sharp.IconBlock>(ActionMessageContent.Icon("fa:Light_Check:#008800", 16, System.Windows.Media.Brushes.White));
            var text = Assert.IsType<TextBlock>(ActionMessageContent.Icon("text:&#x2714;:#008800:Segoe UI", 16, System.Windows.Media.Brushes.White)); Assert.Equal("✔", text.Text);
            Assert.IsType<TextBlock>(ActionMessageContent.Icon("url:https://example.com/icon.png", 16, System.Windows.Media.Brushes.White));
        }
        finally { window.Close(); }
    });
    [Fact]
    public void Selected_editor_step_uses_the_native_selection_text_and_unselected_uses_the_palette() => host.Invoke(() =>
    {
        var resources = System.Windows.Application.Current.Resources.MergedDictionaries;
        var original = resources.ToArray();
        try
        {
            foreach (string theme in new[] { "Dark", "Light" })
            {
                resources.Clear();
                resources.Add(new ResourceDictionary { Source = new Uri($"pack://application:,,,/Clockwork;component/Palette.{theme}.xaml") });
                resources.Add(new ResourceDictionary { Source = new Uri("pack://application:,,,/Clockwork;component/Theme.xaml") });
                var editor = new ActionProgramWindow(ActionMessageBoxTests.Program()) { ShowActivated = false, Left = -10000, Top = -10000, WindowStartupLocation = WindowStartupLocation.Manual };
                var native = new TreeViewItem { Header = "Native selection", IsSelected = true };
                var probe = new System.Windows.Window { Content = new System.Windows.Controls.TreeView { Items = { native } }, Width = 200, Height = 200, ShowActivated = false, Left = -10000, Top = -10000 };
                try
                {
                    editor.Show(); probe.Show(); var tree = (System.Windows.Controls.TreeView)editor.FindName("StepTree");
                    var step = Assert.IsType<TreeViewItem>(tree.Items[0]); step.IsSelected = true; editor.UpdateLayout(); probe.UpdateLayout();
                    var label = Assert.IsType<StackPanel>(step.Header).Children.OfType<TextBlock>().Single();
                    Assert.False(step.IsSelectionActive); Assert.False(native.IsSelectionActive);
                    Assert.Equal(Assert.IsType<System.Windows.Media.SolidColorBrush>(native.Foreground).Color, Assert.IsType<System.Windows.Media.SolidColorBrush>(label.Foreground).Color);
                    step.IsSelected = false; editor.UpdateLayout();
                    Assert.Equal(Assert.IsType<System.Windows.Media.SolidColorBrush>(editor.FindResource("BrushPaper")).Color, Assert.IsType<System.Windows.Media.SolidColorBrush>(label.Foreground).Color);
                }
                finally { probe.Close(); editor.Close(); }
            }
        }
        finally { resources.Clear(); foreach (var dictionary in original) resources.Add(dictionary); }
    });
    [Fact]
    public void Editor_switches_modes_preserves_bindings_and_cleans_only_on_save() => host.Invoke(() =>
    {
        var body = ActionMessageBoxTests.Program(); var window = new ActionProgramWindow(body) { ShowActivated = false, Left = -10000, Top = -10000, WindowStartupLocation = WindowStartupLocation.Manual };
        try
        {
            window.Show(); window.UpdateLayout();
            Panel Fields() => (Panel)window.FindName("ParameterPanel");
            ComboBox Mode() => Fields().Children.OfType<ComboBox>().Single(c => Equals(c.Tag, "select:operation"));
            Assert.DoesNotContain(Fields().Children.OfType<TextBox>(), t => Equals(t.Tag, "customButtons"));
            Mode().SelectedValue = "custom";
            Assert.Contains(Fields().Children.OfType<TextBox>(), t => Equals(t.Tag, "customButtons"));
            Assert.DoesNotContain(Fields().Children.OfType<ComboBox>(), c => Equals(c.Tag, "okOrYes"));
            Assert.True(window.Program.Steps[0].Outputs.ContainsKey("okOrYes"));
            Mode().SelectedValue = "default"; Assert.Equal("confirmed", Fields().Children.OfType<ComboBox>().Single(c => Equals(c.Tag, "okOrYes")).SelectedValue);
            Mode().SelectedValue = "custom";
            typeof(ActionProgramWindow).GetMethod("PrepareSave", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.Invoke(window, null);
            Assert.False(window.Program.Steps[0].Outputs.ContainsKey("okOrYes")); Assert.False(window.Program.Steps[0].Inputs.ContainsKey("buttons"));
        }
        finally { window.Close(); }
    });
}
