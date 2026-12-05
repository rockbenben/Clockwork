using System.IO;
using System.Windows;
using System.Windows.Controls;
using Clockwork.Core;
using Clockwork.I18n;
using Clockwork.Services;
using Clockwork.Views;
using Application = System.Windows.Application;
using DataGrid = System.Windows.Controls.DataGrid;
using TextBox = System.Windows.Controls.TextBox;

namespace Clockwork.Tests.Views;

public partial class ActionBindingJourneyTests
{
    [Theory]
    [InlineData(ActionReferenceKind.Hotkey)]
    [InlineData(ActionReferenceKind.Gesture)]
    [InlineData(ActionReferenceKind.Startup)]
    public void Opening_an_entry_uses_its_rule_id_when_several_rules_call_the_same_action(ActionReferenceKind kind) => host.Invoke(() =>
    {
        var action = new ActionDefinition { Name = "Report", Content = new UrlOperation { Url = "https://example.invalid" } };
        var scene = new ActionScene { Name = "Editor", Process = "notepad.exe" };
        var shape = new ActionGestureShape { Path = "R" };
        var doc = new ActionLibraryDocument { Actions = [action], Scenes = [scene], GestureShapes = [shape],
            HotkeyTriggers = [new() { Hotkey = "Alt+J", ActionId = action.Id }, new() { Id = "chosen-hotkey", SceneId = scene.Id, Hotkey = "Alt+K", ActionId = action.Id, InputParameter = "second" }],
            GestureRules = [new() { ShapeId = shape.Id, ActionId = action.Id }, new() { Id = "chosen-gesture", SceneId = scene.Id, ShapeId = shape.Id, ActionId = action.Id, InputParameter = "second" }],
            StartupTriggers = [new() { ActionId = action.Id }, new() { Id = "chosen-startup", ActionId = action.Id, InputParameter = "second" }] };
        var refs = new ActionReferencesWindow(action.Name, () => new ActionReferenceIndex(doc).ForAction(action.Id),
            new(() => doc, d => doc = d, () => [], _ => null, staged: false));
        WpfHost.DriveModal(refs, queue =>
        {
            refs.SearchBox.Text = "chosen-" + kind.ToString().ToLowerInvariant();
            Assert.Single(refs.ReferenceList.Items);
            queue(() =>
            {
                var child = Assert.Single(refs.OwnedWindows.Cast<Window>());
                var field = (TextBox)child.FindName("ParameterBox");
                Assert.Equal("second", field.Text);
                field.Text = "updated";
                Click((System.Windows.Controls.Button)child.FindName("SaveButton"));
            });
            Click(refs.OpenButton);
            refs.Close();
        }, TimeSpan.FromSeconds(10));
        var values = kind switch
        {
            ActionReferenceKind.Hotkey => doc.HotkeyTriggers.Select(r => r.InputParameter),
            ActionReferenceKind.Gesture => doc.GestureRules.Select(r => r.InputParameter),
            _ => doc.StartupTriggers.Select(r => r.InputParameter)
        };
        Assert.Equal(new[] { "", "updated" }, values);
    });

    [Fact]
    public async Task A_referenced_task_clears_only_the_removed_capture_and_runs_on_its_saved_event()
    {
        var folder = Directory.CreateTempSubdirectory("cw-reference-task-");
        try
        {
            var key = "custom." + Guid.NewGuid().ToString("N");
            var preset = BuiltinActions.Definition("launch", literalLaunchFields: true);
            var program = (ActionProgram)preset.Content;
            program.Variables.Single(v => v.Name == "target").DefaultValue = Path.Combine(Environment.SystemDirectory, "cmd.exe");
            program.Variables.Single(v => v.Name == "directory").DefaultValue = folder.FullName;
            program.Variables.Add(new() { Name = "note", SettingLabel = "Note" });
            var catalog = new ActionLibraryDocument { Templates = [new() { Key = key, Definition = preset }] };
            var task = new Reminder { Message = "Nightly report", Trigger = "unlock", LibraryAction = new() {
                Snapshot = new() { Name = "Report", Content = new ActionTemplateCall { Key = key } }, CapturedVariables = new() {
                    ["note"] = System.Text.Json.JsonSerializer.SerializeToElement("obsolete"),
                    ["arguments"] = System.Text.Json.JsonSerializer.SerializeToElement("/d /c echo schedule>>receipt.txt") } } };
            var config = new RootConfig { Reminders = [task] };
            string configPath = Path.Combine(folder.FullName, "config.json");
            var after = ConfigStore.DeepClone(preset);
            ((ActionProgram)after.Content).Variables.RemoveAll(v => v.Name == "note");
            host.Invoke(() =>
            {
                var main = new MainWindow(config, () => ConfigStore.Write(config, configPath), startupCatalog: () => catalog)
                    { AllowClose = true, ShowActivated = false, WindowStartupLocation = WindowStartupLocation.Manual, Left = -10000 };
                try
                {
                    main.Show();
                    IReadOnlyList<ActionReference> Affected() => ActionTemplates.RemovedSettingReferences(key, preset, after, catalog, config.Reminders);
                    var targets = new ActionReferenceEditors(() => catalog, _ => Assert.Fail("Task edits belong to the main configuration"),
                        () => config.Reminders, _ => null, staged: true);
                    var refs = new ActionReferencesWindow(preset.Name, Affected, targets, settings: true) { Owner = main };
                    WpfHost.DriveModal(refs, queue =>
                    {
                        Assert.Equal(Strings.Get("Ref_ReminderSave"), refs.SaveHint.Text);
                        queue(() =>
                        {
                            var editor = Application.Current.Windows.OfType<ReminderEditorWindow>().Single();
                            Assert.Equal("Nightly report", editor.TaskNameBox.Text);
                            Assert.Equal(Strings.Get("Ref_ClearInputs"), editor.ClearCapturedButton.Content);
                            Click(editor.ClearCapturedButton);
                            Assert.Contains("arguments", editor.CapturedInputsText.Text);
                            Assert.DoesNotContain("note", editor.CapturedInputsText.Text);
                            Click(editor.SaveButton);
                        });
                        Click(refs.OpenButton);
                        Assert.Empty(refs.ReferenceList.Items);
                        refs.Close();
                    }, TimeSpan.FromSeconds(10));
                }
                finally { main.Close(); }
            });
            catalog.Templates.Single().Definition = after;
            var persisted = ConfigStore.Read(configPath);
            var savedTask = Assert.Single(persisted.Reminders);
            Assert.Equal("arguments", Assert.Single(savedTask.LibraryAction!.CapturedVariables).Key);
            var diagnostics = new AppDiagnostics(() => folder.FullName);
            var runner = new RunOrchestrator(() => persisted, () => folder.FullName, diagnostics)
            {
                ActionCatalog = () => catalog,
                CreateLibraryHost = (invocation, _) => ReceiptHost(invocation, folder.FullName)
            };
            var scheduler = new ReminderScheduler(() => persisted, () => folder.FullName, () => { }, diagnostics, runner);
            host.Invoke(() => { scheduler.LoadState(); scheduler.FireReminderEvent("unlock"); });
            string log = Path.Combine(folder.FullName, "clockwork.error.log");
            var deadline = System.Diagnostics.Stopwatch.StartNew();
            while (deadline.Elapsed < TimeSpan.FromSeconds(5))
            {
                diagnostics.FlushErrorLog();
                if (File.Exists(log) && File.ReadAllText(log).Contains($"scheduled action {savedTask.Id}: completed=True")) break;
                await Task.Delay(30);
            }
            var logged = File.ReadAllText(log);
            Assert.True(logged.Contains($"scheduled action {savedTask.Id}: completed=True"), logged);
            Assert.Equal(new[] { "schedule" }, File.ReadAllLines(Path.Combine(folder.FullName, "receipt.txt")));
        }
        finally { folder.Delete(true); }
    }

    [Fact]
    public void Editing_a_template_parameter_opens_the_affected_tile_and_runs_the_repaired_entry() => host.Invoke(() =>
    {
        var folder = Directory.CreateTempSubdirectory("cw-reference-journey-");
        try
        {
            var key = "custom." + Guid.NewGuid().ToString("N");
            var definition = BuiltinActions.Definition("launch", literalLaunchFields: true);
            definition.Name = "Build report";
            var program = (ActionProgram)definition.Content;
            program.Variables.Single(v => v.Name == "target").DefaultValue = Path.Combine(Environment.SystemDirectory, "cmd.exe");
            program.Variables.Single(v => v.Name == "directory").DefaultValue = folder.FullName;
            program.Variables.Single(v => v.Name == "arguments").DefaultValue = "/d /c echo default>>receipt.txt";
            program.Variables.Add(new() { Name = "note", SettingLabel = "Project note" });
            var shared = new ActionDefinition { Name = "Shared report", Content = new ActionTemplateCall { Key = key } };
            var group = new ActionPanelGroup { Name = "Projects" };
            var tile = new ActionPanelLocation { GroupId = group.Id, Label = "Friday report", Template = new ActionTemplateCall
                { Key = key, Parameters = new() { ["arguments"] = "/d /c echo renamed>>receipt.txt", ["note"] = "draft" } } };
            var sharedTile = new ActionPanelLocation { GroupId = group.Id, Label = "Monthly report", ActionId = shared.Id };
            var library = new ActionLibrary(Path.Combine(folder.FullName, ActionLibrary.FileName));
            library.Save(new() { Actions = [shared], Templates = [new() { Key = key, Definition = definition }],
                PanelGroups = [group], PanelLocations = [sharedTile, tile] });
            T Current<T>() where T : Window => Application.Current.Windows.OfType<T>().Single();
            void Fire(string title, string expected)
            {
                var saved = new ActionLibrary(Path.Combine(folder.FullName, ActionLibrary.FileName)).Document;
                ClickRuntimeTile(saved, title, selection =>
                {
                    var result = new ActionRuntime().Run(selection.Action, ReceiptHost(new(ActionEntrySource.Panel, selection.Location.Id),
                        folder.FullName, expected), selection.Document);
                    Assert.True(result.Completed, result.Failure?.Error);
                });
            }

            void EditPreset(bool remove)
            {
                var manager = new TemplateManagerWindow(library.ObserverSnapshot, key, save: library.Save);
                Assert.True(WpfHost.DriveModal(manager, queue =>
                {
                    queue(() =>
                    {
                        var refs = Current<ActionReferencesWindow>();
                        Assert.Equal(3, refs.ReferenceList.Items.Count);
                        refs.SearchBox.Text = "Monthly";
                        Assert.Contains(Strings.Get("Flow_ReferenceIndirect"), Assert.Single(refs.ReferenceList.Items.Cast<object>()).ToString());
                        refs.Close();
                    });
                    Click(manager.ReferencesBtn);
                    queue(() =>
                    {
                        var preset = Current<ActionTemplateEditorWindow>();
                        queue(() =>
                        {
                            var body = Current<ActionProgramWindow>();
                            body.AdvancedToolsToggle.IsChecked = true;
                            body.ProgramTabs.SelectedItem = body.VariablesTab;
                            body.UpdateLayout();
                            if (remove)
                            {
                                var note = body.Program.Variables.Single(v => v.Name == "note");
                                body.VariablesGrid.SelectedItem = note;
                                DataGrid.DeleteCommand.Execute(null, body.VariablesGrid);
                                Assert.DoesNotContain(note, body.Program.Variables);
                            }
                            else
                            {
                                var args = body.Program.Variables.Single(v => v.Name == "arguments");
                                var grid = body.VariablesGrid;
                                grid.ScrollIntoView(args); grid.SelectedItem = args;
                                grid.CurrentCell = new DataGridCellInfo(args, grid.Columns[0]); body.UpdateLayout();
                                Assert.True(grid.BeginEdit()); body.UpdateLayout();
                                Assert.IsType<TextBox>(grid.Columns[0].GetCellContent(args)).Text = "commandLine";
                                Assert.True(grid.CommitEdit(DataGridEditingUnit.Cell, true));
                            }
                            Click(body.SaveProgramButton);
                        });
                        Click(preset.BodyButton);
                        if (remove) queue(() =>
                        {
                            var impact = Current<ActionReferencesWindow>();
                            Assert.Contains("Friday report", Assert.Single(impact.ReferenceList.Items.Cast<object>()).ToString());
                            Assert.Contains("Project note", impact.ReferenceList.SelectedItem.ToString());
                            Assert.True(impact.BlockedHint.IsVisible && impact.OpenButton.IsEnabled);
                            queue(() =>
                            {
                                var panel = Current<ActionPanelWindow>();
                                Assert.Equal("Friday report", panel.TitleBox.Text);
                                Assert.Equal(Strings.Get("Ref_ResetParameters"), panel.TemplateSettings.SettingsButton.Content);
                                Click(panel.TemplateSettings.SettingsButton);
                                var args = WpfHost.Descendants(panel.TemplateSettings).OfType<TextBox>()
                                    .Single(field => System.Windows.Automation.AutomationProperties.GetName(field) == Strings.Get("Ed_Args"));
                                Assert.Contains("renamed", args.Text);
                                Configure(panel.TemplateSettings, folder.FullName, "repaired");
                                Click(panel.SaveButton);
                            });
                            Click(impact.OpenButton);
                            Assert.Empty(impact.ReferenceList.Items);
                            Assert.Equal(Strings.Get("Ref_Resolved"), impact.EmptyHint.Text);
                            impact.Close();
                        });
                        Click(preset.SaveButton);
                    });
                    Click(manager.EditBtn);
                    Assert.True(manager.SaveButton.IsEnabled);
                    Click(manager.SaveButton);
                }, TimeSpan.FromSeconds(20)));
            }

            EditPreset(remove: false);
            Fire("Friday report", "renamed");
            EditPreset(remove: true);
            Fire("Friday report", "repaired");

            // The same browser in a shared action opens the specific panel tile in the action's draft.
            var editor = new ActionLibraryWindow(library, _ => { }, _ => null, shared.Id);
            Assert.True(WpfHost.DriveModal(editor, queue =>
            {
                editor.ActionEditorTabs.SelectedItem = editor.EntryPointsTab;
                queue(() =>
                {
                    var refs = Current<ActionReferencesWindow>();
                    refs.SearchBox.Text = "Monthly";
                    Assert.Single(refs.ReferenceList.Items);
                    queue(() =>
                    {
                        var panel = Current<ActionPanelWindow>();
                        Assert.Equal("Monthly report", panel.TitleBox.Text);
                        panel.TitleBox.Text = "Shared release";
                        Click(panel.SaveButton);
                    });
                    Click(refs.OpenButton);
                    Assert.Empty(refs.ReferenceList.Items);
                    refs.SearchBox.Clear();
                    Assert.Contains("Shared release", Assert.Single(refs.ReferenceList.Items.Cast<object>()).ToString());
                    refs.Close();
                });
                Click(editor.FindRefsButton);
                Assert.Equal("Monthly report", library.ObserverSnapshot.PanelLocations[0].Label);
                Click(editor.SaveLibraryButton);
            }, TimeSpan.FromSeconds(10)));
            Fire("Shared release", "default");
            Assert.Equal(new[] { "renamed", "repaired", "default" }, File.ReadAllLines(Path.Combine(folder.FullName, "receipt.txt")));
        }
        finally { folder.Delete(true); }
    });
}
