using System.IO;
using System.Reflection;
using System.Windows;
using Clockwork.Core;
using Clockwork.Views;
using TextBox = System.Windows.Controls.TextBox;

namespace Clockwork.Tests.Views;

[Collection("WPF")]
public class ActionTemplateEditorTests(WpfHost host)
{
    private static void Invoke(object window, string method) => window.GetType().GetMethod(method, BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(window, [window, new RoutedEventArgs()]);
    private static T Current<T>() where T : Window => System.Windows.Application.Current.Windows.OfType<T>().Single();
    private static void Drive(Window root, Action<Action<Action>> script, bool expected, bool confirmation = false)
        => Assert.Equal(expected, WpfHost.DriveModal(root, script, TimeSpan.FromSeconds(5),
            confirmation ? dialog => Invoke(dialog, "Ok_Click") : null));

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void New_personal_templates_from_the_manager_and_its_action_editor_share_one_draft(bool save) => host.Invoke(() =>
    {
        ActionLibraryDocument? saved = null;
        var manager = new TemplateManagerWindow(new(), save: draft => saved = draft);
        Drive(manager, queue =>
        {
            manager.PersonalOnly.IsChecked = true;
            Assert.Empty(manager.List.Items);
            manager.SearchBox.Text = "missing";
            queue(() =>
            {
                var preset = Current<ActionTemplateEditorWindow>();
                preset.NameBox.Text = "First preset";
                Invoke(preset, "SaveTemplate");
            });
            WpfHost.ChooseMenu(manager.NewPresetButton, BuiltinActions.Definition("launch").Name);
            Assert.Empty(manager.SearchBox.Text);
            Assert.Single(manager.List.Items);
            queue(() =>
            {
                var action = Current<ActionLibraryWindow>();
                queue(() =>
                {
                    var second = Current<ActionTemplateEditorWindow>();
                    second.NameBox.Text = "Second preset";
                    Invoke(second, "SaveTemplate");
                });
                action.SavePresetButton.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
                Invoke(action, "SaveAction");
            });
            Invoke(manager, "Add_Click");
            Assert.Equal(2, manager.List.Items.Count);
            manager.SearchBox.Text = "Second preset";
            Assert.Single(manager.List.Items);
            Assert.Null(saved);
            if (save) Invoke(manager, "Save_Click");
            else manager.DialogResult = false;
        }, save);
        if (save)
        {
            Assert.Equal(2, saved!.Templates.Count);
            var selected = Assert.Single(saved.Actions);
            Assert.Equal(saved.Templates.Single(t => t.Definition.Name == "Second preset").Key,
                Assert.IsType<ActionTemplateCall>(selected.Content).Key);
        }
        else Assert.Null(saved);
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Restore_defaults_discards_unsaved_window_fields_and_only_saves_with_the_owner(bool save) => host.Invoke(() =>
    {
        var key = "custom." + Guid.NewGuid().ToString("N");
        var preset = new ActionTemplateOverride { Key = key, Definition = ActionTemplates.BuiltIn("windowKeys") };
        var source = (WindowOperation)preset.Definition.Content;
        source.Process = "template.exe";
        var call = new ActionTemplateCall { Key = key };
        var customized = (WindowOperation)call.Apply(preset.Definition);
        customized.Process = "local.exe";
        customized.KeyCombo = null;
        call.Capture(preset.Definition, customized);
        var action = new ActionDefinition { Name = "Window", Content = call };
        var original = new ActionLibraryDocument { Templates = [preset], Actions = [action] };
        ActionLibraryDocument? saved = null;
        var editor = new ActionLibraryWindow(original, (draft, _) => saved = draft, _ => { }, _ => null, action.Id);
        Drive(editor, _ =>
        {
            TextBox ProcessField() => editor.TemplateSettings.Children.OfType<BasicOperationEditor>().Single()
                .Children.OfType<System.Windows.Controls.DockPanel>().Single().Children.OfType<TextBox>().Single();
            var reset = editor.TemplateSettings.SettingsButton;
            Assert.Equal("local.exe", ProcessField().Text);
            ProcessField().Text = "draft.exe";
            reset.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
            Assert.Equal("template.exe", ProcessField().Text);
            Assert.False(reset.IsEnabled);
            if (save) Invoke(editor, "SaveAction");
            else editor.DialogResult = false;
        }, save);
        Assert.NotNull(call.WindowSettings);
        if (save)
        {
            var reference = Assert.IsType<ActionTemplateCall>(Assert.Single(saved!.Actions).Content);
            Assert.Null(reference.WindowSettings);
            Assert.Equal(source.KeyCombo, ((WindowOperation)reference.Apply(reference.Source(saved))).KeyCombo);
        }
        else Assert.Null(saved);
    });

    [Fact]
    public void A_configured_builtin_becomes_a_named_template_only_when_saved_explicitly() => host.Invoke(() =>
    {
        var window = new ActionHotkeysWindow(new(), _ => null);
        window.BindPrivate(new() { Name = "Capture", Content = new BuiltinActionCall { Key = "keys", Parameters = new() { ["chord"] = "Ctrl+Alt+F9" } } });
        Drive(window, queue =>
        {
            var fields = window.TemplateSettings.Children.OfType<WorkflowSettingsEditor>().Single();
            fields.Children.OfType<TextBox>().Last().Text = "37";
            Assert.Empty(window.Document.Templates);
            queue(() =>
            {
                var editor = Current<ActionTemplateEditorWindow>();
                editor.NameBox.Text = "My capture";
                Invoke(editor, "SaveTemplate");
            });
            window.TemplateSettings.SettingsButton
                .RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
            typeof(ActionHotkeysWindow).GetMethod("SetHotkey", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(window, ["Alt+J"]);
            Invoke(window, "SaveRules");
        }, true);
        var doc = window.Document;
        var preset = Assert.Single(doc.Templates);
        Assert.Equal("My capture", preset.Definition.Name);
        Assert.Equal("Ctrl+Alt+F9", Assert.IsType<BuiltinActionCall>(preset.Definition.Content).Parameters["chord"]);
        Assert.Equal("37", ((BuiltinActionCall)preset.Definition.Content).Parameters["delay"]);
        Assert.Equal(preset.Key, Assert.IsType<ActionTemplateCall>(Assert.Single(doc.HotkeyTriggers).Snapshot!.Content).Key);
        Assert.Empty(doc.Actions);
    });

    [Fact]
    public void Saving_a_tiles_builtin_as_a_template_refreshes_its_inherited_title_immediately() => host.Invoke(() =>
    {
        var tile = new ActionPanelLocation { Template = new BuiltinActionCall { Key = "keys" } };
        var panel = new ActionPanelWindow(new() { PanelLocations = [tile] }, locationId: tile.Id);
        Drive(panel, queue =>
        {
            queue(() =>
            {
                var preset = Current<ActionTemplateEditorWindow>();
                preset.NameBox.Text = "Project keys";
                Invoke(preset, "SaveTemplate");
            });
            panel.TemplateSettings.SettingsButton
                .RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
            Assert.EndsWith("Project keys", panel.TileDetails.Header.ToString());
            Assert.Empty(panel.TitleBox.Text);
            Invoke(panel, "SavePanel");
        }, true);
        Assert.Equal(Assert.Single(panel.Document.Templates).Key, panel.Document.PanelLocations.Single().Template!.Key);
    });

    [Fact]
    public void Renaming_a_key_preset_preserves_the_builtin_and_existing_chord_overrides() => host.Invoke(() =>
    {
        var key = "custom." + Guid.NewGuid().ToString("N");
        var doc = new ActionLibraryDocument { Templates = [new() { Key = key, Definition = new() { Name = "My keys",
            Content = new BuiltinActionCall { Key = "keys", Parameters = new() { ["chord"] = "Ctrl+C" } } } }] };
        var binding = new ActionDefinition { Name = "Paste", Content = new ActionTemplateCall { Key = key, Parameters = new() { ["chord"] = "Ctrl+V" } } };
        var manager = new TemplateManagerWindow(doc, key, save: saved => doc = ConfigStore.DeepClone(saved));
        Drive(manager, queue =>
        {
            queue(() => { var editor = Current<ActionTemplateEditorWindow>(); editor.NameBox.Text = "Renamed"; Invoke(editor, "SaveTemplate"); });
            Invoke(manager, "Edit_Click");
            Invoke(manager, "Save_Click");
        }, true);
        var preset = Assert.Single(doc.Templates).Definition;
        Assert.Equal("Renamed", preset.Name);
        Assert.IsType<BuiltinActionCall>(preset.Content);
        var program = (ActionProgram)ActionTemplateCall.Expand(binding, doc).Content;
        Assert.Equal(KeysOperation.ParseCombo("Ctrl+V").Serialize(), program.Steps[0].Inputs["keys"].Value);
    });

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_nested_startup_preset_is_committed_together_with_the_parent_action(bool saveParent) => host.Invoke(() =>
    {
        var root = new ActionDefinition { Name = "Root", Content = new UrlOperation { Url = "https://example.org/" } };
        var startup = new ActionStartupTrigger { Snapshot = new() { Name = "Keys", Content = new BuiltinActionCall { Key = "keys" } } };
        var doc = new ActionLibraryDocument { Actions = [root], StartupTriggers = [startup] };
        ActionLibraryDocument? result = null;
        var parent = new ActionLibraryWindow(doc, (draft, _) => { draft.Validate(); result = draft; }, _ => { }, _ => null, root.Id);
        Drive(parent, queue =>
        {
            queue(() =>
            {
                var nested = Current<ActionStartupWindow>();
                queue(() => { var editor = Current<ActionTemplateEditorWindow>(); editor.NameBox.Text = "My keys"; Invoke(editor, "SaveTemplate"); });
                nested.TemplateSettings.SettingsButton
                    .RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
                Invoke(nested, "SaveStartup");
            });
            Invoke(parent, "ManageStartup");
            if (saveParent) Invoke(parent, "SaveAction"); else parent.DialogResult = false;
        }, saveParent);
        Assert.Empty(doc.Templates);
        if (saveParent)
            Assert.Equal(Assert.Single(result!.Templates).Key, Assert.IsType<ActionTemplateCall>(result.StartupTriggers.Single().Snapshot!.Content).Key);
        else Assert.Null(result);
    });

    [Fact]
    public void The_gesture_editor_returns_a_named_preset_with_its_private_binding() => host.Invoke(() =>
    {
        var root = new ActionDefinition { Name = "Root", Content = new UrlOperation { Url = "https://example.org/" } };
        var doc = new ActionLibraryDocument { Actions = [root], GestureShapes = [new() { Id = "right", Path = "R" }],
            GestureRules = [new() { ShapeId = "right", Snapshot = new() { Name = "Keys", Content = new BuiltinActionCall { Key = "keys" } } }] };
        ActionLibraryDocument? saved = null;
        var parent = new ActionLibraryWindow(doc, (draft, _) => { draft.Validate(); saved = draft; }, _ => { }, _ => null, root.Id);
        Drive(parent, queue =>
        {
            queue(() =>
            {
                var gestures = Current<ActionGesturesWindow>();
                queue(() =>
                {
                    var privateBody = System.Windows.Application.Current.Windows.OfType<ActionLibraryWindow>().Single(w => w.Owner == gestures);
                    queue(() => { var preset = Current<ActionTemplateEditorWindow>(); preset.NameBox.Text = "Gesture keys"; Invoke(preset, "SaveTemplate"); });
                    privateBody.TemplateSettings.SettingsButton
                        .RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
                    Invoke(privateBody, "SaveAction");
                });
                Invoke(gestures, "EditDirectAction");
                Invoke(gestures, "SaveGestures");
            });
            Invoke(parent, "ManageGestures");
            Invoke(parent, "SaveAction");
        }, true);
        Assert.Equal(Assert.Single(saved!.Templates).Key, Assert.IsType<ActionTemplateCall>(saved.GestureRules.Single().Snapshot!.Content).Key);
    });

    [Fact]
    public void Binding_a_template_from_the_manager_saves_only_the_shortcut_and_its_fields() => host.Invoke(() =>
    {
        ActionLibraryDocument? saved = null;
        var manager = new TemplateManagerWindow(new() { Templates = [new() { Key = "launchOrSwitch", Definition = ActionTemplates.BuiltIn("launchOrSwitch") }] }, "launchOrSwitch", save: draft => saved = draft);
        Drive(manager, queue =>
        {
            queue(() =>
            {
                var keys = Current<ActionHotkeysWindow>();
                keys.TemplateName.Text = "Project directory";
                var settings = keys.TemplateSettings.Children.OfType<WorkflowSettingsEditor>().Single();
                settings.Children.OfType<TextBox>().First().Text = @"C:\work";
                typeof(ActionHotkeysWindow).GetMethod("SetHotkey", BindingFlags.Instance | BindingFlags.NonPublic)!
                    .Invoke(keys, ["F1+1"]);
                keys.SaveButton.Focus();
                Invoke(keys, "SaveRules");
            });
            Invoke(manager, "Hotkey_Click");
            Assert.Null(saved);
            Invoke(manager, "Save_Click");
        }, true);
        Assert.Empty(saved!.Actions);
        var binding = Assert.Single(saved.HotkeyTriggers);
        Assert.Equal("Project directory", binding.Snapshot!.Name);
        var call = Assert.IsType<ActionTemplateCall>(binding.Snapshot.Content);
        Assert.Equal("launchOrSwitch", call.Key);
        Assert.Equal(@"C:\work", call.Parameters["target"]);
    });

    [Fact]
    public void Switching_an_existing_shortcut_keeps_its_key_target_and_other_callers() => host.Invoke(() =>
    {
        var action = ActionDefinitions.Fresh(ActionTemplates.BuiltIn("launchOrSwitch"));
        action.Name = "Project directory";
        ((ActionProgram)action.Content).Variables.Single(v => v.Name == "target").DefaultValue = @"C:\projects";
        var document = new ActionLibraryDocument { Actions = [action], TrayActions = [action.Id],
            HotkeyTriggers = [new() { Hotkey = "F1+1", ActionId = action.Id, InputParameter = "work" }] };
        var keys = new ActionHotkeysWindow(document, _ => null);
        Drive(keys, _ =>
        {
            Assert.True(keys.LinkTemplateButton.IsVisible);
            Invoke(keys, "LinkTemplate");
            Invoke(keys, "SaveRules");
        }, true);
        var binding = Assert.Single(keys.Document.HotkeyTriggers);
        Assert.Equal(("F1+1", "work", ""), (binding.Hotkey, binding.InputParameter, binding.ActionId));
        Assert.Equal("Project directory", binding.Snapshot!.Name);
        Assert.Equal(@"C:\projects", Assert.IsType<BuiltinActionCall>(binding.Snapshot.Content).Parameters["target"]);
        Assert.Equal(action.Id, Assert.Single(keys.Document.TrayActions));
        Assert.Equal(action.Id, Assert.Single(keys.Document.Actions).Id);
    });

    [Theory]
    [InlineData(false, false)][InlineData(false, true)][InlineData(true, false)][InlineData(true, true)]
    public void Instantiation_or_customization_saves_only_with_the_template_manager(bool customize, bool saveParent)
    {
        string directory = Path.Combine(Path.GetTempPath(), "cw-template-editor-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(directory);
        try { host.Invoke(() => {
            var path = Path.Combine(directory, ActionLibrary.FileName); var library = new ActionLibrary(path); int previews = 0;
            var expected = library.ObserverSnapshot;
            int initialSteps = ((ActionProgram)ActionTemplates.BuiltIn("search").Content).Steps.Count;
            var catalog = library.Draft();
            catalog.Templates.Add(new() { Key = "search", Definition = ActionTemplates.BuiltIn("search") });
            var manager = new TemplateManagerWindow(catalog, "search", save: draft => library.Save(draft, expected),
                debugRunner: (definition, catalog, _, _) => {
                    previews++; Assert.Equal(initialSteps + 1, ((ActionProgram)definition.Content).Steps.Count);
                    Assert.Equal(definition.Id, catalog.Resolve(definition.Id).Id);
                    return Task.FromResult(new ActionFlowResult(true, false, new Dictionary<string, object>(), []));
                });
            Drive(manager, queue => {
                queue(() => {
                    Window editor = customize ? Current<ActionTemplateEditorWindow>() : Current<ActionLibraryWindow>();
                    var settings = (WorkflowSettingsEditor)editor.FindName("WorkflowSettings");
                    var engine = settings.Children.OfType<System.Windows.Controls.ComboBox>().Single(field => Equals(field.SelectedValue, "bing"));
                    engine.SelectedValue = "custom";
                    var source = settings.Children.OfType<System.Windows.Controls.ComboBox>().Single(field => Equals(field.SelectedValue, "input"));
                    source.SelectedValue = "preferSelection";
                    settings.Children.OfType<TextBox>().Single().Text = "https://example.org/search?q=";
                    ((TextBox)editor.FindName("NameBox")).Text = "Changed seed";
                    ((TextBox)editor.FindName("IconBox")).Text = " E8A9 ";
                    queue(() => {
                        var body = Current<ActionProgramWindow>();
                        if (customize) Assert.Equal(Visibility.Collapsed, ((FrameworkElement)body.FindName("ManagePublicButton")).Visibility);
                        body.Program.Steps.Add(ActionModules.Create("sys:delay")); Invoke(body, "StartDebug"); Invoke(body, "SaveProgram");
                    });
                    Invoke(editor, customize ? "EditBody" : "EditProgram");
                    if (!customize)
                    {
                        queue(() => {
                            var startup = Current<ActionStartupWindow>();
                            Invoke(startup, "AddStartup");
                            ((TextBox)startup.FindName("ParameterBox")).Text = "from template";
                            Invoke(startup, "SaveStartup");
                        });
                        Invoke(editor, "ManageStartup");
                    }
                    Invoke(editor, customize ? "SaveTemplate" : "SaveAction");
                });
                Invoke(manager, customize ? "Edit_Click" : "Add_Click");
                Assert.Empty(library.Document.Actions); Assert.Empty(library.Document.Templates);
                Assert.Empty(library.Document.StartupTriggers);
                if (saveParent) Invoke(manager, "Save_Click"); else manager.DialogResult = false;
            }, saveParent);
            Assert.Equal(1, previews);
            var stored = new ActionLibrary(path).Document;
            var definition = customize ? stored.Templates.SingleOrDefault()?.Definition : stored.Actions.SingleOrDefault();
            if (!saveParent) { Assert.Null(definition); Assert.False(File.Exists(path)); }
            else { Assert.NotNull(definition); Assert.Equal("Changed seed", definition.Name); Assert.Equal("E8A9", definition.Icon); Assert.Equal(initialSteps + 1, ((ActionProgram)definition.Content).Steps.Count); }
            if (definition?.Content is ActionProgram saved)
            {
                Assert.Equal("custom", saved.Variables.Single(v => v.Name == "engine").DefaultValue);
                Assert.Equal("preferSelection", saved.Variables.Single(v => v.Name == "source").DefaultValue);
                Assert.Equal("https://example.org/search?q=", saved.Variables.Single(v => v.Name == "customUrl").DefaultValue);
            }
            if (customize) Assert.Empty(stored.Actions); else if (saveParent) Assert.Single(stored.Templates);
            if (saveParent && !customize)
            {
                var trigger = Assert.Single(stored.StartupTriggers);
                Assert.Equal(definition!.Id, trigger.ActionId);
                Assert.Equal("from template", trigger.InputParameter);
            }
            else Assert.Empty(stored.StartupTriggers);
        }); }
        finally { Directory.Delete(directory, true); }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Template_settings_and_inline_step_edits_run_together_before_saving(bool editTemplate) => host.Invoke(() =>
    {
        const string initial = "https://example.test/original";
        const string setting = "https://example.test/setting";
        const string literal = "https://example.test/step";
        var fromSetting = ActionModules.Create("sys:openUrl");
        fromSetting.Inputs["url"] = new() { Variable = "address" };
        var fromStep = ActionModules.Create("sys:openUrl");
        fromStep.Inputs["url"].Value = initial;
        string key = "custom." + Guid.NewGuid().ToString("N");
        var source = new ActionProgram { Steps = [fromSetting, fromStep],
            Variables = [new() { Name = "address", SettingLabel = "Address", DefaultValue = initial }] };
        var catalog = new ActionLibraryDocument { Templates = [new() { Key = key, Definition = new() { Name = "Two addresses", Content = source } }] };
        var opened = new List<string>();
        var previewIds = new List<string>();
        var path = Path.Combine(Path.GetTempPath(), "cw-editor-journey-" + Guid.NewGuid() + ".json");
        void Click(Window window, string name)
        {
            var button = (System.Windows.Controls.Button)window.FindName(name);
            Assert.True(button.IsVisible && button.IsEnabled, name);
            button.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
        }
        try
        {
            var store = new ActionLibrary(path);
            var manager = new TemplateManagerWindow(catalog, save: doc => store.Save(doc),
                traceRunner: (action, doc, trace) =>
                {
                    Assert.False(trace.CaptureValues);
                    previewIds.Add(action.Id);
                    return Task.FromResult(ActionLibrary.Run(action, new() { OpenUrl = opened.Add, Trace = trace }, doc));
                });
            Drive(manager, queue =>
            {
                manager.SearchBox.Text = "Two addresses";
                Assert.Single(manager.List.Items);
                Assert.True(manager.AddBtn.IsDefault);
                queue(() =>
                {
                    Window form = editTemplate ? Current<ActionTemplateEditorWindow>() : Current<ActionLibraryWindow>();
                    var settings = (WorkflowSettingsEditor)form.FindName("WorkflowSettings");
                    settings.Children.OfType<TextBox>().Single().Text = setting;
                    queue(() =>
                    {
                        var designer = Current<ActionProgramWindow>();
                        var row = (System.Windows.Controls.TreeViewItem)designer.StepTree.Items[1];
                        row.IsSelected = true;
                        queue(() =>
                        {
                            var parameters = Current<ActionStepParametersWindow>();
                            designer.ParameterPanel.Children.OfType<TextBox>().Single(field => Equals(field.Tag, "url")).Text = "discarded";
                            parameters.DialogResult = false;
                        });
                        designer.StepTree.RaiseEvent(new System.Windows.Input.MouseButtonEventArgs(System.Windows.Input.Mouse.PrimaryDevice, 0, System.Windows.Input.MouseButton.Left)
                            { RoutedEvent = System.Windows.Controls.Control.MouseDoubleClickEvent, Source = row });
                        Assert.Equal(initial, designer.Program.Steps[1].Inputs["url"].Value);
                        designer.ParameterPanel.Children.OfType<TextBox>().Single(field => Equals(field.Tag, "url")).Text = literal;
                        Assert.Contains(literal, ((System.Windows.Controls.TreeViewItem)designer.StepTree.SelectedItem).ToolTip.ToString());
                        Click(designer, "RunProgramButton");
                        Assert.Equal(new[] { setting, literal }, opened);
                        Assert.Equal(Clockwork.I18n.Strings.Lf("Builder_LastTrial", Clockwork.I18n.Strings.Get("Trace_Completed")), designer.TrialStatus.Text);
                        queue(() => Current<ActionTraceWindow>().Close());
                        Click(designer, "ProgramTraceButton");
                        Assert.Equal(2, opened.Count);
                        Click(designer, "SaveProgramButton");
                    });
                    Click(form, editTemplate ? "BodyButton" : "ProgramButton");
                    if (editTemplate)
                    {
                        Click(form, "RunButton");
                        Assert.Equal(new[] { setting, literal, setting, literal }, opened);
                        Assert.Equal(2, previewIds.Count);
                        Assert.Equal(previewIds[0], previewIds[1]);
                        Assert.NotEqual(catalog.Templates.Single().Definition.Id, previewIds[0]);
                    }
                    Click(form, editTemplate ? "SaveButton" : "SaveLibraryButton");
                });
                Click(manager, editTemplate ? "EditBtn" : "AddBtn");
                Assert.False(File.Exists(path));
                Click(manager, "SaveButton");
            }, true);
            var reopened = new ActionLibrary(path);
            var saved = reopened.Document;
            var definition = editTemplate ? saved.Templates.Single().Definition : saved.Actions.Single();
            var body = Assert.IsType<ActionProgram>(definition.Content);
            Assert.Equal(setting, body.Variables.Single().DefaultValue);
            Assert.Equal(literal, body.Steps[1].Inputs["url"].Value);
            Window reopenedForm = editTemplate ? new ActionTemplateEditorWindow(definition, saved)
                : new ActionLibraryWindow(reopened, opened.Add, _ => null, definition.Id);
            Drive(reopenedForm, _ =>
            {
                var settings = (WorkflowSettingsEditor)reopenedForm.FindName("WorkflowSettings");
                Assert.Equal(setting, settings.Children.OfType<TextBox>().Single().Text);
                if (!editTemplate)
                {
                    Click(reopenedForm, "RunButton");
                    Assert.Equal(new[] { setting, literal, setting, literal }, opened);
                }
                reopenedForm.DialogResult = false;
            }, false);
            if (!editTemplate)
                Assert.Equal(initial, ((ActionProgram)saved.Templates.Single().Definition.Content).Variables.Single().DefaultValue);
        }
        finally { File.Delete(path); }
    });

    [Fact]
    public void Cancelling_body_or_metadata_edits_keeps_the_original_template_and_library() => host.Invoke(() =>
    {
        var definition = ActionTemplates.BuiltIn("search");
        int initialSteps = ((ActionProgram)definition.Content).Steps.Count;
        var document = new ActionLibraryDocument { Templates = [new() { Key = "search", Definition = definition }] };
        var editor = new ActionTemplateEditorWindow(definition, document);
        Drive(editor, queue => {
            queue(() => { var body = Current<ActionProgramWindow>(); body.Program.Steps.Clear(); body.Close(); });
            Invoke(editor, "EditBody"); Assert.Equal(initialSteps, ((ActionProgram)editor.Definition.Content).Steps.Count);
            ((TextBox)editor.FindName("NameBox")).Text = "not saved"; editor.DialogResult = false;
        }, false);
        Assert.Equal(ActionTemplates.BuiltIn("search").Name, definition.Name); Assert.Equal(initialSteps, ((ActionProgram)definition.Content).Steps.Count);
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Staged_action_survives_a_failed_manager_save_without_overwriting_newer_changes(bool concurrent)
    {
        string directory = Path.Combine(Path.GetTempPath(), "cw-template-save-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try { host.Invoke(() =>
        {
            var path = Path.Combine(directory, ActionLibrary.FileName);
            var library = new ActionLibrary(path);
            var expected = library.ObserverSnapshot;
            int attempts = 0;
            var manager = new TemplateManagerWindow(expected, "focus", save: draft =>
            {
                if (++attempts == 1 && !concurrent) throw new IOException("temporary write failure");
                library.Save(draft, expected);
            });
            Drive(manager, queue =>
            {
                queue(() =>
                {
                    var editor = Current<ActionLibraryWindow>();
                    ((TextBox)editor.FindName("NameBox")).Text = "Pending action";
                    Invoke(editor, "SaveAction");
                });
                Invoke(manager, "Add_Click");
                string stagedId = Assert.IsType<string>(manager.LastCreatedActionId);
                if (concurrent)
                {
                    var latest = library.Draft();
                    latest.Actions.Add(new() { Name = "Newer action", Content = new UrlOperation { Url = "https://example.com/" } });
                    library.Save(latest);
                }
                Invoke(manager, "Save_Click");
                Assert.True(manager.IsVisible);
                Assert.Equal(stagedId, manager.LastCreatedActionId);
                Assert.Equal(1, attempts);
                if (concurrent)
                {
                    Assert.Equal("Newer action", Assert.Single(library.Document.Actions).Name);
                    manager.DialogResult = false;
                }
                else
                {
                    Assert.False(File.Exists(path));
                    Invoke(manager, "Save_Click");
                    var saved = Assert.Single(library.Document.Actions);
                    Assert.Equal(stagedId, saved.Id);
                    Assert.Equal("Pending action", saved.Name);
                }
            }, expected: !concurrent, confirmation: true);
        }); }
        finally { Directory.Delete(directory, true); }
    }

    [Theory]
    [InlineData(false)][InlineData(true)]
    public void Reset_is_confirmed_and_does_not_change_already_instantiated_actions(bool saveParent)
    {
        string directory = Path.Combine(Path.GetTempPath(), "cw-template-reset-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(directory);
        try { host.Invoke(() => {
            var path = Path.Combine(directory, ActionLibrary.FileName); var library = new ActionLibrary(path); var source = library.Draft();
            var definition = ActionTemplates.BuiltIn("search"); definition.Name = "Customized";
            source.Templates.Add(new() { Key = "search", Definition = definition }); source.Actions.Add(ActionDefinitions.Fresh(definition)); library.Save(source);
            var expected = library.ObserverSnapshot;
            var manager = new TemplateManagerWindow(expected, "search", save: draft => library.Save(draft, expected));
            int prompts = 0;
            Assert.Equal(saveParent, WpfHost.DriveModal(manager, _ => {
                Invoke(manager, "Reset_Click");
                Assert.True(manager.ResetBtn.IsEnabled);
                Invoke(manager, "Reset_Click");
                Assert.False(manager.ResetBtn.IsEnabled);
                Assert.Single(library.Document.Templates);
                if (saveParent) Invoke(manager, "Save_Click"); else manager.DialogResult = false;
            }, TimeSpan.FromSeconds(8), dialog =>
            {
                Assert.Equal(Clockwork.I18n.Strings.Get("TplMgr_Reset"), dialog.YesBtn.Content);
                Assert.Contains("Customized", dialog.MsgText.Text);
                var choice = ++prompts == 1 ? dialog.NoBtn : dialog.YesBtn;
                // A real confirmation deliberately ignores an early affirmative click.
                if (choice == dialog.YesBtn)
                    Assert.True(SpinWait.SpinUntil(() => !dialog.StillGuarded, TimeSpan.FromSeconds(3)));
                choice.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
            }));
            Assert.Equal(2, prompts);
            var stored = new ActionLibrary(path).Document; Assert.Equal(saveParent ? 0 : 1, stored.Templates.Count);
            Assert.Equal("Customized", Assert.Single(stored.Actions).Name);
        }); }
        finally { Directory.Delete(directory, true); }
    }
}
