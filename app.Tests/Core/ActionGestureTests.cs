using System.IO;
using Clockwork.Core;
using Clockwork.Services;

namespace Clockwork.Tests.Core;

public class ActionGestureTests
{
    internal static ActionLibraryDocument Sample()
    {
        var global = new ActionDefinition { Name = "global", Content = new UrlOperation { Url = "https://example.com/global" } };
        var local = new ActionDefinition { Name = "editor", Content = new UrlOperation { Url = "https://example.com/editor" } };
        var scene = new ActionScene { Name = "Editor", Process = "notepad" };
        var shape = new ActionGestureShape { Path = "R" };
        return new() { Actions = [global, local], Scenes = [scene], GestureShapes = [shape], GestureRules =
            [new() { ShapeId = shape.Id, ActionId = global.Id }, new() { ShapeId = shape.Id, SceneId = scene.Id, ActionId = local.Id, InputParameter = "  $= {raw}  ", DelayMs = 7 }] };
    }

    [Fact]
    public async Task Private_gesture_routes_its_body_and_keeps_post_execution_delay_cancellable()
    {
        var document = Sample();
        var rule = document.GestureRules[1];
        var body = document.Actions[1];
        rule.Snapshot = body; rule.ActionId = ""; rule.AfterDelayMs = 60_000;
        document.Actions.Remove(body);
        var selected = new ActionGestureRouter(document).Resolve("R", "notepad")!;
        Assert.Equal(body.Id, selected.Action!.Id);
        Assert.Equal(7, selected.Rule.DelayMs);
        Assert.Equal(rule.Id, Assert.Single(new ActionReferenceIndex(document).ForAction(body.Id)).Location);
        Assert.DoesNotContain(selected.Document.Actions, item => item.Id == body.Id);
        var started = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        var runtime = new ActionRuntime();
        var pending = runtime.RunAsync(selected.Action, new() { OpenUrl = url => started.TrySetResult(url),
            AfterRunDelayMs = selected.Rule.AfterDelayMs }, selected.Document);
        Assert.Equal("https://example.com/editor", await started.Task.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.False(pending.IsCompleted);
        Assert.Equal(1, runtime.RequestStop(body.Id));
        Assert.True((await pending.WaitAsync(TimeSpan.FromSeconds(5))).Cancelled);
    }

    [Fact]
    public void Program_override_block_and_deletion_have_distinct_inheritance_semantics()
    {
        var document = Sample(); var router = new ActionGestureRouter(document);
        Assert.Equal("editor", router.Resolve("R", @"C:\Windows\NOTEPAD.EXE")!.Action!.Name);
        Assert.Equal("global", router.Resolve("R", "chrome")!.Action!.Name);
        Assert.Equal("global", router.Resolve("R", null)!.Action!.Name);
        var local = document.GestureRules[1]; local.Blocked = true; local.ActionId = ""; local.InputParameter = ""; local.DelayMs = 0;
        var blocked = new ActionGestureRouter(document).Resolve("R", "notepad")!;
        Assert.True(blocked.Rule.Blocked); Assert.Null(blocked.Action);
        document.GestureRules.Remove(local);
        Assert.Equal("global", new ActionGestureRouter(document).Resolve("R", "notepad")!.Action!.Name);
        Assert.Equal("editor", router.Resolve("R", "notepad")!.Action!.Name);
    }

    [Fact]
    public void Shapes_are_shared_by_identity_and_references_cover_actions_scenes_and_blocked_rules()
    {
        var document = Sample(); var index = new ActionReferenceIndex(document);
        Assert.Single(index.ForAction(document.Actions[1].Id), r => r.Kind == ActionReferenceKind.Gesture);
        Assert.Equal(2, index.ForGestureShape(document.GestureShapes[0].Id).Count);
        Assert.Single(index.ForScene(document.Scenes[0].Id));
        document.GestureShapes[0].Path = "U";
        var router = new ActionGestureRouter(document);
        Assert.Null(router.Resolve("R", "notepad")); Assert.Equal("editor", router.Resolve("U", "notepad")!.Action!.Name);
        var local = document.GestureRules[1]; local.Blocked = true; local.ActionId = ""; local.InputParameter = ""; local.DelayMs = 0;
        var blockedIndex = new ActionReferenceIndex(document);
        Assert.Empty(blockedIndex.ForAction(document.Actions[1].Id)); Assert.Single(blockedIndex.ForScene(document.Scenes[0].Id));
        Assert.Equal(2, blockedIndex.ForGestureShape(document.GestureShapes[0].Id).Count);
        document.GestureRules.Clear(); Assert.Equal(2, index.ForGestureShape(document.GestureShapes[0].Id).Count);
    }

    [Fact]
    public void Invalid_metadata_cannot_publish_partial_or_ambiguous_routes()
    {
        Action<ActionLibraryDocument>[] corruptions =
        [
            d => d.Scenes.Add(new() { Name = "duplicate", Process = "NOTEPAD.EXE" }),
            d => d.Scenes[0].Process = "", d => d.Scenes[0].Id = "", d => d.GestureShapes[0].Path = "invalid",
            d => d.GestureShapes.Add(new() { Path = "R" }), d => d.GestureRules[0].ActionId = "missing",
            d => d.GestureRules[0].ShapeId = "missing", d => d.GestureRules[0].SceneId = "missing",
            d => d.GestureRules[1].SceneId = "", d => d.GestureRules[0].DelayMs = -1,
            d => d.GestureRules[0].InputParameter = "a\nb", d => d.GestureRules[0].Blocked = true,
            d => d.Scenes = null!, d => d.GestureShapes = null!, d => d.GestureRules = null!,
        ];
        foreach (var corrupt in corruptions)
        { var document = Sample(); corrupt(document); Assert.Throws<InvalidDataException>(() => document.Validate()); }
    }

    [Fact]
    public void Save_reload_and_remove_a_rule_preserve_other_entries_and_definition_ids()
    {
        var directory = Path.Combine(Path.GetTempPath(), "cw-gesture-model-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(directory);
        try
        {
            var document = Sample(); var action = document.Actions[1];
            document.PanelLocations.Add(new() { ActionId = action.Id }); document.HotkeyTriggers.Add(new() { ActionId = action.Id, Hotkey = "Ctrl+Alt+F9" });
            var path = Path.Combine(directory, ActionLibrary.FileName); var library = new ActionLibrary(path); library.Save(document);
            var loaded = new ActionLibrary(path).Document;
            Assert.Equal(document.GestureRules.Select(r => r.Id), loaded.GestureRules.Select(r => r.Id));
            Assert.Equal("  $= {raw}  ", loaded.GestureRules[1].InputParameter); Assert.Equal(7, loaded.GestureRules[1].DelayMs);
            loaded.GestureRules.RemoveAt(1); library.Save(loaded); loaded = new ActionLibrary(path).Document;
            Assert.Equal(2, loaded.Actions.Count); Assert.Single(loaded.PanelLocations); Assert.Single(loaded.HotkeyTriggers);
            Assert.Equal(document.Scenes[0].Id, loaded.Scenes[0].Id); Assert.Equal(document.GestureShapes[0].Id, loaded.GestureShapes[0].Id);
            Assert.Equal("global", new ActionGestureRouter(loaded).Resolve("R", "notepad")!.Action!.Name);
        }
        finally { Directory.Delete(directory, true); }
    }

    [Fact]
    public void A_stroke_and_its_queued_dispatch_keep_the_published_body_while_next_strokes_use_the_update()
    {
        var document = Sample(); var configuration = new RootConfig(); var opened = new List<string>();
        var coordinator = new GestureCoordinator(() => configuration, () => { }, new AppDiagnostics(() => Path.GetTempPath()));
        coordinator.ActionCatalog = () => document;
        coordinator.RunLibraryGesture = (selected, origin) =>
        {
            Assert.Equal(42, origin.Window);
            var result = new ActionRuntime().Run(selected.Action!, new() { OpenUrl = opened.Add }, selected.Document, selected.Rule.InputParameter);
            Assert.True(result.Completed);
        };
        coordinator.RefreshRoutes(); var gate = new GestureGate(coordinator.CaptureRoutes, 40);
        gate.OnRightDown(100, 100); gate.ContextProcess = "notepad";
        ((UrlOperation)document.Actions[1].Content).Url = "https://example.com/new"; coordinator.RefreshRoutes();
        for (int i = 1; i <= 12; i++) gate.OnMove(100 + i * 10, 100);
        Assert.True(gate.LiveMatch()); Assert.Equal("editor", gate.LiveMatchInfo!.Label);
        Assert.Equal(PressVerdict.Fire, gate.OnRightUp()); var queued = gate.FinalMatch!;
        gate.OnRightDown(100, 100); gate.ContextProcess = "notepad";
        for (int i = 1; i <= 12; i++) gate.OnMove(100 + i * 10, 100);
        Assert.Equal(PressVerdict.Fire, gate.OnRightUp());
        queued.Run!(new(42, new(100, 100))); gate.FinalMatch!.Run!(new(42, new(100, 100)));
        Assert.Equal(new[] { "https://example.com/editor", "https://example.com/new" }, opened);
    }

    [Fact]
    public void A_blocked_scene_rule_never_falls_through_to_the_global_rule()
    {
        var document = Sample(); var rule = document.GestureRules[1]; rule.Blocked = true; rule.ActionId = ""; rule.InputParameter = ""; rule.DelayMs = 0;
        var configuration = new RootConfig();
        int newRuns = 0;
        var coordinator = new GestureCoordinator(() => configuration, () => { }, new AppDiagnostics(() => Path.GetTempPath()));
        coordinator.ActionCatalog = () => document; coordinator.RunLibraryGesture = (_, _) => newRuns++;
        coordinator.RefreshRoutes(); var resolver = coordinator.CaptureRoutes();
        Assert.Null(resolver("R", "notepad")); Assert.NotNull(resolver("R", "chrome")); Assert.Equal(0, newRuns);
    }

    [Fact]
    public void An_empty_catalog_neither_requests_a_hook_nor_supplies_missing_rules()
    {
        var config = new RootConfig();
        config.Settings.GesturesEnabled = true;
        var coordinator = new GestureCoordinator(() => config, () => { }, new AppDiagnostics(() => Path.GetTempPath()));
        coordinator.RefreshRoutes(); Assert.False(coordinator.WantsGestures); Assert.Null(coordinator.CaptureRoutes()("R", "notepad"));
        var document = Sample(); document.GestureShapes[0].Path = "UD";
        coordinator.ActionCatalog = () => document; coordinator.RefreshRoutes();
        Assert.True(coordinator.WantsGestures); Assert.Null(coordinator.CaptureRoutes()("R", "notepad"));
        Assert.NotNull(coordinator.CaptureRoutes()("UD", "notepad"));
    }

    [Fact]
    public void The_master_switch_and_blocked_only_catalog_do_not_request_a_hook()
    {
        var document = Sample(); var config = new RootConfig(); config.Settings.GesturesEnabled = false;
        var coordinator = new GestureCoordinator(() => config, () => { }, new AppDiagnostics(() => Path.GetTempPath())) { ActionCatalog = () => document };
        coordinator.RefreshRoutes(); Assert.False(coordinator.WantsGestures);
        config.Settings.GesturesEnabled = true; Assert.True(coordinator.WantsGestures);
        foreach (var rule in document.GestureRules) { rule.Blocked = true; rule.ActionId = ""; rule.InputParameter = ""; rule.DelayMs = 0; }
        coordinator.RefreshRoutes(); Assert.False(coordinator.WantsGestures);
    }

    [Fact]
    public async Task Prepared_delays_are_registered_and_stopping_the_instance_prevents_dispatch()
    {
        var action = Sample().Actions[0]; var runtime = new ActionRuntime();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var task = runtime.RunAsync(action, new() { OpenUrl = _ => Assert.Fail("stopped during entry delay") }, prepare: async cancelled =>
        { entered.SetResult(); await ActionDelay.WaitAsync(int.MaxValue, cancelled); });
        await entered.Task; Assert.Equal(1, runtime.RunningCount(action.Id)); Assert.Equal(1, runtime.RequestStop(action.Id));
        Assert.True((await task.WaitAsync(TimeSpan.FromSeconds(10))).Cancelled); Assert.False(runtime.IsRunning);
    }
}
