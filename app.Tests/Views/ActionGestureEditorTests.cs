using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Threading;
using Clockwork.Core;
using Clockwork.I18n;
using Clockwork.Tests.Core;
using Clockwork.Views;
using TextBox = System.Windows.Controls.TextBox;
using CheckBox = System.Windows.Controls.CheckBox;
using ListBox = System.Windows.Controls.ListBox;
using ComboBox = System.Windows.Controls.ComboBox;
using TabControl = System.Windows.Controls.TabControl;
using Button = System.Windows.Controls.Button;
using MenuItem = System.Windows.Controls.MenuItem;

namespace Clockwork.Tests.Views;

[Collection("WPF")]
public class ActionGestureEditorTests(WpfHost host)
{
    private static IEnumerable<string> RenderedText(DependencyObject parent)
    {
        if (parent is System.Windows.Controls.TextBlock text) yield return text.Text;
        for (int i = 0; i < System.Windows.Media.VisualTreeHelper.GetChildrenCount(parent); i++)
            foreach (var value in RenderedText(System.Windows.Media.VisualTreeHelper.GetChild(parent, i))) yield return value;
    }
    private static T Field<T>(Window window, string name) => (T)window.FindName(name);
    private static void Invoke(Window window, string method) => window.GetType().GetMethod(method, BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(window, [window, new RoutedEventArgs()]);
    private static ActionGesturesWindow Editor(ActionLibraryDocument document) => new(document)
        { ShowActivated = false, WindowStartupLocation = WindowStartupLocation.Manual, Left = -10000 };
    private static void Drive(Window window, Action script)
    {
        Exception? failure = null;
        window.Dispatcher.BeginInvoke(() => { try { script(); } catch (Exception ex) { failure = ex; window.Close(); } }, DispatcherPriority.ApplicationIdle);
        Assert.True(window.ShowDialog()); Assert.Null(failure);
    }

    [Fact]
    public void Recording_a_private_rule_rebinds_only_that_rule_and_keeps_its_editable_operation() => host.Invoke(() =>
    {
        var original = ActionGestureTests.Sample();
        var rule = original.GestureRules[1];
        rule.Snapshot = original.Actions[1]; original.Actions.RemoveAt(1); rule.ActionId = "";
        var editor = Editor(original);
        Drive(editor, () =>
        {
            Field<ListBox>(editor, "RuleList").SelectedIndex = 1;
            editor.BeginRuleStroke(new(12, 12)); editor.EndStroke(new(12, 88));
            Assert.Equal("editor", Field<Button>(editor, "ChooseActionButton").Content);
            Exception? failure = null;
            editor.Dispatcher.BeginInvoke(() =>
            {
                var body = System.Windows.Application.Current.Windows.OfType<ActionLibraryWindow>().Single(w => w.Owner == editor);
                try
                {
                    Assert.Equal(Visibility.Collapsed, Field<System.Windows.Controls.TabItem>(body, "EntryPointsTab").Visibility);
                    Field<TextBox>(body, "NameBox").Text = "Edited gesture";
                    Invoke(body, "SaveAction");
                }
                catch (Exception error) { failure = error; body.Close(); }
            }, DispatcherPriority.ApplicationIdle);
            Invoke(editor, "EditDirectAction");
            Assert.Null(failure);
            Field<TextBox>(editor, "DelayBox").Text = "123";
            Field<TextBox>(editor, "AfterDelayBox").Text = "456";
            Invoke(editor, "SaveGestures");
        });
        var router = new ActionGestureRouter(editor.Document);
        Assert.Equal("global", router.Resolve("R", "notepad")!.Action!.Name);
        var selected = router.Resolve("D", "notepad")!;
        Assert.Equal(rule.Id, selected.Rule.Id);
        Assert.Equal(rule.Snapshot.Id, selected.Action!.Id);
        Assert.Equal("Edited gesture", selected.Action.Name);
        Assert.Equal(123, selected.Rule.DelayMs);
        Assert.Equal(456, selected.Rule.AfterDelayMs);
        Assert.Null(router.Resolve("D", "unrelated"));
        Assert.Single(editor.Document.Actions);
        Assert.Equal("editor", rule.Snapshot.Name);
    });

    [Fact]
    public void Rule_action_menu_saves_presets_inline_and_can_replace_them_with_a_shared_action() => host.Invoke(() =>
    {
        var original = new ActionLibraryDocument { Actions = ActionGestureTests.Sample().Actions };
        var editor = Editor(original);
        Drive(editor, () =>
        {
            Invoke(editor, "AddRule");
            editor.BeginRuleStroke(new(12, 12)); editor.EndStroke(new(120, 12));
            Assert.False(Field<System.Windows.Controls.Expander>(editor, "RuleAdvanced").IsExpanded);
            Field<TextBox>(editor, "ParameterBox").Text = "keep this";
            MenuItem Item(System.Windows.Controls.ItemsControl parent, string label) =>
                parent.Items.OfType<MenuItem>().Single(item => Equals(item.Header, label));
            void Choose(MenuItem item) => item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            var menu = editor.MakeRuleActionMenu()!;
            var custom = Item(Item(menu, Strings.Get("Startup_Direct")), Strings.Get("Kind_keys"));
            Assert.NotNull(custom);
            Choose(Item(menu, Strings.Get("Flow_OutputPaste")));
            Assert.Equal(Strings.Get("Flow_OutputPaste"), Field<Button>(editor, "ChooseActionButton").Content);
            Assert.Equal(Visibility.Visible, Field<Button>(editor, "EditActionButton").Visibility);

            Invoke(editor, "AddRule");
            editor.BeginRuleStroke(new(12, 12)); editor.EndStroke(new(12, 100));
            menu = editor.MakeRuleActionMenu()!;
            Choose(Item(menu, Strings.Get("Win_maximize")));
            menu = editor.MakeRuleActionMenu()!;
            Choose(Item(Item(menu, Strings.Get("Startup_Add")), original.Actions[0].Name));
            Assert.Equal(Visibility.Collapsed, Field<Button>(editor, "EditActionButton").Visibility);
            Invoke(editor, "SaveGestures");
        });

        var router = new ActionGestureRouter(editor.Document);
        var paste = router.Resolve("R", "other")!;
        Assert.Equal("Ctrl+V", Assert.IsType<KeysOperation>(paste.Action!.Content).Combo);
        Assert.Equal("keep this", paste.Rule.InputParameter);
        var shared = router.Resolve("D", "other")!;
        Assert.Null(shared.Rule.Snapshot);
        Assert.Equal(original.Actions[0].Id, shared.Action!.Id);
        Assert.Empty(original.GestureRules);
    });

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void New_gesture_composite_edits_steps_before_replacing_the_rule_target(bool save) => host.Invoke(() =>
    {
        var original = ActionGestureTests.Sample();
        var existing = original.GestureRules[0];
        var gestures = Editor(original);
        bool opened = false;
        var result = WpfHost.DriveModal(gestures, queue =>
        {
            Field<ListBox>(gestures, "RuleList").SelectedIndex = 0;
            var menu = gestures.MakeRuleActionMenu()!;
            var direct = menu.Items.OfType<MenuItem>().Single(item => Equals(item.Header, Strings.Get("Startup_Direct")));
            var create = direct.Items.OfType<MenuItem>().Single(item => Equals(item.Header, Strings.Get("Flow_Title")));
            queue(() =>
            {
                var editor = Assert.Single(gestures.OwnedWindows.OfType<ActionLibraryWindow>());
                var designer = editor.OwnedWindows.OfType<ActionProgramWindow>().SingleOrDefault(window => window.IsVisible);
                if (designer == null) { editor.Close(); return; }
                opened = true;
                if (!save) { designer.Close(); return; }
                designer.Program.Steps.Add(ActionModules.Create("sys:delay"));
                queue(() => Field<Button>(editor, "SaveLibraryButton").RaiseEvent(new RoutedEventArgs(Button.ClickEvent)));
                Field<Button>(designer, "SaveProgramButton").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            });
            create.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            Invoke(gestures, "SaveGestures");
        }, TimeSpan.FromSeconds(10));

        Assert.True(opened);
        Assert.True(result);
        var rule = gestures.Document.GestureRules.Single(rule => rule.Id == existing.Id);
        Assert.Equal(original.Actions.Count, gestures.Document.Actions.Count);
        Assert.Null(existing.Snapshot);
        if (!save) { Assert.Null(rule.Snapshot); Assert.Equal(existing.ActionId, rule.ActionId); return; }
        Assert.Empty(rule.ActionId);
        Assert.Equal("sys:delay", Assert.Single(Assert.IsType<ActionProgram>(rule.Snapshot!.Content).Steps).Module);
    });

    [Fact]
    public void Editor_uses_runtime_sensitivity_in_screen_pixels_for_each_stroke() => host.Invoke(() =>
    {
        var config = new RootConfig();
        var editor = new ActionGesturesWindow(new(), new(config, () => { }, () => GestureWatchState.Off, () => { }))
        {
            ShowActivated = false, WindowStartupLocation = WindowStartupLocation.Manual, Left = -10000
        };
        Drive(editor, () =>
        {
            Invoke(editor, "AddRule");
            var canvas = Field<FrameworkElement>(editor, "RuleCanvas");
            var start = canvas.PointToScreen(new(12, 12));
            int width = Clockwork.Native.Win32.PrimaryScreenWidth();
            int shortLeg = GestureGate.MinLegForScreen(width, "high");
            int longLeg = GestureGate.MinLegForScreen(width, "low");
            void Draw()
            {
                editor.BeginRuleStroke(canvas.PointFromScreen(start));
                editor.MoveStroke(canvas.PointFromScreen(new(start.X + longLeg, start.Y)));
                editor.EndStroke(canvas.PointFromScreen(new(start.X + longLeg, start.Y + shortLeg)));
            }
            config.Settings.GestureSensitivity = "low";
            Draw();
            Assert.Equal("→", Field<System.Windows.Controls.TextBlock>(editor, "RuleArrows").Text);
            config.Settings.GestureSensitivity = "high";
            Draw();
            Assert.Equal("→↓", Field<System.Windows.Controls.TextBlock>(editor, "RuleArrows").Text);
            editor.DialogResult = true;
        });
    });

    [Fact]
    public void Scene_and_block_labels_render_through_the_application_templates()
    {
        host.Invoke(() =>
        {
            var editor = Editor(ActionGestureTests.Sample());
            Drive(editor, () =>
            {
                Field<ListBox>(editor, "RuleList").SelectedIndex = 1;
                editor.UpdateLayout();
                Assert.Contains("editor", RenderedText(Field<Button>(editor, "ChooseActionButton")));
                Assert.Contains("Editor", RenderedText(Field<ComboBox>(editor, "ScenePicker")));
                Assert.Contains(Clockwork.I18n.Strings.Get("Flow_GestureBlocked"), RenderedText(Field<CheckBox>(editor, "BlockBox")));
                editor.DialogResult = true;
            });
        });
    }

    [Fact]
    public void Shared_shape_scene_and_block_edits_are_saved_as_independent_references()
    {
        host.Invoke(() =>
        {
            var original = ActionGestureTests.Sample(); var editor = Editor(original);
            Drive(editor, () =>
            {
                Field<ListBox>(editor, "RuleList").SelectedIndex = 1;
                Field<CheckBox>(editor, "BlockBox").IsChecked = true;
                Field<TextBox>(editor, "PathBox").Text = "↑↓";
                Field<TextBox>(editor, "SceneNameBox").Text = "Updated scene";
                Field<TextBox>(editor, "ProcessBox").Text = "NOTEPAD.EXE";
                Invoke(editor, "SaveGestures");
            });
            Assert.Equal("R", original.GestureShapes[0].Path); Assert.False(original.GestureRules[1].Blocked);
            Assert.Equal(original.GestureShapes[0].Id, editor.Document.GestureShapes[0].Id);
            Assert.Equal("UD", editor.Document.GestureShapes[0].Path); Assert.Equal("Updated scene", editor.Document.Scenes[0].Name);
            var router = new ActionGestureRouter(editor.Document);
            Assert.True(router.Resolve("UD", "notepad")!.Rule.Blocked); Assert.Equal("global", router.Resolve("UD", "other")!.Action!.Name);
            Assert.Equal("", editor.Document.GestureRules[1].ActionId); Assert.Equal("", editor.Document.GestureRules[1].InputParameter);
            Assert.Equal(0, editor.Document.GestureRules[1].DelayMs);
        });
    }

    [Fact]
    public void Creating_a_program_scene_shape_and_rule_survives_atomic_library_reload()
    {
        var directory = Path.Combine(Path.GetTempPath(), "cw-gesture-editor-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(directory);
        try
        {
            host.Invoke(() =>
            {
                var original = new ActionLibraryDocument { Actions = [ActionGestureTests.Sample().Actions[0]] }; var editor = Editor(original);
                Drive(editor, () =>
                {
                    Invoke(editor, "AddShape"); Invoke(editor, "AddScene");
                    Field<TextBox>(editor, "SceneNameBox").Text = "Editor"; Field<TextBox>(editor, "ProcessBox").Text = "notepad.exe";
                    Invoke(editor, "AddRule");
                    Assert.Equal(editor.Document.Scenes[0].Id, Field<ComboBox>(editor, "ScenePicker").SelectedValue);
                    editor.BeginRuleStroke(new(12, 12)); editor.EndStroke(new(130, 12));
                    var shared = editor.MakeRuleActionMenu()!.Items.OfType<MenuItem>().Last();
                    Assert.Single(shared.Items.OfType<MenuItem>()).RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                    Field<TextBox>(editor, "ParameterBox").Text = "  $= {literal}  "; Field<TextBox>(editor, "DelayBox").Text = "123";
                    Invoke(editor, "SaveGestures");
                });
                Assert.Empty(original.GestureRules); Assert.Empty(original.Scenes); Assert.Empty(original.GestureShapes);
                var path = Path.Combine(directory, ActionLibrary.FileName); new ActionLibrary(path).Save(editor.Document);
                var reloaded = new ActionLibrary(path).Document;
                var matched = new ActionGestureRouter(reloaded).Resolve("R", "notepad")!;
                Assert.Equal("  $= {literal}  ", matched.Rule.InputParameter); Assert.Equal(123, matched.Rule.DelayMs);
                Assert.Equal(editor.Document.GestureRules[0].Id, matched.Rule.Id);
            });
        }
        finally { Directory.Delete(directory, true); }
    }

    [Fact]
    public void Referenced_shape_deletion_shows_real_rules_and_keeps_the_definition()
    {
        host.Invoke(() =>
        {
            var original = ActionGestureTests.Sample(); var editor = Editor(original); Exception? failure = null;
            editor.Dispatcher.BeginInvoke(() =>
            {
                try
                {
                    editor.Dispatcher.BeginInvoke(() =>
                    {
                        var references = System.Windows.Application.Current.Windows.OfType<ActionReferencesWindow>().Single();
                        try { Assert.Contains(original.GestureRules[1].Id, string.Join("\n", references.ReferenceList.Items.Cast<object>())); }
                        catch (Exception ex) { failure = ex; }
                        finally { references.Close(); }
                    }, DispatcherPriority.ApplicationIdle);
                    Invoke(editor, "DeleteShape"); Assert.Single(editor.Document.GestureShapes); editor.DialogResult = false;
                }
                catch (Exception ex) { failure = ex; editor.Close(); }
            }, DispatcherPriority.ApplicationIdle);
            Assert.False(editor.ShowDialog()); Assert.Null(failure); Assert.Single(original.GestureShapes);
        });
    }

    [Fact]
    public void Invalid_shape_is_located_and_cancel_does_not_change_the_parent()
    {
        host.Invoke(() =>
        {
            var original = ActionGestureTests.Sample(); var editor = Editor(original); int warnings = 0;
            BrandDialog.Rehearse = dialog => { warnings++; Field<Button>(dialog, "OkBtn").RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); };
            Exception? failure = null;
            editor.Dispatcher.BeginInvoke(() =>
            {
                try
                {
                    Field<TextBox>(editor, "PathBox").Text = "??"; Invoke(editor, "SaveGestures");
                    Assert.Equal(1, warnings); Assert.Equal(1, Field<TabControl>(editor, "Tabs").SelectedIndex);
                    Assert.Equal("??", Field<TextBox>(editor, "PathBox").Text); editor.DialogResult = false;
                }
                catch (Exception ex) { failure = ex; editor.Close(); }
            }, DispatcherPriority.ApplicationIdle);
            try { Assert.False(editor.ShowDialog()); Assert.Null(failure); Assert.Equal("R", original.GestureShapes[0].Path); }
            finally { BrandDialog.Rehearse = null; editor.Close(); }
        });
    }

    [Fact]
    public void Nested_gesture_editing_does_not_publish_until_the_library_is_saved()
    {
        var directory = Path.Combine(Path.GetTempPath(), "cw-gesture-library-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(directory);
        try
        {
            host.Invoke(() =>
            {
                var path = Path.Combine(directory, ActionLibrary.FileName); var library = new ActionLibrary(path); var original = ActionGestureTests.Sample(); library.Save(original);
                var window = new ActionLibraryWindow(library, _ => { }, _ => null) { ShowActivated = false, WindowStartupLocation = WindowStartupLocation.Manual, Left = -10000 };
                Exception? failure = null;
                Drive(window, () =>
                {
                    window.Dispatcher.BeginInvoke(() =>
                    {
                        var nested = System.Windows.Application.Current.Windows.OfType<ActionGesturesWindow>().Single();
                        try { Field<TextBox>(nested, "PathBox").Text = "UD"; Invoke(nested, "SaveGestures"); }
                        catch (Exception ex) { failure = ex; nested.Close(); }
                    }, DispatcherPriority.ApplicationIdle);
                    Invoke(window, "ManageGestures"); Assert.Null(failure); Assert.Equal("R", library.Document.GestureShapes[0].Path);
                    Invoke(window, "SaveAction");
                });
                Assert.Equal("UD", new ActionLibrary(path).Document.GestureShapes[0].Path);
            });
        }
        finally { Directory.Delete(directory, true); }
    }

    [Fact]
    public void Canvas_records_the_release_point_without_publishing_or_changing_shared_ids()
    {
        host.Invoke(() => {
            var document = ActionGestureTests.Sample(); var editor = Editor(document);
            Drive(editor, () => {
                editor.BeginStroke(new(10, 10)); editor.MoveStroke(new(10, 25)); editor.EndStroke(new(10, 140));
                Assert.Equal("D", Field<TextBox>(editor, "PathBox").Text);
                Assert.NotNull(Field<System.Windows.Controls.ContentControl>(editor, "GestureShape").Content);
                Assert.Equal("R", document.GestureShapes[0].Path);
                Invoke(editor, "SaveGestures");
            });
            Assert.Equal(document.GestureShapes[0].Id, editor.Document.GestureShapes[0].Id);
            Assert.Equal(2, new ActionReferenceIndex(editor.Document).ForGestureShape(document.GestureShapes[0].Id).Count);
            Assert.Equal("editor", new ActionGestureRouter(editor.Document).Resolve("D", "notepad")!.Action!.Name);
        });
    }

    [Fact]
    public void Interrupted_and_duplicate_strokes_keep_the_previous_shape()
    {
        host.Invoke(() => {
            var document = ActionGestureTests.Sample(); document.GestureShapes.Add(new() { Path = "D" });
            var editor = Editor(document); int warnings = 0;
            BrandDialog.Rehearse = dialog => { warnings++; Field<Button>(dialog, "OkBtn").RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); };
            try {
                Drive(editor, () => {
                    editor.BeginStroke(new(10, 10)); editor.MoveStroke(new(10, 130)); editor.CancelStroke(); editor.EndStroke(new(10, 140));
                    Assert.Equal("R", Field<TextBox>(editor, "PathBox").Text);
                    editor.BeginStroke(new(10, 10)); editor.EndStroke(new(10, 140));
                    Assert.Equal(1, warnings); Assert.Equal("R", Field<TextBox>(editor, "PathBox").Text);
                    Invoke(editor, "SaveGestures");
                });
            } finally { BrandDialog.Rehearse = null; }
        });
    }

    [Fact]
    public void Short_window_keeps_the_recording_canvas_and_save_button_inside_the_visible_body()
    {
        host.Invoke(() => {
            var editor = new ActionGesturesWindow(ActionGestureTests.Sample(), new(new(), () => { }, () => GestureWatchState.Off, () => { }))
                { Width = 820, Height = 464, ShowActivated = false, WindowStartupLocation = WindowStartupLocation.Manual, Left = -10000 };
            Drive(editor, () => {
                Field<TabControl>(editor, "Tabs").SelectedIndex = 1; editor.UpdateLayout();
                editor.Dispatcher.Invoke(() => { }, DispatcherPriority.ContextIdle); editor.UpdateLayout();
                var scroll = Field<System.Windows.Controls.ScrollViewer>(editor, "ShapeScroll");
                var canvas = Field<System.Windows.Controls.Grid>(editor, "GestureCanvas");
                var bottom = canvas.TranslatePoint(new(0, canvas.ActualHeight), scroll);
                Assert.True(canvas.ActualHeight >= 40); Assert.True(bottom.Y <= scroll.ActualHeight + 1);
                var save = Field<Button>(editor, "SaveButton");
                Assert.True(save.TranslatePoint(new(0, save.ActualHeight), editor).Y <= editor.ActualHeight);
                editor.DialogResult = true;
            });
        });
    }

    [Fact]
    public void Rows_expose_readable_accessible_names_and_search_the_referenced_action()
    {
        host.Invoke(() => {
            var editor = Editor(ActionGestureTests.Sample());
            Drive(editor, () => {
                var list = Field<ListBox>(editor, "RuleList"); editor.UpdateLayout();
                var row = Assert.IsType<System.Windows.Controls.ListBoxItem>(list.ItemContainerGenerator.ContainerFromIndex(0));
                Assert.Contains("global", System.Windows.Automation.AutomationProperties.GetName(row));
                Assert.Contains("→", System.Windows.Automation.AutomationProperties.GetName(row));
                Assert.True(row.MinHeight >= 40);
                Field<TextBox>(editor, "SearchBox").Text = "editor";
                Assert.Single(list.Items.Cast<object>());
                Assert.Contains("editor", list.SelectedItem.ToString());
                Field<TextBox>(editor, "SearchBox").Text = "unmatched";
                Assert.Empty(list.Items.Cast<object>()); Assert.False(Field<FrameworkElement>(editor, "RuleEditor").IsEnabled);
                Field<TextBox>(editor, "SearchBox").Text = ""; Assert.Equal(2, list.Items.Count);
                editor.DialogResult = true;
            });
        });
    }

    [Fact]
    public void Master_switch_and_settings_commit_independently_of_cancelled_rules()
    {
        host.Invoke(() => {
            var config = new RootConfig(); config.Settings.GesturesEnabled = false;
            var document = ActionGestureTests.Sample(); int saves = 0;
            var editor = new ActionGesturesWindow(document, new(config, () => saves++, () => GestureWatchState.Off, () => Assert.Fail("no repair")))
                { ShowActivated = false, WindowStartupLocation = WindowStartupLocation.Manual, Left = -10000 };
            Exception? failure = null;
            editor.Dispatcher.BeginInvoke(() => {
                try {
                    Assert.Equal(0, saves); Field<System.Windows.Controls.Primitives.ToggleButton>(editor, "GesturesOnChk").IsChecked = true;
                    Assert.True(config.Settings.GesturesEnabled); Assert.Equal(1, saves);
                    Field<TextBox>(editor, "PathBox").Text = "D";
                    editor.Dispatcher.BeginInvoke(() => {
                        var settings = System.Windows.Application.Current.Windows.OfType<GestureSettingsWindow>().Single();
                        try {
                            var fade = Field<CheckBox>(settings, "FadeChk"); fade.IsChecked = !config.Settings.GestureTrailFade;
                            fade.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
                        }
                        catch (Exception error) { failure = error; }
                        finally { settings.Close(); }
                    }, DispatcherPriority.ApplicationIdle);
                    Invoke(editor, "SettingsClick"); Assert.Null(failure); Assert.True(saves > 1);
                    Assert.NotNull(Field<System.Windows.Controls.ContentControl>(editor, "GestureShape").Content);
                    editor.DialogResult = false;
                } catch (Exception error) { failure = error; editor.Close(); }
            }, DispatcherPriority.ApplicationIdle);
            Assert.False(editor.ShowDialog()); Assert.Null(failure);
            Assert.True(config.Settings.GesturesEnabled); Assert.Equal("R", document.GestureShapes[0].Path);
        });
    }

    [Fact]
    public void Watch_feedback_and_repair_follow_the_real_host_state()
    {
        host.Invoke(() => {
            var state = GestureWatchState.Off; int repairs = 0;
            var editor = new ActionGesturesWindow(ActionGestureTests.Sample(), new(new(), () => { }, () => state, () => repairs++))
                { ShowActivated = false, WindowStartupLocation = WindowStartupLocation.Manual, Left = -10000 };
            Drive(editor, () => {
                foreach (var next in Enum.GetValues<GestureWatchState>()) {
                    state = next;
                    editor.GetType().GetMethod("PaintWatchState", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(editor, null);
                    Assert.False(string.IsNullOrWhiteSpace(Field<System.Windows.Controls.TextBlock>(editor, "WatchState").Text));
                    bool trouble = state is GestureWatchState.Failed or GestureWatchState.Stale or GestureWatchState.Deaf or GestureWatchState.Blocked;
                    Assert.Equal(trouble ? Visibility.Visible : Visibility.Collapsed, Field<Button>(editor, "RehookBtn").Visibility);
                }
                Invoke(editor, "RehookClick"); Assert.Equal(1, repairs); editor.DialogResult = true;
            });
        });
    }

    [Fact]
    public void Main_manager_entry_leaves_gesture_preferences_with_the_manager()
    {
        host.Invoke(() => {
            var config = new RootConfig(); config.Settings.GesturesEnabled = false; int opens = 0, saves = 0;
            var main = new MainWindow(config, () => saves++, editGestures: () => { opens++; config.Settings.GesturesEnabled = true; }) { AllowClose = true };
            try {
                int initialSaves = saves; Invoke(main, "GestureManager_Click");
                Assert.Equal(1, opens); Assert.Null(main.FindName("GesturesEnabledChk"));
                Assert.Equal(initialSaves, saves);
                Invoke(main, "Settings_Changed");
                Assert.True(config.Settings.GesturesEnabled); Assert.Equal(initialSaves, saves);
            } finally { main.Close(); }
        });
    }

    [Fact]
    public void Failed_commit_keeps_the_draft_open_and_allows_retry()
    {
        host.Invoke(() => {
            int attempts = 0, warnings = 0; var original = ActionGestureTests.Sample(); ActionLibraryDocument? saved = null;
            var editor = new ActionGesturesWindow(original, commit: document => {
                if (++attempts == 1) throw new IOException("write failed"); saved = ConfigStore.DeepClone(document);
            }) { ShowActivated = false, WindowStartupLocation = WindowStartupLocation.Manual, Left = -10000 };
            BrandDialog.Rehearse = dialog => { warnings++; Field<Button>(dialog, "OkBtn").RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); };
            try {
                Drive(editor, () => {
                    Field<TextBox>(editor, "PathBox").Text = "D"; Invoke(editor, "SaveGestures");
                    Assert.True(editor.IsVisible); Assert.Null(saved); Assert.Equal("D", Field<TextBox>(editor, "PathBox").Text);
                    Assert.Equal("R", original.GestureShapes[0].Path); Invoke(editor, "SaveGestures");
                });
                Assert.Equal(1, warnings); Assert.Equal(2, attempts); Assert.Equal("D", saved!.GestureShapes[0].Path);
            } finally { BrandDialog.Rehearse = null; }
        });
    }

    [Fact]
    public void Invalid_filtered_rule_is_revealed_before_showing_the_error()
    {
        host.Invoke(() => {
            var editor = Editor(ActionGestureTests.Sample()); int warnings = 0; Exception? failure = null;
            BrandDialog.Rehearse = dialog => { warnings++; Field<Button>(dialog, "OkBtn").RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); };
            editor.Dispatcher.BeginInvoke(() => {
                try {
                    Field<ListBox>(editor, "RuleList").SelectedIndex = 1; Field<TextBox>(editor, "DelayBox").Text = "oops";
                    Field<TextBox>(editor, "SearchBox").Text = "global";
                    Assert.Single(Field<ListBox>(editor, "RuleList").Items.Cast<object>()); Invoke(editor, "SaveGestures");
                    Assert.Equal(1, warnings); Assert.Equal("", Field<TextBox>(editor, "SearchBox").Text);
                    Assert.Equal("oops", Field<TextBox>(editor, "DelayBox").Text); Assert.Equal(1, Field<ListBox>(editor, "RuleList").SelectedIndex);
                    editor.DialogResult = false;
                } catch (Exception error) { failure = error; editor.Close(); }
            }, DispatcherPriority.ApplicationIdle);
            try { Assert.False(editor.ShowDialog()); Assert.Null(failure); }
            finally { BrandDialog.Rehearse = null; editor.Close(); }
        });
    }

    [Fact]
    public void Standalone_manager_saves_rules_atomically_and_cancel_does_not_publish()
    {
        var directory = Path.Combine(Path.GetTempPath(), "cw-gesture-direct-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(directory);
        try {
            host.Invoke(() => {
                var path = Path.Combine(directory, ActionLibrary.FileName); var library = new ActionLibrary(path); library.Save(ActionGestureTests.Sample());
                var owner = new Window { ShowActivated = false, Left = -10000 }; owner.Show();
                int changes = 0; library.Changed += () => changes++;
                try {
                    foreach (bool save in new[] { false, true }) {
                        Exception? failure = null;
                        owner.Dispatcher.BeginInvoke(() => {
                            var editor = System.Windows.Application.Current.Windows.OfType<ActionGesturesWindow>().Single();
                            try {
                                Assert.Same(owner, editor.Owner); Field<TextBox>(editor, "PathBox").Text = "D";
                                if (save) Invoke(editor, "SaveGestures"); else editor.DialogResult = false;
                            } catch (Exception error) { failure = error; editor.Close(); }
                        }, DispatcherPriority.ApplicationIdle);
                        Assert.Equal(save, ActionGestureEditing.Edit(owner, library)); Assert.Null(failure);
                        Assert.Equal(save ? "D" : "R", new ActionLibrary(path).Document.GestureShapes[0].Path);
                        Assert.Equal(save ? 1 : 0, changes);
                    }
                } finally { owner.Close(); }
            });
        } finally { Directory.Delete(directory, true); }
    }

    [Fact]
    public void Standalone_manager_does_not_overwrite_a_save_made_during_its_modal_session()
    {
        var directory = Path.Combine(Path.GetTempPath(), "cw-gesture-concurrent-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(directory);
        try {
            host.Invoke(() => {
                var path = Path.Combine(directory, ActionLibrary.FileName); var library = new ActionLibrary(path); library.Save(ActionGestureTests.Sample());
                var owner = new Window { ShowActivated = false, Left = -10000 }; owner.Show(); int warnings = 0; Exception? failure = null;
                BrandDialog.Rehearse = dialog => { warnings++; Field<Button>(dialog, "OkBtn").RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); };
                try {
                    owner.Dispatcher.BeginInvoke(() => {
                        var editor = System.Windows.Application.Current.Windows.OfType<ActionGesturesWindow>().Single();
                        try {
                            var current = library.Draft(); current.Actions[0].Name = "Saved elsewhere"; library.Save(current);
                            Field<TextBox>(editor, "PathBox").Text = "D"; Invoke(editor, "SaveGestures");
                            Assert.True(editor.IsVisible); Assert.Equal("D", Field<TextBox>(editor, "PathBox").Text); editor.DialogResult = false;
                        } catch (Exception error) { failure = error; editor.Close(); }
                    }, DispatcherPriority.ApplicationIdle);
                    Assert.False(ActionGestureEditing.Edit(owner, library)); Assert.Null(failure); Assert.Equal(1, warnings);
                    Assert.Equal("R", library.Document.GestureShapes[0].Path); Assert.Equal("Saved elsewhere", new ActionLibrary(path).Document.Actions[0].Name);
                } finally { BrandDialog.Rehearse = null; owner.Close(); }
            });
        } finally { Directory.Delete(directory, true); }
    }
}
