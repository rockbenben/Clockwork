using System.IO;
using Clockwork.Core;
using Clockwork.Services;
using Clockwork.Views;

namespace Clockwork.Tests.Core;

public class ActionPanelTests
{
    internal static ActionLibraryDocument Sample()
    {
        var action = new ActionDefinition { Name = "Shared", Content = new UrlOperation { Url = "https://example.com/original" } };
        var scene = new ActionScene { Name = "Editor", Process = "notepad" };
        var global = new ActionPanelGroup { Name = "General" }; var local = new ActionPanelGroup { Name = "Local", SceneId = scene.Id };
        return new() { Actions = [action], Scenes = [scene], PanelGroups = [global, local], HotkeyTriggers = [new() { ActionId = action.Id, Hotkey = "Ctrl+Alt+F9" }],
            PanelLocations = [new() { ActionId = action.Id, GroupId = global.Id, InputParameter = "global" },
                new() { ActionId = action.Id, GroupId = local.Id, InputParameter = "local" }] };
    }
    private static IReadOnlyList<PanelTilePage> Tiles(Func<ActionLibraryDocument> catalog, string process,
        Dictionary<string, PanelUsageStore.TileUsage> stats, Action<ActionPanelSelection, nint> run)
        => ActionPanelBuilder.Build(catalog, process, 42, key => PanelUsageStore.RecordClick(stats, key, 1234), run,
            _ => { }, _ => { }, _ => { }, stats);

    [Fact]
    public void Global_and_program_groups_share_definitions_but_keep_distinct_positions_and_order()
    {
        var document = Sample(); var views = ActionPanelLayout.Build(document, @"C:\Windows\NOTEPAD.EXE");
        Assert.Equal(new[] { "Local", "General" }, views.Select(v => v.Name));
        Assert.Equal(new[] { "local", "global" }, views.SelectMany(v => v.Locations).Select(p => p.Location.InputParameter));
        Assert.Equal(2, views.SelectMany(v => v.Locations).Select(p => p.Location.Id).Distinct().Count());
        Assert.Single(ActionPanelLayout.Build(document, "code"));
        document.Actions[0].Name = "Changed"; document.PanelGroups.Clear();
        Assert.All(views.SelectMany(v => v.Locations), p => Assert.Equal("Shared", p.Action.Name));
    }

    [Fact]
    public void Invalid_group_scene_position_and_raw_parameter_metadata_cannot_be_saved()
    {
        Action<ActionLibraryDocument>[] corruptions = [d => d.PanelGroups = null!, d => d.PanelGroups[0].Name = " ",
            d => d.PanelGroups[0].Id = "", d => d.PanelGroups[0].SceneId = "missing", d => d.PanelLocations[0].GroupId = "missing",
            d => d.PanelLocations[0].InputParameter = "a\nb", d => d.PanelLocations[0].Label = null!,
            d => d.PanelLocations[0].Icon = "a\nb", d => d.PanelLocations[0].AfterDelayMs = -1,
            d => d.PanelGroups.Add(d.PanelGroups[0]), d => d.PanelLocations.Add(d.PanelLocations[0])];
        foreach (var corrupt in corruptions)
        { var document = Sample(); corrupt(document); Assert.Throws<InvalidDataException>(() => document.Validate()); }
    }

    [Fact]
    public void Shared_tile_overrides_its_icon_and_delay_without_changing_the_other_reference()
    {
        var document = Sample();
        document.Actions[0].Icon = "E768";
        var location = document.PanelLocations[0];
        location.Icon = "E916";
        location.AfterDelayMs = 100;
        var pages = Tiles(() => document, "notepad", new(), (selection, _) =>
        {
            Assert.Equal(location.Id, selection.Location.Id);
            Assert.Equal(100, selection.Location.AfterDelayMs);
            Assert.Equal("E768", selection.Action.Icon);
        });
        var local = pages[0].Tiles.Single();
        var common = pages[1].Tiles.Single();
        Assert.Equal("\uE768", local.Icon.Value);
        Assert.Equal("\uE916", common.Icon.Value);
        common.Run();
        Assert.Equal(0, document.PanelLocations[1].AfterDelayMs);
    }

    [Fact]
    public void The_same_action_can_have_multiple_named_parameterized_positions_in_one_group()
    {
        var document = Sample(); var first = document.PanelLocations[0]; first.Label = "Work";
        document.PanelLocations.Add(new() { ActionId = first.ActionId, GroupId = first.GroupId, Label = "Home", InputParameter = "home" });
        document.Validate();
        var views = ActionPanelLayout.Build(document, "code"); Assert.Equal(new[] { "Work", "Home" }, views.Single().Locations.Select(ActionPanelLayout.Title));
        Assert.Equal(3, new ActionReferenceIndex(document).ForAction(first.ActionId).Count(r => r.Kind == ActionReferenceKind.Panel));
    }

    [Fact]
    public void Each_tile_resolves_current_body_and_parameters_while_retaining_its_captured_target_and_usage_identity()
    {
        var document = Sample(); var stats = new Dictionary<string, PanelUsageStore.TileUsage>(); var urls = new List<string>();
        var sources = new List<string>(); var pages = Tiles(() => document, "notepad", stats, (selection, target) =>
        {
            Assert.Equal(42, target); sources.Add(selection.Location.Id);
            var result = new ActionRuntime().Run(selection.Action, new() { OpenUrl = urls.Add,
                Invocation = new(ActionEntrySource.Panel, selection.Location.Id) }, selection.Document, selection.Location.InputParameter);
            Assert.True(result.Completed); Assert.Equal(selection.Location.Id, result.Invocation!.SourceId);
        });
        var open = ActionModules.Create("sys:openUrl"); open.Inputs["url"].Value = "$$https://example.com/{quicker_in_param}";
        document.Actions[0].Content = new ActionProgram { Steps = [open] }; document.PanelLocations[0].InputParameter = "updated";
        foreach (var tile in pages.SelectMany(p => p.Tiles)) tile.Run();
        Assert.Equal(new[] { "https://example.com/local", "https://example.com/updated" }, urls);
        Assert.Equal(2, stats.Count); Assert.All(sources, id => Assert.Equal(1, stats[ActionPanelLayout.UsageKey(id)].Clicks));
        Assert.DoesNotContain(document.Actions[0].Id, stats.Keys);
    }

    [Fact]
    public void Disabled_removed_or_retargeted_old_tiles_do_not_run_or_gain_clicks()
    {
        var document = Sample(); var stats = new Dictionary<string, PanelUsageStore.TileUsage>(); int runs = 0;
        var pages = Tiles(() => document, "notepad", stats, (_, _) => runs++); var local = pages[0].Tiles[0]; var global = pages[1].Tiles[0];
        document.PanelLocations[1].Enabled = false; local.Run(); Assert.Equal(0, runs); Assert.Empty(stats);
        document.PanelLocations.RemoveAt(1); local.Run(); Assert.Equal(0, runs);
        global.Run(); Assert.Equal(1, runs); Assert.Single(stats);
        var scene = new ActionScene { Name = "Other", Process = "code" }; document.Scenes.Add(scene); document.PanelGroups[0].SceneId = scene.Id;
        global.Run(); Assert.Equal(1, runs); Assert.Equal(1, stats.Values.Single().Clicks);
    }

    [Fact]
    public void Disabled_and_empty_groups_protect_their_scene_and_positions_protect_their_action()
    {
        var document = Sample(); document.PanelLocations[1].Enabled = false;
        var index = new ActionReferenceIndex(document);
        Assert.Single(index.ForScene(document.Scenes[0].Id), r => r.Kind == ActionReferenceKind.PanelGroup);
        Assert.Single(index.ForPanelGroup(document.PanelGroups[1].Id));
        Assert.Equal(2, index.ForAction(document.Actions[0].Id).Count(r => r.Kind == ActionReferenceKind.Panel));
        document.PanelLocations.Clear(); var empty = new ActionReferenceIndex(document);
        Assert.Single(empty.ForScene(document.Scenes[0].Id)); Assert.Empty(empty.ForPanelGroup(document.PanelGroups[1].Id));
    }

    [Fact]
    public void Atomic_reload_move_and_removal_keep_definition_hotkey_and_other_position_stats()
    {
        var directory = Path.Combine(Path.GetTempPath(), "cw-panel-layout-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(directory);
        try
        {
            var document = Sample(); var library = new ActionLibrary(Path.Combine(directory, ActionLibrary.FileName)); library.Save(document);
            var stats = new Dictionary<string, PanelUsageStore.TileUsage>(); var first = document.PanelLocations[0]; var second = document.PanelLocations[1];
            PanelUsageStore.RecordClick(stats, ActionPanelLayout.UsageKey(first.Id), 1000); PanelUsageStore.RecordClick(stats, ActionPanelLayout.UsageKey(second.Id), 2000);
            var loaded = new ActionLibrary(Path.Combine(directory, ActionLibrary.FileName)).Document;
            loaded.PanelLocations[1].GroupId = loaded.PanelGroups[0].Id; loaded.PanelLocations.RemoveAt(0); library.Save(loaded);
            Assert.Single(library.Document.Actions); Assert.Single(library.Document.HotkeyTriggers); Assert.Equal(second.Id, library.Document.PanelLocations.Single().Id);
            PanelUsageStore.PruneUnreferenced(stats, library.Document.PanelLocations.Select(p => ActionPanelLayout.UsageKey(p.Id)));
            var path = Path.Combine(directory, "usage.json"); Assert.True(PanelUsageStore.Save(path, stats));
            var restored = PanelUsageStore.Load(path); Assert.Equal(1, restored[ActionPanelLayout.UsageKey(second.Id)].Clicks);
            Assert.DoesNotContain(ActionPanelLayout.UsageKey(first.Id), restored.Keys);
        }
        finally { Directory.Delete(directory, true); }
    }

    [Fact]
    public void Click_counts_measure_invocation_attempts_even_when_the_run_fails()
    {
        var document = Sample(); var stats = new Dictionary<string, PanelUsageStore.TileUsage>();
        var tile = Tiles(() => document, "code", stats, (_, _) => throw new IOException("backend failed")).Single().Tiles.Single();
        Assert.Throws<IOException>(() => tile.Run()); Assert.Equal(1, stats.Values.Single().Clicks);
    }
}
