using System.IO;
using Clockwork.Core;
using Clockwork.I18n;

namespace Clockwork.Tests.Core;

public class ActionTemplatesTests
{
    [Fact]
    public void Builtin_calls_ignore_template_overrides_and_named_presets_inherit_their_configured_arguments()
    {
        var direct = new BuiltinActionCall { Key = "keys", Parameters = new() { ["chord"] = "Ctrl+Alt+F9", ["delay"] = "37" } };
        var preset = new ActionTemplateOverride { Key = "custom." + Guid.NewGuid().ToString("N"),
            Definition = new() { Name = "Capture", Content = direct } };
        var panel = new ActionPanelLocation { Template = new BuiltinActionCall { Key = "keys", Parameters = new() { ["chord"] = "Alt+F8" } } };
        var doc = new ActionLibraryDocument { Templates = [preset], PanelLocations = [panel] };
        var reloaded = ConfigStore.DeepClone(doc);
        reloaded.Validate();
        Assert.IsType<BuiltinActionCall>(reloaded.PanelLocations[0].Template);
        var binding = new ActionDefinition { Name = "My shortcut", Content = new ActionTemplateCall { Key = preset.Key } };
        ActionProgram Body() => (ActionProgram)ActionTemplateCall.Expand(binding, reloaded).Content;
        Assert.Equal(KeysOperation.ParseCombo("Ctrl+Alt+F9").Serialize(), Body().Steps[0].Inputs["keys"].Value);
        Assert.Equal("37", Body().Variables.Single(v => v.Name == "delay").DefaultValue);
        ((BuiltinActionCall)reloaded.Templates[0].Definition.Content).Parameters["chord"] = "Win+Shift+S";
        Assert.Equal(KeysOperation.ParseCombo("Win+Shift+S").Serialize(), Body().Steps[0].Inputs["keys"].Value);
        Assert.DoesNotContain(ActionTemplates.Presets(reloaded), t => t.Key == "keys");
        Assert.Single(reloaded.Templates);
        Assert.Empty(reloaded.Actions);

        var changed = ActionTemplates.BuiltIn("search");
        changed.Name = "Custom search";
        reloaded.Templates.Add(new() { Key = "search", Definition = changed });
        Assert.Equal("Custom search", new ActionTemplateCall { Key = "search" }.Source(reloaded).Name);
        Assert.NotEqual("Custom search", new BuiltinActionCall { Key = "search" }.Source(reloaded).Name);
    }

    [Fact]
    public void Personal_template_is_editable_and_runs_from_a_panel_with_its_own_action_identity()
    {
        var key = "custom." + Guid.NewGuid().ToString("N");
        var open = ActionModules.Create("sys:openUrl");
        open.Inputs["url"].Variable = "url";
        var source = new ActionDefinition { Name = "Open link", Content = new ActionProgram {
            Variables = [new() { Name = "url", SettingLabel = "Address", DefaultValue = "https://example.org" }],
            Steps = [open] } };
        var tile = new ActionPanelLocation { TemplateActionId = Guid.NewGuid().ToString(),
            Template = new() { Key = key, Parameters = new() { ["url"] = "https://example.com" } } };
        var doc = new ActionLibraryDocument { Templates = [new() { Key = key, Definition = source }], PanelLocations = [tile] };
        doc.Validate();
        Assert.Contains(ActionTemplates.Resolve(doc), t => t.Key == key);
        Assert.Equal(key, ActionTemplateCall.Match(source, doc)?.Key);
        var opened = new List<string>();
        Assert.True(ActionLibrary.Run(tile.Resolve(doc), new() { OpenUrl = opened.Add }, doc).Completed);
        Assert.Equal("https://example.com", Assert.Single(opened));
        doc.Templates.Clear();
        Assert.Throws<InvalidDataException>(() => doc.Validate());
    }

    [Fact]
    public void Launch_presets_preserve_literal_fields_and_legacy_calls_keep_expression_defaults()
    {
        var original = new ActionDefinition { Name = "Launch", Content = new StartProgramOperation {
            Target = "$=target", Arguments = "$= \"example\"", WorkingDirectory = "$$directory", AlternativePath = "$=alternate" } };
        var preset = new ActionTemplateOverride { Key = "custom." + Guid.NewGuid().ToString("N"), Definition = ActionTemplates.PresetSeed(original) };
        var doc = ConfigStore.DeepClone(new ActionLibraryDocument { Templates = [preset] });
        doc.Validate();
        var action = new ActionDefinition { Name = "Preset", Content = new ActionTemplateCall { Key = preset.Key } };
        var requests = new List<ActionLaunchRequest>();
        var host = new ActionFlowHost { OpenUrl = _ => Assert.Fail(), Launch = (r, _) => requests.Add(r) };
        foreach (var body in new[] { original, action, ActionTemplateCall.IndependentCopy(action, doc) })
        {
            var result = ActionLibrary.Run(body, host, doc);
            Assert.True(result.Completed, result.Failure?.Error);
        }
        Assert.All(requests, request => Assert.Equal(requests[0], request));
        Assert.Equal("$= \"example\"", requests[0].Arguments);

        action.Content = new BuiltinActionCall { Key = "launch", Parameters = new() { ["arguments"] = "$= \"example\"" } };
        Assert.True(ActionLibrary.Run(ConfigStore.DeepClone(action), host, doc).Completed);
        Assert.Equal("example", requests.Last().Arguments);
    }

    [Fact]
    public void A_public_setting_keeps_its_binding_across_renames_reload_and_recapture()
    {
        var key = "custom." + Guid.NewGuid().ToString("N");
        var variable = new ActionVariable { Name = "target", SettingLabel = "Project", DefaultValue = "default" };
        var program = new ActionProgram { Variables = [variable] };
        var preset = new ActionDefinition { Name = "Project", Content = program };
        var call = new ActionTemplateCall { Key = key, Parameters = new() { ["target"] = "custom" } };
        var doc = new ActionLibraryDocument { Templates = [new() { Key = key, Definition = preset }],
            PanelLocations = [new() { Label = "Project tile", Template = call }] };
        var task = new Reminder { Message = "My appointment", LibraryAction = new() {
            Snapshot = new() { Name = "Task", Content = new ActionTemplateCall { Key = key } },
            CapturedVariables = new() { ["target"] = System.Text.Json.JsonSerializer.SerializeToElement("captured") } } };
        ActionVariableEditing.Rename(program, variable, "folder");
        var candidate = ConfigStore.DeepClone(variable);
        candidate.Name = "directory";
        ActionVariableEditing.Change(program, variable, candidate);
        doc = ConfigStore.DeepClone(doc);
        doc.Validate();
        call = doc.PanelLocations.Single().Template!;
        var source = call.Source(doc);
        var edited = (ActionProgram)call.Apply(source);
        var setting = Assert.Single(edited.Variables);
        Assert.Equal(("directory", "custom"), (setting.Name, setting.DefaultValue));
        setting.DefaultValue = "another";
        call.Capture(source, edited);
        Assert.Equal("another", Assert.Single(call.Parameters).Value);
        Assert.Equal("target", Assert.Single(call.Parameters).Key);
        Assert.Equal("captured", new ActionReminderPlan(task, doc).InitialVariables["directory"]);

        var replacement = new ActionDefinition { Name = "Project", Content = new ActionProgram() };
        var affected = ActionTemplates.RemovedSettingReferences(key, source, replacement, doc, [task]);
        Assert.Contains(affected, r => r.Kind == ActionReferenceKind.Panel && r.SourceName.Contains("Project tile") && r.Settings.Contains("directory") && r.Settings.Contains("target"));
        Assert.Contains(affected, r => r.Kind == ActionReferenceKind.Reminder && r.SourceName == "My appointment" && r.Settings.Contains("directory") && r.Settings.Contains("target"));
        ((ActionProgram)source.Content).Variables.Add(new() { Name = "target", SettingLabel = "Conflict" });
        Assert.Throws<InvalidDataException>(() => doc.Validate());
    }

    [Fact]
    public void Every_business_template_is_a_valid_independent_seed()
    {
        Assert.Equal(new[] { "focus", "meeting", "restore", "endOfDay", "bedtime", "away", "sedentary", "search", "powerSchedule", "typeLines", "siteSource", "windowKeys", "launchOrSwitch", "qqGroup" }, ActionTemplates.Keys);
        foreach (var key in ActionTemplates.Keys) {
            var action = ActionTemplates.BuiltIn(key); var second = ActionTemplates.BuiltIn(key);
            Assert.NotEqual(action.Id, second.Id); Assert.False(string.IsNullOrWhiteSpace(action.Name));
            ActionLibraryDocument.ValidateContent(action.Content);
            if (action.Content is ActionProgram program)
                Assert.DoesNotContain(ActionReferenceIndex.Steps(program.Steps), step => ActionReferenceIndex.Steps(((ActionProgram)second.Content).Steps).Any(s => s.Id == step.Id));
            else
            {
                var window = Assert.IsType<WindowOperation>(action.Content);
                Assert.Equal("sendkey", window.Operation);
                Assert.Equal("Enter", window.KeyCombo);
                window.Process = "Weixin";
                Assert.Equal("*", Assert.IsType<WindowOperation>(second.Content).Process);
            }
        }
    }

    [Fact]
    public void Overrides_round_trip_without_registering_a_trigger_destination_and_reset_restores_the_builtin()
    {
        string directory = Path.Combine(Path.GetTempPath(), "cw-template-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(directory);
        try {
            var path = Path.Combine(directory, ActionLibrary.FileName); var library = new ActionLibrary(path); var draft = library.Draft();
            var custom = ActionTemplates.BuiltIn("search"); custom.Name = "My search"; draft.Templates.Add(new() { Key = "search", Definition = custom });
            library.Save(draft); var loaded = new ActionLibrary(path).Document;
            Assert.Empty(loaded.Actions); Assert.Equal("My search", loaded.Templates.Single().Definition.Name);
            var one = ActionTemplates.Resolve(loaded).Single(t => t.Key == "search"); var two = ActionTemplates.Resolve(loaded).Single(t => t.Key == "search");
            Assert.True(one.Customized); Assert.NotEqual(custom.Id, one.Definition.Id); Assert.NotEqual(one.Definition.Id, two.Definition.Id);
            ((ActionProgram)one.Definition.Content).Steps.Clear(); Assert.NotEmpty(((ActionProgram)two.Definition.Content).Steps);
            loaded.Templates.Clear(); Assert.Equal(ActionTemplates.BuiltIn("search").Name, ActionTemplates.Resolve(loaded).Single(t => t.Key == "search").Definition.Name);
            Assert.Single(new ActionLibrary(path).Document.Templates);
        }
        finally { Directory.Delete(directory, true); }
    }

    [Theory]
    [InlineData("unknown")][InlineData("duplicate")][InlineData("identity")][InlineData("body")][InlineData("name")][InlineData("null")]
    public void Invalid_template_storage_is_rejected_instead_of_normalized_or_converted(string problem)
    {
        var definition = ActionTemplates.BuiltIn("search"); var document = new ActionLibraryDocument { Templates = [new() { Key = "search", Definition = definition }] };
        switch (problem) {
            case "unknown": document.Templates[0].Key = "old-search"; break;
            case "duplicate": document.Templates.Add(ConfigStore.DeepClone(document.Templates[0])); break;
            case "identity": document.Actions.Add(ConfigStore.DeepClone(definition)); break;
            case "body": definition.Content = new UrlOperation { Url = "https://example.com" }; break;
            case "name": definition.Name = ""; break;
            case "null": document.Templates = null!; break;
        }
        Assert.Throws<InvalidDataException>(() => document.Validate());
    }

    [Fact]
    public void Template_action_and_public_subprogram_dependencies_are_visible_to_deletion_guards()
    {
        var target = new ActionDefinition { Name = "Shared", Content = new UrlOperation { Url = "https://example.com" } };
        var call = ActionModules.Create("sys:runAction"); call.Inputs["actionId"].Value = target.Id;
        var subprogram = new ActionSubprogram { Name = "Shared sub" };
        var subCall = ActionModules.Create("sys:subprogram"); subCall.SubprogramScope = ActionSubprogramScope.Public; subCall.SubprogramId = subprogram.Id;
        var seed = ActionTemplates.BuiltIn("search"); ((ActionProgram)seed.Content).Steps = [call, subCall];
        var document = new ActionLibraryDocument { Actions = [target], PublicSubprograms = [subprogram], Templates = [new() { Key = "search", Definition = seed }] };
        document.Validate(); var index = new ActionReferenceIndex(document);
        Assert.Contains(index.ForAction(target.Id), r => r.SourceActionId == seed.Id && r.SourceName.Contains(Strings.Get("TplMgr_Title")) && r.Confidence == ActionReferenceConfidence.Confirmed);
        Assert.Contains(index.ForSubprogram(subprogram.Id, ActionSubprogramScope.Public), r => r.SourceActionId == seed.Id && r.Confidence == ActionReferenceConfidence.Confirmed);
    }

    [Fact]
    public void Search_uses_current_input_and_encodes_the_query_and_cancel_opens_nothing()
    {
        var action = ActionTemplates.BuiltIn("search"); var opened = new List<string>();
        var host = new ActionFlowHost { OpenUrl = opened.Add, ReadUserInput = (_, _) => new(true, "a&中") };
        Assert.True(new ActionRuntime().Run(action, host).Completed); Assert.Equal("https://www.bing.com/search?q=a%26%E4%B8%AD", Assert.Single(opened));
        var cancelled = new ActionRuntime().Run(action, host with { ReadUserInput = (_, _) => new(false) });
        Assert.True(cancelled.Completed); Assert.True(cancelled.Stopped); Assert.Single(opened);
    }

    [Fact]
    public void Search_can_read_the_selection_and_use_Google_without_prompting()
    {
        var action = ActionTemplates.BuiltIn("search");
        var program = (ActionProgram)action.Content;
        program.Variables.Single(v => v.Name == "source").DefaultValue = "selection";
        program.Variables.Single(v => v.Name == "engine").DefaultValue = "google";
        var urls = new List<string>();
        var result = new ActionRuntime().Run(action, new() { OpenUrl = urls.Add,
            ReadSelectedText = (_, _) => new(true, "a+b"), ReadUserInput = (_, _) => throw new InvalidOperationException() });
        Assert.True(result.Completed);
        Assert.Equal("https://www.google.com/search?q=a%2Bb", Assert.Single(urls));
    }

    [Theory]
    [InlineData(true, "C# & 中文", false, "C%23%20%26%20%E4%B8%AD%E6%96%87")]
    [InlineData(true, "  ", true, "typed%2Bquery")]
    [InlineData(false, "", true, "typed%2Bquery")]
    public void Preferred_selection_search_prompts_only_when_needed(bool readable, string selection, bool expectPrompt, string encoded)
    {
        var action = ActionTemplates.BuiltIn("search");
        var urls = new List<string>();
        int prompts = 0;
        var result = new ActionRuntime().Run(action, new() {
            OpenUrl = urls.Add,
            InitialVariables = new Dictionary<string, object> { ["source"] = "preferSelection", ["engine"] = "custom",
                ["customUrl"] = "https://example.org/search?lang=en&q=" },
            // Some editors copy the entire line on Ctrl+C when only a caret is present.
            ReadSelectedText = (request, _) => request.WithoutClipboard ? new(readable, selection) : new(true, "unselected line"),
            ReadUserInput = (_, _) => { prompts++; return new(true, "typed+query"); }
        });
        Assert.True(result.Completed, result.Failure?.Error);
        Assert.Equal(expectPrompt ? 1 : 0, prompts);
        Assert.Equal("https://example.org/search?lang=en&q=" + encoded, Assert.Single(urls));
    }

    [Theory]
    [InlineData(true, "  ", "")]
    [InlineData(false, "", "")]
    [InlineData(true, "query", "file:///C:/")]
    [InlineData(true, "query", "")]
    public void Empty_cancelled_or_invalid_custom_search_never_opens_a_target(bool accepted, string input, string prefix)
    {
        var urls = new List<string>();
        var result = new ActionRuntime().Run(ActionTemplates.BuiltIn("search"), new() {
            OpenUrl = urls.Add, InitialVariables = new Dictionary<string, object> {
                ["source"] = "preferSelection", ["engine"] = "custom", ["customUrl"] = prefix },
            ReadSelectedText = (_, _) => new(false, ""), ReadUserInput = (_, _) => new(accepted, input)
        });
        Assert.Empty(urls);
        Assert.Equal(!accepted || string.IsNullOrWhiteSpace(input), result.Completed);
    }

    [Theory]
    [InlineData("EXCEL.exe", "report", true, true, "show")]
    [InlineData("", "report", true, false, "SET_FOREGROUND")]
    [InlineData("EXCEL", "", true, false, "SET_FOREGROUND")]
    [InlineData("EXCEL", "budget", false, false, "launch")]
    public void Launch_or_switch_matches_the_configured_window(string process, string title, bool isPresent,
        bool foreground, string expected)
    {
        var action = ActionTemplates.BuiltIn("launchOrSwitch");
        const string path = @"C:\Work\Quarterly Report.xlsx";
        var launches = new List<string>();
        var operations = new ActionWindowOperationsTests.Host();
        var candidates = new List<ActionWindowInfo> { new(7, "Inbox", "Mail", "", true, !foreground, false) };
        if (isPresent) {
            candidates.Add(new(8, "Quarterly Report", "Excel", "", false, false, false));
            candidates.Add(new(9, "Quarterly REPORT", "Excel", "", true, foreground, !foreground));
            if (foreground) candidates.Insert(0, new(10, "Annual report", "Excel", "", true, false, false));
        }
        var result = new ActionRuntime().Run(action, new() {
            OpenUrl = _ => Assert.Fail("unexpected URL"),
            InitialVariables = new Dictionary<string, object> { ["process"] = process, ["title"] = title, ["target"] = path },
            CreateWindowProbe = _ => new ActionWindowWaitTests.Probe { Scan = () => new(candidates) },
            CreateWindowOperations = () => operations,
            RunProcess = (request, _) => { launches.Add(request.Path); return Task.FromResult(new ActionModuleResult(true, [])); }
        });
        Assert.True(result.Completed, result.Failure?.Error);
        if (expected == "launch") { Assert.Equal(path, Assert.Single(launches)); Assert.Empty(operations.Commands); }
        else {
            Assert.Empty(launches);
            var operation = Assert.Single(operations.Commands);
            Assert.Equal(9, operation.Handle);
            Assert.Equal(expected, operation.Type);
            if (foreground) Assert.Equal("6", operation.ShowCommand);
        }
    }

    [Theory]
    [InlineData("", false)]
    [InlineData("Editor.exe", false)]
    [InlineData("Editor.exe", true)]
    public void Unconfigured_failed_scan_or_failed_activation_does_not_launch(string process, bool present)
    {
        int scans = 0, launches = 0;
        var result = new ActionRuntime().Run(ActionTemplates.BuiltIn("launchOrSwitch"), new() {
            OpenUrl = _ => Assert.Fail("unexpected URL"),
            InitialVariables = new Dictionary<string, object> { ["process"] = process, ["target"] = "Editor.exe" },
            CreateWindowProbe = _ => { scans++; return new ActionWindowWaitTests.Probe { Scan = () => present
                ? new([new(9, "Editor", "Editor", "", true, false, false)]) : throw new IOException("scan failed") }; },
            CreateWindowOperations = () => new ActionWindowOperationsTests.Host { Fail = true },
            RunProcess = (_, _) => { launches++; return Task.FromResult(new ActionModuleResult(true, [])); }
        });
        Assert.False(result.Completed);
        Assert.Equal(process.Length == 0 ? 0 : 1, scans);
        Assert.Equal(0, launches);
    }

    private sealed class SystemSource(List<string> calls) : IActionSystemOperations {
        public long RecycleItems() => 0; public void Execute(string operation) => calls.Add(operation); public void Dispose() { }
    }
    private sealed class Windows(List<ActionWindowOperationCommand> calls) : IActionWindowOperations {
        public ActionModuleResult Execute(ActionWindowOperationCommand command, Func<bool> cancelled) { calls.Add(command); return new(true, new()); }
    }
    [Fact]
    public void Focus_minimizes_only_matching_visible_windows_and_declining_end_of_day_has_no_side_effects()
    {
        var source = new ActionWindowInformationTests.Source(); source.Nodes[1] = source.Nodes[1] with { ProcessName = "Slack" };
        source.Nodes[4] = source.Nodes[4] with { ProcessName = "Slack" }; var windows = new List<ActionWindowOperationCommand>(); var system = new List<string>(); var audio = new List<ActionAudioRequest>();
        var host = new ActionFlowHost { OpenUrl = _ => Assert.Fail("unexpected URL"), CreateWindowInformation = () => source, CreateWindowOperations = () => new Windows(windows),
            CreateSystemOperations = _ => new SystemSource(system), AudioControl = (r, _) => { audio.Add(r); return new(true, []); }, ShowMessageBox = (_, _) => "No" };
        Assert.True(new ActionRuntime().Run(ActionTemplates.BuiltIn("focus"), host).Completed);
        var minimized = Assert.Single(windows); Assert.Equal("show", minimized.Type); Assert.Equal("6", minimized.ShowCommand); Assert.Equal(1, minimized.Handle);
        Assert.Equal(new[] { "notificationsOff", "showDesktop" }, system); Assert.Equal("true", Assert.Single(audio).Mute);
        int reads = source.Enumerations;
        Assert.True(new ActionRuntime().Run(ActionTemplates.BuiltIn("endOfDay"), host).Completed);
        Assert.Equal(reads, source.Enumerations); Assert.Single(windows); Assert.Equal(2, system.Count);
    }

    [Fact]
    public void Blank_process_lines_never_run_an_unfiltered_window_operation()
    {
        var action = ActionTemplates.BuiltIn("focus");
        var program = (ActionProgram)action.Content;
        program.Variables.Single(v => v.Name == "processes").DefaultValue = "  \n  Slack  \n";
        program.Variables.Single(v => v.Name == "windowAction").DefaultValue = "close";
        var source = new ActionWindowInformationTests.Source();
        source.Nodes[1] = source.Nodes[1] with { ProcessName = "Slack" };
        var windows = new List<ActionWindowOperationCommand>();
        var result = new ActionRuntime().Run(action, new() {
            OpenUrl = _ => { }, CreateWindowInformation = () => source, CreateWindowOperations = () => new Windows(windows),
            CreateSystemOperations = _ => new SystemSource([]), AudioControl = (_, _) => new(true, []) });
        Assert.True(result.Completed);
        var window = Assert.Single(windows);
        Assert.Equal("close", window.Type); Assert.Equal(1, window.Handle);
    }

    [Fact]
    public void Confirmed_end_of_day_closes_matching_windows_clears_clipboard_and_locks_last()
    {
        var source = new ActionWindowInformationTests.Source(); source.Nodes[1] = source.Nodes[1] with { ProcessName = "Discord" };
        var calls = new List<string>(); var windows = new List<ActionWindowOperationCommand>();
        var result = new ActionRuntime().Run(ActionTemplates.BuiltIn("endOfDay"), new() {
            OpenUrl = _ => Assert.Fail("unexpected URL"), ShowMessageBox = (_, _) => "Yes", CreateWindowInformation = () => source,
            CreateWindowOperations = () => new Windows(windows), WriteClipboard = (r, _) => calls.Add(r.Type), CreateSystemOperations = _ => new SystemSource(calls) });
        Assert.True(result.Completed); var close = Assert.Single(windows); Assert.Equal("close", close.Type); Assert.Equal(1, close.Handle);
        Assert.Equal(new[] { "clear", "lockScreen" }, calls);
    }

    [Fact]
    public void Repeating_reminder_keeps_eight_rounds_and_only_waits_between_rounds()
    {
        int notifications = 0; var waits = new List<int>();
        Assert.True(new ActionRuntime().Run(ActionTemplates.BuiltIn("sedentary"), new() { OpenUrl = _ => { }, ShowNotification = (_, _) => notifications++, Wait = ms => { waits.Add(ms); return true; } }).Completed);
        Assert.Equal(8, notifications); Assert.Equal(7, waits.Count); Assert.All(waits, ms => Assert.Equal(2700000, ms));
    }

    [Theory]
    [InlineData("bedtime")][InlineData("away")]
    public void Lock_finishes_before_the_delay_and_display_off_and_cancelling_the_wait_does_not_turn_off_the_display(string key)
    {
        var calls = new List<string>(); var windows = new List<ActionWindowOperationCommand>(); var source = new ActionWindowInformationTests.Source();
        var host = new ActionFlowHost { OpenUrl = _ => { }, CreateSystemOperations = _ => new SystemSource(calls), CreateWindowInformation = () => source,
            CreateWindowOperations = () => new Windows(windows), AudioControl = (_, _) => new(true, []), ShowNotification = (_, _) => calls.Add("notification"),
            PlaySound = (r, _) => { Assert.Equal("TTS", r.Type); calls.Add("speech"); return Task.CompletedTask; }, Wait = ms => { calls.Add("wait:" + ms); return true; } };
        Assert.True(new ActionRuntime().Run(ActionTemplates.BuiltIn(key), host).Completed);
        Assert.Equal(new[] { "lockScreen", "wait:1500", "monitorOff" }, calls.TakeLast(3));
        if (key == "bedtime") Assert.Equal(new[] { "notification", "speech" }, calls.Take(2));
        calls.Clear();
        var cancelled = new ActionRuntime().Run(ActionTemplates.BuiltIn(key), host with { Wait = _ => false });
        Assert.True(cancelled.Cancelled); Assert.DoesNotContain("monitorOff", calls);
    }

    [Fact]
    public void Restore_unmutes_microphone_and_playback_without_changing_volume_then_sets_all_monitor_brightness()
    {
        var calls = new List<string>(); var audio = new List<ActionAudioRequest>(); var source = new ActionMonitorTests.Source();
        var result = new ActionRuntime().Run(ActionTemplates.BuiltIn("restore"), new() { OpenUrl = _ => { }, CreateSystemOperations = _ => new SystemSource(calls),
            CreateMonitorSource = _ => source, AudioControl = (r, _) => { audio.Add(r); return new(true, [new("mic", "Microphone", "Active")]); } });
        Assert.True(result.Completed); Assert.Equal("notificationsOn", Assert.Single(calls));
        Assert.Equal(new[] { "GetInputDefaultDevice", "SetDeviceMute", "SetDeviceMute" }, audio.Select(r => r.Operation));
        Assert.Equal("mic", audio[1].Id); Assert.Equal("false", audio[1].Mute); Assert.Equal("", audio[2].Id); Assert.Equal("false", audio[2].Mute);
        Assert.All(source.Levels.Values, level => Assert.Equal(80, level.Value)); Assert.Equal(2, source.Opens);
    }

    [Fact]
    public void Type_lines_preserves_blank_lines_and_Escape_ends_the_loop_before_sending_the_current_or_remaining_lines()
    {
        var calls = new List<string>(); int keys = 0; long clock = 0; var waits = new List<int>();
        var result = new ActionRuntime().Run(ActionTemplates.BuiltIn("typeLines"), new() {
            OpenUrl = _ => { }, ReadUserInput = (_, _) => new(true, "A\r\n\r\nB\rC"),
            MonotonicMilliseconds = () => clock,
            CreateKeyboardSource = _ => new ActionKeyboardWaitTests.Source { OnStart = state => { keys++; clock++; state.Receive(new(keys == 3 ? 27 : 45, true, false, clock)); } },
            ShowKeyboardPrompt = _ => new ActionOutputTextTests.Session.Gate([]),
            CreateTextOutput = _ => new ActionOutputTextTests.Session(calls), Wait = ms => { waits.Add(ms); return true; } });
        Assert.True(result.Completed); Assert.Equal(3, keys); Assert.Equal(new[] { "text:A" }, calls.Where(c => c.StartsWith("text:")));
        Assert.Equal(2, waits.Count(ms => ms == 60));
    }

    [Fact]
    public void Power_choice_is_captured_into_a_durable_private_body_and_executes_only_when_due()
    {
        ActionAppointmentRequest? request = null;
        var action = ActionTemplates.BuiltIn("powerSchedule"); var document = new ActionLibraryDocument { Actions = [action] };
        var result = new ActionRuntime().Run(action, new() {
            OpenUrl = _ => { }, ReadSelection = (_, _) => new(true, [2]), PickAppointmentTiming = (timing, _) => timing,
            ScheduleAction = (r, _) => { request = r; return "scheduled"; } }, document);
        Assert.True(result.Completed); Assert.NotNull(request); Assert.True(request.FreezeDefinition);
        var reminder = ActionAppointment.Prepare(request, document, DateTime.Now); var plan = new ActionReminderPlan(reminder, document); var calls = new List<string>();
        var due = new ActionRuntime().Run(plan.Action, new() { OpenUrl = _ => { }, Invocation = new(ActionEntrySource.Schedule, Interactive: false), InitialVariables = plan.InitialVariables,
            CreateSystemOperations = _ => new SystemSource(calls) }, plan.Document);
        Assert.True(due.Completed); Assert.Equal("sleep", Assert.Single(calls));
        Assert.Contains(Strings.Get("Scn_Sleep"), reminder.Message);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public void Scheduling_a_library_action_uses_its_live_definition_only_after_both_pickers_accept(bool cancelTarget, bool cancelTiming)
    {
        var schedule = ActionTemplates.BuiltIn("powerSchedule");
        var target = new ActionDefinition { Name = "target | {name}", Content = new UrlOperation { Url = "https://example.org/old" } };
        var document = new ActionLibraryDocument { Actions = [schedule, target] };
        var now = new DateTime(2026, 1, 1, 12, 0, 0);
        Reminder? reminder = null;
        var urls = new List<string>();
        int timings = 0;
        var result = new ActionRuntime().Run(schedule, new() {
            OpenUrl = urls.Add, Now = () => now,
            ReadSelection = (request, _) => new(true, [request.Items.Single(i => i.Value == "library").Index]),
            PickText = (request, _) => {
                var item = request.SelectableActions!().Single(i => i.Value == target.Id);
                Assert.Equal(target.Name, item.Title);
                return cancelTarget ? null : item.Value;
            },
            PickAppointmentTiming = (seed, _) => { timings++; return cancelTiming ? null : seed; },
            ScheduleAction = (request, _) => {
                Assert.False(request.FreezeDefinition);
                reminder = ActionAppointment.Prepare(request, document, now);
                return reminder.Id;
            }
        }, document);
        Assert.Empty(urls);
        Assert.Equal(cancelTarget ? 0 : 1, timings);
        if (cancelTarget || cancelTiming) { Assert.Null(reminder); Assert.True(result.Stopped || result.Cancelled); return; }
        Assert.True(result.Completed); Assert.NotNull(reminder);
        Assert.Equal(target.Name, reminder.Message); Assert.Equal(target.Id, reminder.LibraryAction!.ActionId);
        Assert.Null(reminder.LibraryAction.Snapshot);
        target.Content = new UrlOperation { Url = "https://example.org/latest" };
        var plan = new ActionReminderPlan(reminder, document);
        Assert.True(new ActionRuntime().Run(plan.Action, new() { OpenUrl = urls.Add }, plan.Document).Completed);
        Assert.Equal("https://example.org/latest", Assert.Single(urls));
    }

    [Fact]
    public void Browser_url_flows_to_local_source_mapping_and_mapping_failure_stops_the_action()
    {
        var action = ActionTemplates.BuiltIn("siteSource"); var requests = new List<string>();
        var host = new ActionFlowHost { OpenUrl = _ => { }, ReadBrowserUrl = _ => new(true, "https://example.com/post"),
            MapSiteSource = (r, _) => { requests.Add(r.Url); return new(true, "C:\\post.md"); } };
        Assert.True(new ActionRuntime().Run(action, host).Completed); Assert.Equal("https://example.com/post", Assert.Single(requests));
        Assert.False(new ActionRuntime().Run(action, host with { MapSiteSource = (_, _) => new(false, "", "missing mapping") }).Completed);
    }
}
