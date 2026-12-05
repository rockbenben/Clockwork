using System.Reflection;
using System.IO;
using System.Windows.Input;
using System.Windows;
using System.Windows.Threading;
using Clockwork.Core;
using Clockwork.Tests.Core;
using Clockwork.Views;
using ComboBox = System.Windows.Controls.ComboBox;
using CheckBox = System.Windows.Controls.CheckBox;
using TextBox = System.Windows.Controls.TextBox;
using ListBox = System.Windows.Controls.ListBox;

namespace Clockwork.Tests.Views;

[Collection("WPF")]
public class ActionHotkeyEditorTests(WpfHost host)
{
    private static void Invoke(object window, string method) => window.GetType().GetMethod(method, BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(window, [window, new RoutedEventArgs()]);
    [Fact]
    public void Rules_save_scene_scope_enabled_state_and_raw_parameters_without_mutating_the_source_draft() => host.Invoke(() =>
    {
        var document = ActionHotkeyTests.Sample();
        var checkedHotkeys = new List<string>();
        var window = new ActionHotkeysWindow(document, key => { checkedHotkeys.Add(key); return null; }) { ShowActivated = false, WindowStartupLocation = WindowStartupLocation.Manual, Left = -10000, Top = -10000 };
        Exception? failure = null;
        window.Dispatcher.BeginInvoke(() => {
            try {
                Assert.Single(((ListBox)window.FindName("RuleList")).Items);
                ((ComboBox)window.FindName("SceneFilter")).SelectedValue = document.Scenes[0].Id;
                Assert.Single(((ListBox)window.FindName("RuleList")).Items);
                ((TextBox)window.FindName("ParameterBox")).Text = "$=raw input";
                ((CheckBox)window.FindName("EnabledBox")).IsChecked = false;
                Invoke(window, "SaveRules");
            } catch (Exception error) { failure = error; window.Close(); }
        }, DispatcherPriority.ApplicationIdle);
        try {
            Assert.True(window.ShowDialog()); Assert.Null(failure);
            var saved = window.Document.HotkeyTriggers.Single(t => t.SceneId.Length > 0);
            Assert.Equal("$=raw input", saved.InputParameter); Assert.False(saved.Enabled);
            Assert.Equal(document.HotkeyTriggers[1].Id, saved.Id);
            Assert.Equal("local", document.HotkeyTriggers[1].InputParameter); Assert.True(document.HotkeyTriggers[1].Enabled);
            Assert.Empty(ActionHotkeyRouter.Resolve(window.Document, "notepad"));
            Assert.Equal(document.HotkeyTriggers[0].Hotkey, Assert.Single(checkedHotkeys));
        } finally { window.Close(); }
    });

    [Fact]
    public void Choosing_a_held_shortcut_saves_the_binding_without_pressing_the_keys() => host.Invoke(() => {
        var directory = Directory.CreateTempSubdirectory("cw-picked-hotkey-");
        try {
            var library = new ActionLibrary(Path.Combine(directory.FullName, ActionLibrary.FileName));
            var editor = new ActionHotkeysWindow(library.Document, _ => null, save: doc => library.Save(doc));
            Assert.True(WpfHost.DriveModal(editor, queue => {
                BindFile(editor, Path.Combine(directory.FullName, "notes.txt"), false);
                Assert.True(editor.HotkeyBox.IsKeyboardFocused);
                void Choose(Action<ActionHotkeyPickerWindow> edit) {
                    queue(() => edit(Assert.Single(editor.OwnedWindows.OfType<ActionHotkeyPickerWindow>())));
                    editor.PickKeysButton.Focus();
                    editor.PickKeysButton.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
                }
                Choose(p => {
                    p.PrefixKey.SelectedValue = (uint)System.Windows.Forms.Keys.F1;
                    p.ListButton.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
                    Assert.True(p.MainKey.IsDropDownOpen);
                    p.MainKey.SelectedValue = (uint)System.Windows.Forms.Keys.F1;
                    p.MainKey.IsDropDownOpen = false;
                    Assert.Equal(Visibility.Collapsed, p.MainKey.Visibility);
                    Invoke(p, "Accept");
                    Assert.NotEmpty(p.ErrorText.Text);
                    p.ListButton.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
                    p.MainKey.SelectedValue = (uint)System.Windows.Forms.Keys.D1;
                    p.MainKey.IsDropDownOpen = false;
                    Assert.Equal("1", p.MainKeyCapture.Text);
                    Invoke(p, "Accept");
                });
                Assert.Equal("F1+1", editor.HotkeyBox.Text);
                Choose(p => {
                    Assert.Equal((uint)System.Windows.Forms.Keys.F1, p.PrefixKey.SelectedValue);
                    Assert.Equal((uint)System.Windows.Forms.Keys.D1, p.MainKey.SelectedValue);
                    p.AltBox.IsChecked = true;
                    p.MainKey.SelectedValue = (uint)System.Windows.Forms.Keys.NumPad1;
                    p.DialogResult = false;
                });
                Assert.Equal("F1+1", editor.HotkeyBox.Text);
                Invoke(editor, "SaveRules");
            }, TimeSpan.FromSeconds(8)));
            var saved = new ActionLibrary(Path.Combine(directory.FullName, ActionLibrary.FileName)).Document;
            var target = Assert.Single(ActionHotkeyRouter.Resolve(saved, "")[ActionHotkeyChord.Parse("F1+1")!.Value]);
            Assert.Equal(Path.Combine(directory.FullName, "notes.txt"), Assert.IsType<OpenFileOperation>(target.Action.Content).Target);
        } finally { directory.Delete(true); }
    });

    [Theory]
    [InlineData(Key.D1, "F2+Ctrl+1")]
    [InlineData(Key.NumPad1, "F2+Ctrl+NumPad1")]
    [InlineData(Key.F1, "F2+Ctrl+F1")]
    [InlineData(Key.Enter, "F2+Ctrl+Enter")]
    public void Picking_a_prefix_and_modifier_only_requires_pressing_the_main_key(Key key, string expected) => host.Invoke(() => {
        var picker = new ActionHotkeyPickerWindow("");
        Assert.True(WpfHost.DriveModal(picker, _ => {
            picker.PrefixKey.SelectedValue = (uint)System.Windows.Forms.Keys.F2;
            picker.CtrlBox.IsChecked = true;
            Press(picker.MainKeyCapture, key);
            Assert.True(picker.CtrlBox.IsChecked);
            Assert.Equal((uint)KeyInterop.VirtualKeyFromKey(key), picker.MainKey.SelectedValue);
            Assert.False(picker.MainKey.IsDropDownOpen);
            Invoke(picker, "Accept");
        }, TimeSpan.FromSeconds(6)));
        Assert.Equal(expected, picker.Shortcut);
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Creating_a_URL_binding_can_append_a_folder_and_optionally_share_the_sequence(bool share) => host.Invoke(() => {
        var root = Directory.CreateTempSubdirectory("cw-hotkey-steps-");
        try {
            var library = new ActionLibrary(Path.Combine(root.FullName, ActionLibrary.FileName));
            var editor = new ActionHotkeysWindow(library.Document, _ => null, save: library.Save);
            void Click(System.Windows.Controls.Button button) => button.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
            Assert.True(WpfHost.DriveModal(editor, queue => {
                queue(() => {
                    var steps = Assert.Single(editor.OwnedWindows.OfType<HotkeyStepsWindow>());
                    void Target(int row, string value) {
                        var control = steps.StepsEditor.Steps;
                        control.UpdateLayout();
                        var item = (System.Windows.Controls.ContentPresenter)control.ItemContainerGenerator.ContainerFromIndex(row);
                        ((TextBox)item.ContentTemplate.FindName("TargetBox", item)).Text = value;
                    }
                    Target(0, "example.org/work");
                    Click(steps.StepsEditor.AddFolder);
                    Target(1, root.FullName);
                    Click(steps.ApplyButton);
                });
                WpfHost.ChooseMenu(editor.OtherButton, Clockwork.I18n.Strings.Get("Ed_Url"));
                Assert.NotNull(Assert.Single(editor.Document.HotkeyTriggers).Snapshot);
                WpfHost.TypeKeyCombo(editor.HotkeyBox, "F3+W");
                if (share) Click(editor.PromoteButton);
                Click(editor.SaveButton);
            }, TimeSpan.FromSeconds(10)));
            var saved = new ActionLibrary(Path.Combine(root.FullName, ActionLibrary.FileName)).Document;
            var selected = Assert.Single(ActionHotkeyRouter.Resolve(saved, "").Single().Value);
            Assert.Equal(share, saved.Actions.Count == 1);
            Assert.Equal(!share, selected.Trigger.Snapshot != null);
            var calls = new List<string>();
            var result = new ActionRuntime().Run(selected.Action, new() {
                OpenUrl = calls.Add, Launch = (request, _) => calls.Add(request.Target)
            }, selected.Document);
            Assert.True(result.Completed, result.Failure?.Error);
            Assert.Equal(new[] { "https://example.org/work", root.FullName }, calls);
        } finally { root.Delete(true); }
    });

    private static void BindFile(ActionHotkeysWindow window, string path, bool program)
    {
        LaunchOperation operation = program ? new StartProgramOperation() : new OpenFileOperation();
        operation.Target = path;
        window.BindPrivate(new() { Name = Path.GetFileName(path), Content = operation });
    }

    private static void Press(TextBox box, Key key)
    {
        box.Focus();
        Assert.True(box.IsKeyboardFocused);
        foreach (var edge in new[] { Keyboard.PreviewKeyDownEvent, Keyboard.PreviewKeyUpEvent })
            box.RaiseEvent(new System.Windows.Input.KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(box)!, 0, key) { RoutedEvent = edge });
    }

    [Fact]
    public void Filtering_a_prefix_counts_only_its_scene_and_keeps_new_and_edited_bindings_selected() => host.Invoke(() => {
        var doc = ActionHotkeyTests.Sample();
        var action = doc.Actions[0];
        var scene = doc.Scenes[0].Id;
        doc.HotkeyTriggers = new[] { "F1+1", "F10+1", "F2+1", "F2+2", "Ctrl+F2" }
            .Select(key => new ActionHotkeyTrigger { ActionId = action.Id, Hotkey = key }).ToList();
        doc.HotkeyTriggers.Add(new() { ActionId = action.Id, Hotkey = "F2+7", SceneId = scene });
        var window = new ActionHotkeysWindow(doc, _ => null);
        Assert.True(WpfHost.DriveModal(window, _ => {
            int f2 = (int)System.Windows.Forms.Keys.F2, f10 = (int)System.Windows.Forms.Keys.F10;
            var groups = window.PrefixFilter.Items.Cast<object>().Select(item => item.ToString()).ToArray();
            Assert.Equal(new[] { "F1 · 1", "F2 · 2", "F10 · 1" }, groups.Where(item => item!.StartsWith("F")));
            window.PrefixFilter.SelectedValue = f2;
            Assert.Equal(2, window.RuleList.Items.Count);
            window.RuleSearch.Text = "F2+2";
            Assert.Single(window.RuleList.Items);
            BindFile(window, @"C:\work\group.txt", false);
            Assert.Equal("", window.RuleSearch.Text);
            Press(window.HotkeyBox, Key.D3);
            Assert.Equal("F2+3", window.HotkeyBox.Text);
            Assert.Equal(f2, window.PrefixFilter.SelectedValue);
            Assert.Equal(3, window.RuleList.Items.Count);
            var added = window.Document.HotkeyTriggers.Last();
            WpfHost.TypeKeyCombo(window.HotkeyBox, "F10+3");
            Assert.Equal(f10, window.PrefixFilter.SelectedValue);
            Assert.Equal(2, window.RuleList.Items.Count);
            Assert.StartsWith("F10+3", window.RuleList.SelectedItem!.ToString());
            Assert.Equal("F10+3", added.Hotkey);
            window.SceneFilter.SelectedValue = scene;
            Assert.Single(window.RuleList.Items);
            Assert.StartsWith("F2+7", window.RuleList.SelectedItem!.ToString());
            Invoke(window, "SaveRules");
        }, TimeSpan.FromSeconds(8)));
        Assert.Equal(6, doc.HotkeyTriggers.Count);
        Assert.Equal("F10+1", window.Document.HotkeyTriggers[1].Hotkey);
    });

    [Theory]
    [InlineData("CapsLock+Ctrl+Shift+NumPad1")]
    [InlineData("Alt+Oem3")]
    [InlineData("F24+Enter")]
    public void Picker_preserves_modifiers_prefix_and_exact_main_key(string original) => host.Invoke(() => {
        var picker = new ActionHotkeyPickerWindow(original);
        Assert.True(WpfHost.DriveModal(picker, _ => Invoke(picker, "Accept"), TimeSpan.FromSeconds(6)));
        Assert.Equal(ActionHotkeyChord.Parse(original), ActionHotkeyChord.Parse(picker.Shortcut));
    });

    [Fact]
    public void Searching_for_a_shortcut_edits_only_its_binding_and_reveals_hidden_validation_errors() => host.Invoke(() => {
        var a = new ActionDefinition { Name = "Editor", Content = new OpenFileOperation { Target = @"C:\work\a.txt" } };
        var b = new ActionDefinition { Name = "Text tools", Content = new OpenFileOperation { Target = @"C:\work\b.txt" } };
        var original = new ActionLibraryDocument { Actions = [a, b], HotkeyTriggers = [
            new() { ActionId = a.Id, Hotkey = "F3+2" }, new() { ActionId = b.Id, Hotkey = "F2+1" }] };
        var editor = new ActionHotkeysWindow(original, _ => null);
        Assert.True(WpfHost.DriveModal(editor, _ => {
            editor.RuleSearch.Text = "f2+1";
            Assert.Single(editor.RuleList.Items);
            Assert.Equal(b.Id, editor.ActionPicker.SelectedValue);
            editor.ParameterBox.Text = "only B";
            editor.RuleSearch.Text = "missing";
            Assert.Empty(editor.RuleList.Items);
            Assert.Equal(Visibility.Visible, editor.EmptyHint.Visibility);
            editor.RuleSearch.Text = "text tools";
            Assert.Equal("only B", editor.ParameterBox.Text);
            editor.Document.HotkeyTriggers[0].Hotkey = "";
            Invoke(editor, "SaveRules");
            Assert.Equal("", editor.RuleSearch.Text);
            Assert.Equal(a.Id, editor.ActionPicker.SelectedValue);
            Assert.NotEmpty(editor.HotkeyError.Text);
            WpfHost.TypeKeyCombo(editor.HotkeyBox, "F3+2");
            Invoke(editor, "SaveRules");
        }, TimeSpan.FromSeconds(8)));
        Assert.Equal("", editor.Document.HotkeyTriggers[0].InputParameter);
        Assert.Equal("only B", editor.Document.HotkeyTriggers[1].InputParameter);
        Assert.Equal("", original.HotkeyTriggers[1].InputParameter);
    });

    [Fact]
    public void Cancelling_rule_edits_preserves_the_input_document_and_failure_status_is_read_only() => host.Invoke(() =>
    {
        var document = ActionHotkeyTests.Sample(); int refreshes = 0;
        var window = new ActionHotkeysWindow(document, _ => null, () => new Dictionary<ActionHotkeyChord, bool> { [ActionHotkeyChord.Parse("Ctrl+Alt+F9")!.Value] = true }, () => refreshes++);
        try {
            Assert.NotEmpty(((System.Windows.Controls.TextBlock)window.FindName("StatusText")).Text);
            ((TextBox)window.FindName("ParameterBox")).Text = "unsaved"; Invoke(window, "RefreshStatus");
            Assert.Equal(1, refreshes); Assert.Equal("global", document.HotkeyTriggers[0].InputParameter);
            Assert.Equal("unsaved", window.Document.HotkeyTriggers[0].InputParameter);
        } finally { window.Close(); }
    });

    [Theory]
    [InlineData(false)][InlineData(true)]
    public void Picking_a_target_and_recording_F2_plus_1_runs_the_saved_file_or_program(bool program) => host.Invoke(() => {
        string folder = Directory.CreateTempSubdirectory("cw-prefix-").FullName;
        try {
            string target = Path.Combine(folder, program ? "demo.exe" : "notes.txt"); File.WriteAllText(target, "");
            string path = Path.Combine(folder, ActionLibrary.FileName);
            var library = new ActionLibrary(path); var original = library.ObserverSnapshot;
            var window = new ActionHotkeysWindow(original, _ => null, save: draft => library.Save(draft, original));
            Assert.True(WpfHost.DriveModal(window, enqueue => enqueue(() => {
                BindFile(window, target, program);
                var box = (TextBox)window.FindName("HotkeyBox");
                box.Focus();
                void Stroke(Key key, RoutedEvent edge) => box.RaiseEvent(new System.Windows.Input.KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(box)!, 0, key)
                    { RoutedEvent = edge });
                Stroke(Key.F2, Keyboard.PreviewKeyDownEvent); Stroke(Key.D1, Keyboard.PreviewKeyDownEvent);
                Stroke(Key.D1, Keyboard.PreviewKeyUpEvent); Stroke(Key.F2, Keyboard.PreviewKeyUpEvent);
                Assert.Equal("F2+1", box.Text); Assert.Empty(original.HotkeyTriggers);
                var list = (ListBox)window.FindName("RuleList");
                list.UpdateLayout();
                var item = (FrameworkElement)list.ItemContainerGenerator.ContainerFromIndex(0);
                Assert.StartsWith("F2+1", FindCaption(item)?.Text);
                static System.Windows.Controls.TextBlock? FindCaption(DependencyObject node)
                {
                    if (node is System.Windows.Controls.TextBlock caption) return caption;
                    for (int i = 0; i < System.Windows.Media.VisualTreeHelper.GetChildrenCount(node); i++)
                        if (FindCaption(System.Windows.Media.VisualTreeHelper.GetChild(node, i)) is { } child) return child;
                    return null;
                }
                Invoke(window, "SaveRules");
            }), TimeSpan.FromSeconds(5)));
            var saved = new ActionLibrary(path).Document;
            var routes = new KeyboardAssistantBindings(saved).For("editor");
            var keyboard = new KeyboardAssistantState(new(), new());
            AssistantDecision Press(System.Windows.Forms.Keys key) =>
                keyboard.Receive(new((int)key, true, false, 1), 0, 42, () => false, (_, _) => false, routes);
            Assert.True(Press(System.Windows.Forms.Keys.F2).Suppress);
            var command = Press(System.Windows.Forms.Keys.D1).Command;
            Assert.NotNull(command); Assert.Equal(AssistantOperation.RunAction, command.Value.Kind);
            var choice = Assert.Single(ActionHotkeyRouter.Resolve(saved, "editor")[command.Value.Chord]);
            Assert.Equal("F2+1", choice.Trigger.Hotkey);
            ActionLaunchRequest? launch = null;
            var result = new ActionRuntime().Run(choice.Action, new() { OpenUrl = _ => Assert.Fail("unexpected URL"), Launch = (request, _) => launch = request }, saved);
            Assert.True(result.Completed); Assert.NotNull(launch); Assert.Equal(target, launch.Target);
            Assert.Equal(program ? ActionLaunchKind.Program : ActionLaunchKind.File, launch.Kind);
        } finally { Directory.Delete(folder, true); }
    });

    [Fact]
    public void Moving_a_binding_to_an_application_keeps_the_moved_rule_in_the_editor() => host.Invoke(() => {
        var source = ActionHotkeyTests.Sample();
        var window = new ActionHotkeysWindow(source, _ => null);
        Assert.True(WpfHost.DriveModal(window, enqueue => enqueue(() => {
            var scenes = (ComboBox)window.FindName("ScenePicker");
            scenes.SelectedValue = source.Scenes[0].Id;
            scenes.RaiseEvent(new RoutedEventArgs(UIElement.LostFocusEvent, scenes));
            Assert.Equal(source.Scenes[0].Id, ((ComboBox)window.FindName("SceneFilter")).SelectedValue);
            Assert.Equal("global", ((TextBox)window.FindName("ParameterBox")).Text);
            ((TextBox)window.FindName("ParameterBox")).Text = "moved";
            Invoke(window, "SaveRules");
        }), TimeSpan.FromSeconds(5)));
        var moved = window.Document.HotkeyTriggers.Single(rule => rule.Id == source.HotkeyTriggers[0].Id);
        Assert.Equal(source.Scenes[0].Id, moved.SceneId); Assert.Equal("moved", moved.InputParameter);
        Assert.Equal("local", window.Document.HotkeyTriggers.Single(rule => rule.Id == source.HotkeyTriggers[1].Id).InputParameter);
    });

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Configuring_B_from_its_editor_preserves_A_after_reopening(bool saveParent) => host.Invoke(() => {
        var directory = Directory.CreateTempSubdirectory("cw-scoped-shortcut-");
        try {
            string path = Path.Combine(directory.FullName, ActionLibrary.FileName);
            var library = new ActionLibrary(path);
            var a = new ActionDefinition { Name = "A", Content = new UrlOperation { Url = "https://example.org/a" } };
            var b = new ActionDefinition { Name = "B", Content = new UrlOperation { Url = "https://example.org/b" } };
            library.Save(new() { Actions = [a, b], HotkeyTriggers = [new() { ActionId = a.Id, Hotkey = "F2+1" }] });
            var parent = new ActionLibraryWindow(library, _ => { }, _ => null, actionId: b.Id);
            Assert.Equal(saveParent, WpfHost.DriveModal(parent, queue => {
                parent.EntryPointsTab.IsSelected = true;
                queue(() => {
                    var editor = Assert.Single(parent.OwnedWindows.OfType<ActionHotkeysWindow>());
                    Assert.Empty(editor.RuleList.Items);
                    Assert.Contains(b.Name, editor.EmptyHint.Text);
                    editor.AddButton.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
                    Assert.False(editor.ActionPicker.IsVisible);
                    WpfHost.TypeKeyCombo(editor.HotkeyBox, "F2+2");
                    editor.SaveButton.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
                });
                parent.HotkeyTriggerButton.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
                if (saveParent) parent.SaveLibraryButton.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
                else parent.DialogResult = false;
            }, TimeSpan.FromSeconds(10)));
            var saved = new ActionLibrary(path).Document;
            Assert.Equal("F2+1", saved.HotkeyTriggers.Single(rule => rule.ActionId == a.Id).Hotkey);
            Assert.Equal(saveParent ? "F2+2" : null, saved.HotkeyTriggers.SingleOrDefault(rule => rule.ActionId == b.Id)?.Hotkey);
        } finally { directory.Delete(true); }
    });

    [Fact]
    public void Managing_scenes_preserves_an_unfinished_shortcut_in_the_selected_program() => host.Invoke(() =>
    {
        var source = ActionHotkeyTests.Sample();
        source.Scenes.Add(new() { Name = "Second scene", Process = "second" });
        var editor = new ActionHotkeysWindow(source, _ => null);
        Assert.True(WpfHost.DriveModal(editor, queue =>
        {
            string scene = source.Scenes[1].Id;
            editor.SceneFilter.SelectedValue = scene;
            editor.BindPrivate(new() { Name = "New rule", Content = new UrlOperation { Url = "https://example.org" } });
            queue(() =>
            {
                var scenes = Assert.Single(editor.OwnedWindows.OfType<ActionPanelWindow>());
                Assert.Equal("Second scene", scenes.SceneNameBox.Text);
                scenes.SceneNameBox.Text = "Renamed";
                scenes.SaveButton.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
            });
            Invoke(editor, "ManageScenes");
            Assert.Equal("Renamed", editor.Document.Scenes[1].Name);
            Assert.Equal("Second scene", source.Scenes[1].Name);
            Assert.Equal(scene, editor.SceneFilter.SelectedValue);
            Assert.Contains("New rule", editor.RuleList.SelectedItem!.ToString());
            WpfHost.TypeKeyCombo(editor.HotkeyBox, "F2+3");
            Invoke(editor, "SaveRules");
        }, TimeSpan.FromSeconds(8)));
        Assert.Equal("F2+3", editor.Document.HotkeyTriggers.Single(rule => rule.SceneId == source.Scenes[1].Id).Hotkey);
    });

    [Fact]
    public void Cancelling_a_new_file_binding_discards_both_the_action_and_the_rule() => host.Invoke(() => {
        var original = new ActionLibraryDocument();
        var window = new ActionHotkeysWindow(original, _ => null, save: _ => Assert.Fail("unexpected save"));
        Assert.False(WpfHost.DriveModal(window, enqueue => enqueue(() => {
            BindFile(window, @"C:\example\notes.txt", false);
            Assert.Empty(window.Document.Actions); Assert.NotNull(Assert.Single(window.Document.HotkeyTriggers).Snapshot);
            window.DialogResult = false;
        }), TimeSpan.FromSeconds(5)));
        Assert.Empty(original.Actions); Assert.Empty(original.HotkeyTriggers);
    });

    [Fact]
    public void Saving_from_another_scene_selects_the_invalid_shortcut_and_accepts_the_correction() => host.Invoke(() => {
        var source = ActionHotkeyTests.Sample();
        var editor = new ActionHotkeysWindow(source, _ => null);
        Assert.True(WpfHost.DriveModal(editor, queue => {
            editor.SceneFilter.SelectedValue = source.Scenes[0].Id;
            WpfHost.TypeKeyCombo(editor.HotkeyBox, "F2++1");
            editor.SceneFilter.SelectedValue = "";
            editor.SaveButton.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
            Assert.Equal(source.Scenes[0].Id, editor.SceneFilter.SelectedValue);
            Assert.Equal(Clockwork.I18n.Strings.Get("Trigger_InvalidShortcut"), editor.HotkeyError.Text);
            Assert.Equal("F2++1", editor.HotkeyBox.Text);
            Assert.True(editor.HotkeyBox.IsKeyboardFocused);
            Assert.True(editor.HotkeyBox.IsReadOnly);
            foreach (var (key, edge) in new[] { (Key.F2, Keyboard.PreviewKeyDownEvent), (Key.D2, Keyboard.PreviewKeyDownEvent),
                        (Key.D2, Keyboard.PreviewKeyUpEvent), (Key.F2, Keyboard.PreviewKeyUpEvent) })
                editor.HotkeyBox.RaiseEvent(new System.Windows.Input.KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(editor.HotkeyBox)!, 0, key)
                    { RoutedEvent = edge });
            Assert.Empty(editor.HotkeyError.Text);
            editor.SaveButton.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
        }, TimeSpan.FromSeconds(8)));
        Assert.Equal("F2+2", editor.Document.HotkeyTriggers.Single(rule => rule.SceneId == source.Scenes[0].Id).Hotkey);
    });

    [Fact]
    public void Same_named_files_show_their_paths_in_the_editor_picker_and_runtime_choice() => host.Invoke(() => {
        var editor = new ActionHotkeysWindow(new(), _ => null);
        string[] paths = [@"C:\work\notes.txt", @"C:\home\notes.txt"];
        Assert.True(WpfHost.DriveModal(editor, queue => {
            foreach (var path in paths) {
                BindFile(editor, path, false);
                WpfHost.TypeKeyCombo(editor.HotkeyBox, "F2+1");
            }
            Assert.All(paths, path => {
                Assert.Contains(editor.RuleList.Items.Cast<object>(), item => item.ToString()!.Contains(path));
                Assert.Empty(editor.ActionPicker.Items);
            });
            editor.EnabledBox.IsChecked = false;
            editor.EnabledBox.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
            Assert.Contains(Clockwork.I18n.Strings.Get("Trigger_Disabled"), editor.RuleList.SelectedItem.ToString()!);
            editor.EnabledBox.IsChecked = true;
            editor.SaveButton.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
        }, TimeSpan.FromSeconds(8)));
        var selections = Assert.Single(ActionHotkeyRouter.Resolve(editor.Document, "").Values);
        var chooser = new ActionHotkeyChoiceWindow(selections);
        Assert.True(WpfHost.DriveModal(chooser, queue => {
            chooser.Choices.UpdateLayout();
            for (int i = 0; i < paths.Length; i++) {
                var row = (System.Windows.Controls.ListBoxItem)chooser.Choices.ItemContainerGenerator.ContainerFromIndex(i);
                var peer = System.Windows.Automation.Peers.UIElementAutomationPeer.CreatePeerForElement(row);
                Assert.Contains(paths[i], peer!.GetName());
            }
            chooser.Choices.SelectedIndex = 1;
            Invoke(chooser, "Accept");
        }, TimeSpan.FromSeconds(8)));
        var chosen = selections.Single(item => item.Trigger.Id == chooser.SelectedRuleId);
        ActionLaunchRequest? launch = null;
        var result = new ActionRuntime().Run(chosen.Action, new() {
            OpenUrl = _ => Assert.Fail("Unexpected URL"), Launch = (request, _) => launch = request
        }, chosen.Document);
        Assert.True(result.Completed);
        Assert.Equal(paths[1], launch?.Target);
    });

    [Theory]
    [InlineData(760, 400)]
    [InlineData(820, 392)]
    public void German_compact_manager_keeps_the_rule_list_and_its_commands_reachable(int width, int height) => host.Invoke(() => {
        string previous = System.Globalization.CultureInfo.CurrentUICulture.Name;
        try {
            Clockwork.I18n.Strings.ApplyCulture("de");
            var editor = new ActionHotkeysWindow(ActionHotkeyTests.Sample(), _ => null);
            Assert.False(WpfHost.DriveModal(editor, queue => {
                editor.Width = width; editor.Height = height; editor.UpdateLayout();
                var row = (System.Windows.Controls.ListBoxItem)editor.RuleList.ItemContainerGenerator.ContainerFromIndex(0);
                Assert.True(row.ActualHeight > 0);
                Assert.True(editor.RuleList.ActualHeight >= row.ActualHeight);
                editor.MoreButton.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
                Assert.True(editor.MoreButton.ContextMenu.IsOpen);
                Assert.True(editor.DeleteButton.IsEnabled);
                editor.MoreButton.ContextMenu.IsOpen = false;
                var bottom = editor.SaveButton.TranslatePoint(new System.Windows.Point(0, editor.SaveButton.ActualHeight), editor).Y;
                Assert.InRange(bottom, 1, editor.ActualHeight);
                editor.DialogResult = false;
            }, TimeSpan.FromSeconds(8)));
        } finally { Clockwork.I18n.Strings.ApplyCulture(previous); }
    });


    [Fact]
    public void A_same_key_choice_returns_a_rule_identity_instead_of_running_every_action() => host.Invoke(() =>
    {
        var document = ActionHotkeyTests.Sample(); var first = document.HotkeyTriggers[1];
        var second = new ActionHotkeyTrigger { ActionId = first.ActionId, SceneId = first.SceneId, Hotkey = first.Hotkey, InputParameter = "second" };
        document.HotkeyTriggers.Add(second);
        var selections = ActionHotkeyRouter.Resolve(document, "notepad").Single().Value;
        var window = new ActionHotkeyChoiceWindow(selections) { ShowActivated = false, WindowStartupLocation = WindowStartupLocation.Manual, Left = -10000, Top = -10000 };
        window.Dispatcher.BeginInvoke(() => { ((ListBox)window.FindName("Choices")).SelectedIndex = 1; Invoke(window, "Accept"); }, DispatcherPriority.ApplicationIdle);
        try { Assert.True(window.ShowDialog()); Assert.Equal(second.Id, window.SelectedRuleId); }
        finally { window.Close(); }
    });
}
