using System.IO;
using System.Text.Json.Nodes;
using Clockwork.Core;
using Clockwork.Services;
using System.Reflection;

namespace Clockwork.Tests.Core;

public sealed class ActionLibraryTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "cw-actions-" + Guid.NewGuid());
    private string FilePath => Path.Combine(_directory, ActionLibrary.FileName);
    public ActionLibraryTests() => Directory.CreateDirectory(_directory);

    [Fact]
    public void A_stale_draft_only_merges_independent_sections_or_identical_edits()
    {
        var library = new ActionLibrary(FilePath);
        var original = library.ObserverSnapshot;
        var first = library.Draft();
        first.Scenes.Add(new() { Name = "Editor", Process = "notepad" });
        library.Save(first, original);
        var later = ConfigStore.DeepClone(original);
        later.PanelGroups.Add(new() { Name = "Tools" });
        var merged = ActionLibrary.MergeDraft(original, later, library.ObserverSnapshot);
        library.Save(merged, library.ObserverSnapshot);
        Assert.Single(library.Document.Scenes);
        Assert.Single(library.Document.PanelGroups);
        Assert.True(ActionLibrary.DraftMatches(library.Document, ActionLibrary.MergeDraft(original, first, library.ObserverSnapshot)));
        later.Scenes.Add(new() { Name = "Terminal", Process = "pwsh" });
        Assert.Throws<InvalidOperationException>(() => ActionLibrary.MergeDraft(original, later, library.ObserverSnapshot));
        Assert.Equal("Editor", Assert.Single(library.Document.Scenes).Name);
    }

    public void Dispose() => Directory.Delete(_directory, true);

    [Fact]
    public void Shared_icon_round_trips_and_omitted_icon_keeps_the_default()
    {
        var library = new ActionLibrary(FilePath);
        var draft = library.Draft();
        draft.Actions.Add(new() { Name = "Icon", Icon = "E8A9", Content = new UrlOperation { Url = "https://example.com" } });
        library.Save(draft);
        Assert.Equal("E8A9", new ActionLibrary(FilePath).Document.Actions.Single().Icon);
        var json = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(FilePath))!;
        json["actions"]![0]!.AsObject().Remove("icon");
        File.WriteAllText(FilePath, json.ToJsonString());
        Assert.Equal("", new ActionLibrary(FilePath).Document.Actions.Single().Icon);
        foreach (var invalid in new[] { "bad\nicon", new string('a', 32768), null })
        {
            draft.Actions[0].Icon = invalid!;
            Assert.ThrowsAny<Exception>(() => library.Save(draft));
            Assert.Equal("E8A9", library.Document.Actions.Single().Icon);
        }
    }

    [Fact]
    public void Saving_a_legacy_library_omits_defaults_and_preserves_explicit_step_and_startup_states()
    {
        File.WriteAllText(FilePath, """
            {"formatVersion":2,"actions":[
              {"id":"action","name":"Example","icon":"","description":"","menuDefinition":"",
               "runOptions":{"singleInstance":false,"ignoreGlobalStop":false},
               "content":{"type":"composite","subprograms":[],"variables":[],"steps":[
                 {"id":"one","module":"sys:delay","enabled":true,"subprogramId":"","subprogramScope":"Local",
                  "inputs":{"delayMs":{"value":"23"}},"outputs":{},"then":[],"else":[],"timing":null},
                 {"id":"two","module":"sys:delay","enabled":false,"inputs":{"delayMs":{"value":"45"}}}
               ]}}],
             "startupTriggers":[{"id":"on","actionId":"action","enabled":true},{"id":"off","actionId":"action"}]}
            """);
        var library = new ActionLibrary(FilePath);
        library.Save(library.Draft());

        var json = JsonNode.Parse(File.ReadAllText(FilePath))!;
        Assert.Equal(2, (int)json["formatVersion"]!);
        var action = json["actions"]![0]!.AsObject();
        foreach (string field in new[] { "icon", "description", "menuDefinition", "runOptions" })
            Assert.False(action.ContainsKey(field));
        var program = action["content"]!.AsObject();
        Assert.Equal("composite", (string?)program["type"]);
        Assert.False(program.ContainsKey("variables"));
        Assert.False(program.ContainsKey("subprograms"));
        var step = program["steps"]![0]!.AsObject();
        foreach (string field in new[] { "subprogramId", "subprogramScope", "enabled", "outputs", "then", "else", "timing" })
            Assert.False(step.ContainsKey(field));
        Assert.Equal("one", (string?)step["id"]);
        Assert.Equal("sys:delay", (string?)step["module"]);
        Assert.Equal("23", (string?)step["inputs"]!["delayMs"]!["value"]);
        Assert.False((bool)program["steps"]![1]!["enabled"]!);
        Assert.True((bool)json["startupTriggers"]![0]!["enabled"]!);

        var reopened = new ActionLibrary(FilePath);
        var saved = Assert.IsType<ActionProgram>(reopened.Document.Resolve("action").Content);
        Assert.True(saved.Steps[0].Enabled);
        Assert.False(saved.Steps[1].Enabled);
        Assert.Equal(new[] { true, false }, reopened.Document.StartupTriggers.Select(entry => entry.Enabled));
        byte[] before = File.ReadAllBytes(FilePath);
        reopened.Save(reopened.Draft());
        Assert.Equal(before, File.ReadAllBytes(FilePath));
    }

    [Fact]
    public void Shared_definition_updates_both_entries_and_each_entry_can_be_removed_independently()
    {
        var library = new ActionLibrary(FilePath);
        var draft = library.Draft();
        var action = new ActionDefinition { Name = "Search", Content = new UrlOperation { Url = "https://example.com/first" } };
        draft.Actions.Add(action);
        draft.PanelLocations.Add(new() { ActionId = action.Id });
        draft.HotkeyTriggers.Add(new() { ActionId = action.Id, Hotkey = "Ctrl+Alt+F9" });
        library.Save(draft);
        var panelId = library.Document.PanelLocations.Single().Id;
        var triggerId = library.Document.HotkeyTriggers.Single().Id;
        var opened = new List<string>();
        void Panel() => library.Run(library.Document.PanelLocations.Single(p => p.Id == panelId).ActionId, opened.Add);
        void Hotkey() => library.Run(library.Document.HotkeyTriggers.Single(t => t.Id == triggerId).ActionId, opened.Add);
        Panel(); Hotkey();
        Assert.Equal(new[] { "https://example.com/first", "https://example.com/first" }, opened);
        draft = library.Draft();
        draft.Resolve(action.Id).Name = "Updated";
        ((UrlOperation)draft.Resolve(action.Id).Content).Url = "https://example.com/updated";
        library.Save(draft);
        opened.Clear(); Panel(); Hotkey();
        Assert.Equal(new[] { "https://example.com/updated", "https://example.com/updated" }, opened);
        draft = library.Draft();
        draft.PanelLocations.Clear(); library.Save(draft);
        Hotkey();
        Assert.Single(library.Document.Actions);
        Assert.Empty(library.Document.PanelLocations);
        var reloaded = new ActionLibrary(FilePath);
        Assert.Equal("Updated", reloaded.Document.Resolve(action.Id).Name);
        Assert.Equal(triggerId, reloaded.Document.HotkeyTriggers.Single().Id);
        draft = reloaded.Draft();
        draft.PanelLocations.Add(new() { ActionId = action.Id });
        draft.HotkeyTriggers.Clear(); reloaded.Save(draft);
        reloaded.Run(reloaded.Document.PanelLocations.Single().ActionId, opened.Add);
        Assert.Single(reloaded.Document.Actions);
        Assert.Empty(reloaded.Document.HotkeyTriggers);
    }

    [Fact]
    public void Draft_and_test_run_do_not_change_saved_definition()
    {
        var library = new ActionLibrary(FilePath);
        var draft = library.Draft();
        draft.Actions.Add(new() { Name = "One", Content = new UrlOperation { Url = "https://example.com/saved" } });
        library.Save(draft);
        ((UrlOperation)draft.Actions[0].Content).Url = "https://example.com/draft";
        var opened = new List<string>();
        ActionLibrary.RunOperation((UrlOperation)draft.Actions[0].Content, opened.Add);
        Assert.Equal("https://example.com/draft", opened.Single());
        Assert.Equal("https://example.com/saved", ((UrlOperation)new ActionLibrary(FilePath).Document.Actions[0].Content).Url);
        library.Document.Actions.Clear();
        Assert.Single(library.Document.Actions);
    }

    [Fact]
    public void Invalid_or_failed_save_keeps_memory_and_disk_unchanged()
    {
        var library = new ActionLibrary(FilePath);
        library.Save(library.Draft());
        var before = File.ReadAllText(FilePath);
        var draft = library.Draft();
        draft.PanelLocations.Add(new() { ActionId = "missing" });
        Assert.Throws<InvalidDataException>(() => library.Save(draft));
        Assert.Equal(before, File.ReadAllText(FilePath));
        using (var locked = new FileStream(FilePath, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            draft = library.Draft();
            draft.Actions.Add(new() { Name = "One", Content = new UrlOperation { Url = "https://example.com" } });
            Assert.NotNull(Assert.Throws<IOException>(() => library.Save(draft)).InnerException);
            Assert.Empty(library.Document.Actions);
        }
        Assert.Equal(before, File.ReadAllText(FilePath));
    }

    [Fact]
    public async Task A_temporarily_locked_library_retries_without_publishing_the_draft_early()
    {
        var library = new ActionLibrary(FilePath); library.Save(library.Draft());
        var observed = library.ObserverSnapshot;
        var draft = library.Draft();
        draft.Actions.Add(new() { Name = "Saved after release", Content = new UrlOperation { Url = "https://example.com" } });
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var locked = new FileStream(FilePath, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        var saving = Task.Run(() => { started.SetResult(); library.Save(draft); });
        try
        {
            await started.Task.WaitAsync(TimeSpan.FromSeconds(2));
            var held = Task.Delay(150);
            Assert.Same(held, await Task.WhenAny(saving, held));
            Assert.Same(observed, library.ObserverSnapshot);
        }
        finally { locked.Dispose(); await saving; }
        Assert.NotSame(observed, library.ObserverSnapshot);
        Assert.Equal("Saved after release", new ActionLibrary(FilePath).Document.Actions.Single().Name);
    }

    [Fact]
    public void Unknown_data_is_rejected_without_overwriting_the_source()
    {
        const string json = "{\"formatVersion\":1,\"futureOperation\":{\"value\":42}}";
        File.WriteAllText(FilePath, json);
        Assert.Throws<System.Text.Json.JsonException>(() => new ActionLibrary(FilePath));
        Assert.Equal(json, File.ReadAllText(FilePath));
    }

    [Fact]
    public void Multiline_targets_validate_before_any_external_operation()
    {
        var opened = new List<string>();
        ActionLibrary.RunOperation(new() { Url = "https://example.com/a\r\n\nhttps://example.com/b" }, opened.Add);
        Assert.Equal(2, opened.Count);
        opened.Clear();
        Assert.Throws<InvalidDataException>(() => ActionLibrary.RunOperation(
            new() { Url = "https://example.com/a\ninvalid" }, opened.Add));
        Assert.Empty(opened);
    }

    [Fact]
    public void Native_hotkey_dispatch_resolves_the_saved_action_at_execution_time()
    {
        var library = new ActionLibrary(FilePath);
        var draft = library.Draft();
        var action = new ActionDefinition { Name = "One", Content = new UrlOperation { Url = "https://example.com/first" } };
        draft.Actions.Add(action);
        draft.HotkeyTriggers.Add(new() { ActionId = action.Id, Hotkey = "Ctrl+Alt+F9" });
        library.Save(draft);
        var config = new RootConfig();
        var diagnostics = new AppDiagnostics(() => _directory);
        var runner = new RunOrchestrator(() => config, () => _directory, diagnostics);
        var bindings = new ActionHotkeyBindings((_, _) => true, _ => true);
        var manager = new HotkeyManager(() => config, () => 0, diagnostics, runner, bindings);
        var opened = new List<string>();
        manager.ActionCatalog = () => library.ObserverSnapshot; manager.ActionContext = () => (42, "notepad");
        manager.RunActionHotkeys = (selections, target) => { Assert.Equal(42, target); library.Run(Assert.Single(selections).Action.Id, opened.Add); };
        var chord = ActionHotkeyChord.Parse("Ctrl+Alt+F9")!.Value; bindings.Update([chord]);
        var hook = typeof(HotkeyManager).GetMethod("HotkeyHook", BindingFlags.NonPublic | BindingFlags.Instance)!;
        object[] args = [IntPtr.Zero, Clockwork.Native.HotKey.WM_HOTKEY, new IntPtr(0xA000), new IntPtr((long)chord.Key << 16 | chord.Modifiers), false];
        hook.Invoke(manager, args);
        Assert.True((bool)args[4]);
        draft = library.Draft();
        ((UrlOperation)draft.Resolve(action.Id).Content).Url = "https://example.com/updated";
        library.Save(draft);
        hook.Invoke(manager, args);
        Assert.Equal(new[] { "https://example.com/first", "https://example.com/updated" }, opened);
        var scene = new ActionScene { Name = "Editor", Process = "notepad" };
        draft = library.Draft(); draft.Scenes.Add(scene);
        draft.HotkeyTriggers.Add(new() { ActionId = action.Id, SceneId = scene.Id, Hotkey = "Ctrl+Alt+F9", Enabled = false });
        library.Save(draft); hook.Invoke(manager, args); Assert.Equal(2, opened.Count);
        draft = library.Draft(); draft.HotkeyTriggers[1].Enabled = true; library.Save(draft);
        hook.Invoke(manager, args); Assert.Equal(3, opened.Count);
        args[3] = new IntPtr((long)(chord.Key - 1) << 16 | chord.Modifiers);
        hook.Invoke(manager, args); Assert.Equal(3, opened.Count);
        args[3] = new IntPtr((long)chord.Key << 16 | chord.Modifiers);
        config.Settings.StopHotkey = "Ctrl+Alt+F9";
        hook.Invoke(manager, args); Assert.Equal(3, opened.Count);
        config.Settings.StopHotkey = "Ctrl+Alt+Q";
        draft = library.Draft(); draft.HotkeyTriggers.Clear(); library.Save(draft);
        hook.Invoke(manager, args); Assert.Equal(3, opened.Count);
        manager.SuspendHotkeys(); hook.Invoke(manager, args); Assert.Equal(3, opened.Count);

    }
}
