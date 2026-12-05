using System.Globalization;
using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Input;
using Clockwork.Core;
using Clockwork.Engine;
using Clockwork.I18n;
using Clockwork.ViewModels;
using Clockwork.Views;
using Button = System.Windows.Controls.Button;
using DataGrid = System.Windows.Controls.DataGrid;
using FlowDirection = System.Windows.FlowDirection;
using TextBox = System.Windows.Controls.TextBox;
using MenuItem = System.Windows.Controls.MenuItem;
using Rect = System.Windows.Rect;

namespace Clockwork.Tests.Views;

[Collection("WPF")]
public class MainPageJourneyTests(WpfHost host)
{
    [Fact]
    public void Startup_parameter_subtitles_fit_inside_their_rows() => host.Invoke(() =>
    {
        var action = new ActionDefinition { Name = "Same action", Content = new UrlOperation { Url = "https://example.com" } };
        var document = new ActionLibraryDocument { Actions = [action], StartupTriggers = [new() { ActionId = action.Id, InputParameter = "morning" }, new() { ActionId = action.Id, InputParameter = "evening" }] };
        var window = new MainWindow(new(), () => { }, startupCatalog: () => document)
        { AllowClose = true, ShowActivated = false, WindowStartupLocation = WindowStartupLocation.Manual, Left = -10000 };
        try
        {
            window.Show(); window.UpdateLayout();
            var grid = (DataGrid)window.FindName("GridLaunch");
            foreach (var parameter in new[] { "morning", "evening" })
            {
                var text = Descendants(grid).OfType<System.Windows.Controls.TextBlock>().Single(t => t.Text == parameter);
                var bounds = text.TransformToAncestor(grid).TransformBounds(new Rect(text.RenderSize));
                var row = DataGridReorder.RowFromHit(text)!;
                var rowBounds = row.TransformToAncestor(grid).TransformBounds(new Rect(row.RenderSize));
                Assert.True(bounds.Bottom <= rowBounds.Bottom && bounds.Top >= rowBounds.Top);
                Assert.True(row.ActualHeight > 40);
            }
        }
        finally { window.Close(); }
    });

    [Theory]
    [InlineData("de")]
    [InlineData("ar")]
    public void Startup_delays_and_type_icons_fit_at_minimum_width(string language) => host.Invoke(() =>
    {
        var previousCulture = CultureInfo.CurrentUICulture;
        CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo(language);
        Window? window = null;
        try
        {
            var keys = new ActionDefinition { Name = "Win+6", Content = new KeysOperation { Combo = "Win+6" } };
            var operation = new ActionDefinition { Name = "Notepad", Content = new WindowOperation { Process = "notepad" } };
            var document = new ActionLibraryDocument { Actions = [keys, operation], StartupTriggers = [
                new() { ActionId = keys.Id, DelayMs = 1500, AfterDelayMs = 2000 },
                new() { ActionId = operation.Id, AfterDelayMs = 750 }] };
            window = new MainWindow(new(), () => { }, startupCatalog: () => document)
            {
                AllowClose = true, Width = 820, ShowActivated = false, WindowStartupLocation = WindowStartupLocation.Manual,
                Left = -10000, FlowDirection = Strings.IsRightToLeft ? FlowDirection.RightToLeft : FlowDirection.LeftToRight
            };
            window.Show();
            window.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
            window.UpdateLayout();
            var grid = (DataGrid)window.FindName("GridLaunch");
            var rows = grid.Items.Cast<ActionStartupRow>().ToArray();
            var unit = Strings.Get("Unit_Ms");
            Assert.Equal(Strings.Lf("Startup_BeforeDelayValue", 1500, unit), rows[0].BeforeDelayText);
            Assert.Equal(Strings.Lf("Startup_AfterDelayValue", 2000, unit), rows[0].AfterDelayText);
            Assert.Empty(rows[1].BeforeDelayText);

            var texts = Descendants(grid).OfType<System.Windows.Controls.TextBlock>().Where(t => t.IsVisible).ToArray();
            Assert.Contains(texts, t => t.Text == PanelGlyph.ForKind("keys") && t.DataContext == rows[0]);
            Assert.Contains(texts, t => t.Text == PanelGlyph.ForKind("window") && t.DataContext == rows[1]);
            foreach (var value in new[] { rows[0].BeforeDelayText, rows[0].AfterDelayText, rows[1].AfterDelayText })
            {
                var text = Assert.Single(texts, t => t.Text == value);
                var bounds = text.TransformToAncestor(grid).TransformBounds(new Rect(text.RenderSize));
                Assert.True(bounds.Left >= 0 && bounds.Right <= grid.ActualWidth);
                var line = new System.Windows.Media.FormattedText(value, CultureInfo.CurrentCulture, text.FlowDirection,
                    new System.Windows.Media.Typeface(text.FontFamily, text.FontStyle, text.FontWeight, text.FontStretch),
                    text.FontSize, text.Foreground, null, System.Windows.Media.TextOptions.GetTextFormattingMode(text),
                    System.Windows.Media.VisualTreeHelper.GetDpi(text).PixelsPerDip);
                Assert.True(text.ActualWidth >= line.Width - 1, $"{value}: {line.Width:F1} DIP in {text.ActualWidth:F1} DIP");
            }
        }
        finally
        {
            window?.Close();
            CultureInfo.CurrentUICulture = previousCulture;
        }
    });

    private static IEnumerable<DependencyObject> Descendants(DependencyObject root)
    {
        for (int i = 0; i < System.Windows.Media.VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = System.Windows.Media.VisualTreeHelper.GetChild(root, i); yield return child;
            foreach (var nested in Descendants(child)) yield return nested;
        }
    }

    [Fact]
    public void Startup_menu_uses_the_same_editor_callbacks_as_the_empty_list_and_selected_row() => host.Invoke(() =>
    {
        var action = new ActionDefinition { Name = "Sample", Content = new UrlOperation { Url = "https://example.com" } };
        var entry = new ActionStartupTrigger { ActionId = action.Id };
        var document = new ActionLibraryDocument { Actions = [action], StartupTriggers = [entry] };
        var opened = new List<string?>(); var created = new List<ActionDefinition>(); int added = 0;
        var window = new MainWindow(new(), () => { }, startupCatalog: () => document, saveStartup: _ => { },
            editStartup: id => opened.Add(id), editAction: (_, _) => Assert.Fail("Startup opens its own editor"),
            addStartup: () => added++, addDirectStartup: created.Add);
        try
        {
            var menu = window.BuildLaunchAddMenu().Items.OfType<MenuItem>().ToArray();
            menu.Single(item => Equals(item.Header, Strings.Get("Startup_Add"))).RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            ((Button)window.FindName("StartupEmptyAdd")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            var choices = menu.Single(item => Equals(item.Header, Strings.Get("Startup_Direct"))).Items.OfType<MenuItem>().ToArray();
            foreach (var label in new[] { "Flow_Title", "Kind_app", "Script_New" })
                choices.Single(item => Equals(item.Header, Strings.Get(label))).RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            var templates = menu.Single(item => Equals(item.Header, Strings.Get("Builtin_Invoke")));
            templates.Items.OfType<MenuItem>().First().RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            var grid = (DataGrid)window.FindName("GridLaunch"); grid.SelectedIndex = 0;
            typeof(MainWindow).GetMethod("LEdit_Click", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(window, [window, new RoutedEventArgs()]);
            Assert.Equal(2, added);
            Assert.Equal(entry.Id, Assert.Single(opened));
            Assert.Collection(created,
                workflow => Assert.IsType<ActionProgram>(workflow.Content),
                program => Assert.IsType<StartProgramOperation>(program.Content),
                script => {
                    Assert.Equal(Strings.Get("Script_Title"), script.Name);
                    Assert.IsType<ScriptOperation>(script.Content);
                },
                builtin => Assert.IsType<BuiltinActionCall>(builtin.Content));
        }
        finally { window.AllowClose = true; window.Close(); }
    });

    [Fact]
    public void Visible_system_and_port_commands_follow_selection_and_read_only_permissions() => host.Invoke(() =>
    {
        var window = new MainWindow { AllowClose = true, Width = 820, ShowActivated = false, WindowStartupLocation = WindowStartupLocation.Manual, Left = -10000 };
        try
        {
            window.Show();
            var system = (DataGrid)window.FindName("GridSystem");
            var editable = new SystemStartupRowVm(new() { Name = "Editable", CanToggle = true }, (_, _) => throw new Exception("must not change system"), _ => { });
            var readOnly = new SystemStartupRowVm(new() { Name = "Read only", CanToggle = false }, (_, _) => throw new Exception("must not change system"), _ => { });
            var tabs = (System.Windows.Controls.TabControl)window.FindName("Tabs");
            tabs.SelectedItem = window.FindName("TabSystem");
            system.ItemsSource = new[] { editable, readOnly };
            window.UpdateLayout();

            var takeover = (Button)window.FindName("SysTakeoverButton");
            Assert.True(takeover.IsVisible);
            Assert.False(takeover.IsEnabled);
            Assert.Null(window.FindName("SysDeleteButton"));
            Assert.Contains(system.ContextMenu.Items.OfType<MenuItem>(), item => item.Name == "SysMenuDelete");

            system.SelectedItem = readOnly;
            Assert.False(takeover.IsEnabled);
            system.SelectedItem = editable;
            Assert.True(takeover.IsEnabled);
            system.SelectedItem = null;
            Assert.False(takeover.IsEnabled);
            Assert.True(system.Columns[0].ActualWidth >= 52);
            Assert.True(system.Columns[1].ActualWidth >= 170);
            Assert.True(system.Columns[2].ActualWidth >= 240);
            tabs.SelectedItem = window.FindName("TabPorts");
            var ports = (DataGrid)window.FindName("GridPorts");
            var open = (Button)window.FindName("PortOpenButton");
            var kill = (Button)window.FindName("PortKillButton");
            var kernel = new PortRowVm(new() { Port = 80, Owners = [new() { Pid = 4 }] });
            var process = new PortRowVm(new() { Port = 3000, Owners = [new() { Pid = 1234 }] });
            ports.ItemsSource = new[] { kernel, process };
            window.UpdateLayout();
            Assert.False(open.IsEnabled);
            Assert.False(kill.IsEnabled);
            ports.SelectedItem = kernel;
            Assert.True(open.IsEnabled);
            Assert.False(kill.IsEnabled);
            ports.SelectedItem = process;
            Assert.True(open.IsEnabled);
            Assert.True(kill.IsEnabled);
            ports.SelectedItem = null;
            Assert.False(open.IsEnabled);
            Assert.False(kill.IsEnabled);
        }
        finally { window.Close(); }
    });

    [Theory]
    [InlineData("TabLaunch", "GridLaunch", "LAdd", "LEdit", "LRun", "LUp", "LDown", "LDel")]
    [InlineData("TabRemind", "GridRemind", "RAdd", "REdit", "RPreview", "RUp", "RDown", "RDel")]
    [InlineData("TabActions", "GridGroup", "GAdd", "GEdit", "GRun", "GUp", "GDown", "GDel")]
    public void Main_list_row_buttons_follow_selection(string tabName, string gridName, string addName, params string[] rowButtonNames) => host.Invoke(() =>
    {
        var action = new ActionDefinition { Name = "Sample", Content = new UrlOperation { Url = "https://example.com" } };
        var document = new ActionLibraryDocument { Actions = [action], StartupTriggers = [new() { ActionId = action.Id }] };
        var config = new RootConfig { Reminders = [new() { Message = "Sample" }] };
        var window = new MainWindow(config, () => { }, startupCatalog: () => document);
        try
        {
            ((System.Windows.Controls.TabControl)window.FindName("Tabs")).SelectedItem = window.FindName(tabName);
            var grid = (DataGrid)window.FindName(gridName);
            var add = (Button)window.FindName(addName);
            var buttons = rowButtonNames.Select(name => (Button)window.FindName(name)).ToArray();

            grid.SelectedIndex = -1;
            Assert.True(add.IsEnabled);
            Assert.All(buttons, button => Assert.False(button.IsEnabled));
            grid.SelectedIndex = 0;
            Assert.All(buttons, button => Assert.True(button.IsEnabled));
            grid.SelectedIndex = -1;
            Assert.All(buttons, button => Assert.False(button.IsEnabled));
        }
        finally { window.AllowClose = true; window.Close(); }
    });

    [Fact]
    public void Panel_and_gesture_edits_survive_navigation_refresh_and_each_others_apply() => host.Invoke(() =>
    {
        var document = Clockwork.Tests.Core.ActionGestureTests.Sample();
        var tile = new ActionPanelLocation { ActionId = document.Actions[0].Id };
        document.PanelLocations.Add(tile);
        int saves = 0;
        var window = new MainWindow(new(), () => { }, startupCatalog: () => document, saveStartup: draft =>
        {
            draft.Validate();
            document = ConfigStore.DeepClone(draft);
            saves++;
        }) { AllowClose = true, ShowActivated = false, WindowStartupLocation = WindowStartupLocation.Manual, Left = -10000 };
        try
        {
            window.Show();
            window.ShowPanelPage("", tile.Id);
            var panel = (ActionPanelWindow)typeof(MainWindow).GetField("_panelPage", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(window)!;
            panel.TitleBox.Text = "Edited tile";
            window.RefreshActions();
            Assert.Equal("Edited tile", panel.TitleBox.Text);
            window.ShowGesturesPage();
            var gestures = (ActionGesturesWindow)typeof(MainWindow).GetField("_gesturePage", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(window)!;
            gestures.SearchBox.Text = "Editor";
            gestures.Tabs.SelectedIndex = 2;
            System.Windows.Input.ApplicationCommands.Find.Execute(null, window);
            Assert.Equal(0, gestures.Tabs.SelectedIndex);
            Assert.Equal("Editor", gestures.SearchBox.SelectedText);
            var escape = new System.Windows.Input.KeyEventArgs(System.Windows.Input.Keyboard.PrimaryDevice,
                PresentationSource.FromVisual(window)!, 0, System.Windows.Input.Key.Escape)
                { RoutedEvent = System.Windows.Input.Keyboard.PreviewKeyDownEvent };
            gestures.SearchBox.RaiseEvent(escape);
            Assert.True(escape.Handled);
            Assert.Equal(2, gestures.RuleList.Items.Count);
            gestures.RuleList.SelectedIndex = 1;
            gestures.DelayBox.Text = "14";
            window.ShowPanelPage();
            panel.SaveButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Equal("Edited tile", Assert.Single(document.PanelLocations).Label);
            window.ShowGesturesPage();
            Assert.Equal("14", gestures.DelayBox.Text);
            Assert.Equal(Visibility.Visible, gestures.DraftHint.Visibility);
            Assert.Equal(7, document.GestureRules[1].DelayMs);
            gestures.SaveButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Equal(14, document.GestureRules[1].DelayMs);
            Assert.Equal("Edited tile", Assert.Single(document.PanelLocations).Label);
            Assert.Equal(1, gestures.RuleList.SelectedIndex);
            Assert.Equal(Visibility.Collapsed, gestures.CancelButton.Visibility);
            window.ShowPanelPage();
            panel.SaveButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            window.ShowGesturesPage();
            gestures.SaveButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            window.NavHotkeys.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            var hotkeys = (ActionHotkeysWindow)typeof(MainWindow).GetField("_hotkeysPage", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(window)!;
            hotkeys.SaveButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Equal(2, saves);
        }
        finally { window.Close(); }
    });

    [Fact]
    public void Hotkey_page_keeps_its_rule_and_draft_across_settings_navigation_and_panel_saves() => host.Invoke(() =>
    {
        var document = Clockwork.Tests.Core.ActionHotkeyTests.Sample();
        var window = new MainWindow(new(), () => { }, startupCatalog: () => document, saveStartup: draft =>
        {
            draft.Validate();
            document = ConfigStore.DeepClone(draft);
        }) { AllowClose = true };
        Assert.True(WpfHost.DriveModal(window, queue =>
        {
            window.NavHotkeys.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            window.UpdateLayout();
            var page = (ActionHotkeysWindow)typeof(MainWindow).GetField("_hotkeysPage", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(window)!;
            Assert.Same(window, Window.GetWindow(page.RuleList));
            page.SceneFilter.SelectedValue = document.Scenes[0].Id;
            page.RuleSearch.Text = "F9";
            System.Windows.Input.ApplicationCommands.Find.Execute(null, window);
            Assert.Equal("F9", page.RuleSearch.SelectedText);
            page.ParameterBox.Text = "pending";
            queue(() => Assert.Single(window.OwnedWindows.OfType<ActionHotkeyPickerWindow>()).DialogResult = false);
            page.PickKeysButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

            window.ShowPanelPage(document.PanelLocations[0].GroupId, document.PanelLocations[0].Id);
            var panel = (ActionPanelWindow)typeof(MainWindow).GetField("_panelPage", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(window)!;
            panel.TitleBox.Text = "Updated tile";
            panel.SaveButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Equal("Updated tile", document.PanelLocations[0].Label);
            Assert.Equal("local", document.HotkeyTriggers[1].InputParameter);

            window.Tabs.SelectedItem = window.TabSettings;
            window.SettingsManageHotkeys.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            window.UpdateLayout();
            Assert.True(window.NavHotkeys.IsActive);
            Assert.Equal("pending", page.ParameterBox.Text);
            Assert.True(page.DraftHint.IsVisible);
            System.Windows.Input.ApplicationCommands.Save.Execute(null, page.ParameterBox);
            Assert.Equal("Updated tile", document.PanelLocations[0].Label);
            Assert.Equal("pending", document.HotkeyTriggers[1].InputParameter);
            Assert.Equal("global", document.HotkeyTriggers[0].InputParameter);
            Assert.Equal("F9", page.RuleSearch.Text);
            Assert.Equal(document.Scenes[0].Id, page.SceneFilter.SelectedValue);
            Assert.False(page.DraftHint.IsVisible);
            Assert.True(page.SavedBadge.IsVisible);

            document = ConfigStore.DeepClone(document);
            document.HotkeyTriggers[1].InputParameter = "new saved value";
            window.RefreshActions();
            Assert.Equal("new saved value", page.ParameterBox.Text);
            window.DialogResult = true;
        }, TimeSpan.FromSeconds(12)));
    });

    [Fact]
    public void Catalog_refresh_preserves_a_held_prefix_until_the_binding_is_complete() => host.Invoke(() =>
    {
        var document = Clockwork.Tests.Core.ActionHotkeyTests.Sample();
        var window = new MainWindow(new(), () => { }, startupCatalog: () => document,
            saveStartup: draft => document = ConfigStore.DeepClone(draft)) { AllowClose = true };
        Assert.True(WpfHost.DriveModal(window, _ =>
        {
            window.NavHotkeys.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            window.UpdateLayout();
            var page = (ActionHotkeysWindow)typeof(MainWindow).GetField("_hotkeysPage", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(window)!;
            var box = page.HotkeyBox;
            Assert.True(box.Focus());
            void Stroke(Key key, RoutedEvent edge) =>
                box.RaiseEvent(new System.Windows.Input.KeyEventArgs(Keyboard.PrimaryDevice,
                    PresentationSource.FromVisual(box)!, 0, key) { RoutedEvent = edge });
            Stroke(Key.F2, Keyboard.PreviewKeyDownEvent);
            document = ConfigStore.DeepClone(document);
            document.PanelLocations[0].Label = "Moved elsewhere";
            window.RefreshActions();
            Assert.True(box.IsKeyboardFocused);
            Stroke(Key.D1, Keyboard.PreviewKeyDownEvent);
            Stroke(Key.D1, Keyboard.PreviewKeyUpEvent);
            Stroke(Key.F2, Keyboard.PreviewKeyUpEvent);
            page.SaveButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Equal("F2+1", document.HotkeyTriggers[0].Hotkey);
            Assert.Equal("Moved elsewhere", document.PanelLocations[0].Label);
            window.DialogResult = true;
        }, TimeSpan.FromSeconds(10)));
    });

    [Fact]
    public void Finishing_a_shared_action_in_the_panel_preserves_a_live_tile_move() => host.Invoke(() =>
    {
        var document = Clockwork.Tests.Core.ActionPanelTests.Sample();
        var tile = document.PanelLocations[0];
        var window = new MainWindow(new(), () => { }, startupCatalog: () => document,
            saveStartup: draft => document = ConfigStore.DeepClone(draft)) { AllowClose = true };
        Assert.True(WpfHost.DriveModal(window, queue =>
        {
            window.ShowPanelPage(tile.GroupId, tile.Id);
            var panel = (ActionPanelWindow)typeof(MainWindow).GetField("_panelPage", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(window)!;
            panel.TitleBox.Text = "Pending label";
            queue(() =>
            {
                var editor = Assert.Single(window.OwnedWindows.OfType<ActionLibraryWindow>());
                editor.EntryPointsTab.IsSelected = true;
                queue(() =>
                {
                    var bindings = Assert.Single(editor.OwnedWindows.OfType<ActionHotkeysWindow>());
                    WpfHost.TypeKeyCombo(bindings.HotkeyBox, "F3+2");
                    bindings.SaveButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                });
                editor.HotkeyTriggerButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                var previous = document;
                document = ConfigStore.DeepClone(previous);
                var move = new ActionPanelMove(tile.GroupId, tile.Id, tile.GroupId, null, 4);
                Assert.True(ActionPanelLayout.MoveLocation(document, move));
                window.ApplySavedPanelOrder(previous, document, move);
                editor.SaveLibraryButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            });
            panel.EditSharedActionButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Equal("Ctrl+Alt+F9", Assert.Single(document.HotkeyTriggers).Hotkey);
            panel.SaveButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            var savedTile = document.PanelLocations.Single(p => p.Id == tile.Id);
            Assert.Equal(4, savedTile.Slot);
            Assert.Equal("Pending label", savedTile.Label);
            Assert.Equal("F3+2", Assert.Single(document.HotkeyTriggers).Hotkey);
            window.DialogResult = true;
        }, TimeSpan.FromSeconds(10)));
    });

    [Fact]
    public void Conflicting_tile_edits_require_explicit_discard_before_reloading() => host.Invoke(() =>
    {
        var document = Clockwork.Tests.Core.ActionGestureTests.Sample();
        var tile = new ActionPanelLocation { ActionId = document.Actions[0].Id, Label = "Original" };
        document.PanelLocations.Add(tile);
        int saves = 0;
        var window = new MainWindow(new(), () => { }, startupCatalog: () => document, saveStartup: _ => saves++)
            { AllowClose = true, ShowActivated = false, WindowStartupLocation = WindowStartupLocation.Manual, Left = -10000 };
        try
        {
            window.Show();
            window.ShowPanelPage("", tile.Id);
            var panel = (ActionPanelWindow)typeof(MainWindow).GetField("_panelPage", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(window)!;
            panel.TitleBox.Text = "Local";
            document = ConfigStore.DeepClone(document);
            document.PanelLocations[0].Label = "External";
            window.RefreshActions();
            Assert.Equal(Visibility.Visible, panel.CancelButton.Visibility);
            BrandDialog.Rehearse = dialog => dialog.OkBtn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            panel.SaveButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Equal(0, saves);
            Assert.Equal("External", document.PanelLocations[0].Label);
            BrandDialog.Rehearse = dialog => dialog.NoBtn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            panel.CancelButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Equal("Local", panel.TitleBox.Text);
            BrandDialog.Rehearse = async dialog =>
            {
                await Task.Delay(750);
                dialog.YesBtn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            };
            panel.CancelButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Equal("External", panel.TitleBox.Text);
            Assert.Equal(Visibility.Collapsed, panel.CancelButton.Visibility);
            Assert.Equal(0, saves);
        }
        finally { BrandDialog.Rehearse = null; window.Close(); }
    });

    [Theory]
    [InlineData("de")]
    [InlineData("ar")]
    public void Settings_controls_fit_and_accept_Enter_at_minimum_window_size(string language) => host.Invoke(() =>
    {
        var previous = CultureInfo.CurrentUICulture;
        MainWindow? window = null;
        try
        {
            CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo(language);
            var config = new RootConfig();
            int saves = 0;
            window = new MainWindow(config, () => saves++)
            {
                AllowClose = true, Width = 760, Height = 420, ShowActivated = false,
                WindowStartupLocation = WindowStartupLocation.Manual, Left = -10000,
                FlowDirection = Strings.IsRightToLeft ? FlowDirection.RightToLeft : FlowDirection.LeftToRight
            };
            window.Show();
            window.Tabs.SelectedItem = window.TabSettings;
            window.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
            Assert.True(window.ActualHeight <= WindowSizing.WorkAreaHeight(window));
            foreach (FrameworkElement control in new FrameworkElement[] { window.AutostartModeCombo, window.AutostartApplyBtn,
                window.AutostartRefreshBtn, window.NotifyPlacementCombo, window.NotifyDurationBox })
            {
                control.BringIntoView();
                window.UpdateLayout();
                var bounds = control.TransformToAncestor(window.SettingsScroll).TransformBounds(new Rect(control.RenderSize));
                Assert.InRange(bounds.Left, -1, window.SettingsScroll.ActualWidth);
                Assert.InRange(bounds.Right, 0, window.SettingsScroll.ActualWidth + 1);
                Assert.InRange(bounds.Top, -1, window.SettingsScroll.ActualHeight);
                Assert.InRange(bounds.Bottom, 0, window.SettingsScroll.ActualHeight + 1);
            }
            window.NotifyDurationBox.Text = "12";
            var enter = new System.Windows.Input.KeyEventArgs(System.Windows.Input.Keyboard.PrimaryDevice,
                PresentationSource.FromVisual(window)!, 0, System.Windows.Input.Key.Enter)
                { RoutedEvent = System.Windows.Input.Keyboard.PreviewKeyDownEvent };
            window.NotifyDurationBox.RaiseEvent(enter);
            window.NotifyDurationBox.RaiseEvent(new RoutedEventArgs(UIElement.LostFocusEvent));
            Assert.True(enter.Handled);
            Assert.Equal(12, config.Settings.ActionNotifyDurationSeconds);
            Assert.Equal("", config.Settings.ActionNotifyPlacement);
            Assert.Equal(1, saves);
        }
        finally { window?.Close(); CultureInfo.CurrentUICulture = previous; }
    });

    [Fact]
    public void Failed_setting_saves_restore_the_previous_values() => host.Invoke(() =>
    {
        var config = new RootConfig();
        int attempts = 0;
        var window = new MainWindow(config, () => Assert.Fail("Unexpected save"), trySaveSettings: () => { attempts++; return false; })
            { AllowClose = true };
        try
        {
            var language = Languages.Normalize(config.Settings.Language);
            window.LangCombo.SelectedValue = language == "en" ? "de" : "en";
            window.ThemeCombo.SelectedValue = "light";
            Assert.Equal("", config.Settings.Language);
            Assert.Equal(language, window.LangCombo.SelectedValue);
            Assert.Equal("dark", config.Settings.Theme);
            Assert.Equal("dark", window.ThemeCombo.SelectedValue);
            window.NotifyPlacementCombo.SelectedValue = "TopLeft";
            Assert.Equal("", config.Settings.ActionNotifyPlacement);
            Assert.Equal("FixedBottomCenter", window.NotifyPlacementCombo.SelectedValue);
            window.StartupDelayBox.Text = "42";
            window.StartupDelayBox.RaiseEvent(new RoutedEventArgs(UIElement.LostFocusEvent));
            Assert.Equal(config.Settings.StartupDelaySeconds.ToString(), window.StartupDelayBox.Text);
            Assert.NotEqual(42, config.Settings.StartupDelaySeconds);
            Assert.Equal(4, attempts);
        }
        finally { window.Close(); }
    });

    [Fact]
    public void Numeric_settings_commit_on_focus_loss_and_reopen_with_the_normalized_value() => host.Invoke(() =>
    {
        var directory = Path.Combine(Path.GetTempPath(), "cw-main-settings-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, "settings.json");
        var config = new RootConfig(); config.Settings.Language = "zh-CN";
        var window = new MainWindow(config, () => ConfigStore.Write(config, path));
        try
        {
            var box = (TextBox)window.FindName("StartupDelayBox"); box.Text = "999";
            box.RaiseEvent(new RoutedEventArgs(UIElement.LostFocusEvent));
            Assert.Equal(600, ConfigStore.Read(path).Settings.StartupDelaySeconds);
            Assert.Equal("600", box.Text);
            box.Text = "invalid"; box.RaiseEvent(new RoutedEventArgs(UIElement.LostFocusEvent));
            Assert.Equal(600, ConfigStore.Read(path).Settings.StartupDelaySeconds);
            Assert.Equal("600", box.Text);
        }
        finally { window.AllowClose = true; window.Close(); Directory.Delete(directory, true); }
    });
}
