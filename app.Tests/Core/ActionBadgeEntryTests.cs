using System.IO;
using Clockwork.Core;
using Clockwork.Services;

namespace Clockwork.Tests.Core;

public class ActionBadgeEntryTests
{
    [Fact]
    public async Task The_production_state_is_shared_by_all_locations_and_survives_removing_one_location_without_saving_into_definitions()
    {
        string directory = Path.Combine(Path.GetTempPath(), "cw-badge-entry-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(directory);
        try
        {
            string path = Path.Combine(directory, ActionLibrary.FileName); var library = new ActionLibrary(path);
            var action = ActionScriptTests.Script("void Main(){qk.Actions.SetBadge(\"7\",\"#123\");}");
            var other = ActionScriptTests.Script("void Main(){}"); other.Name = action.Name;
            library.Save(new() { Actions = [action, other], PanelLocations = [new() { ActionId = action.Id }, new() { ActionId = action.Id }, new() { ActionId = other.Id }] });
            var runner = new RunOrchestrator(() => new(), () => directory, new AppDiagnostics(() => directory)) { ActionCatalog = () => library.Document };
            var bytes = File.ReadAllBytes(path);
            IReadOnlyList<Clockwork.Views.PanelTilePage> Pages() => ActionPanelBuilder.Build(() => library.Document, null, 0, _ => true, (_, _) => { }, _ => { }, _ => { }, _ => { }, new Dictionary<string, PanelUsageStore.TileUsage>(), buttonState: runner.ButtonStates.For);
            var tiles = Pages().SelectMany(page => page.Tiles).ToArray(); Assert.Equal(3, tiles.Length);
            Assert.Same(tiles[0].ButtonState, tiles[1].ButtonState); Assert.NotSame(tiles[0].ButtonState, tiles[2].ButtonState);
            var result = await runner.RunLibraryAsync(action, new() { OpenUrl = _ => { } }, document: library.Document).WaitAsync(TimeSpan.FromSeconds(15));
            Assert.True(result.Completed, result.Failure?.Error); Assert.Equal("7", tiles[0].ButtonState!.Badge!.Text); Assert.Equal("7", tiles[1].ButtonState!.Badge!.Text); Assert.Null(tiles[2].ButtonState!.Badge);
            Assert.Equal(bytes, File.ReadAllBytes(path));
            var draft = library.Draft(); draft.PanelLocations.RemoveAt(0); library.Save(draft);
            tiles = Pages().SelectMany(page => page.Tiles).ToArray(); Assert.Equal("7", tiles[0].ButtonState!.Badge!.Text); Assert.Null(tiles[1].ButtonState!.Badge);
            var reloaded = new ActionLibrary(path); Assert.Equal(2, reloaded.Document.PanelLocations.Count); Assert.Contains("SetBadge", ((ScriptOperation)reloaded.Document.Resolve(action.Id).Content).Source);
            Assert.Null(new ActionButtonStates().For(action.Id).Badge);
        }
        finally { Directory.Delete(directory, true); }
    }
}
