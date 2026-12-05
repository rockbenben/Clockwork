using System.IO;
using System.Text.Json;
using Clockwork.Core;

namespace Clockwork.Tests.Core;

public class ActionTemplateCallTests
{
    [Fact]
    public void Saved_shortcuts_run_updated_steps_with_separate_parameters_after_reload()
    {
        var directory = Directory.CreateTempSubdirectory("cw-template-call-");
        try
        {
            var path = Path.Combine(directory.FullName, ActionLibrary.FileName);
            var library = new ActionLibrary(path);
            var draft = library.Draft();
            var source = ActionTemplates.BuiltIn("launchOrSwitch");
            var program = (ActionProgram)source.Content;
            var open = ActionModules.Create("sys:openUrl");
            open.Inputs["url"].Value = "$$https://example.org/{target}";
            program.Steps = [open];
            draft.Templates.Add(new() { Key = "launchOrSwitch", Definition = source });
            foreach (var (key, target) in new[] { ("F1+1", "first"), ("F1+2", "second") })
                draft.HotkeyTriggers.Add(new() { Hotkey = key, Snapshot = new() { Name = target,
                    Content = new ActionTemplateCall { Key = "launchOrSwitch", Parameters = new() { ["target"] = target } } } });
            library.Save(draft);
            using var stored = JsonDocument.Parse(File.ReadAllText(path));
            Assert.Empty(stored.RootElement.GetProperty("actions").EnumerateArray());
            foreach (var rule in stored.RootElement.GetProperty("hotkeyTriggers").EnumerateArray())
            {
                var body = rule.GetProperty("snapshot").GetProperty("content");
                Assert.Equal("launchOrSwitch", body.GetProperty("key").GetString());
                Assert.False(body.TryGetProperty("steps", out _));
            }

            var opened = new List<string>();
            void RunKeys()
            {
                var doc = new ActionLibrary(path).Document;
                foreach (var binding in ActionHotkeyRouter.Resolve(doc, "").Values)
                {
                    var selected = Assert.Single(binding);
                    Assert.True(new ActionRuntime().Run(selected.Action, new() { OpenUrl = opened.Add }, selected.Document).Completed);
                }
            }
            RunKeys();
            open.Inputs["url"].Value = "$$https://example.org/changed/{target}";
            library.Save(draft);
            RunKeys();
            Assert.Equal(new[] { "https://example.org/first", "https://example.org/second",
                "https://example.org/changed/first", "https://example.org/changed/second" }, opened);
        }
        finally { directory.Delete(true); }
    }

    [Fact]
    public async Task Panel_gesture_startup_and_meeting_task_dispatch_the_current_template()
    {
        var step = ActionModules.Create("sys:openUrl");
        step.Inputs["url"].Value = "https://example.org/meeting";
        var source = new ActionDefinition { Name = "Meeting", Content = new ActionProgram { Steps = [step] } };
        ActionDefinition Binding() => new() { Name = "Meeting", Content = new ActionTemplateCall { Key = "meeting" } };
        var document = new ActionLibraryDocument
        {
            Templates = [new() { Key = "meeting", Definition = source }],
            StartupTriggers = [new() { Enabled = true, Snapshot = Binding() }],
            GestureShapes = [new() { Id = "right", Path = "R" }],
            GestureRules = [new() { ShapeId = "right", Snapshot = Binding() }],
            PanelLocations = [new() { Id = "tile", Template = new() { Key = "meeting" } }]
        };
        document.Validate();
        var opened = new List<string>();
        var host = new ActionFlowHost { OpenUrl = opened.Add };
        var runtime = new ActionRuntime();
        var tile = ActionPanelLayout.Resolve(document, "tile", "")!;
        Assert.True(runtime.Run(tile.Action, host, tile.Document).Completed);
        var gesture = new ActionGestureRouter(document).Resolve("R", "")!;
        Assert.True(runtime.Run(gesture.Action!, host, gesture.Document).Completed);
        await new Clockwork.Engine.ActionStartupPlan(document).RunAsync(
            (_, action, catalog, _) => runtime.RunAsync(action, host, catalog), _ => Task.FromResult(true), () => false);
        var (_, reminder) = ScenarioTemplates.Instantiate(ScenarioTemplates.All().Single(s => s.Key == "meetingMode"));
        var task = new ActionReminderPlan(reminder, document);
        Assert.True(runtime.Run(task.Action, host, task.Document).Completed);
        Assert.Equal(Enumerable.Repeat("https://example.org/meeting", 4), opened);
        Assert.Empty(document.Actions);
    }

    [Fact]
    public void Relinking_an_old_copy_preserves_settings_and_rejects_changed_steps()
    {
        var document = new ActionLibraryDocument();
        var copy = ActionDefinitions.Fresh(ActionTemplates.BuiltIn("launchOrSwitch"));
        copy.Name = "Project directory";
        var program = (ActionProgram)copy.Content;
        program.Variables.Single(v => v.Name == "target").DefaultValue = @"C:\work";
        Assert.Equal(@"C:\work", ActionTemplateCall.Match(copy, document)!.Parameters["target"]);
        program.Steps[0].Enabled = false;
        Assert.Null(ActionTemplateCall.Match(copy, document));
    }

    [Fact]
    public void Matching_skips_a_key_preset_when_an_unrelated_workflow_uses_chord_as_text()
    {
        var preset = new ActionTemplateOverride { Key = "custom." + Guid.NewGuid().ToString("N"),
            Definition = new() { Name = "Keys", Content = new BuiltinActionCall { Key = "keys" } } };
        var workflow = BuiltinActions.Definition("keys");
        ((ActionProgram)workflow.Content).Variables.Single(v => v.Name == "chord").DefaultValue = "not a key";
        Assert.Null(ActionTemplateCall.Match(workflow, new() { Templates = [preset] }));
    }

    [Fact]
    public void Upgrade_relinks_bodies_in_place_and_preserves_external_and_shared_targets()
    {
        var directory = Directory.CreateTempSubdirectory("cw-upgrade-hotkeys-");
        try
        {
            var file = Path.Combine(directory.FullName, ActionLibrary.FileName);
            var library = new ActionLibrary(file);
            ActionDefinition Copy(string name)
            {
                var action = ActionTemplates.BuiltIn("launchOrSwitch");
                action.Name = name;
                ((ActionProgram)action.Content).Variables[0].DefaultValue = name;
                return action;
            }
            var unused = Copy("unrelated");
            var external = Copy("project");
            var retained = Copy("scheduled");
            var changed = Copy("edited");
            ((ActionProgram)changed.Content).Steps[1].Then.Clear();
            var owned = Copy("private");
            var chooser = ActionTemplates.BuiltIn("powerSchedule");
            var old = new ActionLibraryDocument {
                Actions = [unused, external, retained, changed, chooser],
                HotkeyTriggers = [new() { ActionId = external.Id, Hotkey = "Alt+Z", InputParameter = "one" },
                    new() { ActionId = external.Id, Hotkey = "Alt+X", Enabled = false },
                    new() { ActionId = retained.Id, Hotkey = "Alt+Y" },
                    new() { ActionId = changed.Id, Hotkey = "Alt+T" },
                    new() { Snapshot = owned, Hotkey = "Alt+V" }] };
            library.Save(old);
            var bytes = File.ReadAllBytes(file);
            var reminders = new[] { new Reminder { LibraryAction = new() { ActionId = retained.Id } } };
            library.MigrateTemplateEntries(reminders);
            var upgraded = new ActionLibrary(file);
            var draft = upgraded.Draft();
            Assert.Equal(old.Actions.Select(a => a.Id), draft.Actions.Select(a => a.Id));
            Assert.IsType<ActionProgram>(draft.Resolve(unused.Id).Content);
            Assert.Equal(external.Name, ActionRuntime.Resolve(draft, external.Id).Name);
            Assert.Equal(old.HotkeyTriggers.Select(r => r.Id), draft.HotkeyTriggers.Select(r => r.Id));
            Assert.Equal("one", draft.HotkeyTriggers[0].InputParameter);
            Assert.False(draft.HotkeyTriggers[1].Enabled);
            Assert.All(draft.HotkeyTriggers.Take(2), r => { Assert.Null(r.Snapshot); Assert.Equal(external.Id, r.ActionId); });
            Assert.Equal(owned.Id, draft.HotkeyTriggers[4].Snapshot!.Id);
            foreach (int i in new[] { 0, 1, 2, 4 })
            {
                var action = draft.HotkeyTriggers[i].Resolve(draft);
                var call = Assert.IsType<BuiltinActionCall>(action.Content);
                Assert.Equal("launchOrSwitch", call.Key);
                Assert.Equal(action.Name, call.Parameters["target"]);
            }
            Assert.Equal(changed.Id, draft.HotkeyTriggers[3].ActionId);
            var backup = Assert.Single(Directory.GetFiles(Path.Combine(directory.FullName, "backup"), ActionLibrary.FileName, SearchOption.AllDirectories));
            Assert.Equal(bytes, File.ReadAllBytes(backup));

            // A shared binding deliberately created after the upgrade stays shared.
            draft.HotkeyTriggers.Add(new() { ActionId = unused.Id, Hotkey = "Alt+P" });
            upgraded.Save(draft);
            var saved = File.ReadAllBytes(file);
            new ActionLibrary(file).MigrateTemplateEntries(reminders);
            Assert.Equal(saved, File.ReadAllBytes(file));
        }
        finally { directory.Delete(true); }
    }

    [Fact]
    public void Upgrade_preserves_shared_entries_and_frozen_tasks_and_writes_only_the_library()
    {
        var folder = Directory.CreateTempSubdirectory("cw-entry-upgrade-");
        try
        {
            string path = Path.Combine(folder.FullName, ActionLibrary.FileName);
            string settings = Path.Combine(folder.FullName, ConfigPath.FileName);
            var library = new ActionLibrary(path);
            var shared = ActionTemplates.BuiltIn("away");
            var reminderOnly = ActionTemplates.BuiltIn("windowKeys");
            var retained = ActionTemplates.BuiltIn("typeLines");
            var edited = ActionTemplates.BuiltIn("away");
            ((ActionProgram)edited.Content).Steps.RemoveAt(1);
            var privateBody = ActionTemplates.BuiltIn("launchOrSwitch");
            var launch = new ActionPanelLaunch { Name = "Direct tile", Description = "Details",
                Operation = new() { Target = "clock.exe" }, AfterDelayMs = 18 };
            var directTemplate = launch.BuildAction();
            directTemplate.Id = Guid.NewGuid().ToString();
            var old = new ActionLibraryDocument
            {
                TemplateHotkeysMigrated = true,
                Templates = [new() { Key = "meeting", Definition = directTemplate }],
                Actions = [shared, reminderOnly, retained, edited],
                TrayActions = [retained.Id],
                StartupTriggers = [new() { ActionId = shared.Id, Enabled = false, DelayMs = 37 }],
                GestureShapes = [new() { Id = "right", Path = "R" }],
                GestureRules = [new() { ShapeId = "right", ActionId = shared.Id, InputParameter = "gesture" }],
                PanelLocations = [new() { Id = shared.Id, ActionId = shared.Id, Label = "tile", AfterDelayMs = 17 },
                    new() { ActionId = retained.Id }, new() { ActionId = edited.Id },
                    new() { DirectLaunch = launch }]
            };
            var config = new RootConfig { Reminders = [
                new() { Enabled = false, LibraryAction = new() { ActionId = reminderOnly.Id, RequireConfirmation = true } },
                new() { LibraryAction = new() { Snapshot = privateBody, CapturedVariables = new() {
                    ["target"] = JsonSerializer.SerializeToElement("example.exe") } } }] };
            library.Save(old);
            ConfigStore.Write(config, settings);
            var originalActions = File.ReadAllBytes(path);
            var originalSettings = File.ReadAllBytes(settings);
            library.MigrateTemplateEntries(config.Reminders);
            Assert.Equal(originalSettings, File.ReadAllBytes(settings));
            var backup = Assert.Single(Directory.GetFiles(Path.Combine(folder.FullName, "backup"), ActionLibrary.FileName, SearchOption.AllDirectories));
            Assert.Equal(originalActions, File.ReadAllBytes(backup));
            var saved = new ActionLibrary(path).Document;
            Assert.True(saved.TemplateEntriesMigrated);
            Assert.Equal(old.Actions.Select(a => a.Id), saved.Actions.Select(a => a.Id));
            Assert.Equal(shared.Id, saved.StartupTriggers[0].ActionId);
            Assert.IsType<ActionTemplateCall>(saved.Resolve(shared.Id).Content);
            Assert.False(saved.StartupTriggers[0].Enabled);
            Assert.Equal(37, saved.StartupTriggers[0].DelayMs);
            Assert.Equal(shared.Id, saved.GestureRules[0].ActionId);
            Assert.Equal("gesture", saved.GestureRules[0].InputParameter);
            Assert.Equal(shared.Id, saved.PanelLocations[0].ActionId);
            Assert.Equal("tile", saved.PanelLocations[0].Label);
            Assert.Equal(17, saved.PanelLocations[0].AfterDelayMs);
            Assert.Equal(edited.Id, saved.PanelLocations[2].ActionId);
            var tile = saved.PanelLocations[3];
            Assert.Equal("meeting", tile.Template!.Key);
            Assert.Null(tile.DirectLaunch);
            Assert.Equal(0, tile.AfterDelayMs);
            var body = (ActionProgram)ActionTemplateCall.Expand(tile.Resolve(saved), saved).Content;
            Assert.Equal("18", body.Steps.Last().Inputs["delayMs"].Value);
            Assert.Equal(launch.Id, tile.Resolve(saved).Id);
            Assert.Equal(launch.Description, tile.Resolve(saved).Description);
            Assert.True(config.Reminders[0].LibraryAction!.RequireConfirmation);
            Assert.Equal(reminderOnly.Id, config.Reminders[0].LibraryAction!.ActionId);
            Assert.Equal("windowKeys", Assert.IsType<BuiltinActionCall>(saved.Resolve(reminderOnly.Id).Content).Key);
            Assert.IsType<ActionProgram>(config.Reminders[1].LibraryAction!.Snapshot!.Content);
            Assert.Equal(privateBody.Id, config.Reminders[1].LibraryAction!.Snapshot!.Id);
            Assert.Equal("example.exe", new ActionReminderPlan(config.Reminders[1], saved).InitialVariables["target"]);
            var committed = File.ReadAllBytes(path);
            library.MigrateTemplateEntries(config.Reminders);
            Assert.Equal(committed, File.ReadAllBytes(path));
            Assert.Equal(originalSettings, File.ReadAllBytes(settings));
        }
        finally { folder.Delete(true); }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Only_a_guaranteed_adjacent_action_picker_excludes_a_dynamic_schedule_reference(bool enabled)
    {
        var chooser = ActionTemplates.BuiltIn("powerSchedule");
        var program = (ActionProgram)chooser.Content;
        var picker = ActionReferenceIndex.Steps(program.Steps).Single(step => step.Module == ActionTextSelect.Key);
        picker.Enabled = enabled;
        var target = ActionTemplates.BuiltIn("away");
        var refs = new ActionReferenceIndex(new() { Actions = [chooser, target] }).ForAction(target.Id);
        Assert.Equal(!enabled, refs.Any(reference => reference.Confidence == ActionReferenceConfidence.Dynamic));
    }

    [Fact]
    public void Window_template_keeps_only_overrides_and_inherits_new_defaults()
    {
        var source = ActionTemplates.BuiltIn("windowKeys");
        var call = new ActionTemplateCall { Key = "windowKeys" };
        var window = (WindowOperation)call.Apply(source);
        window.Process = "notepad";
        window.KeyCombo = null;
        call.Capture(source, window);
        Assert.Equal(2, call.WindowSettings!.Count);
        ((WindowOperation)source.Content).ReadyDelayMs = 250;
        var current = (WindowOperation)ConfigStore.DeepClone(call).Apply(source);
        Assert.Equal("notepad", current.Process);
        Assert.Null(current.KeyCombo);
        Assert.Equal(250, current.EffectiveReadyDelayMs);
    }
}
