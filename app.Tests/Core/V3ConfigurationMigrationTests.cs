using System.IO;
using System.Text;
using System.Text.Json;
using Clockwork.Core;
using Clockwork.Engine;

namespace Clockwork.Tests.Core;

public sealed class V3ConfigurationMigrationTests : IDisposable
{
    [Fact]
    public void Optional_real_configuration_copy_migrates_and_validates()
    {
        string? source = Environment.GetEnvironmentVariable("CW_V3_SAMPLE");
        Assert.SkipWhen(string.IsNullOrEmpty(source), "Set CW_V3_SAMPLE to validate a local v3 file without modifying it.");
        byte[] active = File.ReadAllBytes(source!);
        using var activeReader = new StreamReader(new MemoryStream(active), Encoding.UTF8, true);
        var activeRoot = System.Text.Json.Nodes.JsonNode.Parse(activeReader.ReadToEnd())!.AsObject();
        string legacyPath = V3ConfigurationMigration.IsV3(activeRoot) ? source! : source + ".v3.bak";
        byte[] original = File.ReadAllBytes(legacyPath);
        if (legacyPath != source)
        {
            string libraryPath = Path.Combine(Path.GetDirectoryName(source!)!, ActionLibrary.FileName);
            byte[] savedLibrary = File.ReadAllBytes(libraryPath);
            File.WriteAllBytes(Settings, active); File.WriteAllBytes(Actions, savedLibrary); File.WriteAllBytes(Settings + ".v3.bak", original);
            V3ConfigurationMigration.RepairGeneratedLibrary(Settings);
            var repaired = new ActionLibrary(Actions).Document;
            var bodies = repaired.Actions.Concat(repaired.StartupTriggers.Select(entry => entry.Resolve(repaired)))
                .Concat(repaired.GestureRules.Where(rule => !rule.Blocked).Select(rule => rule.Resolve(repaired))).ToArray();
            Assert.Contains(bodies, action => action.Content is StartProgramOperation);
            Assert.Contains(bodies, action => action.Content is VolumeOperation);
            Assert.Contains(bodies, action => action.Content is KeysOperation);
            Assert.Contains(bodies, action => action.Content is WindowOperation);
            byte[] repairedBytes = File.ReadAllBytes(Actions);
            V3ConfigurationMigration.RepairGeneratedLibrary(Settings);
            Assert.Equal(repairedBytes, File.ReadAllBytes(Actions));
            Assert.Equal(active, File.ReadAllBytes(Settings));
            Assert.Equal(original, File.ReadAllBytes(Settings + ".v3.bak"));
            Assert.Equal(savedLibrary, File.ReadAllBytes(libraryPath)); Assert.Equal(active, File.ReadAllBytes(source!));
            File.Delete(Actions); File.Delete(Settings + ".v3.bak");
        }
        File.WriteAllBytes(Settings, original);
        using var reader = new StreamReader(new MemoryStream(original), Encoding.UTF8, true);
        var legacy = System.Text.Json.Nodes.JsonNode.Parse(reader.ReadToEnd())!.AsObject(); Assert.True(V3ConfigurationMigration.IsV3(legacy));
        _ = V3ConfigurationMigration.Migrate(Settings, original, legacy);
        new ActionLibrary(Actions).Document.Validate();
        Assert.Equal(active, File.ReadAllBytes(source!)); Assert.Equal(original, File.ReadAllBytes(legacyPath));
        Assert.Equal(original, File.ReadAllBytes(Settings + ".v3.bak"));
    }

    private readonly string _directory = Path.Combine(Path.GetTempPath(), "cw-v3-" + Guid.NewGuid().ToString("N"));
    private string Settings => Path.Combine(_directory, "clockwork.settings.json");
    private string Actions => Path.Combine(_directory, ActionLibrary.FileName);
    public V3ConfigurationMigrationTests() => Directory.CreateDirectory(_directory);
    public void Dispose() => Directory.Delete(_directory, true);

    private const string Source = """
        {"launchSteps":[{"id":"startup","kind":"app","target":"test.exe","delayMs":0}],
         "actionGroups":[{"id":"group","name":"Test","hotkey":"Ctrl+Alt+J","showInTray":true,
           "steps":[{"kind":"prompt","message":"Name?","outputVar":"name"},{"kind":"text","text":"Hello {name}"}]}],
         "panelPages":[{"name":"Tools","forProcess":"notepad.exe","steps":[{"kind":"group","groupId":"group"}]}],
         "gestures":[{"kind":"keys","combo":"Ctrl+C","gesture":"U"}],
         "reminders":[{"id":"r","message":"Keep","onYes":{"type":"group","target":"group"}},
           {"id":"silent","silentGroupId":"group"}],"sites":[],"settings":{"panelSchema":5,"startupDelaySeconds":0}}
        """;

    [Theory]
    [InlineData("launchSteps")]
    [InlineData("actionGroups")]
    [InlineData("panelPages")]
    [InlineData("gestures")]
    public void Every_legacy_root_marker_is_converted_before_strict_current_schema_reading(string marker)
    {
        string source = "{\"" + marker + "\":[]}";
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<RootConfig>(source, ConfigStore.JsonOptions));
        File.WriteAllText(Settings, source);
        _ = ConfigStore.Read(Settings, out _, out bool unreadable); Assert.False(unreadable);
        Assert.Equal(source, File.ReadAllText(Settings + ".v3.bak"));
        Assert.DoesNotContain(marker, File.ReadAllText(Settings));
    }

    [Fact]
    public void Gesture_upgrade_preserves_path_scope_and_wait_after_simple_operations()
    {
        const string source = """
            {"gestures":[{"kind":"keys","combo":"Ctrl+C","gesture":"U","forProcess":"NOTEPAD.EXE","delayMs":300},
              {"kind":"app","target":"test.exe","gesture":"U","delayMs":500}]}
            """;
        File.WriteAllText(Settings, source);
        _ = ConfigStore.Read(Settings, out _, out bool unreadable); Assert.False(unreadable);
        var document = new ActionLibrary(Actions).Document;
        Assert.Empty(document.Actions);
        Assert.Equal("U", Assert.Single(document.GestureShapes).Path);
        var router = new ActionGestureRouter(document);
        var local = router.Resolve("U", "notepad")!;
        Assert.Equal("Ctrl+C", Assert.IsType<KeysOperation>(local.Action!.Content).Combo);
        Assert.Equal(0, local.Rule.DelayMs); Assert.Equal(300, local.Rule.AfterDelayMs);
        var global = router.Resolve("U", "other")!;
        Assert.Equal("test.exe", Assert.IsType<StartProgramOperation>(global.Action!.Content).Target);
        Assert.Equal("", global.Rule.SceneId);
        Assert.Equal(0, global.Rule.DelayMs); Assert.Equal(500, global.Rule.AfterDelayMs);
        Assert.Equal(source, File.ReadAllText(Settings + ".v3.bak"));
    }

    [Theory]
    [InlineData("")]
    [InlineData("gesture")]
    [InlineData("tray")]
    [InlineData("workflow")]
    [InlineData("dynamic")]
    public void Gesture_repair_moves_only_the_original_independently_used_body(string otherUse)
    {
        const string source = """{"gestures":[{"kind":"keys","combo":"Ctrl+C","gesture":"U","forProcess":"notepad","delayMs":0}]}""";
        File.WriteAllText(Settings, source);
        _ = ConfigStore.Read(Settings, out _, out bool unreadable); Assert.False(unreadable);
        var library = new ActionLibrary(Actions);
        var document = library.Draft();
        var rule = Assert.Single(document.GestureRules);
        var body = Assert.IsType<ActionDefinition>(rule.Snapshot);
        rule.Snapshot = null; rule.ActionId = body.Id; rule.DelayMs = 812; rule.AfterDelayMs = 310;
        rule.InputParameter = "saved";
        document.Actions.Add(body);
        switch (otherUse)
        {
            case "gesture": document.GestureRules.Add(new() { ActionId = body.Id, ShapeId = rule.ShapeId }); break;
            case "tray": document.TrayActions.Add(body.Id); break;
            case "workflow":
            case "dynamic":
                var call = ActionModules.Create("sys:runAction");
                call.Inputs["actionId"].Value = otherUse == "dynamic" ? "$= {target}" : body.Id;
                document.Actions.Add(new() { Name = "Caller", Content = new ActionProgram {
                    Variables = [new() { Name = "target", DefaultValue = body.Id }], Steps = [call] } });
                break;
        }
        library.Save(document);
        V3ConfigurationMigration.RepairGeneratedLibrary(Settings);
        var repaired = new ActionLibrary(Actions).Document;
        var selection = new ActionGestureRouter(repaired).Resolve("U", "notepad")!;
        Assert.Equal(body.Id, selection.Action!.Id);
        Assert.Equal(rule.Id, selection.Rule.Id);
        Assert.Equal(rule.ShapeId, selection.Rule.ShapeId);
        Assert.Equal(rule.SceneId, selection.Rule.SceneId);
        Assert.Equal(812, selection.Rule.DelayMs); Assert.Equal(310, selection.Rule.AfterDelayMs);
        Assert.Equal("saved", selection.Rule.InputParameter);
        Assert.Equal(otherUse == "", selection.Rule.Snapshot != null);
        Assert.Equal(otherUse != "", repaired.Actions.Any(a => a.Id == body.Id));
        byte[] saved = File.ReadAllBytes(Actions);
        V3ConfigurationMigration.RepairGeneratedLibrary(Settings);
        Assert.Equal(saved, File.ReadAllBytes(Actions));
    }

    [Fact]
    public void Interrupted_settings_write_can_retry_the_already_committed_action_library()
    {
        File.WriteAllText(Settings, Source);
        using (new FileStream(Settings, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            _ = ConfigStore.Read(Settings, out _, out bool unreadable); Assert.True(unreadable);
            Assert.Equal(Source, File.ReadAllText(Settings));
            Assert.NotEmpty(new ActionLibrary(Actions).Document.Actions);
        }
        byte[] library = File.ReadAllBytes(Actions);
        _ = ConfigStore.Read(Settings, out _, out bool failed); Assert.False(failed);
        Assert.Equal(library, File.ReadAllBytes(Actions));
        Assert.Equal(Source, File.ReadAllText(Settings + ".v3.bak"));
    }

    [Fact]
    public async Task Basic_actions_keep_startup_time_rules_and_scheduled_actions_keep_their_own_time()
    {
        File.WriteAllText(Settings, """
            {"launchSteps":[
                {"kind":"volume","volumeAction":"mute","days":[1],"onlyBefore8":true,"delayMs":300},
                {"kind":"keys","combo":"Ctrl+C","delayMs":0},
                {"kind":"window","windowAction":"minimize","process":"*","delayMs":0}],
             "reminders":[{"id":"scheduled","time":"14:30","scheduledAction":{"kind":"volume","volumeAction":"set","volumeLevel":65}}]}
            """);
        var config = ConfigStore.Read(Settings, out _, out bool unreadable);
        Assert.False(unreadable);
        var document = new ActionLibrary(Actions).Document;
        Assert.Empty(document.Actions);
        Assert.IsType<VolumeOperation>(document.StartupTriggers[0].Snapshot!.Content);
        Assert.IsType<KeysOperation>(document.StartupTriggers[1].Snapshot!.Content);
        Assert.IsType<WindowOperation>(document.StartupTriggers[2].Snapshot!.Content);
        var startup = document.StartupTriggers[0];
        Assert.Equal([1], startup.TimeRule!.Days);
        Assert.Equal(new TimeOnly(8, 0), startup.TimeRule.Before);
        Assert.Equal(300, startup.AfterDelayMs);

        var reminder = Assert.Single(config.Reminders);
        Assert.Equal("14:30", reminder.Time);
        var scheduled = new ActionReminderPlan(reminder, document);
        Assert.Equal(0.65, Assert.IsType<VolumeOperation>(scheduled.Action.Content).Level);

        var executed = new List<string>();
        var waits = new List<int>();
        var plan = new ActionStartupPlan(document);
        Task RunAt(DateTime time) => plan.RunAsync((_, action, _, _) => {
            executed.Add(Assert.IsAssignableFrom<BasicOperation>(action.Content).Kind);
            return Task.FromResult(new ActionFlowResult(true, false, new Dictionary<string, object>(), []));
        }, ms => { waits.Add(ms); return Task.FromResult(true); }, () => false, now: () => time);

        await RunAt(new DateTime(2026, 11, 16, 8, 0, 0));
        Assert.Equal(["keys", "window"], executed);
        Assert.Empty(waits);
        executed.Clear();
        await RunAt(new DateTime(2026, 11, 16, 7, 59, 0));
        Assert.Equal(["volume", "keys", "window"], executed);
        Assert.Equal([300], waits);
    }

    [Fact]
    public void Basic_window_close_does_not_act_on_another_window_when_its_target_is_missing()
    {
        var operation = new WindowOperation { Operation = "close", Process = "missing", WaitSeconds = 1 };
        long elapsed = 0;
        var result = ActionFlowRunner.Run(operation, new()
        {
            OpenUrl = _ => Assert.Fail("Unexpected URL"),
            CreateWindowProbe = _ => new MissingWindow(),
            CreateWindowOperations = () => throw new InvalidOperationException("Unexpected window operation"),
            MonotonicMilliseconds = () => elapsed,
            Wait = _ => { elapsed += 1000; return true; }
        });
        Assert.True(result.Completed);
        Assert.DoesNotContain(result.Events, entry => entry.Module == ActionWindowOperations.Key);
    }

    private sealed class MissingWindow : IActionWindowProbe
    {
        public ActionWindowScan Check(Func<bool> cancelled) => new([]);
        public void Dispose() { }
    }

    [Fact]
    public void Startup_delays_belong_to_entries_and_plain_bodies_keep_their_native_types()
    {
        string folder = Path.Combine(_directory, "folder"); Directory.CreateDirectory(folder);
        var rows = new[] {
            new { kind = "app", target = "tool.exe", delayMs = 300 }, new { kind = "url", target = "https://example.com", delayMs = 500 },
            new { kind = "path", target = folder, delayMs = 100 }, new { kind = "path", target = "document.txt", delayMs = 0 } };
        File.WriteAllText(Settings, JsonSerializer.Serialize(new { launchSteps = rows }));
        _ = ConfigStore.Read(Settings, out _, out bool unreadable); Assert.False(unreadable);
        var document = new ActionLibrary(Actions).Document;
        Assert.Empty(document.Actions);
        Assert.IsType<StartProgramOperation>(document.StartupTriggers[0].Snapshot!.Content);
        Assert.IsType<UrlOperation>(document.StartupTriggers[1].Snapshot!.Content);
        Assert.IsType<OpenFolderOperation>(document.StartupTriggers[2].Snapshot!.Content);
        Assert.IsType<OpenFileOperation>(document.StartupTriggers[3].Snapshot!.Content);
        Assert.Equal(new[] { 300, 500, 100, 0 }, document.StartupTriggers.Select(e => e.AfterDelayMs));
        Assert.All(document.StartupTriggers, entry => Assert.Equal(0, entry.DelayMs));
    }

    [Fact]
    public async Task A_migrated_panel_launch_keeps_its_arguments_and_waits_after_a_handled_failure()
    {
        File.WriteAllText(Settings, """
            {"panelPages":[{"name":"Tools","steps":[{"kind":"app","label":"Run tool","target":"C:\\Apps\\tool.exe",
                "args":"--name {literal}","workDir":"C:\\Apps","windowStyle":"minimized","delayMs":200}]}]}
            """);
        _ = ConfigStore.Read(Settings, out _, out bool unreadable);
        Assert.False(unreadable);
        var library = new ActionLibrary(Actions).Document;
        Assert.Empty(library.Actions);
        var location = Assert.Single(library.PanelLocations);
        Assert.Equal(200, location.DirectLaunch!.AfterDelayMs);
        var selection = ActionPanelLayout.Resolve(library, location.Id, null)!;
        Assert.Equal("Run tool", ActionPanelLayout.Title(selection));
        Assert.Null(ActionRuntime.Find(library, selection.Action.Id));

        var requests = new List<ActionRunProcessRequest>();
        long elapsed = 0;
        var result = await new ActionRuntime().RunAsync(selection.Action, new()
        {
            OpenUrl = _ => Assert.Fail("Unexpected URL"),
            RunProcess = (request, _) => {
                Assert.Equal(0, elapsed);
                requests.Add(request);
                return Task.FromResult(new ActionModuleResult(false, new(), "fake failure"));
            },
            MonotonicMilliseconds = () => elapsed,
            Wait = ms => { elapsed += ms; return true; }
        }, selection.Document);
        var launch = Assert.Single(requests);
        Assert.Equal(@"C:\Apps\tool.exe", launch.Path);
        Assert.Equal("--name {literal}", launch.Arguments);
        Assert.Equal(@"C:\Apps", launch.WorkingDirectory);
        Assert.Equal("2", launch.WindowStyle);
        Assert.False(launch.ActivateIfRunning);
        Assert.True(result.Completed);
        Assert.Equal(200, elapsed);
    }

    [Fact]
    public void A_panel_launch_keeps_powershell_interpreter_selection_for_a_script_target()
    {
        File.WriteAllText(Settings, """
            {"panelPages":[{"name":"Tools","steps":[{"kind":"app","target":"tool.ps1","delayMs":200},
              {"kind":"path","target":"tool.ps1","delayMs":200}]}]}
            """);
        _ = ConfigStore.Read(Settings, out _, out bool unreadable);
        Assert.False(unreadable);
        var library = new ActionLibrary(Actions).Document;
        var launch = library.PanelLocations[0].DirectLaunch!;
        Assert.Equal("tool.ps1", launch.Operation.Target);
        var program = Assert.IsType<ActionProgram>(launch.BuildAction().Content);
        Assert.Equal(ActionRun.PowerShellBindings("tool.ps1", "", ""), (program.Steps[0].Inputs["path"].Value, program.Steps[0].Inputs["arg"].Value));
        Assert.Null(library.PanelLocations[1].DirectLaunch);
        Assert.IsType<ActionProgram>(library.Resolve(library.PanelLocations[1].ActionId).Content);
    }

    [Fact]
    public void Separating_the_final_startup_delay_retains_the_delays_between_repetitions()
    {
        File.WriteAllText(Settings, """{"launchSteps":[{"kind":"url","target":"https://example.com","repeat":3,"delayMs":300}]}""");
        _ = ConfigStore.Read(Settings, out _, out bool unreadable); Assert.False(unreadable);
        var document = new ActionLibrary(Actions).Document;
        int opened = 0; List<int> delays = [];
        var result = ActionFlowRunner.Run(document.StartupTriggers[0].Snapshot!.Content, new() { OpenUrl = _ => opened++, Wait = ms => { delays.Add(ms); return true; } });
        Assert.True(result.Completed); Assert.Equal(3, opened); Assert.Equal(300, document.StartupTriggers[0].AfterDelayMs);
        Assert.Equal(600, delays.Sum());
    }

    [Fact]
    public void Startup_programs_keep_explicit_elevation_and_other_launch_options()
    {
        File.WriteAllText(Settings, """
            {"launchSteps":[{"kind":"app","target":"C:\\Tools\\tool.exe","enabled":false,"elevated":true,
                "windowStyle":"minimized","altTargets":"D:\\Tools\\tool.exe","delayMs":300}]}
            """);
        _ = ConfigStore.Read(Settings, out _, out bool unreadable); Assert.False(unreadable);
        var document = new ActionLibrary(Actions).Document;
        var program = Assert.IsType<StartProgramOperation>(Assert.Single(document.StartupTriggers).Snapshot!.Content);
        Assert.True(program.RunAs); Assert.True(program.ActivateIfRunning); Assert.Equal("2", program.WindowStyle);
        Assert.Equal(@"D:\Tools\tool.exe", program.AlternativePath); Assert.False(document.StartupTriggers[0].Enabled);
        ActionLaunchRequest? request = null;
        Assert.True(ActionFlowRunner.Run(program, new() { OpenUrl = _ => Assert.Fail("Unexpected URL"), Launch = (value, _) => request = value }).Completed);
        Assert.NotNull(request); Assert.True(request.RunAs); Assert.True(request.ActivateIfRunning);
    }

    [Fact]
    public void Repeated_startup_and_tray_programs_keep_elevation()
    {
        File.WriteAllText(Settings, """
            {"launchSteps":[{"kind":"app","target":"test.exe","elevated":true,"repeat":2,"delayMs":0}],
             "actionGroups":[{"id":"manual","name":"Manual","steps":[{"kind":"app","target":"test.exe","elevated":true}]}]}
            """);
        _ = ConfigStore.Read(Settings, out _, out bool unreadable); Assert.False(unreadable);
        var document = new ActionLibrary(Actions).Document;
        var startup = Assert.IsType<ActionProgram>(Assert.Single(document.StartupTriggers).Snapshot!.Content);
        var launch = Assert.Single(Assert.Single(startup.Steps).Then);
        Assert.Equal(ActionRun.Key, launch.Module);
        Assert.Equal("true", launch.Inputs["runas"].Value);
        Assert.True(Assert.IsType<StartProgramOperation>(document.Resolve(Assert.Single(document.TrayActions)).Content).RunAs);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public void Startup_elevation_repair_only_updates_exact_generated_pairs(bool interrupted, bool edited)
    {
        byte[] source = Encoding.UTF8.GetBytes("""
            {"launchSteps":[{"kind":"app","target":"test.exe","elevated":true,"onlyBefore8":true,"delayMs":300}]}
            """);
        File.WriteAllBytes(Settings, source);
        _ = ConfigStore.Read(Settings, out _, out bool unreadable); Assert.False(unreadable);
        var library = new ActionLibrary(Actions);
        var previous = library.Draft();
        var shared = ShareStartupBody(previous);
        Assert.IsType<StartProgramOperation>(shared.Content).RunAs = false;
        if (edited) previous.StartupTriggers[0].DelayMs = 42;
        library.Save(previous);
        byte[] before = File.ReadAllBytes(Actions);

        if (interrupted) {
            File.WriteAllBytes(Settings, source);
            _ = ConfigStore.Read(Settings, out _, out unreadable); Assert.False(unreadable);
        }
        else V3ConfigurationMigration.RepairGeneratedLibrary(Settings);

        var repaired = new ActionLibrary(Actions).Document;
        var entry = Assert.Single(repaired.StartupTriggers);
        Assert.Equal(!edited, Assert.IsType<StartProgramOperation>(entry.Resolve(repaired).Content).RunAs);
        Assert.Equal(!edited, entry.Snapshot != null);
        Assert.Equal(previous.StartupTriggers[0].Id, entry.Id);
        Assert.Equal(new TimeOnly(8, 0), entry.TimeRule!.Before);
        Assert.Equal(300, entry.AfterDelayMs);
        Assert.Equal(source, File.ReadAllBytes(Settings + ".v3.bak"));
        if (edited) Assert.Equal(before, File.ReadAllBytes(Actions));
    }

    private static ActionDefinition ShareStartupBody(ActionLibraryDocument document)
    {
        var entry = Assert.Single(document.StartupTriggers);
        var body = Assert.IsType<ActionDefinition>(entry.Snapshot);
        entry.Snapshot = null;
        entry.ActionId = body.Id;
        document.Actions.Add(body);
        return body;
    }

    [Fact]
    public void Startup_bodies_with_legacy_callers_remain_shared_on_fresh_upgrade()
    {
        File.WriteAllText(Settings, """
            {"launchSteps":[{"id":"reused","kind":"url","target":"https://example.com","delayMs":300},
              {"id":"standalone","kind":"app","target":"tool.exe","delayMs":500}],
             "actionGroups":[{"id":"group","name":"Caller","steps":[{"kind":"step","refId":"reused","delayMs":0}]}]}
            """);
        _ = ConfigStore.Read(Settings, out _, out bool unreadable);
        Assert.False(unreadable);
        var library = new ActionLibrary(Actions).Document;
        var shared = library.StartupTriggers[0];
        Assert.Null(shared.Snapshot);
        Assert.IsType<UrlOperation>(shared.Resolve(library).Content);
        Assert.IsType<StartProgramOperation>(library.StartupTriggers[1].Snapshot!.Content);
        var caller = Assert.Single(library.Actions, action => action.Name == "Caller");
        var call = Assert.Single(Assert.IsType<ActionProgram>(caller.Content).Steps);
        Assert.Equal(shared.ActionId, call.Inputs["actionId"].Value);
    }

    [Theory]
    [InlineData("startup")]
    [InlineData("tray")]
    [InlineData("reminder")]
    [InlineData("workflow")]
    [InlineData("dynamic")]
    public void Repair_keeps_generated_bodies_with_other_uses(string use)
    {
        File.WriteAllText(Settings, """{"launchSteps":[{"kind":"url","target":"https://example.com","delayMs":300}]}""");
        var config = ConfigStore.Read(Settings, out _, out bool unreadable);
        Assert.False(unreadable);
        var library = new ActionLibrary(Actions);
        var document = library.Draft();
        var shared = ShareStartupBody(document);
        switch (use)
        {
            case "startup": document.StartupTriggers.Add(new() { ActionId = shared.Id }); break;
            case "tray": document.TrayActions.Add(shared.Id); break;
            case "reminder":
                config.Reminders.Add(new() { LibraryAction = new() { ActionId = shared.Id } });
                ConfigStore.Write(config, Settings);
                break;
            default:
                var call = ActionModules.Create("sys:runAction");
                call.Inputs["actionId"].Value = use == "workflow" ? shared.Id : "$= \"" + shared.Id + "\"";
                document.Actions.Add(new() { Name = "Caller", Content = new ActionProgram { Steps = [call] } });
                break;
        }
        library.Save(document);
        byte[] before = File.ReadAllBytes(Actions);
        V3ConfigurationMigration.RepairGeneratedLibrary(Settings);
        Assert.Equal(before, File.ReadAllBytes(Actions));
    }

    [Fact]
    public void A_retry_converts_the_shared_pair_committed_by_the_previous_release()
    {
        byte[] source = Encoding.UTF8.GetBytes("""{"launchSteps":[{"kind":"app","target":"tool.exe","delayMs":300}]}""");
        File.WriteAllBytes(Settings, source);
        _ = ConfigStore.Read(Settings, out _, out bool unreadable);
        Assert.False(unreadable);
        byte[] expected = File.ReadAllBytes(Actions);
        var library = new ActionLibrary(Actions);
        var previous = library.Draft();
        ShareStartupBody(previous);
        library.Save(previous);

        File.WriteAllBytes(Settings, source);
        _ = ConfigStore.Read(Settings, out _, out unreadable);
        Assert.False(unreadable);
        Assert.Equal(expected, File.ReadAllBytes(Actions));
        Assert.Equal(source, File.ReadAllBytes(Settings + ".v3.bak"));
    }

    private void WriteEarlierGeneratedLibrary()
    {
        File.WriteAllText(Settings + ".v3.bak", """{"launchSteps":[{"kind":"url","target":"https://example.com","delayMs":300}]}""");
        ConfigStore.Write(new RootConfig(), Settings);
        var action = new ActionDefinition { Id = "v3-1f77b50860dbf5e8a8757f4341189b3d", Name = "url", Content = new ActionProgram {
            Steps = [new() { Id = "v3-ddff8253de00632f7bc58533a9c76963", Module = "sys:openUrl", Inputs = new() {
                ["url"] = new() { Value = "$= \"https://example.com\"" }, ["stopIfFail"] = new() { Value = "false" } } },
                new() { Id = "v3-fe6a719029611a25c579aca6b75fdc86", Module = "sys:delay", Inputs = new() { ["delayMs"] = new() { Value = "300" } } }] } };
        new ActionLibrary(Actions).Save(new() { Actions = [action], StartupTriggers = [new() {
            Id = "v3-b8612f09da88f422c7d8c22021bd98d2", ActionId = action.Id, Enabled = true }] });
    }

    [Fact]
    public void Earlier_generated_wrapper_is_repaired_in_place_without_touching_settings_or_backup()
    {
        WriteEarlierGeneratedLibrary(); byte[] settings = File.ReadAllBytes(Settings), backup = File.ReadAllBytes(Settings + ".v3.bak");
        V3ConfigurationMigration.RepairGeneratedLibrary(Settings);
        var document = new ActionLibrary(Actions).Document;
        Assert.Empty(document.Actions);
        var entry = Assert.Single(document.StartupTriggers);
        Assert.IsType<UrlOperation>(entry.Snapshot!.Content);
        Assert.Equal(300, entry.AfterDelayMs);
        Assert.Equal(settings, File.ReadAllBytes(Settings)); Assert.Equal(backup, File.ReadAllBytes(Settings + ".v3.bak"));
        byte[] library = File.ReadAllBytes(Actions); V3ConfigurationMigration.RepairGeneratedLibrary(Settings);
        Assert.Equal(library, File.ReadAllBytes(Actions));
    }

    [Theory]
    [InlineData("body")]
    [InlineData("name")]
    [InlineData("entry")]
    public void Repair_preserves_user_edited_generated_actions_and_entries(string edit)
    {
        WriteEarlierGeneratedLibrary(); var library = new ActionLibrary(Actions); var document = library.Draft();
        if (edit == "body") ((ActionProgram)document.Actions[0].Content).Steps[0].Inputs["url"].Value = "https://changed.example.com";
        else if (edit == "name") document.Actions[0].Name = "My action";
        else document.StartupTriggers[0].DelayMs = 17;
        library.Save(document); byte[] original = File.ReadAllBytes(Actions);
        V3ConfigurationMigration.RepairGeneratedLibrary(Settings);
        Assert.Equal(original, File.ReadAllBytes(Actions));
    }

    [Fact]
    public void PowerShell_migration_selects_an_interpreter_at_runtime_and_keeps_arguments_literal()
    {
        string script = Path.Combine(_directory, "script.ps1");
        File.WriteAllText(script, "Write-Output 'test'", new UTF8Encoding(true));
        File.WriteAllText(Settings, JsonSerializer.Serialize(new { launchSteps = new[] {
            new { kind = "app", target = script, args = "-Name \"{literal}\"", delayMs = 0 } } }));
        _ = ConfigStore.Read(Settings, out _, out bool unreadable); Assert.False(unreadable);
        var program = Assert.IsType<StartProgramOperation>(Assert.Single(new ActionLibrary(Actions).Document.StartupTriggers).Snapshot!.Content);
        ActionLaunchRequest? request = null;
        var result = ActionFlowRunner.Run(program, new() { OpenUrl = _ => Assert.Fail("Unexpected URL"), Launch = (value, _) => request = value });
        Assert.True(result.Completed); Assert.NotNull(request);
        var prepared = new ActionLauncher(Path.Combine(_directory, "Clockwork.exe")).Prepare(request);
        Assert.Equal(LaunchTarget.PowerShellExe, prepared.FileName);
        Assert.Equal(LaunchTarget.PowerShellFileArgs(script, "-Name \"{literal}\""), prepared.Arguments);
        Assert.False(request.ActivateIfRunning);
    }

    [Fact]
    public void Missing_window_does_not_close_the_foreground_window_or_stop_later_steps()
    {
        File.WriteAllText(Settings, """
            {"actionGroups":[{"id":"windows","name":"Windows","steps":[
              {"kind":"window","windowAction":"close","process":"missing","waitForWindowSeconds":1,"delayMs":0},
              {"kind":"url","target":"https://example.com/","delayMs":0}]}]}
            """);
        _ = ConfigStore.Read(Settings, out _, out bool unreadable); Assert.False(unreadable);
        var program = Assert.IsType<ActionProgram>(Assert.Single(new ActionLibrary(Actions).Document.Actions).Content);
        bool opened = false;
        long elapsed = 0;
        var result = ActionFlowRunner.Run(program, new() { CreateWindowProbe = _ => new MissingWindow(), OpenUrl = _ => opened = true,
            MonotonicMilliseconds = () => elapsed, Wait = _ => { elapsed += 1000; return true; } });
        Assert.True(result.Completed); Assert.True(opened);
    }

    [Fact]
    public void Migrated_prompt_values_are_url_encoded_once_and_unknown_placeholders_remain_literal()
    {
        File.WriteAllText(Settings, """
            {"actionGroups":[{"id":"search","name":"Search","steps":[
              {"kind":"prompt","message":"Search?","outputVar":"query","delayMs":0},
              {"kind":"url","target":"https://example.com/?q={query}&unknown={missing}","delayMs":0}]}]}
            """);
        _ = ConfigStore.Read(Settings, out _, out bool unreadable); Assert.False(unreadable);
        var program = Assert.IsType<ActionProgram>(Assert.Single(new ActionLibrary(Actions).Document.Actions).Content);
        string? opened = null;
        var result = ActionFlowRunner.Run(program, new()
        {
            ReadUserInput = (_, _) => new(true, "中文 a&b\r\nx"), OpenUrl = url => opened = url
        });
        Assert.True(result.Completed);
        Assert.Equal("https://example.com/?q=" + Uri.EscapeDataString("中文 a&b  x") + "&unknown={missing}", opened);
    }

    [Fact]
    public void Declining_a_migrated_confirmation_stops_following_steps()
    {
        File.WriteAllText(Settings, """
            {"actionGroups":[{"id":"confirm","name":"Confirm","steps":[
              {"kind":"message","message":"Continue?","confirm":true,"delayMs":0},
              {"kind":"url","target":"https://example.com/","delayMs":0}]}]}
            """);
        _ = ConfigStore.Read(Settings, out _, out bool unreadable); Assert.False(unreadable);
        var program = Assert.IsType<ActionProgram>(Assert.Single(new ActionLibrary(Actions).Document.Actions).Content);
        bool opened = false;
        var result = ActionFlowRunner.Run(program, new() { ShowMessageBox = (_, _) => "No", OpenUrl = _ => opened = true });
        Assert.False(opened); Assert.True(result.Stopped);
    }

    [Fact]
    public void Read_migrates_all_entry_points_preserves_bytes_and_is_idempotent()
    {
        File.WriteAllText(Settings, Source, new UTF8Encoding(true));
        byte[] original = File.ReadAllBytes(Settings);
        var config = ConfigStore.Read(Settings, out _, out bool unreadable);
        Assert.False(unreadable);
        Assert.Equal(original, File.ReadAllBytes(Settings + ".v3.bak"));
        Assert.Equal("Keep", config.Reminders[0].Message);
        Assert.True(config.Reminders[0].LibraryAction!.RequireConfirmation);
        Assert.False(config.Reminders[1].LibraryAction!.RequireConfirmation);
        Assert.Equal(0, config.Settings.StartupDelaySeconds);
        Assert.True(config.Settings.GesturesEnabled);
        var library = new ActionLibrary(Actions).Document;
        Assert.Single(library.StartupTriggers); Assert.Single(library.HotkeyTriggers);
        Assert.Single(library.PanelLocations); Assert.Single(library.GestureRules);
        Assert.Equal("notepad", Assert.Single(library.Scenes).Process);
        Assert.Equal(config.Reminders[0].LibraryAction!.ActionId, Assert.Single(library.TrayActions));
        var program = Assert.IsType<ActionProgram>(library.Resolve(config.Reminders[0].LibraryAction!.ActionId).Content);
        Assert.Contains(program.Variables, v => v.Name == "name");
        byte[] migratedSettings = File.ReadAllBytes(Settings), migratedActions = File.ReadAllBytes(Actions);
        _ = ConfigStore.Read(Settings, out _, out unreadable); Assert.False(unreadable);
        Assert.Equal(migratedSettings, File.ReadAllBytes(Settings)); Assert.Equal(migratedActions, File.ReadAllBytes(Actions));
        // Simulate interruption after committing the library but before committing settings.
        File.WriteAllBytes(Settings, original);
        _ = ConfigStore.Read(Settings, out _, out unreadable); Assert.False(unreadable);
        Assert.Equal(migratedActions, File.ReadAllBytes(Actions));
    }

    [Fact]
    public void Existing_library_entries_are_kept()
    {
        var library = new ActionLibrary(Actions);
        library.Save(new() { Actions = [new() { Id = "existing", Name = "Existing", Content = new UrlOperation { Url = "https://example.com" } }] });
        File.WriteAllText(Settings, Source);
        _ = ConfigStore.Read(Settings, out _, out bool unreadable); Assert.False(unreadable);
        Assert.Contains(new ActionLibrary(Actions).Document.Actions, a => a.Id == "existing");
    }

    [Theory]
    [InlineData("{\"launchSteps\":[{\"kind\":\"future\"}]}")]
    [InlineData("{\"launchSteps\":[],\"future\":42}")]
    [InlineData("{\"launchSteps\":[{\"kind\":\"app\",\"target\":\"test.exe\",\"ifPower\":\"battery\"}]}")]
    public void Unsupported_data_is_preserved_without_partial_conversion(string source)
    {
        File.WriteAllText(Settings, source);
        _ = ConfigStore.Read(Settings, out bool normalized, out bool unreadable);
        Assert.True(unreadable); Assert.False(normalized);
        Assert.Equal(source, File.ReadAllText(Settings)); Assert.False(File.Exists(Actions));
    }

    [Fact]
    public void A_backup_conflict_or_locked_destination_preserves_source_and_existing_library()
    {
        File.WriteAllText(Settings, Source); File.WriteAllText(Settings + ".v3.bak", "previous backup");
        _ = ConfigStore.Read(Settings, out _, out bool unreadable); Assert.True(unreadable);
        Assert.Equal(Source, File.ReadAllText(Settings)); Assert.False(File.Exists(Actions));
        Assert.Equal("previous backup", File.ReadAllText(Settings + ".v3.bak"));
        File.Delete(Settings + ".v3.bak");
        File.WriteAllText(Actions, "{\"formatVersion\":2}");
        using (new FileStream(Actions, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            _ = ConfigStore.Read(Settings, out _, out unreadable); Assert.True(unreadable);
            Assert.Equal(Source, File.ReadAllText(Settings)); Assert.Equal("{\"formatVersion\":2}", File.ReadAllText(Actions));
        }
        _ = ConfigStore.Read(Settings, out _, out unreadable); Assert.False(unreadable);
    }
}
