using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using Clockwork.Core;
using Clockwork.I18n;
using Clockwork.Services;
using Clockwork.Tests.Core;
using Clockwork.Views;
using Xunit;
using Button = System.Windows.Controls.Button;
using ContextMenu = System.Windows.Controls.ContextMenu;
using MenuItem = System.Windows.Controls.MenuItem;
using Panel = System.Windows.Controls.Panel;
using TextBox = System.Windows.Controls.TextBox;
namespace Clockwork.Tests.Views;

[Collection("WPF")]
public class QuickPanelJourneyTests(WpfHost host)
{
    [Fact]
    public void Small_panels_offer_search_across_groups_and_clearing_restores_results() => host.Invoke(() =>
    {
        var panel = Create();
        try
        {
            var search = (TextBox)panel.FindName("SearchBox");
            Assert.True(search.IsVisible);
            search.Text = "report";
            panel.UpdateLayout();
            Assert.Equal("report", search.Text);
            Assert.Equal("report", Assert.Single(Hits(panel)).Label);
            search.Clear();
            Assert.Equal(2, Hits(panel).Count);
            search.Text = "no-such-action";
            Assert.Empty(Hits(panel));
            Assert.Equal(Visibility.Visible, ((TextBlock)panel.FindName("EmptyNote")).Visibility);
        }
        finally { panel.Close(); }
    });

    [Fact]
    public void Slash_opens_search_and_refocuses_it_without_overwriting_the_query() => host.Invoke(() =>
    {
        var panel = Create();
        try
        {
            var search = (TextBox)panel.FindName("SearchBox");
            Assert.True(Type(panel, "/"));
            Assert.Empty(search.Text);
            Assert.Equal(2, Hits(panel).Count);
            Assert.False(Type(search, "/"));

            search.Text = "report";
            var result = Assert.Single(((PanelSlotGrid)panel.FindName("Tiles")).Children.OfType<Button>());
            result.Focus();
            Assert.True(Type(result, "/"));
            Assert.Equal("report", search.SelectedText);
            Assert.Equal("report", Assert.Single(Hits(panel)).Label);
        }
        finally { panel.Close(); }
    });

    [Fact]
    public void Slash_leaves_an_empty_panel_in_browse_mode() => host.Invoke(() =>
    {
        var panel = Open([]);
        try
        {
            Assert.False(Type(panel, "/"));
            Assert.False(((FrameworkElement)panel.FindName("SearchField")).IsVisible);
        }
        finally { panel.Close(); }
    });

    [Fact]
    public void Page_keys_cycle_groups_and_escape_returns_from_search_before_closing() => host.Invoke(() =>
    {
        int ran = 0;
        var panel = Create(() => ran++);
        try
        {
            var title = (TextBlock)panel.FindName("PageTitle");
            Assert.True(Press(panel, Key.PageUp));
            Assert.Equal("work", title.Text);
            Assert.True(Press(panel, Key.PageDown));
            Assert.Equal("writing", title.Text);
            Assert.True(Press(panel, Key.PageDown));
            Assert.Equal("work", title.Text);

            Assert.True(Type(panel, "draft"));
            Assert.Equal("draft", Assert.Single(Hits(panel)).Label);
            var search = (TextBox)panel.FindName("SearchBox");
            Assert.True(Press(search, Key.Escape));
            panel.UpdateLayout();
            Assert.Equal(Visibility.Visible, ((FrameworkElement)panel.FindName("SearchField")).Visibility);
            Assert.Empty(search.Text);
            Assert.Equal("work", title.Text);
            Assert.Equal(0, ran);
            Assert.True(panel.IsVisible);
            Assert.True(Press(panel, Key.Escape));
            Assert.False(panel.IsVisible);
        }
        finally { if (panel.IsVisible) panel.Close(); }
    });

    private static bool Type(UIElement source, string text)
    {
        var composition = new TextComposition(InputManager.Current, source, text);
        var args = new TextCompositionEventArgs(Keyboard.PrimaryDevice, composition)
        { RoutedEvent = TextCompositionManager.PreviewTextInputEvent };
        source.RaiseEvent(args);
        return args.Handled;
    }

    private static bool Press(UIElement source, Key key)
    {
        var args = new System.Windows.Input.KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(source), 0, key)
        { RoutedEvent = Keyboard.PreviewKeyDownEvent };
        source.RaiseEvent(args);
        return args.Handled;
    }

    private static List<PanelTile> Hits(QuickPanelWindow panel) => (List<PanelTile>)typeof(QuickPanelWindow).GetField("_hits", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(panel)!;

    [Fact]
    public void Multiline_tile_titles_keep_the_same_icon_alignment_and_full_tooltip() => host.Invoke(() =>
    {
        const string longTitle = "搜索选中的文字\r\n后备标题";
        var catalog = ActionPanelTests.Sample();
        var first = catalog.PanelLocations[0];
        first.Label = "短标题";
        catalog.PanelLocations.Add(new() { GroupId = first.GroupId, ActionId = first.ActionId, Label = longTitle });
        var pages = ActionPanelBuilder.Build(() => catalog, null, 0, _ => true, (_, _) => { },
            _ => { }, _ => { }, _ => { }, new Dictionary<string, PanelUsageStore.TileUsage>());
        var panel = new QuickPanelWindow(pages)
        { ShowActivated = false, WindowStartupLocation = WindowStartupLocation.Manual, Left = -32000 };
        try
        {
            panel.Show();
            panel.UpdateLayout();
            var grid = (PanelSlotGrid)panel.FindName("Tiles");
            var buttons = grid.Children.OfType<Button>().ToArray();
            Assert.Equal(2, buttons.Length);
            var shortStack = Assert.IsType<StackPanel>(buttons[0].Content);
            var longStack = Assert.IsType<StackPanel>(buttons[1].Content);
            var label = Assert.IsType<TextBlock>(longStack.Children[1]);
            Assert.Equal(TextWrapping.NoWrap, label.TextWrapping);
            Assert.Equal(TextTrimming.CharacterEllipsis, label.TextTrimming);
            Assert.Equal("搜索选中的文字 后备标题", label.Text);
            Assert.Contains(longTitle, Assert.IsType<string>(buttons[1].ToolTip));
            var shortIcon = Assert.IsType<Grid>(shortStack.Children[0]);
            var longIcon = Assert.IsType<Grid>(longStack.Children[0]);
            Assert.Equal(shortIcon.TranslatePoint(new System.Windows.Point(), buttons[0]).Y,
                longIcon.TranslatePoint(new System.Windows.Point(), buttons[1]).Y);
            Assert.Equal(PanelMetrics.For("normal").IconSize, longIcon.ActualHeight);
        }
        finally { panel.Close(); }
    });

    [Fact]
    public void Smaller_groups_keep_one_populated_row_and_named_navigation_when_tabs_are_hidden() => host.Invoke(() =>
    {
        var panel = Create(look: new PanelLook(LeftTabs: false, TopTabs: false));
        try
        {
            var scroll = (ScrollViewer)panel.FindName("Scroll");
            var title = (TextBlock)panel.FindName("PageTitle");
            var navigation = (StackPanel)panel.FindName("GroupNavigation");
            var next = navigation.Children.OfType<Button>().Last();
            Assert.True(next.IsVisible);
            Assert.Equal("writing", title.Text);
            Assert.Equal(PanelMetrics.RowHeight("normal", false), scroll.Height);
            next.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Equal("work", title.Text);
            Assert.Equal(PanelMetrics.RowHeight("normal", false), scroll.Height);
            Assert.False(((FrameworkElement)panel.FindName("GlobalScroll")).IsVisible);
        }
        finally { panel.Close(); }
    });

    [Fact]
    public void A_small_work_area_keeps_the_footer_visible_while_the_body_scrolls() => host.Invoke(() =>
    {
        var tile = new PanelTile("safe", "x", () => { });
        var panel = new QuickPanelWindow([new("group", Enumerable.Repeat(tile, 30).ToArray())], [tile]);
        panel.ShowActivated = false; panel.Left = -32000;
        try
        {
            panel.Show(); panel.MaxHeight = 392;
            panel.UpdateLayout();
            var footer = (FrameworkElement)panel.FindName("OpsPlate");
            Assert.True(footer.IsVisible);
            Assert.True(footer.TranslatePoint(new System.Windows.Point(0, footer.ActualHeight), panel).Y <= panel.ActualHeight);
            var scroll = (ScrollViewer)panel.FindName("Scroll");
            Assert.True(scroll.ExtentHeight > scroll.ViewportHeight);
        }
        finally { panel.Close(); }
    });

    [Fact]
    public void Global_band_snaps_to_whole_rows_without_clipping_a_row_in_half() => host.Invoke(() =>
    {
        var tile = new PanelTile("Global", "x", () => { });
        var globalPage = new PanelTilePage("Global", Enumerable.Repeat(tile, 12).ToArray(), IsGlobal: true);
        var contextPage = new PanelTilePage("Work", Enumerable.Repeat(tile, 4).ToArray());
        var panel = Open([globalPage, contextPage], new PanelLook(Columns: 4, TopRows: 3, BottomRows: 4));
        try
        {
            var globalScroll = (ScrollViewer)panel.FindName("GlobalScroll");
            double rowHeight = PanelMetrics.RowHeight("normal", false);
            Assert.True(globalScroll.Height > 0);
            Assert.Equal(0, globalScroll.Height % rowHeight, 3);
        }
        finally { panel.Close(); }
    });

    [Fact]
    public void The_group_selector_fits_long_names_and_the_body_keeps_its_height() => host.Invoke(() =>
    {
        string longName = string.Concat(Enumerable.Repeat("A long action group name ", 10)).TrimEnd();
        var tile = new PanelTile("Item", "x", () => { });
        var pages = new[] { new PanelTilePage(longName, Enumerable.Repeat(tile, 30).ToArray()) }
            .Concat(Enumerable.Range(1, 18).Select(i => new PanelTilePage($"Group {i}", [tile])))
            .Append(new PanelTilePage("Empty group", [])).ToArray();
        var panel = Open(pages, new PanelLook(Columns: 3, IconOnly: true));
        try
        {
            var selector = (Button)panel.FindName("GroupSelector");
            var scroll = (ScrollViewer)panel.FindName("Scroll");
            Assert.True(selector.IsVisible);
            Assert.False(((TextBlock)panel.FindName("PageTitle")).IsVisible);
            Assert.Equal(longName, selector.ToolTip);
            Assert.InRange(selector.ActualWidth, 1, scroll.MaxWidth);
            Assert.Equal(0.0, ((FrameworkElement)panel.FindName("GroupSelectorChevron")).Opacity);
            var position = (TextBlock)panel.FindName("GroupPosition");
            Assert.True(position.IsVisible);
            Assert.Equal("1 / 20", position.Text);
            selector.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            var menu = Assert.IsType<ContextMenu>(typeof(QuickPanelWindow)
                .GetField("_heldMenu", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(panel));
            Assert.True(menu.IsOpen);
            menu.UpdateLayout();
            Assert.InRange(menu.ActualHeight, 1, menu.MaxHeight);
            Assert.Contains(Descendants(menu).OfType<ScrollViewer>(), viewport => viewport.ScrollableHeight > 0);
            var items = menu.Items.OfType<MenuItem>().ToArray();
            Assert.Equal(20, items.Length);
            Assert.Same(items[0], Assert.Single(items, item => item.IsChecked));
            var footer = (FrameworkElement)panel.FindName("OpsPlate");
            double viewportHeight = scroll.ActualHeight;
            double footerTop = footer.TranslatePoint(new System.Windows.Point(), panel).Y;
            Assert.True(viewportHeight > PanelMetrics.RowHeight("normal", true));

            items[^2].RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            menu.IsOpen = false;
            panel.UpdateLayout();
            Assert.True(panel.IsVisible);
            Assert.Equal("Group 18", AutomationProperties.GetName(selector));
            Assert.Equal("19 / 20", position.Text);
            Assert.Equal(viewportHeight, scroll.ActualHeight);
            Assert.Equal(footerTop, footer.TranslatePoint(new System.Windows.Point(), panel).Y);

            panel.BuildGroupMenu().Items.OfType<MenuItem>().Last().RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            panel.UpdateLayout();
            Assert.Equal("Empty group", AutomationProperties.GetName(selector));
            Assert.Equal("20 / 20", position.Text);
            Assert.True(((FrameworkElement)panel.FindName("EmptyBlock")).IsVisible);
            Assert.Equal(viewportHeight, scroll.ActualHeight);
            Assert.Equal(footerTop, footer.TranslatePoint(new System.Windows.Point(), panel).Y);
            Assert.Equal("Empty group", AutomationProperties.GetName(Assert.Single(
                panel.BuildGroupMenu().Items.OfType<MenuItem>(), item => item.IsChecked)));
        }
        finally { panel.Dismiss(); }
    });

    [Fact]
    public void Dropping_a_tile_updates_the_open_panel_and_persists_its_position() => host.Invoke(() =>
    {
        var directory = Directory.CreateTempSubdirectory("cw-quick-panel-order-");
        try
        {
            string path = Path.Combine(directory.FullName, ActionLibrary.FileName);
            var library = new ActionLibrary(path);
            var document = ActionPanelTests.Sample();
            var first = document.PanelLocations[0];
            var second = new ActionPanelLocation { GroupId = first.GroupId, ActionId = first.ActionId, Label = "Second", Enabled = false };
            var third = new ActionPanelLocation { GroupId = first.GroupId, ActionId = first.ActionId, Label = "Third" };
            var pinned = new ActionPanelGroup { Name = "Pinned", IsGlobal = true };
            document.PanelGroups.Add(pinned);
            document.PanelLocations.AddRange([second, third, new() { GroupId = pinned.Id, ActionId = first.ActionId }]);
            library.Save(document);
            Assert.DoesNotContain("\"slot\"", File.ReadAllText(path));

            int runs = 0, saves = 0;
            bool reject = true;
            IReadOnlyList<PanelTilePage> BuildPages() => ActionPanelBuilder.Build(() => library.Document, null, 0, _ => true, (_, _) => runs++,
                _ => { }, _ => { }, _ => { }, new Dictionary<string, PanelUsageStore.TileUsage>());
            var panel = new QuickPanelWindow(BuildPages())
            {
                ShowActivated = false, WindowStartupLocation = WindowStartupLocation.Manual, Left = -32000,
                ReloadTilePages = BuildPages,
                SaveTileOrder = move =>
                {
                    saves++;
                    return !reject && library.MovePanelLocation(move);
                },
            };
            try
            {
                panel.Show();
                panel.UpdateLayout();
                var grid = (PanelSlotGrid)panel.FindName("Tiles");
                var globalGrid = (PanelSlotGrid)panel.FindName("GlobalTiles");
                var global = Assert.Single(globalGrid.Children.OfType<Button>());
                var tiles = grid.Children.OfType<Button>().ToArray();
                Assert.False(tiles[1].IsEnabled);
                Assert.False(panel.TryMoveTile(tiles[0], grid, 0));
                Assert.Equal(0, saves);

                Assert.False(panel.TryMoveTile(tiles[0], globalGrid, 5));
                Assert.Equal(tiles, grid.Children.OfType<Button>());
                Assert.Same(global, Assert.Single(globalGrid.Children.OfType<Button>()));
                Assert.Equal(first.Id, new ActionLibrary(path).Document.PanelLocations[0].Id);

                reject = false;
                Assert.True(panel.TryMoveTile(tiles[0], grid, 2));
                Assert.Equal(new[] { "Second", "Third", "Shared" },
                    grid.Children.OfType<Button>().Select(AutomationProperties.GetName));
                Assert.Equal(2, Grid.GetColumn(grid.Children[2]));
                var saved = new ActionLibrary(path).Document;
                Assert.Equal(new[] { second.Id, third.Id, first.Id },
                    saved.PanelLocations.Where(location => location.GroupId == first.GroupId).Select(location => location.Id));

                panel.StartSearch("Shared");
                var results = grid.Children.OfType<Button>().ToArray();
                Assert.True(results.Length > 1);
                Assert.False(panel.TryMoveTile(results[0], grid, 1));
                Assert.Equal(2, saves);
                Press(panel, Key.Escape);

                Assert.True(panel.TryMoveTile((Button)grid.Children[2], globalGrid, 5));
                var moved = (Button)globalGrid.Children[1];
                Assert.Equal(5, PanelSlotGrid.GetSlot(moved));
                Assert.Equal(1, Grid.GetRow(moved));
                Assert.Equal(1, Grid.GetColumn(moved));
                Assert.Contains(pinned.Name, Assert.IsType<string>(moved.ToolTip));
                Assert.Equal(new[] { 0, 5 }, globalGrid.Children.Cast<UIElement>().Select(PanelSlotGrid.GetSlot));
                panel.UpdateLayout();
                var gap = new System.Windows.Point(globalGrid.CellWidth * 2.5, globalGrid.CellHeight * 0.5);
                Assert.Equal(2, globalGrid.SlotAt(gap));
                Assert.Same(globalGrid, globalGrid.InputHitTest(gap));
                Assert.Equal(new[] { "Second", "Third" }, grid.Children.OfType<Button>().Select(AutomationProperties.GetName));
                saved = new ActionLibrary(path).Document;
                var position = saved.PanelLocations.Single(location => location.Id == first.Id);
                Assert.Equal(pinned.Id, position.GroupId);
                Assert.Equal(5, position.Slot);
                Assert.Equal(first.InputParameter, position.InputParameter);

                Assert.True(panel.TryMoveTile(moved, grid, 6));
                Assert.True(panel.TryMoveTile(Assert.Single(globalGrid.Children.OfType<Button>()), grid, 7));
                Assert.Empty(globalGrid.Children);
                Assert.Equal(new[] { 0, 1, 6, 7 }, grid.Children.Cast<UIElement>().Select(PanelSlotGrid.GetSlot));
                Assert.True(panel.TryMoveTile((Button)grid.Children[2], globalGrid, 3));
                Assert.Equal(3, PanelSlotGrid.GetSlot(Assert.Single(globalGrid.Children.OfType<Button>())));
                saved = new ActionLibrary(path).Document;
                position = saved.PanelLocations.Single(location => location.Id == first.Id);
                Assert.Equal(pinned.Id, position.GroupId);
                Assert.Equal(3, position.Slot);

                var reopened = Open(BuildPages());
                try
                {
                    var reopenedGlobal = (PanelSlotGrid)reopened.FindName("GlobalTiles");
                    Assert.Equal(3, PanelSlotGrid.GetSlot(Assert.Single(reopenedGlobal.Children.OfType<Button>())));
                    Assert.Equal(new[] { 0, 1, 7 }, ((PanelSlotGrid)reopened.FindName("Tiles")).Children
                        .Cast<UIElement>().Select(PanelSlotGrid.GetSlot));
                }
                finally { reopened.Dismiss(); }
                Assert.True(panel.IsVisible);
                Assert.Equal(0, runs);
            }
            finally { panel.Close(); }
        }
        finally { directory.Delete(recursive: true); }
    });

    private static IEnumerable<DependencyObject> Descendants(DependencyObject root)
    {
        for (int i = 0; i < System.Windows.Media.VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = System.Windows.Media.VisualTreeHelper.GetChild(root, i);
            yield return child;
            foreach (var next in Descendants(child)) yield return next;
        }
    }

    private static QuickPanelWindow Create(Action? run = null, PanelLook? look = null)
    {
        run ??= () => { };
        return Open([new("writing", [new PanelTile("draft", "x", run)], Tab: "personal"),
            new("work", [new PanelTile("report", "x", run)], Tab: "office")], look);
    }

    private static QuickPanelWindow Open(IReadOnlyList<PanelTilePage> pages, PanelLook? look = null)
    {
        var panel = new QuickPanelWindow(pages, look: look)
        { ShowActivated = false, WindowStartupLocation = WindowStartupLocation.Manual, Left = -32000 };
        panel.Show(); panel.UpdateLayout(); return panel;
    }

    [Fact]
    public void Global_tiles_stay_above_program_pages_and_common_remains_selectable() => host.Invoke(() =>
    {
        var catalog = ActionPanelTests.Sample();
        catalog.PanelLocations[0].Label = "Note";
        catalog.PanelLocations[1].Label = "Insert row";
        var global = new ActionPanelGroup { Name = "Tools", IsGlobal = true };
        catalog.PanelGroups.Add(global);
        catalog.PanelLocations.Add(new() { GroupId = global.Id, ActionId = catalog.Actions[0].Id, Label = "Screenshot" });
        var extraPage = new ActionPanelGroup { Name = "Tools page" };
        catalog.PanelGroups.Add(extraPage);
        catalog.PanelLocations.Add(new() { GroupId = extraPage.Id, ActionId = catalog.Actions[0].Id, Label = "Tool" });
        catalog.Scenes.Add(new() { Name = "No panel pages", Process = "example" });
        catalog = ConfigStore.DeepClone(catalog);

        QuickPanelWindow Open(string process)
        {
            var pages = ActionPanelBuilder.Build(() => catalog, process, 0, _ => true, (_, _) => { },
                _ => { }, _ => { }, _ => { }, new Dictionary<string, PanelUsageStore.TileUsage>());
            var panel = new QuickPanelWindow(pages)
            { ShowActivated = false, WindowStartupLocation = WindowStartupLocation.Manual, Left = -32000 };
            panel.Show();
            panel.UpdateLayout();
            return panel;
        }

        static Button Tile(QuickPanelWindow panel, string grid)
            => Assert.Single(((PanelSlotGrid)panel.FindName(grid)).Children.OfType<Button>());
        var app = Open("NOTEPAD.EXE");
        try
        {
            var screenshot = Tile(app, "GlobalTiles");
            Assert.Equal("Screenshot", System.Windows.Automation.AutomationProperties.GetName(screenshot));
            Assert.Equal("Insert row", System.Windows.Automation.AutomationProperties.GetName(Tile(app, "Tiles")));
            var categories = (StackPanel)app.FindName("TopTabBar");
            var program = categories.Children.OfType<Button>().First();
            Assert.Equal("Editor", AutomationProperties.GetName(program));
            Assert.Equal("Editor (notepad)", program.ToolTip);
            var common = categories.Children.OfType<Button>().Last();
            Assert.Equal(Strings.Get("Panel_Common"), System.Windows.Automation.AutomationProperties.GetName(common));
            common.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            app.UpdateLayout();
            Assert.Same(screenshot, Tile(app, "GlobalTiles"));
            var note = Tile(app, "Tiles");
            Assert.Equal("Note", System.Windows.Automation.AutomationProperties.GetName(note));
            var selector = (Button)app.FindName("GroupSelector");
            Assert.True(selector.IsVisible);
            var dots = (StackPanel)app.FindName("GroupDots");
            Assert.Equal(2, dots.Children.Count);
            Assert.Equal(1.0, dots.Children[0].Opacity);
            Assert.Equal(screenshot.TranslatePoint(new System.Windows.Point(), app).X,
                note.TranslatePoint(new System.Windows.Point(), app).X);
            Assert.InRange(selector.TranslatePoint(new System.Windows.Point(), app).Y,
                screenshot.TranslatePoint(new System.Windows.Point(0, screenshot.ActualHeight), app).Y,
                note.TranslatePoint(new System.Windows.Point(), app).Y);
            app.BuildGroupMenu().Items.OfType<MenuItem>().Last().RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            Assert.Equal(1.0, dots.Children[1].Opacity);
            Assert.Same(screenshot, Tile(app, "GlobalTiles"));
            Assert.Equal("Tool", System.Windows.Automation.AutomationProperties.GetName(Tile(app, "Tiles")));
            app.StartSearch("screenshot");
            Assert.False(screenshot.IsVisible);
            Assert.Equal("Screenshot", AutomationProperties.GetName(Tile(app, "Tiles")));
            Assert.Equal("Screenshot", Assert.Single(Hits(app)).Label);
            app.StartSearch("tools page");
            Assert.Equal("Tool", Assert.Single(Hits(app)).Label);
            typeof(QuickPanelWindow).GetMethod("EndSearch", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(app, null);
            Assert.Same(screenshot, Tile(app, "GlobalTiles"));
            Assert.True(screenshot.IsVisible);
            Assert.Equal("Tools page", AutomationProperties.GetName(selector));
            Assert.Equal("Tool", AutomationProperties.GetName(Tile(app, "Tiles")));
        }
        finally { app.Close(); }

        var fallback = Open("example");
        try
        {
            Assert.Equal("Screenshot", System.Windows.Automation.AutomationProperties.GetName(Tile(fallback, "GlobalTiles")));
            Assert.Equal("Note", System.Windows.Automation.AutomationProperties.GetName(Tile(fallback, "Tiles")));
        }
        finally { fallback.Close(); }
    });

    [Fact]
    public void Scope_tabs_use_identity_and_reselecting_the_active_tab_keeps_its_group() => host.Invoke(() =>
    {
        var catalog = ActionPanelTests.Sample();
        catalog.Scenes[0].Name = Strings.Get("Panel_Common");
        catalog.PanelGroups.Add(new() { SceneId = catalog.Scenes[0].Id, Name = "Second group" });
        var pages = ActionPanelBuilder.Build(() => catalog, "notepad", 0, _ => true, (_, _) => { },
            _ => { }, _ => { }, _ => { }, new Dictionary<string, PanelUsageStore.TileUsage>());
        Assert.Equal(Strings.Get("Panel_Common") + " (notepad)", pages[0].Tab);
        var panel = Open(pages.Select(page => page with { Tab = "Shared label" }).ToArray());
        try
        {
            var scopes = ((StackPanel)panel.FindName("TopTabBar")).Children.OfType<Button>().ToArray();
            Assert.Equal(2, scopes.Length);
            var groups = panel.BuildGroupMenu().Items.OfType<MenuItem>().ToArray();
            Assert.Equal(2, groups.Length);
            groups[1].RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            scopes[0].RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Equal("Second group", ((TextBlock)panel.FindName("PageTitle")).Text);
            scopes[1].RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Equal("General", ((TextBlock)panel.FindName("PageTitle")).Text);
            Assert.Single(panel.BuildGroupMenu().Items.OfType<MenuItem>());
        }
        finally { panel.Close(); }
    });

    [Fact]
    public void Search_enter_runs_the_marked_enabled_result_and_empty_group_adds_in_place() => host.Invoke(() =>
    {
        var ran = new List<string>();
        int added = 0;
        var panel = Open([
            new("Empty", [], () => added++),
            new("Other", [new PanelTile("Report", "x", () => ran.Add("disabled"), enabled: false),
                new PanelTile("Report draft", "x", () => ran.Add("enabled"))])]);
        try
        {
            var add = (Button)panel.FindName("EmptyAction");
            Assert.True(add.IsVisible);
            Assert.Equal(Strings.Get("Panel_AddTile"), add.Content);
            add.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Equal(1, added);
            panel.StartSearch("report");
            var results = ((PanelSlotGrid)panel.FindName("Tiles")).Children.OfType<Button>().ToArray();
            Assert.False(results[0].IsEnabled);
            Assert.IsType<Grid>(results[1].Content);
            var search = (TextBox)panel.FindName("SearchBox");
            var enter = new System.Windows.Input.KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(search), 0, Key.Enter)
            { RoutedEvent = Keyboard.PreviewKeyDownEvent };
            search.RaiseEvent(enter);
            Assert.True(enter.Handled);
            Assert.Equal(new[] { "enabled" }, ran);
        }
        finally { if (panel.IsVisible) panel.Close(); }
    });
}
