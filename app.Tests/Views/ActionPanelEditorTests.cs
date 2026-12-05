using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Threading;
using Clockwork.Core;
using Clockwork.I18n;
using Clockwork.Services;
using Clockwork.Tests.Core;
using Clockwork.Views;
using static Clockwork.Views.WpfHost;
using Button = System.Windows.Controls.Button;
using CheckBox = System.Windows.Controls.CheckBox;
using ComboBox = System.Windows.Controls.ComboBox;
using ContextMenu = System.Windows.Controls.ContextMenu;
using ListBox = System.Windows.Controls.ListBox;
using MenuItem = System.Windows.Controls.MenuItem;
using TextBox = System.Windows.Controls.TextBox;

namespace Clockwork.Tests.Views;

[Collection("WPF")]
public class ActionPanelEditorTests(WpfHost host)
{
    private static T Field<T>(Window window, string name) => (T)window.FindName(name);
    private static void Invoke(Window window, string method) => window.GetType().GetMethod(method, BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(window, [window, new RoutedEventArgs()]);
    private static void ConfirmNext(Window owner, Action confirmed)
    {
        // Respect the confirmation's accidental-input guard instead of bypassing it.
        var timer = new DispatcherTimer(DispatcherPriority.Normal, owner.Dispatcher) { Interval = TimeSpan.FromMilliseconds(750) };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            var dialog = System.Windows.Application.Current.Windows.OfType<BrandDialog>().Single();
            confirmed(); Field<Button>(dialog, "YesBtn").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        };
        timer.Start();
    }
    private static void Drive(Window window, Action script, bool expected = true)
    {
        Exception? failure = null; window.ShowActivated = false; window.WindowStartupLocation = WindowStartupLocation.Manual; window.Left = -10000;
        window.Dispatcher.BeginInvoke(() => { try { script(); } catch (Exception ex) { failure = ex; window.Close(); } }, DispatcherPriority.ApplicationIdle);
        var result = window.ShowDialog(); Assert.Null(failure); Assert.Equal(expected, result);
    }

    [Fact]
    public void Scope_picker_selects_the_lower_scope_and_opens_tile_edits()
    {
        host.Invoke(() =>
        {
            var original = ActionPanelTests.Sample();
            PanelLook? appearance = null;
            var editor = new ActionPanelWindow(original, onLookChanged: look => appearance = look);
            Drive(editor, () =>
            {
                var scopes = Field<ComboBox>(editor, "ScopeSelector");
                var groups = Field<ListBox>(editor, "GroupList");
                var details = Field<Expander>(editor, "TileDetails");
                editor.Width = 1080;
                editor.Height = Math.Min(editor.MaxHeight, 464);
                editor.UpdateLayout();
                Assert.Equal(2, groups.Items.Count);
                Assert.True(details.IsExpanded);
                scopes.SelectedIndex = 0;
                editor.UpdateLayout();
                Assert.Empty(PageTiles(groups, 0));
                Assert.Single(PageTiles(groups, 1));
                scopes.SelectedIndex = 2;
                editor.UpdateLayout();
                Assert.Single(PageTiles(groups, 1));
                Invoke(editor, "OpenTileDetails");
                editor.UpdateLayout();
                Assert.True(details.IsExpanded);
                Assert.True(Field<TextBox>(editor, "TitleBox").IsVisible);
                var viewport = Field<ScrollViewer>(editor, "LocationScroll");
                Assert.True(viewport.ViewportHeight >= 40,
                    $"Editor viewport {viewport.ViewportHeight}, details height {details.ActualHeight}, window height {editor.ActualHeight}");
                var workspace = Field<Grid>(editor, "PanelWorkspace");
                var tilesEnd = groups.TranslatePoint(new System.Windows.Point(groups.ActualWidth, 0), workspace).X;
                var inspectorStart = details.TranslatePoint(new System.Windows.Point(), workspace).X;
                Assert.InRange(inspectorStart - tilesEnd, 0, 12);
                Assert.InRange(details.ActualWidth, 220, workspace.ActualWidth);
                details.IsExpanded = false;
                editor.UpdateLayout();
                Assert.InRange(details.ActualWidth, 34, 48);
                Invoke(editor, "OpenTileDetails");
                Field<TextBox>(editor, "TitleBox").Text = "Edited in the grid";

                Field<ComboBox>(editor, "LookRowsCombo").SelectedValue = 2;
                Assert.Equal(2, appearance!.TopRows);
                Assert.Equal(0, appearance.BottomRows);
                Assert.Equal("Edited in the grid", Field<TextBox>(editor, "TitleBox").Text);
                Invoke(editor, "SavePanel");
            });

            Assert.Equal("Edited in the grid", editor.Document.PanelLocations[1].Label);
            Assert.NotEqual("Edited in the grid", original.PanelLocations[1].Label);
        });
    }

    [Fact]
    public void Open_inspector_moves_below_and_respects_manual_collapse()
    {
        host.Invoke(() =>
        {
            var editor = new ActionPanelWindow(ActionPanelTests.Sample(), look: new(Columns: 6)) { Width = 650 };
            Drive(editor, () =>
            {
                var details = Field<Expander>(editor, "TileDetails");
                var groups = Field<ListBox>(editor, "GroupList");
                var title = Field<TextBox>(editor, "TitleBox");
                var workspace = Field<Grid>(editor, "PanelWorkspace");
                var splitter = Field<GridSplitter>(editor, "PanelHeightSplitter");
                var bandsRow = workspace.RowDefinitions[0];
                var detailsRow = workspace.RowDefinitions[2];
                Resize(650);
                Assert.False(details.IsExpanded, $"Window width {editor.ActualWidth}, workspace {workspace.ActualWidth}, "
                    + $"layout slot {LayoutInformation.GetLayoutSlot(workspace).Width}");
                Resize(1080);
                Assert.True(details.IsExpanded);
                Assert.Equal(0, Grid.GetRow(details));
                Assert.False(splitter.IsVisible);
                Resize(650);
                Assert.True(details.IsExpanded);
                Assert.Equal(2, Grid.GetRow(details));
                Assert.True(Field<ScrollViewer>(editor, "LocationScroll").ViewportHeight > 40);
                Assert.True(splitter.IsVisible);
                var initialBands = bandsRow.ActualHeight;
                var initialDetails = detailsRow.ActualHeight;
                Drag(-36);
                Assert.InRange(bandsRow.ActualHeight, initialBands - 37, initialBands - 35);
                Assert.InRange(detailsRow.ActualHeight, initialDetails + 35, initialDetails + 37);
                Drag(-1000);
                Assert.Equal(bandsRow.MinHeight, bandsRow.ActualHeight, 0.5);
                Drag(1000);
                Assert.Equal(detailsRow.MinHeight, detailsRow.ActualHeight, 0.5);
                Drag(-70);
                var bandsHeight = bandsRow.ActualHeight;
                title.Text = "Unsaved title";
                Resize(1080);
                Assert.True(details.IsExpanded);
                Assert.Equal(0, Grid.GetRow(details));
                Assert.False(splitter.IsVisible);
                Assert.Equal("Unsaved title", title.Text);

                details.IsExpanded = false;
                Resize(1140);
                Assert.False(details.IsExpanded);
                PageTiles(groups, 1)[0].RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert.True(details.IsExpanded);
                Assert.Equal("Unsaved title", title.Text);
                Resize(650);
                Assert.True(details.IsExpanded);
                Assert.Equal(2, Grid.GetRow(details));
                Assert.Equal(bandsHeight, bandsRow.ActualHeight, 0.5);
                details.IsExpanded = false;
                Assert.False(details.IsExpanded);
                Assert.False(splitter.IsVisible);
                PageTiles(groups, 1)[0].RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert.True(details.IsExpanded);
                Assert.Equal(2, Grid.GetRow(details));
                editor.UpdateLayout();
                Assert.Equal(bandsHeight, bandsRow.ActualHeight, 0.5);
                Assert.Equal("Unsaved title", title.Text);
                Invoke(editor, "SavePanel");

                void Drag(double change)
                {
                    splitter.RaiseEvent(new DragStartedEventArgs(0, 0) { RoutedEvent = Thumb.DragStartedEvent });
                    splitter.RaiseEvent(new DragDeltaEventArgs(0, change) { RoutedEvent = Thumb.DragDeltaEvent });
                    splitter.RaiseEvent(new DragCompletedEventArgs(0, change, false) { RoutedEvent = Thumb.DragCompletedEvent });
                    editor.UpdateLayout();
                }

                void Resize(double width)
                {
                    editor.Width = width;
                    editor.Dispatcher.Invoke(() => { }, DispatcherPriority.Background);
                    editor.UpdateLayout();
                }
            });
        });
    }

    [Fact]
    public void Expanded_inspector_uses_extra_width_for_both_path_and_parameter_fields()
    {
        host.Invoke(() =>
        {
            var original = ActionPanelTests.Sample();
            var location = new ActionPanelLocation
            {
                GroupId = original.PanelGroups[0].Id,
                InputParameter = "sample input",
                DirectLaunch = new()
                {
                    Name = "Tool",
                    Operation = new() { Target = @"C:\Tools\tool.exe", Arguments = "--test", WorkingDirectory = @"C:\Tools" },
                },
            };
            original.PanelLocations.Add(location);
            var editor = new ActionPanelWindow(original, locationId: location.Id);
            Drive(editor, () =>
            {
                var workspace = Field<Grid>(editor, "PanelWorkspace");
                var board = Field<ListBox>(editor, "GroupList");
                var details = Field<Expander>(editor, "TileDetails");
                var direct = Field<ActionLaunchEditor>(editor, "DirectLaunchEditor");
                var parameter = Field<TextBox>(editor, "ParameterBox");
                // Simulate a wider monitor independently of the test host's work area.
                editor.MaxWidth = double.PositiveInfinity;
                Resize(820);
                double boardWidth = board.ActualWidth;
                double targetWidth = direct.TargetBox.ActualWidth;
                double argumentsWidth = direct.ArgumentsBox.ActualWidth;
                double directoryWidth = direct.DirectoryBox.ActualWidth;
                double parameterWidth = parameter.ActualWidth;

                direct.TargetBox.Text = @"C:\A longer directory\tool.exe";
                direct.ArgumentsBox.Text = "--draft arguments";
                parameter.Text = "draft input";
                Resize(1320);

                Assert.Equal(boardWidth, board.ActualWidth, 1);
                Assert.InRange(workspace.ActualWidth - (board.ActualWidth + details.Margin.Left + details.ActualWidth), -1, 1);
                Assert.True(direct.TargetBox.ActualWidth > targetWidth + 300);
                Assert.True(direct.ArgumentsBox.ActualWidth > argumentsWidth + 300);
                Assert.True(direct.DirectoryBox.ActualWidth > directoryWidth + 300);
                Assert.True(parameter.ActualWidth > parameterWidth + 300);
                Resize(820);
                Assert.Equal(targetWidth, direct.TargetBox.ActualWidth, 1);
                Assert.Equal(@"C:\A longer directory\tool.exe", direct.TargetBox.Text);
                Assert.Equal("--draft arguments", direct.ArgumentsBox.Text);
                Assert.Equal("draft input", parameter.Text);
                Invoke(editor, "SavePanel");

                void Resize(double width)
                {
                    editor.Width = width;
                    editor.Dispatcher.Invoke(() => { }, DispatcherPriority.Background);
                    editor.UpdateLayout();
                }
            });
        });
    }

    [Fact]
    public void Layout_browses_empty_and_program_groups_and_moves_tiles_without_recreating_them()
    {
        host.Invoke(() =>
        {
            var original = ActionPanelTests.Sample();
            var global = original.PanelGroups[0].Id;
            var local = original.PanelGroups[1].Id;
            var empty = new ActionPanelGroup { Name = "Empty" };
            original.PanelGroups.Add(empty);
            var shared = original.PanelLocations[0];
            var direct = new ActionPanelLocation { GroupId = global, Label = "Open tools", DirectLaunch = new() {
                Name = "Tools", Operation = new() { Target = "tool.exe" }, AfterDelayMs = 246 } };
            original.PanelLocations.Add(direct);
            var editor = new ActionPanelWindow(original, groupId: empty.Id, look: new(Columns: 3, TileSize: "compact", IconOnly: true));
            Drive(editor, () =>
            {
                var groups = Field<ListBox>(editor, "GroupList");
                Assert.Equal(1, groups.SelectedIndex);
                editor.UpdateLayout();
                Assert.Empty(PageTiles(groups, 1));
                Assert.False(Field<FrameworkElement>(editor, "LocationEditor").IsEnabled);
                BandPicker(groups, 1).SelectedIndex = 0;
                editor.UpdateLayout();
                var populatedPage = (ListBoxItem)groups.ItemContainerGenerator.ContainerFromIndex(1);
                Assert.Equal(PanelMetrics.GridWidth("compact", true, 3), Descendants(populatedPage).OfType<PanelSlotGrid>().Single().ActualWidth);
                var tiles = PageTiles(groups, 1);
                Assert.Equal(2, tiles.Length);
                var button = tiles[1];
                Assert.Equal("Open tools", AutomationProperties.GetName(button));
                Assert.Equal(PanelMetrics.For("compact", true).Width, button.ActualWidth, 1);
                Assert.Single(Assert.IsType<StackPanel>(button.Content).Children);
                button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert.Equal(1, groups.SelectedIndex);
                editor.UpdateLayout();
                Assert.True(Field<FrameworkElement>(editor, "DirectTarget").IsVisible);
                tiles[0].RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                var moved = editor.Document.PanelLocations.Single(item => item.Id == direct.Id);
                var anchor = editor.Document.PanelLocations.Single(item => item.Id == shared.Id);
                Assert.True(editor.MoveTile(moved, global, anchor));
                Assert.Equal(new[] { direct.Id, shared.Id }, editor.Document.PanelLocations.Where(item => item.GroupId == global).Select(item => item.Id));
                Assert.True(editor.MoveTile(moved, global, anchor));
                Assert.Equal(new[] { shared.Id, direct.Id }, editor.Document.PanelLocations.Where(item => item.GroupId == global).Select(item => item.Id));
                Assert.True(editor.MoveTile(moved, local));
                Field<ComboBox>(editor, "ScopeSelector").SelectedIndex = 2;
                editor.UpdateLayout();
                Assert.Equal(2, PageTiles(groups, 1).Length);
                Assert.Equal(editor.Document.Scenes[0].Id, Field<ComboBox>(editor, "ScenePicker").SelectedValue);
                Assert.Equal(246, moved.DirectLaunch!.AfterDelayMs);
                Assert.Equal("Open tools", moved.Label);
                Assert.False(editor.MoveTile(moved, local));
                Invoke(editor, "SavePanel");
            });
            Assert.Equal(global, direct.GroupId);
            var saved = ActionPanelLayout.Build(editor.Document, "notepad").First();
            Assert.Equal(local, saved.Id);
            Assert.Equal(direct.Id, saved.Locations.Last().Location.Id);
            Assert.Single(original.Actions); Assert.Single(editor.Document.Actions);
        });
    }

    [Fact]
    public void Editor_uses_the_quick_panel_tile_face_while_disabled_tiles_remain_editable()
    {
        host.Invoke(() =>
        {
            var original = ActionPanelTests.Sample();
            var tile = original.PanelLocations[0];
            tile.Label = "First line\r\nSecond line";
            tile.Enabled = false;
            var look = new PanelLook(Columns: 3, TileSize: "roomy");
            int runs = 0;
            var pages = ActionPanelBuilder.Build(() => original, null, 0, _ => true, (_, _) => runs++,
                _ => { }, _ => { }, _ => { }, new Dictionary<string, PanelUsageStore.TileUsage>());
            var editor = new ActionPanelWindow(original, groupId: tile.GroupId, look: look);
            Drive(editor, () =>
            {
                var popup = new QuickPanelWindow(pages, look: look)
                    { ShowActivated = false, WindowStartupLocation = WindowStartupLocation.Manual, Left = -32000 };
                try
                {
                    popup.Show();
                    popup.UpdateLayout();
                    editor.UpdateLayout();
                    var editTile = Assert.Single(PageTiles(Field<ListBox>(editor, "GroupList"), 1));
                    var runTile = Assert.Single(Field<PanelSlotGrid>(popup, "Tiles").Children.OfType<Button>());
                    Assert.Same(runTile.Style, editTile.Style.BasedOn);
                    Assert.Equal(runTile.Opacity, editTile.Opacity);
                    Assert.False(runTile.IsEnabled);
                    Assert.True(editTile.IsEnabled);
                    Assert.Equal(runTile.Width, editTile.ActualWidth, 1);
                    Assert.Equal(runTile.Height, editTile.Height);
                    var editFace = Assert.IsType<StackPanel>(editTile.Content);
                    var runFace = Assert.IsType<StackPanel>(runTile.Content);
                    var editLabel = Assert.IsType<TextBlock>(editFace.Children[1]);
                    var runLabel = Assert.IsType<TextBlock>(runFace.Children[1]);
                    Assert.Equal("First line Second line", editLabel.Text);
                    Assert.Equal(runLabel.Text, editLabel.Text);
                    Assert.Equal(runLabel.TextTrimming, editLabel.TextTrimming);
                    Assert.Same(runLabel.Foreground, editLabel.Foreground);
                    Assert.Equal(Assert.IsType<Grid>(runFace.Children[0]).Height, Assert.IsType<Grid>(editFace.Children[0]).Height);
                    Assert.Equal(tile.Label, AutomationProperties.GetName(editTile));
                    editTile.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    Assert.True(Field<Expander>(editor, "TileDetails").IsExpanded);
                    Assert.Equal(0, runs);
                    Invoke(editor, "SavePanel");
                }
                finally { popup.Dismiss(); }
            });
        });
    }

    [Fact]
    public void Editor_keeps_pinned_above_the_selected_common_group_and_fits_both_viewports()
    {
        host.Invoke(() =>
        {
            var original = ActionPanelTests.Sample();
            var common = original.PanelGroups[0];
            var empty = new ActionPanelGroup { Name = "Empty" };
            var pinned = new ActionPanelGroup { Name = "Pinned", IsGlobal = true };
            original.PanelGroups.AddRange([empty, pinned]);
            for (int i = 0; i < 10; i++)
                original.PanelLocations.Add(new() { GroupId = common.Id, ActionId = original.Actions[0].Id });
            original.PanelLocations.Add(new() { GroupId = pinned.Id, ActionId = original.Actions[0].Id });
            var editor = new ActionPanelWindow(original, groupId: common.Id,
                look: new(Columns: 4, TileSize: "compact", TopRows: 1, BottomRows: 2));
            Drive(editor, () =>
            {
                var groups = Field<ListBox>(editor, "GroupList");
                var scopes = Field<ComboBox>(editor, "ScopeSelector");
                var board = Descendants(groups).OfType<ScrollViewer>().First();
                double row = PanelMetrics.RowHeight("compact", false);

                editor.Width = 1180;
                editor.Height = Math.Min(editor.MaxHeight, 660);
                editor.UpdateLayout();
                Assert.Equal(Origin(0).X, Origin(1).X);
                Assert.True(Origin(1).Y > Origin(0).Y);
                Assert.Equal(row, TileScroll(0).ViewportHeight);
                Assert.Equal(row * 2, TileScroll(1).ViewportHeight);
                Assert.Equal(row, TileScroll(1).ScrollableHeight);
                Assert.False(Wheel(TileScroll(1), -120));
                Assert.Equal(0, BandPicker(groups, 1).SelectedIndex);
                TileScroll(1).ScrollToEnd();
                editor.UpdateLayout();
                Assert.Equal(row, TileScroll(1).VerticalOffset);
                Field<TextBox>(editor, "TitleBox").Text = "Preserved draft";

                Assert.True(Wheel(TileScroll(1), -120));
                editor.UpdateLayout();
                Assert.Equal(1, BandPicker(groups, 1).SelectedIndex);
                Assert.Equal("Preserved draft", editor.Document.PanelLocations[0].Label);
                Assert.True(Wheel(TileScroll(1), -120));
                editor.UpdateLayout();
                Assert.Equal(0, BandPicker(groups, 1).SelectedIndex);
                Assert.True(Wheel(BandPicker(groups, 1), 120));
                editor.UpdateLayout();
                Assert.Equal(1, BandPicker(groups, 1).SelectedIndex);
                Assert.Single(PageTiles(groups, 0));
                Assert.Empty(PageTiles(groups, 1));
                scopes.SelectedIndex = 0;
                editor.UpdateLayout();
                Assert.Single(PageTiles(groups, 0));
                Assert.Empty(PageTiles(groups, 1));

                editor.Width = 680;
                Field<ComboBox>(editor, "LookRowsCombo").SelectedValue = 8;
                Field<ComboBox>(editor, "LookColumnsCombo").SelectedValue = 8;
                editor.UpdateLayout();
                Invoke(editor, "OpenTileDetails");
                editor.UpdateLayout();
                Assert.Equal(0, board.ScrollableWidth);
                Assert.Equal(Origin(0).X, Origin(1).X);
                Assert.True(Origin(1).Y > Origin(0).Y);
                Assert.InRange(TileScroll(1).ViewportHeight, row, row * 7);
                Invoke(editor, "SavePanel");

                ListBoxItem Card(int index) => (ListBoxItem)groups.ItemContainerGenerator.ContainerFromIndex(index);
                System.Windows.Point Origin(int index) => Card(index).TranslatePoint(new System.Windows.Point(), groups);
                ScrollViewer TileScroll(int index) => Descendants(Card(index)).OfType<ScrollViewer>()
                    .Single(scroll => scroll.Name == "GroupTileScroll");
            });
        });
    }

    [Fact]
    public void Narrow_editor_keeps_the_last_column_available_for_exact_slot_drops()
    {
        host.Invoke(() =>
        {
            var original = ActionPanelTests.Sample();
            var editor = new ActionPanelWindow(original,
                look: new(Columns: 8, TileSize: "roomy", TopRows: 1, BottomRows: 1)) { Width = 650 };
            Drive(editor, () =>
            {
                var board = Field<ListBox>(editor, "GroupList");
                var details = Field<Expander>(editor, "TileDetails");
                PageTiles(board, 1)[0].RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                editor.Height = 720;
                editor.UpdateLayout();
                Assert.Equal(2, Grid.GetRow(details));
                Assert.Equal(0, Descendants(board).OfType<ScrollViewer>().First().ScrollableWidth);

                var card = (ListBoxItem)board.ItemContainerGenerator.ContainerFromIndex(0);
                var grid = Descendants(card).OfType<PanelSlotGrid>().Single();
                Assert.Equal(8, grid.Columns);
                Assert.True(grid.CellWidth < PanelMetrics.GridWidth("roomy", false, 8) / 8);
                var lastCell = grid.TranslatePoint(
                    new System.Windows.Point(grid.CellWidth * 7.5, grid.CellHeight * 0.5), board);
                Assert.InRange(lastCell.X, 0, board.ActualWidth);
                var moved = editor.Document.PanelLocations[0];
                Assert.True(editor.DropTileAt(moved, lastCell));
                Assert.Equal(7, moved.Slot);
                Assert.True(editor.Document.PanelGroups.Single(group => group.Id == moved.GroupId).IsGlobal);
                Invoke(editor, "SavePanel");
            });
            Assert.Null(original.PanelLocations[0].Slot);
        });
    }

    [Fact]
    public void Dropping_on_reserved_space_keeps_the_exact_cell_and_leaves_existing_gaps()
    {
        host.Invoke(() =>
        {
            var original = ActionPanelTests.Sample();
            var common = original.PanelGroups[0];
            var firstPinned = new ActionPanelGroup { Name = "First pinned", IsGlobal = true };
            var secondPinned = new ActionPanelGroup { Name = "Second pinned", IsGlobal = true };
            var actionId = original.Actions[0].Id;
            original.PanelGroups.AddRange([firstPinned, secondPinned]);
            original.PanelLocations.AddRange([
                new() { GroupId = common.Id, ActionId = actionId },
                new() { GroupId = firstPinned.Id, ActionId = actionId },
                new() { GroupId = secondPinned.Id, ActionId = actionId },
            ]);
            var editor = new ActionPanelWindow(original, groupId: common.Id,
                look: new(Columns: 3, TileSize: "compact", TopRows: 2, BottomRows: 2));
            Drive(editor, () =>
            {
                var board = Field<ListBox>(editor, "GroupList");
                var moved = editor.Document.PanelLocations.Single(tile => tile.Id == original.PanelLocations[0].Id);
                editor.Height = Math.Min(editor.MaxHeight, 680);
                editor.UpdateLayout();

                Assert.Equal(2, PageTiles(board, 0).Length);
                Assert.Equal(2, PageTiles(board, 1).Length);
                Assert.False(editor.DropTileAt(moved, new System.Windows.Point(-5, -5)));
                Assert.True(editor.DropTileAt(moved, Position(0, 4)));
                Assert.Equal(secondPinned.Id, moved.GroupId);
                Assert.Equal(3, moved.Slot);
                editor.UpdateLayout();
                Assert.Equal(3, PageTiles(board, 0).Length);
                Assert.Single(PageTiles(board, 1));

                Assert.True(editor.DropTileAt(moved, Position(1, 5)));
                Assert.Equal(common.Id, moved.GroupId);
                Assert.Equal(5, moved.Slot);
                Assert.Equal(new int?[] { 1, 5 }, editor.Document.PanelLocations
                    .Where(tile => tile.GroupId == common.Id).Select(tile => tile.Slot));
                editor.UpdateLayout();
                PageTiles(board, 1)[1].RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert.True(Field<Expander>(editor, "TileDetails").IsExpanded);
                Invoke(editor, "SavePanel");

                System.Windows.Point Position(int band, int slot)
                {
                    var card = (ListBoxItem)board.ItemContainerGenerator.ContainerFromIndex(band);
                    var grid = Descendants(card).OfType<PanelSlotGrid>().Single();
                    var position = grid.TranslatePoint(new System.Windows.Point(
                        (slot % grid.Columns + 0.5) * grid.CellWidth, (slot / grid.Columns + 0.5) * grid.CellHeight), board);
                    Assert.True(Assert.IsAssignableFrom<UIElement>(board.InputHitTest(position)).AllowDrop);
                    return position;
                }
            });
            Assert.Equal(common.Id, original.PanelLocations[0].GroupId);
            Assert.Null(original.PanelLocations[0].Slot);
        });
    }

    [Fact]
    public void Dropping_into_an_empty_pinned_band_creates_its_group_in_the_draft()
    {
        host.Invoke(() =>
        {
            var original = ActionPanelTests.Sample();
            var editor = new ActionPanelWindow(original);
            Drive(editor, () =>
            {
                var board = Field<ListBox>(editor, "GroupList");
                editor.UpdateLayout();
                var upper = (ListBoxItem)board.ItemContainerGenerator.ContainerFromIndex(0);
                var grid = Descendants(upper).OfType<PanelSlotGrid>().Single();
                var point = grid.TranslatePoint(new System.Windows.Point(grid.CellWidth * 2.5, grid.CellHeight * 0.5), board);
                var tile = editor.Document.PanelLocations[0];
                Assert.True(editor.DropTileAt(tile, point));
                Assert.Equal(Assert.Single(editor.Document.PanelGroups, group => group.IsGlobal).Id, tile.GroupId);
                Assert.Equal(2, tile.Slot);
                Invoke(editor, "SavePanel");
            });
            Assert.All(original.PanelGroups, group => Assert.False(group.IsGlobal));
        });
    }

    [Fact]
    public void Scene_group_and_parameterized_position_edits_save_only_the_isolated_draft()
    {
        host.Invoke(() =>
        {
            var original = ActionPanelTests.Sample(); var editor = new ActionPanelWindow(original);
            Drive(editor, () =>
            {
                Invoke(editor, "AddScene"); Field<TextBox>(editor, "SceneNameBox").Text = "Browser"; Field<TextBox>(editor, "ProcessBox").Text = "MSEDGE.EXE";
                Invoke(editor, "AddGroup"); Field<TextBox>(editor, "GroupNameBox").Text = "Searches";
                Assert.Equal(editor.Document.Scenes.Last().Id, editor.Document.PanelGroups.Last().SceneId);
                Invoke(editor, "AddLocation");
                Field<ComboBox>(editor, "GroupPicker").SelectedValue = editor.Document.PanelGroups.Last().Id;
                Field<TextBox>(editor, "TitleBox").Text = "Work search"; Field<TextBox>(editor, "ParameterBox").Text = "  $= {raw}  ";
                Assert.True(Field<Button>(editor, "TileIconButton").IsEnabled);
                Field<TextBox>(editor, "AfterDelayBox").Text = "125";
                Field<CheckBox>(editor, "EnabledBox").IsChecked = false;
                Invoke(editor, "SavePanel");
            });
            Assert.Equal(2, original.PanelLocations.Count); Assert.Equal(2, original.PanelGroups.Count); Assert.Single(original.Scenes);
            Assert.Equal("msedge", editor.Document.Scenes.Last().Process.ToLowerInvariant());
            var added = editor.Document.PanelLocations.Last(); Assert.False(added.Enabled); Assert.Equal("Work search", added.Label);
            Assert.Equal("  $= {raw}  ", added.InputParameter); Assert.Equal(editor.Document.PanelGroups.Last().Id, added.GroupId);
            Assert.Equal(125, added.AfterDelayMs);
            Assert.All(original.PanelLocations, location => Assert.Equal(0, location.AfterDelayMs));
            Assert.Single(editor.Document.Actions); Assert.Single(editor.Document.HotkeyTriggers);
        });
    }

    [Fact]
    public void A_common_target_can_be_saved_as_a_direct_launch()
    {
        host.Invoke(() =>
        {
            var original = new ActionLibraryDocument();
            var editor = new ActionPanelWindow(original);
            Drive(editor, () =>
            {
                Invoke(editor, "AddDirectLocation");
                editor.UpdateLayout();
                Assert.True(Field<FrameworkElement>(editor, "DirectTarget").IsVisible);
                Assert.False(Field<ComboBox>(editor, "ActionPicker").IsVisible);
                var launch = Field<ActionLaunchEditor>(editor, "DirectLaunchEditor");
                launch.ArgumentsBox.Text = "-NoExit";
                var button = launch.CommonTargetsButton;
                Assert.True(button.IsVisible);
                button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                var menu = Assert.IsType<ContextMenu>(button.ContextMenu);
                var items = menu.Items.OfType<MenuItem>().ToArray();
                var modern = Assert.Single(items, item => Equals(item.Header, "PowerShell 7 (pwsh.exe)"));
                var windows = Assert.Single(items, item => Equals(item.Header, "Windows PowerShell (powershell.exe)"));
                modern.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                Assert.Equal("pwsh.exe", launch.TargetBox.Text);
                windows.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                menu.IsOpen = false;
                Field<TextBox>(editor, "AfterDelayBox").Text = "200";
                Field<TextBox>(editor, "TitleBox").Text = "Tools";
                Invoke(editor, "SavePanel");
            });
            Assert.Empty(original.PanelLocations);
            Assert.Empty(editor.Document.Actions);
            var location = Assert.Single(editor.Document.PanelLocations);
            Assert.Equal("Tools", location.Label);
            Assert.Equal("powershell.exe", location.DirectLaunch!.Operation.Target);
            Assert.Equal("-NoExit", location.DirectLaunch.Operation.Arguments);
            Assert.Equal(200, location.DirectLaunch.AfterDelayMs);
        });
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, false)]
    [InlineData(true, true)]
    [InlineData(false, true)]
    public void New_composite_tile_opens_the_step_designer_before_staging_the_action(bool save, bool nested) => host.Invoke(() =>
    {
        var group = new ActionPanelGroup { Name = "Work" };
        var existing = new ActionDefinition { Name = "Existing", Content = new UrlOperation { Url = "https://example.test/" } };
        var original = new ActionLibraryDocument { PanelGroups = [group], Actions = nested ? [existing] : [] };
        ActionLibraryDocument? applied = null;
        void Apply(ActionLibraryDocument draft) => applied = ConfigStore.DeepClone(draft);
        bool openedDesigner = false;

        void DrivePanel(ActionPanelWindow panel, Action<Action> queue)
        {
            var add = Descendants(panel).OfType<Button>().Single(button => button.IsVisible
                && AutomationProperties.GetName(button) == Strings.Get("Panel_AddTile")
                && AutomationProperties.GetHelpText(button) == group.Name);
            queue(() =>
            {
                var editor = Assert.Single(panel.OwnedWindows.OfType<ActionLibraryWindow>());
                var designer = editor.OwnedWindows.OfType<ActionProgramWindow>().SingleOrDefault(window => window.IsVisible);
                if (designer == null) { editor.Close(); return; }
                openedDesigner = true;
                var delay = ActionModules.Create("sys:delay");
                delay.Inputs["delayMs"].Value = "10";
                designer.Program.Steps.Add(delay);
                if (!save) { designer.Close(); return; }
                queue(() =>
                {
                    var tray = Field<CheckBox>(editor, "TrayToggleChk");
                    tray.IsChecked = true;
                    tray.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    Field<Button>(editor, "SaveLibraryButton").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                });
                Field<Button>(designer, "SaveProgramButton").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            });
            WpfHost.ChooseMenu(add, Strings.Get("Panel_NewSharedAction"), Strings.Get("Flow_Title"));
            Assert.Null(applied);
            if (save && openedDesigner) Field<Button>(panel, "SaveButton").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            else panel.Close();
        }

        var root = nested
            ? (Window)new ActionLibraryWindow(original, (draft, _) => Apply(draft), _ => { }, _ => null, existing.Id)
            : new ActionPanelWindow(original, groupId: group.Id, save: Apply);
        var result = WpfHost.DriveModal(root, queue =>
        {
            if (root is ActionPanelWindow panel) { DrivePanel(panel, queue); return; }
            queue(() => DrivePanel(Assert.Single(root.OwnedWindows.OfType<ActionPanelWindow>()), queue));
            Field<FrameworkElement>(root, "PanelTriggerButton").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Null(applied);
            if (save && openedDesigner) Field<Button>(root, "SaveLibraryButton").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            else root.Close();
        }, TimeSpan.FromSeconds(15));

        Assert.True(openedDesigner, "Creating a composite tile must show the step designer.");
        Assert.Equal(save, result == true);
        Assert.Equal(nested ? 1 : 0, original.Actions.Count);
        Assert.Empty(original.PanelLocations);
        if (save)
        {
            var document = Assert.IsType<ActionLibraryDocument>(applied);
            var action = Assert.Single(document.Actions, definition => definition.Id != existing.Id);
            Assert.Equal("sys:delay", Assert.Single(Assert.IsType<ActionProgram>(action.Content).Steps).Module);
            Assert.Equal(action.Id, Assert.Single(document.TrayActions));
            var tile = Assert.Single(document.PanelLocations);
            Assert.Equal(action.Id, tile.ActionId);
            Assert.Equal(group.Id, tile.GroupId);
        }
        else
        {
            Assert.Null(applied);
            if (root is ActionPanelWindow panel)
            {
                Assert.Empty(panel.Document.Actions);
                Assert.Empty(panel.Document.PanelLocations);
            }
        }
    });

    [Fact]
    public void Adding_a_tile_in_the_empty_global_scope_creates_a_pinned_page()
    {
        host.Invoke(() =>
        {
            var original = ActionPanelTests.Sample();
            var editor = new ActionPanelWindow(original);
            Drive(editor, () =>
            {
                Field<ComboBox>(editor, "ScopeSelector").SelectedIndex = 0;
                Invoke(editor, "AddLocation");
                Field<TextBox>(editor, "TitleBox").Text = "Screenshot";
                Invoke(editor, "SavePanel");
            });
            var pinned = Assert.Single(editor.Document.PanelGroups, group => group.IsGlobal);
            var tile = Assert.Single(editor.Document.PanelLocations, location => location.GroupId == pinned.Id);
            Assert.Equal("Screenshot", tile.Label);
            Assert.All(original.PanelGroups, group => Assert.False(group.IsGlobal));
        });
    }

    [Fact]
    public void Moving_a_common_page_to_global_preserves_its_existing_tiles()
    {
        host.Invoke(() =>
        {
            var original = ActionPanelTests.Sample();
            var editor = new ActionPanelWindow(original);
            Drive(editor, () =>
            {
                var scope = Field<ComboBox>(editor, "ScenePicker");
                scope.SelectedIndex = 0;
                Assert.Equal(0, Field<ComboBox>(editor, "ScopeSelector").SelectedIndex);
                Invoke(editor, "SavePanel");
            });
            Assert.True(editor.Document.PanelGroups[0].IsGlobal);
            Assert.Equal(original.PanelGroups[0].Id, editor.Document.PanelGroups[0].Id);
            Assert.Equal(original.PanelLocations[0].Id, editor.Document.PanelLocations[0].Id);
            Assert.Equal(original.PanelLocations[0].GroupId, editor.Document.PanelLocations[0].GroupId);
        });
    }

    [Fact]
    public void Deleting_a_group_confirms_its_positions_and_keeps_shared_actions_and_other_entries()
    {
        host.Invoke(() =>
        {
            var original = ActionPanelTests.Sample(); var editor = new ActionPanelWindow(original); int confirms = 0;
            Drive(editor, () => { ConfirmNext(editor, () => confirms++); Invoke(editor, "DeleteGroup"); Invoke(editor, "SavePanel"); });
            Assert.Equal(1, confirms); Assert.Single(editor.Document.PanelLocations); Assert.Single(editor.Document.PanelGroups);
            Assert.Single(editor.Document.Actions); Assert.Single(editor.Document.HotkeyTriggers); Assert.Equal(2, original.PanelLocations.Count);
        });
    }

    [Fact]
    public void Shared_scene_deletion_lists_both_panel_groups_and_gesture_rules()
    {
        host.Invoke(() =>
        {
            var document = ActionPanelTests.Sample(); var shape = new ActionGestureShape { Path = "R" }; document.GestureShapes.Add(shape);
            var rule = new ActionGestureRule { ShapeId = shape.Id, SceneId = document.Scenes[0].Id, Blocked = true }; document.GestureRules.Add(rule);
            var editor = new ActionPanelWindow(document);
            Drive(editor, () =>
            {
                Exception? failure = null;
                editor.Dispatcher.BeginInvoke(() =>
                {
                    var references = System.Windows.Application.Current.Windows.OfType<ActionReferencesWindow>().Single();
                    try
                    {
                        var text = string.Join("\n", references.ReferenceList.Items.Cast<object>());
                        Assert.Contains(document.PanelGroups[1].Id, text); Assert.Contains(rule.Id, text);
                    }
                    catch (Exception ex) { failure = ex; }
                    finally { references.Close(); }
                }, DispatcherPriority.ApplicationIdle);
                Invoke(editor, "DeleteScene"); Assert.Null(failure); Assert.Single(editor.Document.Scenes); editor.DialogResult = false;
            }, expected: false);
        });
    }

    [Fact]
    public void Nested_position_editing_requires_the_parent_library_save_and_keeps_other_bindings()
    {
        var directory = Path.Combine(Path.GetTempPath(), "cw-panel-parent-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(directory);
        try
        {
            host.Invoke(() =>
            {
                var library = new ActionLibrary(Path.Combine(directory, ActionLibrary.FileName)); var original = ActionPanelTests.Sample(); library.Save(original);
                var window = new ActionLibraryWindow(library, _ => { }, _ => null);
                Drive(window, () =>
                {
                    Exception? failure = null;
                    window.Dispatcher.BeginInvoke(() =>
                    {
                        var panel = System.Windows.Application.Current.Windows.OfType<ActionPanelWindow>().Single();
                        try { Invoke(panel, "AddLocation"); Field<TextBox>(panel, "TitleBox").Text = "Another entry"; Invoke(panel, "SavePanel"); }
                        catch (Exception ex) { failure = ex; panel.Close(); }
                    }, DispatcherPriority.ApplicationIdle);
                    Invoke(window, "ManagePanel"); Assert.Null(failure); Assert.Equal(2, library.Document.PanelLocations.Count);
                    Field<TextBox>(window, "NameBox").Text = "Updated body";
                    Invoke(window, "SaveAction");
                });
                var loaded = new ActionLibrary(Path.Combine(directory, ActionLibrary.FileName)).Document;
                Assert.Equal(3, loaded.PanelLocations.Count); Assert.Equal("Another entry", loaded.PanelLocations.Last().Label);
                Assert.Equal("Updated body", loaded.Actions.Single().Name); Assert.Single(loaded.HotkeyTriggers);
            });
        }
        finally { Directory.Delete(directory, true); }
    }

    [Fact]
    public void Usage_reload_keeps_hidden_locations_and_unknown_catalogs_and_prunes_only_confirmed_removed_positions()
    {
        var directory = Path.Combine(Path.GetTempPath(), "cw-panel-usage-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(directory);
        try
        {
            host.Invoke(() =>
            {
                var document = ActionPanelTests.Sample(); var path = Path.Combine(directory, "usage.json");
                var first = ActionPanelLayout.UsageKey(document.PanelLocations[0].Id); var second = ActionPanelLayout.UsageKey(document.PanelLocations[1].Id);
                var stats = new Dictionary<string, PanelUsageStore.TileUsage>(); PanelUsageStore.RecordClick(stats, first, 1000); PanelUsageStore.RecordClick(stats, second, 2000);
                Assert.True(PanelUsageStore.Save(path, stats));
                var unknown = new PanelUsageTracker(); unknown.LoadFrom(path, null); Assert.Equal(2, unknown._panelUsage.Count);
                var tracker = new PanelUsageTracker(); tracker.LoadFrom(path, document.PanelLocations.Select(p => ActionPanelLayout.UsageKey(p.Id)));
                tracker.RecordClick(second); tracker.FlushUsageNow(); Assert.Equal(2, PanelUsageStore.Load(path)[second].Clicks);
                tracker.PruneTo([second]); Assert.DoesNotContain(first, PanelUsageStore.Load(path).Keys); Assert.Equal(2, tracker._panelUsage[second].Clicks);
            });
        }
        finally { Directory.Delete(directory, true); }
    }

    [Fact]
    public void Reset_usage_is_confirmed_and_immediate_without_changing_the_library_draft()
    {
        host.Invoke(() =>
        {
            var document = ActionPanelTests.Sample(); var stats = new Dictionary<string, PanelUsageStore.TileUsage>();
            PanelUsageStore.RecordClick(stats, ActionPanelLayout.UsageKey(document.PanelLocations[0].Id), 1000);
            var editor = new ActionPanelWindow(document, stats, stats.Clear); int confirms = 0;
            Drive(editor, () =>
            {
                Assert.Contains(Strings.Lf("Panel_UsageCount", 1), Field<TextBlock>(editor, "UsageText").Text);
                Field<TextBox>(editor, "TitleBox").Text = "Pending title"; Field<TextBox>(editor, "ParameterBox").Text = "Pending parameter";
                ConfirmNext(editor, () => confirms++);
                Invoke(editor, "ResetUsage"); Assert.Empty(stats); Assert.Equal(1, confirms);
                Assert.Equal("Pending title", Field<TextBox>(editor, "TitleBox").Text);
                Assert.Equal("Pending parameter", Field<TextBox>(editor, "ParameterBox").Text);
                Assert.Contains(Strings.Lf("Panel_UsageCount", 0), Field<TextBlock>(editor, "UsageText").Text); editor.DialogResult = false;
            }, expected: false);
            Assert.Equal(2, document.PanelLocations.Count); Assert.Single(document.Actions); Assert.Empty(document.PanelLocations[0].Label);
        });
    }

    [Fact]
    public void Manager_settings_save_immediately_without_committing_the_layout_draft()
    {
        host.Invoke(() =>
        {
            var settings = RootConfig.Default().Settings;
            settings.PanelEnabled = false;
            int saved = 0;
            PanelLook? look = null;
            var editor = new ActionPanelWindow(ActionPanelTests.Sample(), look: PanelLook.FromSettings(settings),
                onLookChanged: value => look = value, panelSettings: settings, savePanelSettings: () => saved++,
                save: _ => throw new InvalidOperationException("Settings must not commit the layout draft."));
            Drive(editor, () =>
            {
                Field<TabItem>(editor, "PreferencesTab").IsSelected = true;
                var activationOptions = Field<FrameworkElement>(editor, "ActivationOptions");
                Assert.Equal(Visibility.Collapsed, activationOptions.Visibility);
                Assert.Equal(0, saved);
                var toggle = Field<System.Windows.Controls.Primitives.ToggleButton>(editor, "PanelOnChk");
                toggle.IsChecked = true;
                toggle.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert.True(settings.PanelEnabled);
                Assert.Equal(Visibility.Visible, activationOptions.Visibility);
                Assert.Equal(1, saved);

                var duration = Field<TextBox>(editor, "LongPressMsBox");
                duration.Text = "3000";
                duration.RaiseEvent(new RoutedEventArgs(FrameworkElement.LostFocusEvent));
                Assert.Equal(2000, settings.PanelLongPressMs);
                Assert.Equal("2000", duration.Text);
                Assert.Equal(2, saved);

                var tabs = Field<CheckBox>(editor, "LookTopTabsChk");
                tabs.IsChecked = !settings.PanelTopTabs;
                tabs.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert.NotNull(look);
                Assert.Equal(!settings.PanelTopTabs, look.TopTabs);
                editor.DialogResult = false;
            }, expected: false);
        });
    }

    private static bool Wheel(UIElement source, int delta)
    {
        var e = new System.Windows.Input.MouseWheelEventArgs(System.Windows.Input.Mouse.PrimaryDevice, 0, delta)
            { RoutedEvent = UIElement.PreviewMouseWheelEvent };
        source.RaiseEvent(e);
        return e.Handled;
    }

    private static ComboBox BandPicker(ListBox groups, int index)
        => Descendants((ListBoxItem)groups.ItemContainerGenerator.ContainerFromIndex(index)).OfType<ComboBox>().Single();

    private static Button[] PageTiles(ListBox pages, int index)
        => Descendants(pages.ItemContainerGenerator.ContainerFromIndex(index)).OfType<ItemsControl>()
            .SelectMany(control => Descendants(control).OfType<Button>()).ToArray();
    [Fact]
    public void Clicking_a_real_panel_button_dispatches_its_position_once_after_dismissal()
    {
        host.Invoke(() =>
        {
            var document = ActionPanelTests.Sample(); var stats = new Dictionary<string, PanelUsageStore.TileUsage>(); int runs = 0;
            var pages = ActionPanelBuilder.Build(() => document, "code", 42,
                key => PanelUsageStore.RecordClick(stats, key, 1234), (_, target) => { Assert.Equal(42, target); runs++; }, _ => { }, _ => { }, _ => { }, stats);
            var panel = new QuickPanelWindow(pages) { ShowActivated = false, WindowStartupLocation = WindowStartupLocation.Manual, Left = -10000 };
            try
            {
                panel.Show(); panel.UpdateLayout();
                var button = Descendants(panel).OfType<Button>().Single(b => AutomationProperties.GetName(b) == "Shared");
                button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); Assert.Equal(1, runs);
                Assert.Equal(1, stats[ActionPanelLayout.UsageKey(document.PanelLocations[0].Id)].Clicks);
            }
            finally { panel.Close(); }
        });
    }
}
