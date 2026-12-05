using System.Reflection;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using Clockwork.Core;
using Clockwork.I18n;
using Clockwork.Services;
using Clockwork.Tests.Core;
using Clockwork.Views;
using Button = System.Windows.Controls.Button;
using MenuItem = System.Windows.Controls.MenuItem;
using TextBlock = System.Windows.Controls.TextBlock;

namespace Clockwork.Tests.Views;

[Collection("WPF")]
public class ActionMenuViewTests(WpfHost host)
{
    [Fact]
    public void Unsaved_definitions_can_run_without_an_edit_command_that_would_open_another_definition()
    {
        host.Invoke(() =>
        {
            var action = new ActionDefinition { Name = "unsaved" };
            var menu = ActionMenuView.Create(new(action, new(), [], false), (_, _) => { }, null);
            Assert.Equal(2, menu.Items.Count);
            Assert.DoesNotContain(menu.Items.OfType<MenuItem>(), item => Equals(item.Header, Strings.Get("Btn_Edit")));
        });
    }

    [Fact]
    public void A_selection_after_the_caller_returns_starts_the_same_definition_with_its_raw_parameter()
    {
        host.Invoke(() =>
        {
            var open = ActionModules.Create("sys:openUrl"); open.Inputs["url"].Value = "$$https://example.com/{quicker_in_param}";
            var target = new ActionDefinition { Name = "target", MenuDefinition = "Modes\n  Search|search\n  Home|home", Content = new ActionProgram { Steps = [open] } };
            var parent = new ActionDefinition { Name = "parent", Content = new ActionProgram { Steps = [ActionMenuTests.Show(target.Id, "true")] } };
            var runtime = new ActionRuntime(); var opened = new List<string>(); System.Windows.Controls.ContextMenu? menu = null;
            var result = runtime.Run(parent, new() { OpenUrl = opened.Add, ShowActionMenu = (request, _) =>
            {
                menu = ActionMenuView.Create(request, (parameter, debug) =>
                {
                    var child = runtime.Run(request.Action, new() { OpenUrl = opened.Add, Invocation = new(ActionEntrySource.ContextMenu) { RecordParameters = debug } }, request.Document, parameter);
                    Assert.True(child.Completed); Assert.Equal(ActionEntrySource.ContextMenu, child.Invocation!.Source);
                }, () => Assert.Fail("custom-only edit")); return true;
            } }, new() { Actions = [target] });
            Assert.True(result.Completed); Assert.Empty(opened); Assert.False(runtime.IsRunning); Assert.NotNull(menu);
            var group = Assert.IsType<MenuItem>(Assert.Single(menu.Items));
            ((MenuItem)group.Items[0]).RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            ((MenuItem)group.Items[1]).RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            Assert.Equal(new[] { "https://example.com/search", "https://example.com/home" }, opened);
            Assert.Equal("", result.Variables[ActionModules.InputParameterName]);
        });
    }

    [Theory] [InlineData(true)] [InlineData(false)]
    public void Menu_preserves_literal_underscores_nested_items_and_independent_debug_commands(bool onlyCustom)
    {
        host.Invoke(() =>
        {
            var action = new ActionDefinition { Name = "menu", MenuDefinition = "Group\n  [fa:Light_Flag:#123456]_Search(help)|  $= {not_evaluated}|tail  \n----\nHome|" };
            var called = new List<(string, bool)>(); int edits = 0;
            var menu = ActionMenuView.Create(new(action, new() { Actions = [action] }, ActionMenu.Parse(action.MenuDefinition), onlyCustom),
                (parameter, debug) => called.Add((parameter, debug)), () => edits++);
            Assert.Equal(onlyCustom ? 3 : 7, menu.Items.Count);
            if (!onlyCustom)
            {
                ((MenuItem)menu.Items[0]).RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                ((MenuItem)menu.Items[1]).RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                ((MenuItem)menu.Items[2]).RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                Assert.Equal(new[] { ("", false), ("", true) }, called); Assert.Equal(1, edits); called.Clear();
            }
            var group = (MenuItem)menu.Items[onlyCustom ? 0 : 4]; var child = Assert.IsType<MenuItem>(Assert.Single(group.Items));
            var header = Assert.IsType<TextBlock>(child.Header);
            Assert.Equal("_Search", new System.Windows.Documents.TextRange(header.ContentStart, header.ContentEnd).Text); Assert.IsType<FontAwesome.Sharp.IconBlock>(child.Icon); Assert.Equal("help", child.ToolTip);
            header.Measure(new System.Windows.Size(600, 100)); Assert.True(header.DesiredSize.Width > 30);
            Assert.Equal("_Search", AutomationProperties.GetName(child));
            child.Foreground = System.Windows.Media.Brushes.Magenta; Assert.Same(child.Foreground, header.Foreground);
            child.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            Assert.Equal(("  $= {not_evaluated}|tail  ", false), Assert.Single(called));
        });
    }

    [Theory] [InlineData("de", false)] [InlineData("ar", true)]
    public void Standalone_menus_follow_the_ui_language_without_a_placement_window(string language, bool rtl)
    {
        host.Invoke(() =>
        {
            var previous = System.Globalization.CultureInfo.CurrentUICulture;
            try
            {
                System.Globalization.CultureInfo.CurrentUICulture = System.Globalization.CultureInfo.GetCultureInfo(language);
                var action = new ActionDefinition { Name = "menu" };
                var menu = ActionMenuView.Create(new(action, new(), [], false), (_, _) => { }, () => { });
                Assert.Equal(rtl ? System.Windows.FlowDirection.RightToLeft : System.Windows.FlowDirection.LeftToRight, menu.FlowDirection);
            }
            finally { System.Globalization.CultureInfo.CurrentUICulture = previous; }
        });
    }

    [Fact]
    public void Panel_custom_selection_dismisses_before_a_fresh_run_and_retains_the_captured_target()
    {
        host.Invoke(() =>
        {
            var document = ActionPanelTests.Sample();
            var location = document.PanelLocations[0];
            for (int i = 1; i < 8; i++)
                document.PanelLocations.Add(new() { GroupId = location.GroupId, ActionId = location.ActionId, Label = $"Tile {i}" });
            int catalogReads = 0;
            QuickPanelWindow? panel = null; var calls = new List<(string, bool)>();
            var pages = ActionPanelBuilder.Build(() => { catalogReads++; return document; }, "code", 42, _ => true, (_, _) => { }, _ => { }, _ => { }, _ => { }, new Dictionary<string, PanelUsageStore.TileUsage>(),
                (selection, target, parameter, debug) => { Assert.False(panel!.IsVisible); Assert.Equal(42, target); Assert.Equal(document.Actions[0].Id, selection.Action.Id); calls.Add((parameter, debug)); });
            panel = new QuickPanelWindow(pages) { ShowActivated = false, WindowStartupLocation = WindowStartupLocation.Manual, Left = -10000 };
            try
            {
                panel.Show(); panel.UpdateLayout();
                var tile = Descendants(panel).OfType<Button>().Single(b => AutomationProperties.GetName(b) == "Shared");
                Assert.Equal(1, catalogReads);
                document.Actions[0].MenuDefinition = "Group\n  Search|menu-param";
                var menu = OpenTileMenu(tile);
                Assert.Equal(2, catalogReads);
                var group = menu.Items.OfType<MenuItem>().Single(i => i.Header is TextBlock);
                ((MenuItem)group.Items[0]).RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                Assert.Equal(("menu-param", false), Assert.Single(calls));
            }
            finally { panel.Close(); }
        });
    }

    [Fact]
    public void Disabled_position_keeps_editing_but_disables_custom_and_run_commands()
    {
        host.Invoke(() =>
        {
            var document = ActionPanelTests.Sample(); document.PanelLocations[0].Enabled = false; document.Actions[0].MenuDefinition = "Custom|p";
            var pages = ActionPanelBuilder.Build(() => document, "code", 42, _ => true, (_, _) => { }, _ => { }, _ => { }, _ => { }, new Dictionary<string, PanelUsageStore.TileUsage>(), (_, _, _, _) => Assert.Fail("disabled run"));
            var panel = new QuickPanelWindow(pages) { ShowActivated = false, WindowStartupLocation = WindowStartupLocation.Manual, Left = -10000 };
            try
            {
                panel.Show(); panel.UpdateLayout();
                var menu = OpenTileMenu(Descendants(panel).OfType<Button>().Single(b => AutomationProperties.GetName(b) == "Shared"));
                Assert.False(((MenuItem)menu.Items[0]).IsEnabled); Assert.False(((MenuItem)menu.Items[1]).IsEnabled);
                Assert.True(menu.Items.OfType<MenuItem>().Single(i => Equals(i.Header, Strings.Get("Btn_Edit"))).IsEnabled);
                Assert.False(menu.Items.OfType<MenuItem>().Single(i => i.Header is TextBlock).IsEnabled);
            }
            finally { panel.Close(); }
        });
    }

    internal static System.Windows.Controls.ContextMenu OpenTileMenu(Button tile)
    {
        var constructor = typeof(ContextMenuEventArgs).GetConstructor(BindingFlags.NonPublic | BindingFlags.Instance, null, [typeof(object), typeof(bool)], null)!;
        var args = (ContextMenuEventArgs)constructor.Invoke([tile, true]);
        args.RoutedEvent = ContextMenuService.ContextMenuOpeningEvent;
        tile.RaiseEvent(args);
        return Assert.IsType<System.Windows.Controls.ContextMenu>(tile.ContextMenu);
    }

    private static IEnumerable<DependencyObject> Descendants(DependencyObject root)
    {
        yield return root;
        for (int i = 0; i < System.Windows.Media.VisualTreeHelper.GetChildrenCount(root); i++)
            foreach (var child in Descendants(System.Windows.Media.VisualTreeHelper.GetChild(root, i))) yield return child;
    }
}
