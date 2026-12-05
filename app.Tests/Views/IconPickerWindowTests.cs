using System.Globalization;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Input;
using Clockwork.Core;
using Clockwork.I18n;
using Clockwork.Views;
using Button = System.Windows.Controls.Button;
using FlowDirection = System.Windows.FlowDirection;
using Point = System.Windows.Point;

namespace Clockwork.Tests.Views;

[Collection("WPF")]
public class IconPickerWindowTests(WpfHost host)
{
    [Theory]
    [InlineData("de", 420, 392)]
    [InlineData("ar", 560, 464)]
    public void Short_window_keeps_footer_and_last_icon_reachable(string language, double width, double height) => host.Invoke(() =>
    {
        string previousCulture = CultureInfo.CurrentUICulture.Name;
        try
        {
            Strings.ApplyCulture(language);
            var picker = new IconPickerWindow("")
            {
                FlowDirection = Strings.IsRightToLeft ? FlowDirection.RightToLeft : FlowDirection.LeftToRight,
            };
            picker.SourceInitialized += (_, _) =>
            {
                picker.MaxWidth = width;
                picker.MaxHeight = height;
            };
            string lastIcon = IconLibrary.Format(IconLibrary.Glyphs[^1]);
            bool? accepted = WpfHost.DriveModal(picker, _ =>
            {
                picker.UpdateLayout();
                var buttons = WpfHost.Descendants(picker).OfType<Button>().ToArray();
                foreach (string key in new[] { "Icon_UseImage", "Icon_None", "Ed_Cancel" })
                    AssertHit(picker, buttons.Single(button => Equals(button.Content, Strings.Get(key))), key);

                var firstBrand = buttons.Single(button => Equals(button.ToolTip, BrandIcons.All[0].Title));
                Assert.IsType<Button>(firstBrand.PredictFocus(FocusNavigationDirection.Down));

                var last = buttons.Single(button => Equals(button.ToolTip, lastIcon));
                last.BringIntoView();
                picker.UpdateLayout();
                AssertHit(picker, last, lastIcon);
                Assert.Equal(FlowDirection.LeftToRight, last.FlowDirection);
                Assert.Equal(lastIcon, new ButtonAutomationPeer(last).GetName());
                last.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            }, TimeSpan.FromSeconds(5));
            Assert.True(accepted);
            Assert.Equal(lastIcon, picker.Picked);
        }
        finally { Strings.ApplyCulture(previousCulture); }
    });

    [Fact]
    public void Action_editor_applies_the_brand_chosen_in_its_owned_picker() => host.Invoke(() =>
    {
        var action = new ActionDefinition { Name = "Example", Content = new UrlOperation { Url = "https://example.invalid/" } };
        var editor = new ActionLibraryWindow(new() { Actions = [action] }, (_, _) => { }, _ => { }, _ => null, action.Id);
        var brand = BrandIcons.All[0];
        WpfHost.DriveModal(editor, queue =>
        {
            queue(() =>
            {
                var picker = Assert.Single(editor.OwnedWindows.OfType<IconPickerWindow>());
                try
                {
                    picker.UpdateLayout();
                    double cap = WindowSizing.WorkAreaHeight(picker) - 72;
                    Assert.InRange(picker.ActualHeight, Math.Min(520, cap) - 1, cap + 1);
                    var buttons = WpfHost.Descendants(picker).OfType<Button>().ToArray();
                    AssertHit(picker, buttons.Single(button => Equals(button.Content, Strings.Get("Icon_UseImage"))), "Icon_UseImage");
                    var choice = buttons.Single(button => Equals(button.ToolTip, brand.Title));
                    Assert.Equal(brand.Title, new ButtonAutomationPeer(choice).GetName());
                    choice.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                }
                finally { picker.Close(); }
            });
            ((Button)editor.FindName("ActionIconPreviewBtn")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Equal(BrandIcons.Prefix + brand.Slug, ((System.Windows.Controls.TextBox)editor.FindName("IconBox")).Text);
            editor.Close();
        }, TimeSpan.FromSeconds(5));
    });

    private static void AssertHit(Window window, Button button, string name)
    {
        var center = button.TranslatePoint(new Point(button.ActualWidth / 2, button.ActualHeight / 2), window);
        var hit = window.InputHitTest(center) as DependencyObject;
        Assert.True(hit == button || (hit != null && button.IsAncestorOf(hit)), $"{name} is clipped at {center}");
    }
}
