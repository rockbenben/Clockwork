using Clockwork.Core;
using Clockwork.Services;
using Clockwork.Views;
using System.Reflection;
using System.Text.Json.Serialization;

namespace Clockwork.Tests.Core;

public class ActionPanelCutoverTests
{
    [Fact]
    public void Production_pages_use_only_the_action_provider_and_never_fall_back_to_legacy_pages()
    {
        var config = new RootConfig();
        var coordinator = new PanelCoordinator(() => config, null!, null!, null!);
        Assert.Empty(coordinator.BuildPanelPages("code"));
        coordinator.ActionPages = process => { Assert.Equal("code", process); return [new("library", [], Tab: "current scene")]; };
        Assert.Equal("library", Assert.Single(coordinator.BuildPanelPages("code")).Title);
        int managers = 0; coordinator.ShowPanelManager = owner => { Assert.Null(owner); managers++; }; coordinator.OpenPanelManager(); Assert.Equal(1, managers);
    }
    [Fact]
    public void Shared_icons_and_simple_targets_reach_every_panel_location_without_an_independent_body()
    {
        var document = ActionPanelTests.Sample(); document.Actions[0].Icon = "E8A9";
        IReadOnlyList<PanelTilePage> Build() => ActionPanelBuilder.Build(() => document, "notepad", 0, _ => true, (_, _) => { }, _ => { }, _ => { }, _ => { }, new Dictionary<string, PanelUsageStore.TileUsage>());
        var tiles = Build().SelectMany(page => page.Tiles).ToArray(); Assert.Equal(2, tiles.Length); Assert.All(tiles, tile => Assert.Equal("\uE8A9", tile.Icon.Value));
        Assert.All(tiles, tile => Assert.Contains("https://example.com/original", tile.Search));
        document.Actions[0].Icon = "E774"; Assert.All(Build().SelectMany(page => page.Tiles), tile => Assert.Equal("\uE774", tile.Icon.Value));
        document.Actions[0].Icon = ""; Assert.All(Build().SelectMany(page => page.Tiles), tile => Assert.Equal(new PanelIconSpec(PanelIconKind.Glyph, "\uE774", "\uE774"), tile.Icon));
    }
    [Fact]
    public void Every_saved_action_type_has_its_own_default_panel_icon()
    {
        var types = typeof(ActionContent).GetCustomAttributes<JsonDerivedTypeAttribute>().ToArray();
        var actions = types.Select(type => new ActionDefinition
        {
            Name = (string)type.TypeDiscriminator!,
            Content = (ActionContent)Activator.CreateInstance(type.DerivedType)!
        }).ToList();
        var document = new ActionLibraryDocument
        {
            Actions = actions,
            PanelLocations = actions.Select(action => new ActionPanelLocation { ActionId = action.Id }).ToList()
        };
        var tiles = Assert.Single(ActionPanelBuilder.Build(() => document, null, 0, _ => true, (_, _) => { },
            _ => { }, _ => { }, _ => { }, new Dictionary<string, PanelUsageStore.TileUsage>())).Tiles;

        Assert.Equal(types.Length, tiles.Count);
        Assert.Equal(types.Length, tiles.Select(tile => tile.Icon.Value).Distinct().Count());
        Assert.All(tiles, tile =>
        {
            Assert.Equal(PanelIconKind.Glyph, tile.Icon.Kind);
            Assert.NotEqual(PanelGlyph.Fallback, tile.Icon.Value);
            Assert.Equal(PanelGlyph.ForKind(tile.Label), tile.Icon.Value);
        });
    }

    [Fact]
    public void Management_callbacks_follow_retargeted_positions_and_ignore_removed_positions()
    {
        var document = ActionPanelTests.Sample(); var edited = new List<string>(); var removed = new List<string>();
        var pages = ActionPanelBuilder.Build(() => document, "notepad", 0, _ => true, (_, _) => { }, edited.Add, removed.Add, _ => { },
            new Dictionary<string, PanelUsageStore.TileUsage>());
        var tile = pages.SelectMany(page => page.Tiles).First();
        var local = document.PanelLocations.Single(position => position.InputParameter == "local");
        var replacement = new ActionDefinition { Name = "Replacement", Content = new UrlOperation { Url = "https://example.com/new" } };
        document.Actions.Add(replacement); local.ActionId = replacement.Id;
        tile.OnEdit!(); Assert.Equal(replacement.Id, Assert.Single(edited));
        tile.OnDelete!(); Assert.Equal(local.Id, Assert.Single(removed));
        document.PanelLocations.Remove(local); tile.OnEdit!(); tile.OnDelete!();
        Assert.Single(edited); Assert.Single(removed);
    }
    [Fact]
    public void Scheduling_resolves_the_current_reference_without_counting_a_run_and_rejects_disabled_or_removed_locations()
    {
        var document = ActionPanelTests.Sample(); var scheduled = new List<ActionPanelSelection>(); int clicks = 0;
        var pages = ActionPanelBuilder.Build(() => document, "notepad", 42, _ => { clicks++; return true; }, (_, _) => Assert.Fail("must not run"), _ => { }, _ => { }, _ => { },
            new Dictionary<string, PanelUsageStore.TileUsage>(), schedule: scheduled.Add);
        var tile = pages.SelectMany(page => page.Tiles).First();
        var localGroup = document.PanelGroups.Single(group => group.SceneId.Length > 0);
        var location = document.PanelLocations.Single(position => position.GroupId == localGroup.Id);
        document.Actions[0].Name = "changed"; location.InputParameter = "new parameter";
        tile.OnSchedule!(); Assert.Equal(0, clicks); Assert.Equal("changed", Assert.Single(scheduled).Action.Name); Assert.Equal("new parameter", scheduled[0].Location.InputParameter);
        location.Enabled = false; tile.OnSchedule!(); Assert.Single(scheduled); document.PanelLocations.Remove(location); tile.OnSchedule!(); Assert.Single(scheduled);
    }
}
