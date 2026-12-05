using System.IO;
using Clockwork.Core;
using Clockwork.Services;

namespace Clockwork.Tests.Core;

public class ActionOverlayEntryTests
{
    [Fact]
    public async Task The_real_runner_persists_shared_locations_and_a_fresh_state_service_restores_them()
    {
        string directory = Path.Combine(Path.GetTempPath(), "cw-overlay-entry-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(directory);
        try
        {
            string libraryPath = Path.Combine(directory, ActionLibrary.FileName), statePath = Path.Combine(directory, ActionButtonStates.FileName);
            var action = ActionScriptTests.Script("void Main(){qk.Actions.SetOverlay(\"fa:Solid_Circle:#0f0\",\"ready\");}"); var library = new ActionLibrary(libraryPath);
            library.Save(new() { Actions = [action], PanelLocations = [new() { ActionId = action.Id }, new() { ActionId = action.Id }] }); var bytes = File.ReadAllBytes(libraryPath);
            RunOrchestrator Runner() => new(() => new(), () => directory, new AppDiagnostics(() => directory)) { ActionCatalog = () => library.Document };
            var runner = Runner(); var result = await runner.RunLibraryAsync(action, new() { OpenUrl = _ => { } }, document: library.Document).WaitAsync(TimeSpan.FromSeconds(15));
            Assert.Equal("HOST_UNAVAILABLE", result.Failure!.ScriptError!.Code); Assert.False(File.Exists(statePath));
            runner.ButtonStates.LoadPersistentState(statePath);
            result = await runner.RunLibraryAsync(action, new() { OpenUrl = _ => { } }, document: library.Document).WaitAsync(TimeSpan.FromSeconds(15));
            Assert.True(result.Completed, result.Failure?.Error); Assert.Equal(bytes, File.ReadAllBytes(libraryPath));
            var next = Runner(); next.ButtonStates.LoadPersistentState(statePath);
            IReadOnlyList<Clockwork.Views.PanelTilePage> Pages() => ActionPanelBuilder.Build(() => library.Document, null, 0, _ => true, (_, _) => { }, _ => { }, _ => { }, _ => { }, new Dictionary<string, PanelUsageStore.TileUsage>(), buttonState: next.ButtonStates.For);
            var tiles = Pages().SelectMany(page => page.Tiles).ToArray(); Assert.Same(tiles[0].ButtonState, tiles[1].ButtonState); Assert.Equal("ready", tiles[0].ButtonState!.Overlay!.Tooltip);
            var draft = library.Draft(); draft.PanelLocations.RemoveAt(0); library.Save(draft);
            Assert.Equal("ready", Assert.Single(Pages().SelectMany(page => page.Tiles)).ButtonState!.Overlay!.Tooltip);
            next.ButtonStates.SetOverlay(action.Id, null); var restored = new ActionButtonStates(); restored.LoadPersistentState(statePath); Assert.Null(restored.For(action.Id).Overlay);
        }
        finally { Directory.Delete(directory, true); }
    }
}
