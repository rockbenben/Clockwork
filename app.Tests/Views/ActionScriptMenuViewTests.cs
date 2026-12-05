using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using Clockwork.Core;
using Clockwork.Views;
using FontAwesome.Sharp;
using Button = System.Windows.Controls.Button;
using ContextMenu = System.Windows.Controls.ContextMenu;
using MenuItem = System.Windows.Controls.MenuItem;
using TextBlock = System.Windows.Controls.TextBlock;

namespace Clockwork.Tests.Views;

[Collection("WPF")]
public class ActionScriptMenuViewTests(WpfHost host)
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Groups_are_not_commands_and_real_icons_do_not_alter_literal_headers_or_values(bool enabled)
    {
        host.Invoke(() =>
        {
            var items = ActionScriptMenu.Parse("[+]Recent\n[-][fa:Solid_Circle:#FF0000]Item (literal)| $= {raw}|tail \n----\n[+]Empty")!.Items;
            var calls = new List<string>(); var menu = new ContextMenu(); ActionMenuView.Append(menu, items, (value, _) => calls.Add(value), enabled);
            var group = Assert.IsType<MenuItem>(menu.Items[0]); var child = Assert.IsType<MenuItem>(Assert.Single(group.Items));
            Assert.Equal("Item (literal)", new TextRange(((TextBlock)child.Header).ContentStart, ((TextBlock)child.Header).ContentEnd).Text);
            var icon = Assert.IsType<IconBlock>(child.Icon); Assert.Equal(IconChar.Circle, icon.Icon);
            menu.Visibility = Visibility.Visible; menu.ApplyTemplate(); menu.Measure(new System.Windows.Size(600, 1000)); menu.Arrange(new System.Windows.Rect(menu.DesiredSize)); menu.UpdateLayout();
            child.ApplyTemplate(); child.Measure(new System.Windows.Size(600, 100)); child.Arrange(new System.Windows.Rect(child.DesiredSize)); child.UpdateLayout();
            Assert.NotNull(System.Windows.Media.VisualTreeHelper.GetParent(icon)); Assert.True(icon.ActualWidth > 0 && icon.ActualHeight > 0);
            Assert.Equal(System.Windows.Media.Colors.Red, Assert.IsType<System.Windows.Media.SolidColorBrush>(icon.Foreground).Color);
            Assert.Equal(enabled, child.IsEnabled);
            var empty = Assert.IsType<MenuItem>(menu.Items[2]); Assert.False(empty.IsEnabled); empty.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent)); Assert.Empty(calls);
            if (enabled) { child.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent)); Assert.Equal(" $= {raw}|tail ", Assert.Single(calls)); }
        });
    }

    [Fact]
    public void Opening_the_same_tile_rebuilds_the_menu_from_current_state_and_clearing_keeps_static_items()
    {
        string directory = Path.Combine(Path.GetTempPath(), "cw-menu-view-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(directory);
        try
        {
            host.Invoke(() =>
            {
                var states = new ActionButtonStates(); states.LoadPersistentState(Path.Combine(directory, ActionButtonStates.FileName));
                var action = new ActionDefinition { Name = "action", MenuDefinition = "Static|static" }; states.SetContextMenu(action.Id, ActionScriptMenu.Parse("Old|old"));
                var calls = new List<string>();
                var model = new PanelTile("action", "\uE774", () => { })
                {
                    ButtonState = states.For(action.Id),
                    OnActionMenuRun = (value, _) => calls.Add(value),
                    ReadActionMenuItems = () => ActionMenu.Compose(action, states.For(action.Id).ContextMenu)
                };
                var panel = new QuickPanelWindow([]);
                try
                {
                    var tile = (Button)typeof(QuickPanelWindow).GetMethod("MakeTile", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(panel, [model])!;
                    var initial = tile.ContextMenu; states.SetContextMenu(action.Id, ActionScriptMenu.Parse("[+]Recent\n[-]New|new"));
                    var menu = ActionMenuViewTests.OpenTileMenu(tile);
                    Assert.NotSame(initial, menu); Assert.False(menu.IsOpen);
                    var custom = menu.Items.OfType<MenuItem>().Where(item => item.Header is TextBlock).ToArray(); Assert.Equal(2, custom.Length);
                    var recent = custom[1]; Assert.Equal("Recent", new TextRange(((TextBlock)recent.Header).ContentStart, ((TextBlock)recent.Header).ContentEnd).Text);
                    states.SetContextMenu(action.Id, null);
                    var remaining = Assert.Single(ActionMenuViewTests.OpenTileMenu(tile).Items.OfType<MenuItem>(), item => item.Header is TextBlock);
                    Assert.Equal("Static", new TextRange(((TextBlock)remaining.Header).ContentStart, ((TextBlock)remaining.Header).ContentEnd).Text); Assert.Empty(calls);
                }
                finally { panel.Close(); }
            });
        }
        finally { Directory.Delete(directory, true); }
    }
}
