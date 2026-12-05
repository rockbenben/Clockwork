using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Threading;
using Clockwork.Core;
using Clockwork.I18n;
using Clockwork.ViewModels;
using Clockwork.Views;
using DataGrid = System.Windows.Controls.DataGrid;
using ComboBox = System.Windows.Controls.ComboBox;
using TextBox = System.Windows.Controls.TextBox;
using Forms = System.Windows.Forms;

namespace Clockwork.Tests.Views;

[Collection("WPF")]
public class ActionMainCutoverTests(WpfHost host)
{
    private static void Invoke(object window, string method) => window.GetType().GetMethod(method, BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(window, [window, new RoutedEventArgs()]);
    private static T Current<T>() where T : Window => System.Windows.Application.Current.Windows.OfType<T>().Single();
    private static RootConfig Config()
    {
        var config = new RootConfig(); config.Settings.Language = Languages.Normalize(System.Globalization.CultureInfo.CurrentUICulture.Name);
        return config;
    }
    private static ActionLibraryDocument Sample() => new() { Actions = [
        new() { Id = "a", Name = "First", Content = new UrlOperation { Url = "https://example.com/first" } },
        new() { Id = "b", Name = "Second", Content = new UrlOperation { Url = "https://example.com/second" } }] };
    private static void Drive(Window root, Action<Action<Action>> script, bool? confirm = null)
        => WpfHost.DriveModal(root, script, TimeSpan.FromSeconds(8),
            confirm is { } yes ? dialog => Invoke(dialog, yes ? "Ok_Click" : "No_Click") : null);

    [Fact]
    public void Keyboard_edit_opens_the_focused_row_in_a_multi_selection() => host.Invoke(() =>
    {
        var document = Sample();
        var edited = new List<string?>();
        var main = new MainWindow(Config(), () => { }, startupCatalog: () => document, saveStartup: _ => { },
            editAction: (id, _) => edited.Add(id)) { AllowClose = true };
        Drive(main, _ => {
            ((System.Windows.Controls.TabControl)main.FindName("Tabs")).SelectedItem = main.FindName("TabActions");
            var grid = (DataGrid)main.FindName("GridGroup");
            grid.SelectedItem = grid.Items[0];
            grid.SelectedItems.Add(grid.Items[1]);
            main.UpdateLayout();
            var row = Assert.IsType<System.Windows.Controls.DataGridRow>(grid.ItemContainerGenerator.ContainerFromIndex(1));
            Assert.Equal(0, grid.SelectedIndex);
            var key = new System.Windows.Input.KeyEventArgs(System.Windows.Input.Keyboard.PrimaryDevice,
                PresentationSource.FromVisual(row)!, 0, System.Windows.Input.Key.F2)
                { RoutedEvent = System.Windows.Input.Keyboard.PreviewKeyDownEvent };
            row.RaiseEvent(key);
            Assert.True(key.Handled);
            Assert.Equal("b", Assert.Single(edited));
            main.Close();
        });
    });

    [Fact]
    public void Main_lists_only_library_definitions_and_wires_selected_run_edit_and_ordered_combination() => host.Invoke(() =>
    {
        var config = Config(); var document = Sample(); int rootSaves = 0; var runs = new List<string>(); var edits = new List<(string?, ActionDefinition?)>();
        var main = new MainWindow(config, () => rootSaves++, startupCatalog: () => document, saveStartup: d => document = d,
            editAction: (id, seed) => edits.Add((id, seed)), runAction: runs.Add) { AllowClose = true };
        try {
            var grid = (DataGrid)main.FindName("GridGroup"); Assert.Equal(new[] { "First", "Second" }, grid.Items.Cast<ActionRow>().Select(r => r.Name));
            grid.SelectedIndex = 1; Invoke(main, "GRun_Click"); Invoke(main, "GEdit_Click"); Assert.Equal("b", Assert.Single(runs)); Assert.Equal("b", edits.Single().Item1);
            grid.SelectedItems.Add(grid.Items[0]); Invoke(main, "GCombine_Click");
            var seed = edits.Last().Item2!; Assert.Equal(new[] { "a", "b" }, ((ActionProgram)seed.Content).Steps.Select(s => s.Inputs["actionId"].Value));
            ((ActionRow)grid.Items[0]).InTray = true; Assert.Equal("a", Assert.Single(document.TrayActions));
            var latest = ConfigStore.DeepClone(document); latest.Actions[0].Name = "Changed shared definition"; document = latest; main.RefreshActions();
            ((TextBox)main.FindName("ActionSearch")).Text = "Changed";
            Assert.Equal("Changed shared definition", ((ActionRow)grid.Items[0]).Name); Assert.Equal(0, rootSaves); } finally { main.Close(); }
    });

    [Fact]
    public void Main_defaults_to_all_and_manual_overview_shows_counts_and_shortcuts() => host.Invoke(() =>
    {
        var document = Sample();
        document.Scenes.Add(new() { Id = "editor", Name = "Editor", Process = "notepad.exe" });
        document.PanelGroups.AddRange([new() { Id = "tools", Name = "Tools" }, new() { Id = "text", Name = "Tools", SceneId = "editor" }]);
        document.PanelLocations.Add(new() { ActionId = "a", GroupId = "tools" });
        document.PanelLocations.Add(new() { ActionId = "b" });
        document.PanelLocations.Add(new() { ActionId = "c", GroupId = "tools" });
        document.PanelLocations.Add(new() { ActionId = "c", GroupId = "text" });
        document.PanelLocations.Add(new() { ActionId = "c", GroupId = "text" });
        document.PanelLocations.Add(new() { ActionId = "d", GroupId = "tools" });
        document.Actions.Add(new() { Id = "c", Name = "Workflow", Content = new ActionProgram() });
        var call = ActionModules.Create("sys:runAction");
        call.Inputs["actionId"].Value = "e";
        document.Actions.Add(new() { Id = "d", Name = "Multi-entry", Content = new ActionProgram { Steps = [call] } });
        document.Actions.Add(new() { Id = "e", Name = "Flow helper", Content = new ActionProgram() });
        document.TrayActions.Add("d");
        var main = new MainWindow(Config(), () => Assert.Fail("filter must not save"), startupCatalog: () => document,
            saveStartup: _ => Assert.Fail("filter must not save")) { AllowClose = true, Width = 820, Height = 464 };
        Drive(main, _ =>
        {
            var tabs = (System.Windows.Controls.TabControl)main.FindName("Tabs");
            tabs.SelectedItem = main.FindName("TabActions");
            var grid = (DataGrid)main.FindName("GridGroup");
            var search = (TextBox)main.FindName("ActionSearch");
            var entries = (System.Windows.Controls.ComboBox)main.FindName("ActionEntries");
            var flowCalls = (System.Windows.Controls.Button)main.FindName("FlowCallActions");
            var back = (System.Windows.Controls.Button)main.FindName("ReturnToActionOverview");
            var showAll = (System.Windows.Controls.Button)main.FindName("ViewAllActions");
            var summary = (FrameworkElement)main.FindName("ActionOverviewSummary");
            var count = (System.Windows.Controls.TextBlock)main.FindName("ActionOverviewCount");
            var folded = (System.Windows.Controls.Expander)main.FindName("ActionPanelGroupsExpander");
            var groups = (System.Windows.Controls.ItemsControl)main.FindName("ActionPanelGroups");
            var overview = entries.Items.Cast<ActionEntryFilter>().Single(filter => filter.View == ActionListView.Overview);
            Assert.Equal(ActionListView.All, ((ActionEntryFilter)entries.SelectedItem).View);
            Assert.Equal(5, grid.Items.Count);
            Assert.Equal(Visibility.Collapsed, summary.Visibility);
            entries.SelectedItem = overview;
            Assert.Equal("d", Assert.Single(grid.Items.Cast<ActionRow>()).Action.Id);
            Assert.Equal(Visibility.Visible, summary.Visibility);
            Assert.Equal(Strings.Lf("ActionList_OverviewCount", 1, 5), count.Text);
            main.UpdateLayout();
            var buttonBounds = showAll.TransformToAncestor(main).TransformBounds(new System.Windows.Rect(showAll.RenderSize));
            Assert.True(buttonBounds.Height > 0);
            Assert.InRange(buttonBounds.Bottom, 0, main.ActualHeight);
            Assert.Equal(Strings.Lf("ActionList_PanelCount", Strings.Get("Settings_Panel"), 4), folded.Header);
            Assert.False(folded.IsExpanded);
            Assert.Equal(new (string?, int)[] { ("tools", 3), ("text", 1), ("", 1) },
                groups.Items.Cast<ActionPanelGroupLink>().Select(group => (group.Filter.GroupId, group.Count)));

            grid.SelectedIndex = 0;
            showAll.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
            Assert.Equal(5, grid.Items.Count);
            Assert.Equal("d", ((ActionRow)grid.SelectedItem).Action.Id);

            entries.SelectedItem = overview;
            search.Text = "First";
            Assert.Equal("a", Assert.Single(grid.Items.Cast<ActionRow>()).Action.Id);
            search.Text = "Workflow";
            Assert.Equal("c", Assert.Single(grid.Items.Cast<ActionRow>()).Action.Id);
            search.Text = "No matching action";
            Assert.Equal(Strings.Lf("ActionList_OverviewCount", 0, 5), count.Text);
            showAll.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
            Assert.Equal(ActionListView.All, ((ActionEntryFilter)entries.SelectedItem).View);
            Assert.Equal(5, grid.Items.Count);
            Assert.Empty(search.Text);
            entries.SelectedItem = overview;
            Assert.Equal("d", Assert.Single(grid.Items.Cast<ActionRow>()).Action.Id);

            folded.IsExpanded = true;
            main.Dispatcher.Invoke(() => { }, DispatcherPriority.ContextIdle);
            main.UpdateLayout();
            Assert.True(folded.IsVisible);
            Assert.True(groups.IsVisible);
            var container = Assert.IsType<System.Windows.Controls.ContentPresenter>(groups.ItemContainerGenerator.ContainerFromIndex(1));
            var groupButton = Assert.IsType<System.Windows.Controls.Button>(System.Windows.Media.VisualTreeHelper.GetChild(container, 0));
            var label = Strings.Lf("ActionList_PanelCount", "Editor (notepad.exe) · Tools", 1);
            Assert.Equal(label, groupButton.Content);
            Assert.Contains(label, RenderedText(groupButton));
            groupButton.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
            Assert.Equal("text", ((ActionEntryFilter)entries.SelectedItem).GroupId);
            var panelAction = Assert.Single(grid.Items.Cast<ActionRow>());
            Assert.Equal("c", panelAction.Action.Id);
            Assert.Contains("Editor (notepad.exe) · Tools", panelAction.Usage);
            search.Text = "Second";
            Assert.Empty(grid.Items.Cast<ActionRow>());
            Assert.Equal(Visibility.Visible, ((FrameworkElement)main.FindName("ActionSearchEmpty")).Visibility);

            var tools = entries.Items.Cast<ActionEntryFilter>().Single(filter => filter.GroupId == "tools");
            entries.SelectedItem = tools;
            Assert.Equal("Second", search.Text);
            Assert.Empty(grid.Items.Cast<ActionRow>());
            var escape = new System.Windows.Input.KeyEventArgs(System.Windows.Input.Keyboard.PrimaryDevice,
                PresentationSource.FromVisual(search)!, 0, System.Windows.Input.Key.Escape)
                { RoutedEvent = System.Windows.Input.Keyboard.PreviewKeyDownEvent };
            search.RaiseEvent(escape);
            Assert.True(escape.Handled);
            Assert.Empty(search.Text);
            Assert.Equal(tools, entries.SelectedItem);
            Assert.Equal(new[] { "a", "c", "d" }, grid.Items.Cast<ActionRow>().Select(row => row.Action.Id));
            Assert.Equal(Visibility.Collapsed, ((FrameworkElement)main.FindName("ActionSearchEmpty")).Visibility);
            search.Text = "Second";

            var source = System.ComponentModel.DependencyPropertyDescriptor.FromProperty(
                System.Windows.Controls.ItemsControl.ItemsSourceProperty, typeof(DataGrid))!;
            int replacements = 0;
            EventHandler countReplacement = (_, _) => replacements++;
            source.AddValueChanged(grid, countReplacement);
            try { back.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent)); }
            finally { source.RemoveValueChanged(grid, countReplacement); }
            Assert.Equal(1, replacements);
            Assert.Equal("d", Assert.Single(grid.Items.Cast<ActionRow>()).Action.Id);
            Assert.Equal("", search.Text);
            Assert.Equal(overview, entries.SelectedItem);
            Assert.Equal(Strings.Lf("ActionList_OverviewCount", 1, 5), count.Text);
            Assert.Equal(Visibility.Visible, flowCalls.Visibility);
            flowCalls.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
            Assert.Equal(ActionListView.FlowCalls, ((ActionEntryFilter)entries.SelectedItem).View);
            Assert.Equal("e", Assert.Single(grid.Items.Cast<ActionRow>()).Action.Id);
            back.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
            search.Text = "Flow helper";
            Assert.Equal("e", Assert.Single(grid.Items.Cast<ActionRow>()).Action.Id);
            main.Close();
        });
    });

    private static IEnumerable<string> RenderedText(DependencyObject element)
    {
        if (element is System.Windows.Controls.TextBlock text && text.IsVisible) yield return text.Text;
        for (int i = 0; i < System.Windows.Media.VisualTreeHelper.GetChildrenCount(element); i++)
            foreach (string child in RenderedText(System.Windows.Media.VisualTreeHelper.GetChild(element, i)))
                yield return child;
    }

    [Theory]
    [InlineData(false, false)][InlineData(true, false)][InlineData(false, true)][InlineData(true, true)]
    public void Main_new_composite_refreshes_overview_or_reveals_the_saved_action_when_filtered(bool save, bool filtered)
    {
        string directory = Path.Combine(Path.GetTempPath(), "cw-main-create-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(directory);
        try { host.Invoke(() => {
            var path = Path.Combine(directory, ActionLibrary.FileName); var library = new ActionLibrary(path); var config = Config();
            MainWindow? main = null;
            main = new MainWindow(config, () => Assert.Fail("must not write the old root"), startupCatalog: () => library.ObserverSnapshot, saveStartup: library.Save,
                editAction: (id, seed) => {
                    var editor = new ActionLibraryWindow(library, _ => Assert.Fail("must not run while creating"), _ => null, id, seed: seed)
                        { Owner = main, ShowActivated = false };
                    if (editor.ShowDialog() == true) main!.SelectSavedAction(editor.ActionId);
                }) { AllowClose = true };
            library.Changed += () => main.RefreshActions();
            Drive(main, queue => {
                var grid = (DataGrid)main.FindName("GridGroup");
                var entries = (ComboBox)main.FindName("ActionEntries");
                var search = (TextBox)main.FindName("ActionSearch");
                var count = (System.Windows.Controls.TextBlock)main.FindName("ActionOverviewCount");
                var overview = entries.Items.Cast<ActionEntryFilter>().Single(filter => filter.View == ActionListView.Overview);
                entries.SelectedItem = overview;
                Assert.Equal(Strings.Lf("ActionList_OverviewCount", 0, 0), count.Text);
                if (filtered)
                {
                    entries.SelectedItem = entries.Items.Cast<ActionEntryFilter>().Single(filter => filter.Kind == ActionReferenceKind.Startup);
                    search.Text = "No matches";
                }
                queue(() => {
                    var body = Current<ActionProgramWindow>(); var step = ActionModules.Create("sys:openUrl"); step.Inputs["url"].Value = "https://example.com/created"; body.Program.Steps.Add(step);
                    queue(() => {
                        var editor = Current<ActionLibraryWindow>(); ((TextBox)editor.FindName("NameBox")).Text = "Created from main";
                        if (save) Invoke(editor, "SaveAction"); else editor.DialogResult = false;
                    });
                    Invoke(body, "SaveProgram");
                });
                Invoke(main, "GAdd_Click");
                Assert.Equal(save ? 1 : 0, grid.Items.Count);
                if (save)
                {
                    Assert.Equal(library.ObserverSnapshot.Actions.Single().Id, Assert.IsType<ActionRow>(grid.SelectedItem).Action.Id);
                    Assert.Equal(filtered ? ActionListView.All : ActionListView.Overview, ((ActionEntryFilter)entries.SelectedItem).View);
                    Assert.Empty(search.Text);
                }
                else if (filtered)
                {
                    Assert.Equal(ActionReferenceKind.Startup, ((ActionEntryFilter)entries.SelectedItem).Kind);
                    Assert.Equal("No matches", search.Text);
                }
                if (filtered && !save) search.Clear();
                entries.SelectedItem = overview;
                Assert.Equal(Strings.Lf("ActionList_OverviewCount", save ? 1 : 0, save ? 1 : 0), count.Text);
                main.Close();
            });
            var stored = new ActionLibrary(path).Document; Assert.Equal(save ? 1 : 0, stored.Actions.Count); if (save) Assert.Equal("Created from main", stored.Actions[0].Name); else Assert.False(File.Exists(path));
        }); }
        finally { Directory.Delete(directory, true); }
    }

    [Theory]
    [InlineData(false, false)][InlineData(true, false)][InlineData(false, true)][InlineData(true, true)]
    public void Main_rename_refreshes_the_selected_row_search_and_overview(bool save, bool searchActive)
    {
        string directory = Path.Combine(Path.GetTempPath(), "cw-main-edit-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try { host.Invoke(() => {
            var library = new ActionLibrary(Path.Combine(directory, ActionLibrary.FileName));
            var document = Sample();
            var call = ActionModules.Create("sys:runAction");
            call.Inputs["actionId"].Value = "Second";
            document.Actions.Add(new() { Id = "caller", Name = "Caller", Content = new ActionProgram { Steps = [call] } });
            library.Save(document);
            var action = library.ObserverSnapshot.Actions[1];
            MainWindow? main = null;
            main = new MainWindow(Config(), () => Assert.Fail("must not save settings"), startupCatalog: () => library.ObserverSnapshot, saveStartup: library.Save,
                editAction: (id, seed) => new ActionLibraryWindow(library, _ => Assert.Fail("must not run while editing"), _ => null, id, seed: seed)
                    { Owner = main, ShowActivated = false }.ShowDialog()) { AllowClose = true };
            library.Changed += () => main.RefreshActions();
            Drive(main, queue => {
                var grid = (DataGrid)main.FindName("GridGroup");
                var filters = (ComboBox)main.FindName("ActionEntries");
                var search = (TextBox)main.FindName("ActionSearch");
                var count = (System.Windows.Controls.TextBlock)main.FindName("ActionOverviewCount");
                var overview = filters.Items.OfType<ActionEntryFilter>().Single(filter => filter.View == ActionListView.Overview);
                if (searchActive)
                {
                    filters.SelectedItem = overview;
                    search.Text = "Second";
                    Assert.Equal(Strings.Lf("ActionList_OverviewCount", 1, 3), count.Text);
                }
                grid.SelectedItem = grid.Items.OfType<ActionRow>().Single(row => row.Action.Id == action.Id);
                queue(() => {
                    var editor = Current<ActionLibraryWindow>();
                    var name = (TextBox)editor.FindName("NameBox");
                    Assert.Equal(action.Name, name.Text);
                    Assert.Null(editor.FindName("ActionList"));
                    name.Text = "Edited from main";
                    if (save) Invoke(editor, "SaveAction"); else editor.DialogResult = false;
                });
                Invoke(main, "GEdit_Click");
                if (searchActive)
                {
                    Assert.Equal("Second", search.Text);
                    Assert.Equal(overview, filters.SelectedItem);
                    Assert.Equal(save ? 0 : 1, grid.Items.Count);
                    Assert.Equal(Strings.Lf("ActionList_OverviewCount", save ? 0 : 1, 3), count.Text);
                    Assert.Equal(save ? null : action.Id, (grid.SelectedItem as ActionRow)?.Action.Id);
                    search.Text = "Edited from main";
                    Assert.Equal(save ? action.Id : null, grid.Items.OfType<ActionRow>().SingleOrDefault()?.Action.Id);
                    search.Clear();
                    Assert.Equal(save ? 3 : 2, grid.Items.Count);
                    Assert.Equal(Strings.Lf("ActionList_OverviewCount", save ? 3 : 2, 3), count.Text);
                }
                else
                {
                    var selected = Assert.IsType<ActionRow>(grid.SelectedItem);
                    Assert.Equal(action.Id, selected.Action.Id);
                    Assert.Equal(save ? "Edited from main" : action.Name, selected.Name);
                }
                main.Close();
            });
            Assert.Equal(save ? "Edited from main" : action.Name, library.ObserverSnapshot.Resolve(action.Id).Name);
        }); }
        finally { Directory.Delete(directory, true); }
    }

    public static IEnumerable<object[]> EntryEditCases()
    {
        foreach (var kind in new[] { ActionReferenceKind.Startup, ActionReferenceKind.Panel, ActionReferenceKind.Hotkey, ActionReferenceKind.Gesture })
            foreach (bool hadEntry in new[] { false, true })
                foreach (bool save in new[] { false, true })
                    yield return [kind, hadEntry, save];
    }

    [Theory]
    [MemberData(nameof(EntryEditCases))]
    public void Main_refreshes_usage_and_overview_after_editing_an_entry(ActionReferenceKind kind, bool hadEntry, bool save)
    {
        string directory = Path.Combine(Path.GetTempPath(), "cw-main-edit-usage-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try { host.Invoke(() =>
        {
            var library = new ActionLibrary(Path.Combine(directory, ActionLibrary.FileName));
            var document = Sample();
            if (kind == ActionReferenceKind.Gesture) document.GestureShapes.Add(new() { Path = "R" });
            if (hadEntry)
                switch (kind)
                {
                    case ActionReferenceKind.Startup: document.StartupTriggers.Add(new() { ActionId = "b" }); break;
                    case ActionReferenceKind.Panel: document.PanelLocations.Add(new() { ActionId = "b" }); break;
                    case ActionReferenceKind.Hotkey: document.HotkeyTriggers.Add(new() { ActionId = "b", Hotkey = "Ctrl+Alt+F9" }); break;
                    case ActionReferenceKind.Gesture: document.GestureRules.Add(new() { ActionId = "b", ShapeId = document.GestureShapes[0].Id }); break;
                }
            library.Save(document);
            MainWindow? main = null;
            main = new MainWindow(Config(), () => Assert.Fail("must not save settings"), startupCatalog: () => library.ObserverSnapshot, saveStartup: library.Save,
                editAction: (id, seed) => new ActionLibraryWindow(library, _ => Assert.Fail("must not run while editing"), _ => null, id, seed: seed)
                    { Owner = main, ShowActivated = false }.ShowDialog()) { AllowClose = true };
            library.Changed += () => main.RefreshActions();
            Drive(main, queue =>
            {
                var grid = (DataGrid)main.FindName("GridGroup");
                var filters = (ComboBox)main.FindName("ActionEntries");
                var overview = filters.Items.OfType<ActionEntryFilter>().Single(filter => filter.View == ActionListView.Overview);
                ActionEntryFilter UsageFilter(string? groupId = null) => filters.Items.OfType<ActionEntryFilter>()
                    .Single(filter => filter.Kind == kind && filter.GroupId == groupId);
                bool filteringDefaultPanelGroup = hadEntry && kind == ActionReferenceKind.Panel;
                var initialFilter = hadEntry ? UsageFilter(filteringDefaultPanelGroup ? "" : null) : overview;
                var count = (System.Windows.Controls.TextBlock)main.FindName("ActionOverviewCount");
                filters.SelectedItem = initialFilter;
                grid.SelectedItem = grid.Items.OfType<ActionRow>().Single(row => row.Action.Id == "b");
                bool SavedHasEntry() => ActionReferenceIndex.EntriesOnly(library.ObserverSnapshot, []).ForEntries("b")
                    .Any(reference => reference.Kind == kind);
                queue(() =>
                {
                    var editor = Current<ActionLibraryWindow>();
                    var (open, add, remove, confirm) = kind switch
                    {
                        ActionReferenceKind.Panel => ("ManagePanel", "AddLocation", "DeleteLocation", "SavePanel"),
                        ActionReferenceKind.Hotkey => ("ManageHotkeys", "AddRule", "DeleteRule", "SaveRules"),
                        ActionReferenceKind.Gesture => ("ManageGestures", "AddRule", "DeleteRule", "SaveGestures"),
                        _ => ("ManageStartup", "AddStartup", "DeleteStartup", "SaveStartup")
                    };
                    queue(() =>
                    {
                        var entries = System.Windows.Application.Current.Windows.OfType<Window>().Single(window => window.Owner == editor);
                        Invoke(entries, hadEntry ? remove : add);
                        if (!hadEntry && entries is ActionHotkeysWindow)
                            WpfHost.TypeKeyCombo((TextBox)entries.FindName("HotkeyBox"), "Ctrl+Alt+F9");
                        if (!hadEntry && entries is ActionGesturesWindow gestures)
                        {
                            gestures.BeginRuleStroke(new(12, 12));
                            gestures.EndStroke(new(130, 12));
                            Assert.Equal("→", ((System.Windows.Controls.TextBlock)gestures.FindName("RuleArrows")).Text);
                        }
                        Invoke(entries, confirm);
                    });
                    Invoke(editor, open);
                    Assert.Equal(hadEntry, SavedHasEntry());
                    Assert.Contains(grid.Items.OfType<ActionRow>(), row => row.Action.Id == "b");
                    if (save) Invoke(editor, "SaveAction"); else editor.DialogResult = false;
                });
                Invoke(main, "GEdit_Click");
                bool hasEntry = hadEntry ^ save;
                bool fallsBackToAll = filteringDefaultPanelGroup && save;
                if (fallsBackToAll)
                    Assert.Equal(ActionListView.All, Assert.IsType<ActionEntryFilter>(filters.SelectedItem).View);
                else Assert.Equal(initialFilter, filters.SelectedItem);
                Assert.Equal(!save || fallsBackToAll, grid.Items.OfType<ActionRow>().Any(row => row.Action.Id == "b"));
                Assert.Equal(hasEntry, SavedHasEntry());

                var usage = UsageFilter();
                filters.SelectedItem = usage;
                Assert.Equal(hasEntry ? new[] { "b" } : [], grid.Items.OfType<ActionRow>().Select(row => row.Action.Id));
                if (hasEntry) Assert.Contains(usage.Name, Assert.IsType<ActionRow>(grid.Items[0]).Usage);
                filters.SelectedItem = overview;
                Assert.Equal(Strings.Lf("ActionList_OverviewCount", hasEntry ? 1 : 2, 2), count.Text);
                Assert.Equal(hasEntry ? new[] { "a" } : new[] { "a", "b" }, grid.Items.OfType<ActionRow>().Select(row => row.Action.Id));
                if (kind == ActionReferenceKind.Panel)
                {
                    var groups = (System.Windows.Controls.ItemsControl)main.FindName("ActionPanelGroups");
                    var expander = (System.Windows.Controls.Expander)main.FindName("ActionPanelGroupsExpander");
                    Assert.Equal(hasEntry ? Visibility.Visible : Visibility.Collapsed, expander.Visibility);
                    if (hasEntry)
                    {
                        var group = Assert.Single(groups.Items.OfType<ActionPanelGroupLink>());
                        Assert.Equal("", group.Filter.GroupId);
                        Assert.Equal(1, group.Count);
                        Assert.Equal(Strings.Lf("ActionList_PanelCount", Strings.Get("Settings_Panel"), 1), expander.Header);
                    }
                    else Assert.Empty(groups.Items);
                }
                main.Close();
            }, confirm: hadEntry ? true : null);
        }); }
        finally { Directory.Delete(directory, true); }
    }

    [Theory]
    [InlineData(false)][InlineData(true)]
    public void Main_unreferenced_delete_updates_overview_count_only_after_confirmation(bool yes) => host.Invoke(() =>
    {
        var config = Config(); var document = Sample(); int saves = 0;
        document.TrayActions.Add("a");
        var main = new MainWindow(config, () => Assert.Fail("old root save"), startupCatalog: () => document, saveStartup: d => { document = d; saves++; }) { AllowClose = true };
        Drive(main, _ => {
            var grid = (DataGrid)main.FindName("GridGroup");
            var entries = (ComboBox)main.FindName("ActionEntries");
            var count = (System.Windows.Controls.TextBlock)main.FindName("ActionOverviewCount");
            entries.SelectedItem = entries.Items.Cast<ActionEntryFilter>().Single(filter => filter.View == ActionListView.Overview);
            Assert.Equal("b", Assert.IsType<ActionRow>(Assert.Single(grid.Items)).Action.Id);
            Assert.Equal(Strings.Lf("ActionList_OverviewCount", 1, 2), count.Text);
            grid.SelectedIndex = 0;
            Invoke(main, "GDel_Click");
            Assert.Equal(yes ? 0 : 1, grid.Items.Count);
            Assert.Equal(Strings.Lf("ActionList_OverviewCount", yes ? 0 : 1, yes ? 1 : 2), count.Text);
            Invoke(main, "ViewAllActions_Click");
            Assert.Equal(yes ? 1 : 2, grid.Items.Count);
            Assert.Equal("a", Assert.IsType<ActionRow>(grid.Items[0]).Action.Id);
            main.Close();
        }, confirm: yes);
        Assert.Equal(yes ? 1 : 2, document.Actions.Count); Assert.Equal(yes ? 1 : 0, saves); });

    [Fact]
    public void Main_referenced_delete_shows_the_shared_reference_guard_and_does_not_cascade() => host.Invoke(() =>
    {
        var document = Sample(); document.TrayActions.Add("a"); int saves = 0;
        var main = new MainWindow(Config(), () => { }, startupCatalog: () => document, saveStartup: d => { document = d; saves++; }) { AllowClose = true };
        Drive(main, queue => {
            ((TextBox)main.FindName("ActionSearch")).Text = "First";
            ((DataGrid)main.FindName("GridGroup")).SelectedIndex = 0;
            queue(() => { var guard = Current<ActionReferencesWindow>(); Assert.Contains(Strings.Get("Ed_GroupShowInTray"), string.Join("\n", guard.ReferenceList.Items.Cast<object>())); guard.Close(); });
            Invoke(main, "GDel_Click"); main.Close();
        });
        Assert.Equal(2, document.Actions.Count); Assert.Single(document.TrayActions); Assert.Equal(0, saves);
    });

    [Fact]
    public void Saving_workflow_call_changes_updates_both_filters_and_overview() => host.Invoke(() =>
    {
        string directory = Path.Combine(Path.GetTempPath(), "cw-flow-filter-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            var library = new ActionLibrary(Path.Combine(directory, ActionLibrary.FileName));
            var document = Sample();
            document.Actions.Add(new() { Id = "caller", Name = "Caller", Content = new ActionProgram() });
            document.Actions.Add(new() { Id = "bound", Name = "Bound", Content = new UrlOperation { Url = "https://example.com/" } });
            document.TrayActions.Add("bound");
            library.Save(document);
            var main = new MainWindow(Config(), () => Assert.Fail("must not save settings"),
                startupCatalog: () => library.ObserverSnapshot, saveStartup: library.Save) { AllowClose = true };
            library.Changed += () => main.RefreshActions();
            Drive(main, queue =>
            {
                var grid = (DataGrid)main.FindName("GridGroup");
                var filters = (ComboBox)main.FindName("ActionEntries");
                var count = (System.Windows.Controls.TextBlock)main.FindName("ActionOverviewCount");
                var shortcut = (System.Windows.Controls.Button)main.FindName("FlowCallActions");
                var search = (TextBox)main.FindName("ActionSearch");
                ActionEntryFilter? Filter(ActionListView view) => filters.Items.OfType<ActionEntryFilter>().SingleOrDefault(item => item.View == view);
                void Select(ActionListView view) => filters.SelectedItem = Assert.IsType<ActionEntryFilter>(Filter(view));
                void AssertRows(params string[] ids) => Assert.Equal(ids, grid.Items.OfType<ActionRow>().Select(row => row.Action.Id));
                void AssertOverview(int visible, int called)
                {
                    Select(ActionListView.Overview);
                    Assert.Equal(Strings.Lf("ActionList_OverviewCount", visible, 4), count.Text);
                    Assert.Equal(called == 0 ? Visibility.Collapsed : Visibility.Visible, shortcut.Visibility);
                    Assert.Equal(Strings.Lf("ActionList_PanelCount", Strings.Get("ActionList_FlowCalls"), called), shortcut.Content);
                }
                void EditSteps(Action<List<ActionProgramStep>> change, bool save = true)
                {
                    var before = library.ObserverSnapshot;
                    var editor = new ActionLibraryWindow(library, _ => Assert.Fail("editing must not run actions"), _ => null, "caller")
                        { Owner = main, ShowActivated = false };
                    queue(() =>
                    {
                        queue(() =>
                        {
                            var body = Current<ActionProgramWindow>();
                            change(body.Program.Steps);
                            Invoke(body, "SaveProgram");
                        });
                        Invoke(editor, "EditProgram");
                        Assert.Same(before, library.ObserverSnapshot);
                        if (save) Invoke(editor, "SaveAction"); else editor.DialogResult = false;
                    });
                    Assert.Equal(save, editor.ShowDialog());
                }
                static ActionProgramStep StartAction(string target)
                {
                    var step = ActionModules.Create("sys:runAction");
                    step.Inputs["actionId"].Value = target;
                    return step;
                }

                AssertOverview(3, 0);
                EditSteps(steps => steps.Add(StartAction("a")), save: false);
                AssertOverview(3, 0);
                Assert.Null(Filter(ActionListView.FlowCalls));

                EditSteps(steps => steps.Add(StartAction("a")));
                AssertOverview(2, 1);
                AssertRows("b", "caller");
                Select(ActionListView.FlowCalls);
                AssertRows("a");
                EditSteps(steps => steps[0].Inputs["actionId"].Value = "Second");
                Assert.Equal(ActionListView.FlowCalls, Assert.IsType<ActionEntryFilter>(filters.SelectedItem).View);
                AssertRows("b");
                AssertOverview(2, 1);
                AssertRows("a", "caller");
                Select(ActionListView.Unbound);
                AssertRows("a", "b", "caller");
                var unbound = grid.Items.OfType<ActionRow>().ToDictionary(row => row.Action.Id);
                Assert.Empty(unbound["a"].Usage);
                Assert.Equal(Strings.Get("ActionList_FlowCalls"), unbound["b"].Usage);

                EditSteps(steps => steps.Add(StartAction("b")));
                AssertRows("a", "b", "caller");
                AssertOverview(2, 1);
                Select(ActionListView.FlowCalls);
                EditSteps(steps => steps.RemoveAt(0));
                AssertRows("b");
                search.Text = "Second";
                EditSteps(steps => steps.Clear());
                Assert.Null(Filter(ActionListView.FlowCalls));
                Assert.Equal(ActionListView.All, Assert.IsType<ActionEntryFilter>(filters.SelectedItem).View);
                Assert.Equal("Second", search.Text);
                AssertRows("b");
                search.Clear();
                AssertOverview(3, 0);
                AssertRows("a", "b", "caller");

                EditSteps(steps => steps.Add(StartAction("bound")));
                AssertOverview(3, 0);
                Assert.Null(Filter(ActionListView.FlowCalls));
                Select(ActionListView.Unbound);
                AssertRows("a", "b", "caller");
                main.Close();
            });
        }
        finally { Directory.Delete(directory, true); }
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Workflow_target_keeps_each_remaining_usage_until_its_last_entry_is_removed(bool reminderLast) => host.Invoke(() =>
    {
        string directory = Path.Combine(Path.GetTempPath(), "cw-mixed-entries-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            var library = new ActionLibrary(Path.Combine(directory, ActionLibrary.FileName));
            var document = Sample();
            document.Resolve("b").Content = new ActionProgram();
            var call = ActionModules.Create("sys:runAction");
            call.Inputs["actionId"].Value = "b";
            document.Actions.Add(new() { Id = "caller", Name = "Caller", Content = new ActionProgram { Steps = [call] } });
            document.PanelLocations.AddRange([new() { ActionId = "b" }, new() { ActionId = "b" }]);
            document.HotkeyTriggers.Add(new() { ActionId = "b", Hotkey = "Ctrl+Alt+F9" });
            document.GestureShapes.Add(new() { Path = "R" });
            document.GestureRules.Add(new() { ActionId = "b", ShapeId = document.GestureShapes[0].Id });
            document.StartupTriggers.Add(new() { ActionId = "b" });
            document.TrayActions.Add("b");
            library.Save(document);
            var config = Config();
            var reminder = new Reminder { LibraryAction = new() { ActionId = "b" } };
            config.Reminders.Add(reminder);
            var main = new MainWindow(config, () => { }, startupCatalog: () => library.ObserverSnapshot, saveStartup: library.Save)
                { AllowClose = true };
            library.Changed += () => main.RefreshActions();
            Drive(main, _ =>
            {
                var grid = (DataGrid)main.FindName("GridGroup");
                var filters = (ComboBox)main.FindName("ActionEntries");
                var count = (System.Windows.Controls.TextBlock)main.FindName("ActionOverviewCount");
                var shortcut = (System.Windows.Controls.Button)main.FindName("FlowCallActions");
                var overview = filters.Items.OfType<ActionEntryFilter>().Single(filter => filter.View == ActionListView.Overview);
                var unbound = filters.Items.OfType<ActionEntryFilter>().Single(filter => filter.View == ActionListView.Unbound);
                var kinds = new[] { ActionReferenceKind.Panel, ActionReferenceKind.Startup, ActionReferenceKind.Reminder,
                    ActionReferenceKind.Gesture, ActionReferenceKind.Hotkey, ActionReferenceKind.Tray };
                var remaining = kinds.ToHashSet();
                ActionEntryFilter UsageFilter(ActionReferenceKind kind) => filters.Items.OfType<ActionEntryFilter>()
                    .Single(filter => filter.Kind == kind && filter.GroupId == null);
                string[] Rows() => grid.Items.OfType<ActionRow>().Select(row => row.Action.Id).ToArray();
                void AssertViews(int visible)
                {
                    foreach (var kind in kinds)
                    {
                        filters.SelectedItem = UsageFilter(kind);
                        Assert.Equal(remaining.Contains(kind) ? new[] { "b" } : [], Rows());
                    }
                    bool onlyCalled = remaining.Count == 0;
                    filters.SelectedItem = unbound;
                    Assert.Equal(onlyCalled ? new[] { "a", "b", "caller" } : new[] { "a", "caller" }, Rows());
                    var flow = filters.Items.OfType<ActionEntryFilter>().SingleOrDefault(filter => filter.View == ActionListView.FlowCalls);
                    if (onlyCalled)
                    {
                        Assert.Equal(Strings.Get("ActionList_FlowCalls"), grid.Items.OfType<ActionRow>().Single(row => row.Action.Id == "b").Usage);
                        filters.SelectedItem = Assert.IsType<ActionEntryFilter>(flow);
                        Assert.Equal(new[] { "b" }, Rows());
                    }
                    else Assert.Null(flow);
                    filters.SelectedItem = overview;
                    Assert.Equal(visible, grid.Items.Count);
                    Assert.Equal(Strings.Lf("ActionList_OverviewCount", visible, 3), count.Text);
                    Assert.Equal(onlyCalled ? Visibility.Visible : Visibility.Collapsed, shortcut.Visibility);
                    Assert.Equal(Strings.Lf("ActionList_PanelCount", Strings.Get("ActionList_FlowCalls"), onlyCalled ? 1 : 0), shortcut.Content);
                }
                void Remove(ActionReferenceKind kind, Action remove, int visible)
                {
                    var filter = UsageFilter(kind);
                    filters.SelectedItem = filter;
                    remove();
                    Assert.Equal(filter, filters.SelectedItem);
                    Assert.Empty(Rows());
                    Assert.True(remaining.Remove(kind));
                    AssertViews(visible);
                }
                void UpdateLibrary(Action<ActionLibraryDocument> edit)
                {
                    var draft = library.Draft();
                    edit(draft);
                    library.Save(draft);
                }

                AssertViews(3);
                UpdateLibrary(draft => draft.PanelLocations.RemoveAt(0));
                AssertViews(3);
                Remove(ActionReferenceKind.Panel, () => UpdateLibrary(draft => draft.PanelLocations.Clear()), visible: 3);
                Remove(ActionReferenceKind.Startup, () => UpdateLibrary(draft => draft.StartupTriggers.Clear()), visible: 3);
                if (!reminderLast) Remove(ActionReferenceKind.Reminder, () => main.RemoveReminderRow(reminder), visible: 3);
                Remove(ActionReferenceKind.Gesture, () => UpdateLibrary(draft => draft.GestureRules.Clear()), visible: 3);
                Remove(ActionReferenceKind.Hotkey, () => UpdateLibrary(draft => draft.HotkeyTriggers.Clear()), visible: 3);
                Remove(ActionReferenceKind.Tray, () => Assert.IsType<ActionRow>(Assert.Single(grid.Items)).InTray = false, visible: 2);
                if (reminderLast) Remove(ActionReferenceKind.Reminder, () => main.RemoveReminderRow(reminder), visible: 2);
                Assert.Equal("b", Assert.Single(Assert.IsType<ActionProgram>(library.ObserverSnapshot.Resolve("caller").Content).Steps).Inputs["actionId"].Value);
                main.Close();
            });
        }
        finally { Directory.Delete(directory, true); }
    });

    [Fact]
    public void First_independent_entry_reclassifies_the_workflow_target_across_both_filters_and_overview() => host.Invoke(() =>
    {
        string directory = Path.Combine(Path.GetTempPath(), "cw-first-entry-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            var library = new ActionLibrary(Path.Combine(directory, ActionLibrary.FileName));
            var document = Sample();
            document.Resolve("b").Content = new ActionProgram();
            var call = ActionModules.Create("sys:runAction");
            call.Inputs["actionId"].Value = "b";
            document.Actions.Add(new() { Id = "caller", Name = "Caller", Content = new ActionProgram { Steps = [call] } });
            library.Save(document);
            var config = Config();
            var main = new MainWindow(config, () => { }, startupCatalog: () => library.ObserverSnapshot, saveStartup: library.Save)
                { AllowClose = true };
            library.Changed += () => main.RefreshActions();
            Drive(main, _ =>
            {
                var grid = (DataGrid)main.FindName("GridGroup");
                var filters = (ComboBox)main.FindName("ActionEntries");
                var count = (System.Windows.Controls.TextBlock)main.FindName("ActionOverviewCount");
                var shortcut = (System.Windows.Controls.Button)main.FindName("FlowCallActions");
                var overview = filters.Items.OfType<ActionEntryFilter>().Single(filter => filter.View == ActionListView.Overview);
                var unbound = filters.Items.OfType<ActionEntryFilter>().Single(filter => filter.View == ActionListView.Unbound);
                void Publish(Action<ActionLibraryDocument> change)
                {
                    var draft = library.Draft();
                    change(draft);
                    library.Save(draft);
                }
                ActionEntryFilter? FlowFilter() => filters.Items.OfType<ActionEntryFilter>().SingleOrDefault(filter => filter.View == ActionListView.FlowCalls);
                ActionRow TargetRow() => grid.Items.OfType<ActionRow>().Single(row => row.Action.Id == "b");
                void VerifyFirstEntry(ActionReferenceKind kind, Action add, Action remove, int expectedVisible)
                {
                    filters.SelectedItem = unbound;
                    Assert.Equal(Strings.Get("ActionList_FlowCalls"), TargetRow().Usage);
                    var activeView = kind switch
                    {
                        ActionReferenceKind.Reminder => ActionListView.Unbound,
                        ActionReferenceKind.Hotkey => ActionListView.Overview,
                        _ => ActionListView.FlowCalls
                    };
                    if (activeView == ActionListView.FlowCalls)
                    {
                        filters.SelectedItem = Assert.IsType<ActionEntryFilter>(FlowFilter());
                        Assert.Equal("b", Assert.IsType<ActionRow>(Assert.Single(grid.Items)).Action.Id);
                    }
                    if (activeView == ActionListView.Overview)
                    {
                        filters.SelectedItem = overview;
                        Assert.Equal(Strings.Lf("ActionList_OverviewCount", 2, 3), count.Text);
                    }
                    add();
                    Assert.Null(FlowFilter());
                    var expectedView = activeView == ActionListView.FlowCalls ? ActionListView.All : activeView;
                    Assert.Equal(expectedView, Assert.IsType<ActionEntryFilter>(filters.SelectedItem).View);
                    if (activeView == ActionListView.Unbound)
                        Assert.DoesNotContain(grid.Items.OfType<ActionRow>(), row => row.Action.Id == "b");
                    if (activeView == ActionListView.Overview)
                        Assert.Equal(Strings.Lf("ActionList_OverviewCount", expectedVisible, 3), count.Text);
                    filters.SelectedItem = filters.Items.OfType<ActionEntryFilter>()
                        .Single(filter => filter.Kind == kind && filter.GroupId == null);
                    var target = Assert.IsType<ActionRow>(Assert.Single(grid.Items));
                    Assert.Equal("b", target.Action.Id);
                    Assert.Contains(Assert.IsType<ActionEntryFilter>(filters.SelectedItem).Name, target.Usage);
                    filters.SelectedItem = unbound;
                    Assert.DoesNotContain(grid.Items.OfType<ActionRow>(), row => row.Action.Id == "b");
                    filters.SelectedItem = overview;
                    Assert.Equal(Strings.Lf("ActionList_OverviewCount", expectedVisible, 3), count.Text);
                    Assert.Equal(expectedVisible, grid.Items.Count);
                    Assert.Equal(Visibility.Collapsed, shortcut.Visibility);
                    remove();
                    Assert.NotNull(FlowFilter());
                    Assert.Equal(Strings.Lf("ActionList_OverviewCount", 2, 3), count.Text);
                    Assert.Equal(Strings.Lf("ActionList_PanelCount", Strings.Get("ActionList_FlowCalls"), 1), shortcut.Content);
                }

                VerifyFirstEntry(ActionReferenceKind.Panel,
                    () => Publish(draft => draft.PanelLocations.Add(new() { ActionId = "b" })),
                    () => Publish(draft => draft.PanelLocations.Clear()), expectedVisible: 2);
                VerifyFirstEntry(ActionReferenceKind.Startup,
                    () => Publish(draft => draft.StartupTriggers.Add(new() { ActionId = "b" })),
                    () => Publish(draft => draft.StartupTriggers.Clear()), expectedVisible: 2);
                var reminder = new Reminder { LibraryAction = new() { ActionId = "b" } };
                VerifyFirstEntry(ActionReferenceKind.Reminder, () => main.AddReminderRow(reminder),
                    () => main.RemoveReminderRow(reminder), expectedVisible: 2);
                VerifyFirstEntry(ActionReferenceKind.Hotkey,
                    () => Publish(draft => draft.HotkeyTriggers.Add(new() { ActionId = "b", Hotkey = "Ctrl+Alt+F9" })),
                    () => Publish(draft => draft.HotkeyTriggers.Clear()), expectedVisible: 3);
                VerifyFirstEntry(ActionReferenceKind.Gesture, () => Publish(draft =>
                {
                    var shape = new ActionGestureShape { Path = "R" };
                    draft.GestureShapes.Add(shape);
                    draft.GestureRules.Add(new() { ActionId = "b", ShapeId = shape.Id });
                }), () => Publish(draft => draft.GestureRules.Clear()), expectedVisible: 3);
                VerifyFirstEntry(ActionReferenceKind.Tray, () => TargetRow().InTray = true,
                    () => TargetRow().InTray = false, expectedVisible: 3);
                Assert.Equal("b", Assert.Single(Assert.IsType<ActionProgram>(library.ObserverSnapshot.Resolve("caller").Content).Steps).Inputs["actionId"].Value);
                main.Close();
            });
        }
        finally { Directory.Delete(directory, true); }
    });

    [Fact]
    public void Workflow_filter_stays_selected_when_a_target_gains_and_loses_its_only_entry() => host.Invoke(() =>
    {
        string directory = Path.Combine(Path.GetTempPath(), "cw-remaining-flow-targets-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            var library = new ActionLibrary(Path.Combine(directory, ActionLibrary.FileName));
            var document = Sample();
            document.Resolve("b").Content = new ActionProgram();
            document.Actions.Add(new() { Id = "c", Name = "Third", Content = new ActionProgram() });
            var caller = new ActionProgram();
            foreach (var id in new[] { "a", "b", "c" })
            {
                var call = ActionModules.Create("sys:runAction");
                call.Inputs["actionId"].Value = id;
                caller.Steps.Add(call);
            }
            document.Actions.Add(new() { Id = "caller", Name = "Caller", Content = caller });
            library.Save(document);
            var main = new MainWindow(Config(), () => { }, startupCatalog: () => library.ObserverSnapshot, saveStartup: library.Save)
                { AllowClose = true };
            library.Changed += () => main.RefreshActions();
            Drive(main, _ =>
            {
                var grid = (DataGrid)main.FindName("GridGroup");
                var filters = (ComboBox)main.FindName("ActionEntries");
                var count = (System.Windows.Controls.TextBlock)main.FindName("ActionOverviewCount");
                var shortcut = (System.Windows.Controls.Button)main.FindName("FlowCallActions");
                ActionEntryFilter Filter(ActionListView view) => filters.Items.OfType<ActionEntryFilter>().Single(filter => filter.View == view);
                string[] Rows() => grid.Items.OfType<ActionRow>().Select(row => row.Action.Id).ToArray();
                string FlowCount(int value) => Strings.Lf("ActionList_PanelCount", Strings.Get("ActionList_FlowCalls"), value);

                filters.SelectedItem = Filter(ActionListView.Overview);
                Assert.Equal(Strings.Lf("ActionList_OverviewCount", 1, 4), count.Text);
                Assert.Equal(FlowCount(3), shortcut.Content);
                filters.SelectedItem = Filter(ActionListView.FlowCalls);
                Assert.Equal(new[] { "a", "b", "c" }, Rows());

                grid.Items.OfType<ActionRow>().Single(row => row.Action.Id == "b").InTray = true;
                Assert.Equal(Filter(ActionListView.FlowCalls), filters.SelectedItem);
                Assert.Equal(new[] { "a", "c" }, Rows());
                Assert.Equal(FlowCount(2), shortcut.Content);

                filters.SelectedItem = Filter(ActionListView.Overview);
                Assert.Equal(Strings.Lf("ActionList_OverviewCount", 2, 4), count.Text);
                Assert.Equal(new[] { "b", "caller" }, Rows());
                Assert.Equal(Visibility.Visible, shortcut.Visibility);
                Assert.Equal(FlowCount(2), shortcut.Content);
                shortcut.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
                Assert.Equal(Filter(ActionListView.FlowCalls), filters.SelectedItem);
                Assert.Equal(new[] { "a", "c" }, Rows());

                var draft = library.Draft();
                Assert.True(draft.TrayActions.Remove("b"));
                library.Save(draft);
                Assert.Equal(Filter(ActionListView.FlowCalls), filters.SelectedItem);
                Assert.Equal(new[] { "a", "b", "c" }, Rows());
                Assert.Equal(FlowCount(3), shortcut.Content);

                filters.SelectedItem = Filter(ActionListView.Overview);
                Assert.Equal(Strings.Lf("ActionList_OverviewCount", 1, 4), count.Text);
                Assert.Equal(new[] { "caller" }, Rows());
                Assert.Equal(Visibility.Visible, shortcut.Visibility);
                Assert.Equal(FlowCount(3), shortcut.Content);
                main.Close();
            });
        }
        finally { Directory.Delete(directory, true); }
    });

    [Fact]
    public void Scheduled_task_edits_reclassify_both_actions_and_existing_references_keep_their_membership() => host.Invoke(() =>
    {
        var document = Sample();
        var config = Config();
        config.Reminders.Add(new() { Message = "Task", Trigger = "time", RecurType = "daily", Time = "09:00" });
        int saves = 0;
        var main = new MainWindow(config, () => saves++, startupCatalog: () => document) { AllowClose = true };
        Drive(main, queue =>
        {
            var grid = (DataGrid)main.FindName("GridGroup");
            var tasks = (DataGrid)main.FindName("GridRemind");
            var filters = (ComboBox)main.FindName("ActionEntries");
            var usage = filters.Items.OfType<ActionEntryFilter>().Single(filter => filter.Kind == ActionReferenceKind.Reminder);
            var overview = filters.Items.OfType<ActionEntryFilter>().Single(filter => filter.View == ActionListView.Overview);
            var count = (System.Windows.Controls.TextBlock)main.FindName("ActionOverviewCount");
            void EditTask(string? target, bool save = true)
            {
                tasks.SelectedIndex = 0;
                queue(() =>
                {
                    var editor = Current<ReminderEditorWindow>();
                    string mode = target == null ? "ActPopup" : "ActLibrary";
                    ((System.Windows.Controls.RadioButton)editor.FindName(mode)).IsChecked = true;
                    if (target != null) ((ComboBox)editor.FindName("LibraryActionPicker")).SelectedValue = target;
                    else editor.MsgBox.Text = "Check the task";
                    if (save) Invoke(editor, "Ok_Click"); else editor.DialogResult = false;
                });
                Invoke(main, "REdit_Click");
            }
            void AssertRows(params string[] ids) => Assert.Equal(ids, grid.Items.OfType<ActionRow>().Select(row => row.Action.Id));

            filters.SelectedItem = usage;
            AssertRows();
            EditTask("b");
            AssertRows("b");
            EditTask("a", save: false);
            AssertRows("b");

            var second = ConfigStore.DeepClone(config.Reminders[0]);
            second.Id = Guid.NewGuid().ToString();
            main.AddReminderRow(second);
            AssertRows("b");
            EditTask("a");
            AssertRows("a", "b");
            filters.SelectedItem = overview;
            AssertRows();
            Assert.Equal(Strings.Lf("ActionList_OverviewCount", 0, 2), count.Text);

            EditTask(null);
            AssertRows("a");
            Assert.Equal(Strings.Lf("ActionList_OverviewCount", 1, 2), count.Text);
            main.RemoveReminderRow(second);
            AssertRows("a", "b");
            Assert.Equal(Strings.Lf("ActionList_OverviewCount", 2, 2), count.Text);
            filters.SelectedItem = usage;
            AssertRows();
            Assert.Null(Assert.Single(config.Reminders).LibraryAction);
            Assert.Equal(5, saves);
            main.Close();
        });
    });

    [Fact]
    public void Confirming_task_deletion_after_its_automatic_removal_keeps_the_remaining_task_and_its_usage() => host.Invoke(() =>
    {
        var document = Sample();
        var config = Config();
        var temporary = new Reminder { Temporary = true, Message = "Temporary", LibraryAction = new() { ActionId = "a" } };
        var remaining = new Reminder { Message = "Keep", LibraryAction = new() { ActionId = "b" } };
        config.Reminders.AddRange([temporary, remaining]);
        int saves = 0;
        var main = new MainWindow(config, () => saves++, startupCatalog: () => document) { AllowClose = true };
        Drive(main, queue =>
        {
            var tasks = (DataGrid)main.FindName("GridRemind");
            var actions = (DataGrid)main.FindName("GridGroup");
            var filters = (ComboBox)main.FindName("ActionEntries");
            var count = (System.Windows.Controls.TextBlock)main.FindName("ActionOverviewCount");
            filters.SelectedItem = filters.Items.OfType<ActionEntryFilter>().Single(filter => filter.View == ActionListView.Overview);
            Assert.Equal(Strings.Lf("ActionList_OverviewCount", 0, 2), count.Text);
            tasks.SelectedIndex = 0;
            queue(() =>
            {
                main.RemoveReminderRow(temporary);
                tasks.SelectedIndex = 0;
            });
            Invoke(main, "RDel_Click");
            Assert.Same(remaining, Assert.Single(config.Reminders));
            Assert.Equal(1, saves);
            Assert.Equal(Strings.Lf("ActionList_OverviewCount", 1, 2), count.Text);
            filters.SelectedItem = filters.Items.OfType<ActionEntryFilter>().Single(filter => filter.Kind == ActionReferenceKind.Reminder);
            Assert.Equal("b", Assert.IsType<ActionRow>(Assert.Single(actions.Items)).Action.Id);
            main.Close();
        }, confirm: true);
    });

    [Theory]
    [InlineData(false, false)][InlineData(true, false)][InlineData(false, true)][InlineData(true, true)]
    public void Toggling_the_tray_entry_refreshes_both_views_and_restores_saved_state_on_failure(bool hadEntry, bool saveFails) => host.Invoke(() =>
    {
        var document = Sample();
        if (hadEntry) document.TrayActions.Add("b");
        int saveAttempts = 0;
        MainWindow? main = null;
        main = new MainWindow(Config(), () => { }, startupCatalog: () => document, saveStartup: draft =>
        {
            saveAttempts++;
            if (saveFails) throw new IOException("test write failure");
            document = draft;
            main!.RefreshActions();
        }) { AllowClose = true };
        Drive(main, _ =>
        {
            var grid = (DataGrid)main.FindName("GridGroup");
            var filters = (ComboBox)main.FindName("ActionEntries");
            var overview = filters.Items.OfType<ActionEntryFilter>().Single(filter => filter.View == ActionListView.Overview);
            var tray = filters.Items.OfType<ActionEntryFilter>().Single(filter => filter.Kind == ActionReferenceKind.Tray);
            var count = (System.Windows.Controls.TextBlock)main.FindName("ActionOverviewCount");
            filters.SelectedItem = hadEntry ? tray : overview;
            grid.Items.OfType<ActionRow>().Single(row => row.Action.Id == "b").InTray = !hadEntry;
            bool hasEntry = saveFails ? hadEntry : !hadEntry;
            Assert.Equal(hadEntry ? tray : overview, filters.SelectedItem);
            Assert.Equal(saveFails, grid.Items.OfType<ActionRow>().Any(row => row.Action.Id == "b"));
            Assert.Equal(1, saveAttempts);
            Assert.Equal(hasEntry, document.TrayActions.Contains("b"));
            Assert.Equal(2, document.Actions.Count);
            filters.SelectedItem = tray;
            Assert.Equal(hasEntry ? new[] { "b" } : [], grid.Items.OfType<ActionRow>().Select(row => row.Action.Id));
            filters.SelectedItem = overview;
            Assert.Equal(Strings.Lf("ActionList_OverviewCount", hasEntry ? 1 : 2, 2), count.Text);
            Invoke(main, "ViewAllActions_Click");
            Assert.Equal(hasEntry, grid.Items.OfType<ActionRow>().Single(row => row.Action.Id == "b").InTray);
            main.Close();
        }, confirm: saveFails ? true : null);
    });

    [Fact]
    public void Native_tray_items_keep_ids_and_dispatch_latest_definitions_then_reject_removed_entries() => host.Invoke(() =>
    {
        var document = Sample(); document.TrayActions.Add("a"); document.HotkeyTriggers.Add(new() { ActionId = "a", Hotkey = "Ctrl+Alt+F9" });
        var opened = new List<string>(); var failures = new List<string>(); using var menu = new Forms.ContextMenuStrip();
        TrayIcon.AddActionItems(menu, document, id => {
            try { var action = ActionTray.Resolve(document, id); Assert.True(new ActionRuntime().Run(action,
                new() { OpenUrl = opened.Add, Invocation = new(ActionEntrySource.Tray, id) }, document).Completed); }
            catch (Exception error) { failures.Add(error.Message); }
        });
        var item = Assert.IsType<Forms.ToolStripMenuItem>(menu.Items[1]); Assert.Contains("First", item.Text);
        Assert.Equal(PanelGlyph.ForKind("openUrl"), Assert.IsType<TrayMeta>(item.Tag).Glyph);
        var next = ConfigStore.DeepClone(document); next.Actions[0].Name = "Changed"; ((UrlOperation)next.Actions[0].Content).Url = "https://example.com/changed"; document = next;
        item.PerformClick(); Assert.Equal("https://example.com/changed", Assert.Single(opened));
        document.TrayActions.Clear(); item.PerformClick(); Assert.Single(opened); Assert.Equal(Strings.Get("Flow_EntryChanged"), Assert.Single(failures));
        Assert.Equal(2, document.Actions.Count); Assert.Single(document.HotkeyTriggers);
        using var refreshed = new Forms.ContextMenuStrip(); TrayIcon.AddActionItems(refreshed, document, _ => Assert.Fail("no tray entries")); Assert.Empty(refreshed.Items.Cast<Forms.ToolStripItem>());
    });
}
