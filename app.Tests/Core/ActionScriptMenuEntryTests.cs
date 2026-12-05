using System.IO;
using System.Text.Json;
using Clockwork.Core;
using Clockwork.Services;

namespace Clockwork.Tests.Core;

public class ActionScriptMenuEntryTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Menu_values_rerun_the_current_saved_main_with_context_menu_origin_and_optional_raw_parameter(bool parameter)
    {
        string directory = Path.Combine(Path.GetTempPath(), "cw-menu-entry-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(directory);
        try
        {
            const string value = "  $= {literal}|tail  ";
            const string menu = "[+]Recent\n[-]Item|  $= {literal}|tail  \r\nHome|";
            string source = "string Main(" + (parameter ? "string quicker_in_param=\"\"" : "") + "){if(qk.Context.Trigger==\"contextMenu\")return qk.Context.Trigger+\"|\"+qk.Context.Input" + (parameter ? "+\"|\"+quicker_in_param" : "") + ";qk.Actions.SetContextMenu(" + JsonSerializer.Serialize(menu) + ");return \"installed\";}";
            var action = ActionScriptTests.Script(source); action.MenuDefinition = "Static|static";
            string path = Path.Combine(directory, ActionLibrary.FileName); var library = new ActionLibrary(path);
            library.Save(new() { Actions = [action], PanelLocations = [new() { ActionId = action.Id }, new() { ActionId = action.Id }] }); var bytes = File.ReadAllBytes(path);
            var runner = new RunOrchestrator(() => new(), () => directory, new AppDiagnostics(() => directory)) { ActionCatalog = () => library.Document };
            runner.ButtonStates.LoadPersistentState(Path.Combine(directory, ActionButtonStates.FileName));
            ActionFlowHost Host(ActionEntrySource origin) => new() { OpenUrl = _ => { }, Invocation = new(origin), ReadScriptParameters = (_, _) => throw new InvalidOperationException("unexpected parameter form") };
            var installed = await runner.RunLibraryAsync(action, Host(ActionEntrySource.Hotkey), document: library.Document).WaitAsync(TimeSpan.FromSeconds(15));
            Assert.True(installed.Completed, installed.Failure?.Error); Assert.Equal("installed", installed.ReturnValue); Assert.Equal(bytes, File.ReadAllBytes(path));
            Task<ActionFlowResult>? selected = null;
            var pages = ActionPanelBuilder.Build(() => library.Document, null, 0, _ => true, (_, _) => { }, _ => { }, _ => { }, _ => { }, new Dictionary<string, PanelUsageStore.TileUsage>(),
                runMenu: (current, _, input, _) => selected = runner.RunLibraryAsync(current.Action, Host(ActionEntrySource.ContextMenu), document: current.Document, inputParameter: input), buttonState: runner.ButtonStates.For);
            var tiles = pages.SelectMany(page => page.Tiles).ToArray(); Assert.Same(tiles[0].ButtonState, tiles[1].ButtonState);
            Assert.Equal(new[] { "Static", "Recent", "Home" }, tiles[0].ReadActionMenuItems!().Select(item => item.Title));
            var draft = library.Draft(); ((ScriptOperation)draft.Actions[0].Content).Source = source.Replace("return qk.Context.Trigger", "return \"updated:\"+qk.Context.Trigger");
            draft.PanelLocations.RemoveAt(0); library.Save(draft);
            tiles[1].OnActionMenuRun!(value, false); Assert.NotNull(selected); var result = await selected.WaitAsync(TimeSpan.FromSeconds(15));
            Assert.True(result.Completed, result.Failure?.Error); Assert.Equal("updated:contextMenu|" + value + (parameter ? "|" + value : ""), result.ReturnValue);
            var restored = new ActionButtonStates(); restored.LoadPersistentState(Path.Combine(directory, ActionButtonStates.FileName));
            Assert.Equal(value, restored.For(action.Id).ContextMenu!.Items[0].Children[0].Parameter);
        }
        finally { Directory.Delete(directory, true); }
    }

    [Fact]
    public async Task The_existing_show_context_menu_step_sees_static_then_dynamic_items()
    {
        string directory = Path.Combine(Path.GetTempPath(), "cw-menu-step-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(directory);
        try
        {
            var target = ActionScriptTests.Script("void Main(){}"); target.MenuDefinition = "Static|static";
            var caller = new ActionDefinition { Name = "caller", Content = new ActionProgram { Steps = [ActionMenuTests.Show(target.Id, "true")] } };
            var document = new ActionLibraryDocument { Actions = [target, caller] }; ActionMenuRequest? shown = null;
            var runner = new RunOrchestrator(() => new(), () => directory, new AppDiagnostics(() => directory)) { ActionCatalog = () => document };
            runner.ButtonStates.LoadPersistentState(Path.Combine(directory, ActionButtonStates.FileName)); runner.ButtonStates.SetContextMenu(target.Id, ActionScriptMenu.Parse("Dynamic|dynamic"));
            var result = await runner.RunLibraryAsync(caller, new() { OpenUrl = _ => { }, ShowActionMenu = (request, _) => { shown = request; return true; } }, document: document).WaitAsync(TimeSpan.FromSeconds(15));
            Assert.True(result.Completed, result.Failure?.Error); Assert.Equal(new[] { "Static", "Dynamic" }, shown!.Items.Select(item => item.Title));
        }
        finally { Directory.Delete(directory, true); }
    }
}
