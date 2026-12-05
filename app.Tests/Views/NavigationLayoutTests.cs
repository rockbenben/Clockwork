using System.Globalization;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Threading;
using Clockwork.I18n;
using Clockwork.Views;
using TabItem = System.Windows.Controls.TabItem;
using TabControl = System.Windows.Controls.TabControl;
using FlowDirection = System.Windows.FlowDirection;
using Button = System.Windows.Controls.Button;
using DataGrid = System.Windows.Controls.DataGrid;
using Point = System.Windows.Point;

namespace Clockwork.Tests.Views;

[Collection("WPF")]
public class NavigationLayoutTests(WpfHost host)
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Opening_margin_only_limits_resize_when_requested(bool initialSizeOnly) => host.Invoke(() =>
    {
        var window = new Window
        {
            Width = 600, Height = 400, MaxWidth = 900, MaxHeight = 600,
            ShowActivated = false, ShowInTaskbar = false,
            WindowStartupLocation = WindowStartupLocation.Manual, Left = -10000, Top = -10000,
        };
        WindowSizing.FitToWorkArea(window, fitWidth: true, initialSizeOnly: initialSizeOnly);
        // The action editors use MaxHeight here to recover from WPF's early fallback.
        window.SourceInitialized += (_, _) => window.Height = Math.Min(10000, window.MaxHeight);
        try
        {
            window.Show();
            window.Dispatcher.Invoke(() => { }, DispatcherPriority.Loaded);
            Assert.True(WindowSizing.WorkAreaHeight(window) > 72);
            Assert.Equal(initialSizeOnly, double.IsPositiveInfinity(window.MaxWidth));
            Assert.Equal(initialSizeOnly, double.IsPositiveInfinity(window.MaxHeight));
            Assert.InRange(window.Height, 1, WindowSizing.WorkAreaHeight(window) - 72);
        }
        finally { window.Close(); }
    });

    [Fact]
    public void Compact_hotkey_page_keeps_bindings_and_apply_visible_in_the_monitor_work_area() => host.Invoke(() =>
    {
        var document = Clockwork.Tests.Core.ActionHotkeyTests.Sample();
        document.HotkeyTriggers[0].Hotkey = "F2+1";
        var window = new MainWindow(new(), () => { }, startupCatalog: () => document)
        {
            AllowClose = true, ShowActivated = false, ShowInTaskbar = false, Opacity = 0,
            Width = 760, Height = 420, WindowStartupLocation = WindowStartupLocation.CenterScreen,
        };
        try
        {
            window.Show();
            window.NavHotkeys.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            window.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
            window.UpdateLayout();
            var screen = System.Windows.Forms.Screen.FromHandle(new System.Windows.Interop.WindowInteropHelper(window).Handle).WorkingArea;
            var controls = Descendants(window.HotkeysPageHost).OfType<FrameworkElement>().ToList();
            var list = controls.OfType<System.Windows.Controls.ListBox>().Single(l => l.Name == "RuleList");
            var row = (FrameworkElement)list.ItemContainerGenerator.ContainerFromIndex(0);
            Assert.Contains(Descendants(row).OfType<TextBlock>(), t => t.Text == "F2+1");
            Assert.True(list.ActualHeight >= row.ActualHeight && row.ActualHeight > 0);
            foreach (string name in new[] { "OtherButton", "RuleSearch", "PickKeysButton", "SaveButton" })
            {
                var control = controls.Single(c => c.Name == name);
                AssertInside(control, window);
                var start = control.PointToScreen(new Point());
                var end = control.PointToScreen(new Point(control.ActualWidth, control.ActualHeight));
                Assert.InRange(start.X, screen.Left, screen.Right); Assert.InRange(end.X, screen.Left, screen.Right);
                Assert.InRange(start.Y, screen.Top, screen.Bottom); Assert.InRange(end.Y, screen.Top, screen.Bottom);
            }
        }
        finally { window.Close(); }
    });

    [Theory]
    [InlineData("zh-CN", "Dark", 820, 464)]
    [InlineData("de", "Light", 820, 464)]
    [InlineData("de", "Dark", 760, 420)]
    [InlineData("ru", "Dark", 820, 464)]
    [InlineData("ar", "Dark", 760, 464)]
    [InlineData("en", "Light", 1040, 672)]
    public void Destinations_and_page_actions_remain_reachable(string language, string theme, double width, double height) => host.Invoke(() =>
    {
        var dictionaries = System.Windows.Application.Current.Resources.MergedDictionaries;
        var original = dictionaries.ToArray();
        var culture = CultureInfo.CurrentUICulture.Name;
        MainWindow? window = null;
        try
        {
            Strings.ApplyCulture(language);
            dictionaries.Clear();
            dictionaries.Add(new() { Source = new Uri($"pack://application:,,,/Clockwork;component/Palette.{theme}.xaml") });
            dictionaries.Add(new() { Source = new Uri("pack://application:,,,/Clockwork;component/Theme.xaml") });
            window = new MainWindow
            {
                AllowClose = true, ShowActivated = false, Width = width, Height = height,
                WindowStartupLocation = WindowStartupLocation.Manual, Left = -10000, Top = -10000,
                FlowDirection = Strings.IsRightToLeft ? FlowDirection.RightToLeft : FlowDirection.LeftToRight,
            };
            window.Show();
            var tabs = (TabControl)window.FindName("Tabs");
            var navigation = (Wpf.Ui.Controls.NavigationView)window.FindName("MainNavigation");
            window.Dispatcher.Invoke(() => { }, DispatcherPriority.Loaded);
            window.UpdateLayout();
            Assert.InRange(window.ActualWidth, width - 1, width + 1);
            var destinations = navigation.MenuItems.Cast<object>().Concat(navigation.FooterMenuItems.Cast<object>());
            Assert.Equal(window.MainNavigation.MenuItems.IndexOf(window.NavActions) + 1, window.MainNavigation.MenuItems.IndexOf(window.NavHotkeys));
            foreach (var destination in destinations.OfType<Wpf.Ui.Controls.NavigationViewItem>())
            {
                Assert.True(destination.ActualWidth >= 160, $"{language}: navigation width {destination.ActualWidth}");
                Assert.Contains(Descendants(destination).OfType<TextBlock>(),
                    label => label.Text == destination.Content as string && label.TextWrapping == TextWrapping.Wrap);
                destination.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                // Page automation peers invalidate after layout at a lower dispatcher priority.
                window.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
                window.UpdateLayout();
                Assert.Equal(destination.Tag, ((TabItem)tabs.SelectedItem).Name);
                Assert.True(destination.IsActive);
                var contentHost = (FrameworkElement)tabs.Template.FindName("PART_SelectedContentHost", tabs);
                Assert.True(contentHost.ActualWidth >= 400, $"{language}: content width {contentHost.ActualWidth}");
                Assert.True(contentHost.ActualHeight > 200);
                if (tabs.SelectedItem == window.TabHotkeys)
                {
                    var button = Descendants(window.HotkeysPageHost).OfType<Button>().Single(b => b.Name == "SaveButton");
                    AssertInside(button, window);
                }
                destination.BringIntoView();
                window.UpdateLayout();
                AssertInside(destination, window);
                var peer = UIElementAutomationPeer.CreatePeerForElement(tabs);
                string expected = new[] { "GridLaunch", "GridRemind", "GridGroup", "RuleSearch", "GroupList", "RuleList", "GridSystem", "GridPorts", "SettingsScroll" }[tabs.SelectedIndex];
                Assert.Contains(AccessibleDescendants(peer!), p => p.GetAutomationId() == expected);
            }
            var settings = (FrameworkElement)window.FindName("NavSettings");
            var menuScroll = (ScrollViewer)navigation.Template.FindName("PART_ScrollViewer", navigation);
            menuScroll.ScrollToHome();
            window.UpdateLayout();
            var hitPoint = settings.TranslatePoint(new Point(settings.ActualWidth / 2, settings.ActualHeight - 6), navigation);
            var hit = navigation.InputHitTest(hitPoint) as DependencyObject;
            Assert.True(hit == settings || (hit is not null && settings.IsAncestorOf(hit)), $"{language}: settings is clipped by navigation");
            foreach (var (page, action) in new[] { (0, "LAdd"), (1, "RAdd"), (2, "GAdd"), (2, "GTemplate"), (2, "GPublicSubprograms") })
            {
                tabs.SelectedIndex = page;
                window.UpdateLayout();
                var button = (FrameworkElement)window.FindName(action);
                button.BringIntoView();
                window.UpdateLayout();
                AssertInside(button, window);
            }
            var actionGrid = (DataGrid)window.FindName("GridGroup");
            var headers = Descendants(actionGrid).OfType<System.Windows.Controls.Primitives.DataGridColumnHeader>();
            Assert.NotEmpty(headers);
            Assert.All(headers, column => Assert.InRange(column.ActualHeight, 0, 90));
            var actionScroll = Descendants(actionGrid).OfType<ScrollViewer>().First();
            Assert.InRange(actionScroll.ScrollableWidth, 0, 1);
            tabs.SelectedIndex = 0; window.UpdateLayout();
            Assert.True(((FrameworkElement)window.FindName("GridLaunch")).ActualWidth > window.ActualWidth * 0.65,
                "The list should keep the page width instead of losing space to a fixed action sidebar.");
            foreach (string name in new[] { "LEdit", "LRun", "LUp", "LDown", "LDel" })
                AssertInside((FrameworkElement)window.FindName(name), window);

            tabs.SelectedIndex = tabs.Items.Count - 1; window.UpdateLayout();
            var settingsScroll = (ScrollViewer)window.FindName("SettingsScroll");
            Assert.NotEmpty(Descendants(settingsScroll).OfType<Wpf.Ui.Controls.Card>());
            AssertInside((FrameworkElement)window.FindName("LangCombo"), window);
            AssertInside((FrameworkElement)window.FindName("ThemeCombo"), window);
            var expansion = (Button)window.FindName("TextExpansionButton");
            var shortcuts = window.SettingsManageHotkeys;
            Assert.True(settingsScroll.IsAncestorOf(shortcuts));
            shortcuts.BringIntoView();
            window.UpdateLayout();
            AssertInside(shortcuts, window);
            Assert.True(settingsScroll.IsAncestorOf(expansion));
            expansion.BringIntoView();
            window.UpdateLayout();
            AssertInside(expansion, window);
            settingsScroll.ScrollToEnd();
            window.UpdateLayout();
            AssertInside((FrameworkElement)window.FindName("ExportBtn"), window);
            AssertInside((FrameworkElement)window.FindName("ImportBtn"), window);
            foreach (var control in new FrameworkElement[] { window.CheckUpdatesChk, window.CheckUpdateBtn })
            {
                Assert.True(settingsScroll.IsAncestorOf(control));
                AssertInside(control, window);
            }
        }
        finally
        {
            window?.Close();
            dictionaries.Clear();
            foreach (var dictionary in original) dictionaries.Add(dictionary);
            Strings.ApplyCulture(culture);
        }
    });

    private static IEnumerable<DependencyObject> Descendants(DependencyObject root)
    {
        for (int i = 0; i < System.Windows.Media.VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = System.Windows.Media.VisualTreeHelper.GetChild(root, i); yield return child;
            foreach (var descendant in Descendants(child)) yield return descendant;
        }
    }

    private static IEnumerable<AutomationPeer> AccessibleDescendants(AutomationPeer peer)
    {
        // The offscreen window has no UIA client to refresh cached children after a page change.
        peer.ResetChildrenCache();
        foreach (var child in peer.GetChildren() ?? [])
        {
            yield return child;
            foreach (var nested in AccessibleDescendants(child)) yield return nested;
        }
    }

    private static void AssertInside(FrameworkElement element, FrameworkElement window)
    {
        var bounds = element.TransformToAncestor(window).TransformBounds(new Rect(element.RenderSize));
        Assert.True(element.ActualWidth > 0 && element.ActualHeight > 0);
        Assert.True(bounds.Left >= 0 && bounds.Top >= 0 && bounds.Right <= window.ActualWidth && bounds.Bottom <= window.ActualHeight,
            $"{element.Name}: {bounds} outside {window.RenderSize}");
    }
}
