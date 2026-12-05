using System.IO;
using Clockwork.Core;
using Clockwork.I18n;
using Clockwork.Services;

namespace Clockwork.Tests.Core;

public class ActionDeclaredMenuTests
{
    internal const string Source = "string Main(string required) => throw new Exception(\"Main must not run\");\n[ActionMenu(\"Tools/Inspect\", Description=\"Details\", Icon=\"fa:Light_Cog\")]\nvoid Inspect(){qk.Log(qk.Context.Trigger);qk.Log(qk.Context.Input==null?\"no input\":qk.Context.Input);}";
    private static ActionFlowHost Host(ActionDefinition action) => new() { OpenUrl = _ => { }, Invocation = new(ActionEntrySource.ContextMenu),
        ReadSavedScriptSource = id => id == action.Id ? (action.Content as ScriptOperation)?.Source : null,
        ReadScriptParameters = (_, _) => throw new Exception("unexpected parameter form"), PromptScriptParameters = true };
    private static ActionMenuItem Leaf(ActionDefinition action) => ActionScriptMenus.Items(action.Id, ((ScriptOperation)action.Content).Source).SelectMany(item => item.Children.Count > 0 ? item.Children : [item]).Single();

    [Fact]
    public void Constant_metadata_creates_nested_saved_menu_entries_in_source_order()
    {
        const string source = "void Main(){}\n[ActionMenu(\"Tools/\" + nameof(First), Description=nameof(Main), Icon=\"fa:Light_Cog\")] void First(){}\n[ActionMenu(\"Last\")] void Last(){}";
        var action = ActionScriptTests.Script(source); action.MenuDefinition = "Static|raw";
        var entries = ActionScriptCompiler.AnalyzeMenus(source); Assert.Equal(new[] { "First", "Last" }, entries.Select(e => e.Method));
        Assert.Equal("Main", entries[0].Description); Assert.Equal(2, entries[0].Line);
        var items = ActionMenu.Compose(action, ActionScriptMenu.Parse("Dynamic|dynamic"), source);
        Assert.Equal(new[] { "Tools", "Last", "Static", "Dynamic" }, items.Select(i => i.Title));
        Assert.True(items[0].IsGroup); var leaf = Assert.Single(items[0].Children);
        Assert.Equal("First", leaf.Title); Assert.Equal("Main", leaf.Tooltip); Assert.Equal("Light_Cog", leaf.Icon);
        Assert.StartsWith(ActionScriptMenus.Prefix, leaf.Parameter);
    }

    [Theory]
    [InlineData("[ActionMenu(\"Bad\")] void Main(){}")]
    [InlineData("void Main(){} [ActionMenu(\"Bad\")] int Menu()=>0;")]
    [InlineData("void Main(){} [ActionMenu(\"Bad\")] void Menu(int value=0){}")]
    [InlineData("void Main(){} [ActionMenu(\"Bad\")] public void Menu(){}")]
    [InlineData("void Main(){} [ActionMenu(\"Bad\")] static void Menu(){}")]
    [InlineData("void Main(){} [ActionMenu(\"Bad\")] async void Menu(){}")]
    [InlineData("void Main(){} [ActionMenu(\"Bad\")] void Menu<T>(){}")]
    [InlineData("void Main(){} [ActionMenu(\"Bad\")] void Menu(){} void Menu(int x){}")]
    [InlineData("void Main(){} [ActionMenu(\"Bad\"),ActionMenu(\"Other\")] void Menu(){}")]
    [InlineData("void Main(){ [ActionMenu(\"Bad\")] void Local(){} }")]
    [InlineData("void Main(){} [ActionMenu(\"Same\")] void One(){} [ActionMenu(\"Same\")] void Two(){}")]
    [InlineData("void Main(){} [ActionMenu(\"Tools\")] void One(){} [ActionMenu(\"Tools/Other\")] void Two(){}")]
    [InlineData("void Main(){} [ActionMenu(\"/Bad\")] void Menu(){}")]
    [InlineData("void Main(){} [ActionMenu(\"Bad/\")] void Menu(){}")]
    [InlineData("void Main(){} [ActionMenu(\"Bad/ /Other\")] void Menu(){}")]
    [InlineData("void Main(){} [ActionMenu(null)] void Menu(){}")]
    [InlineData("void Main(){} [ActionMenu(\"Bad\",Description=null)] void Menu(){}")]
    [InlineData("void Main(){} [ActionMenu(\"Bad\",Icon=null)] void Menu(){}")]
    [InlineData("void Main(){} [ActionMenu(\"Bad\",Icon=\"other:icon\")] void Menu(){}")]
    [InlineData("void Main(){} [ActionMenu(\"Bad\",Icon=\"fa:Solid_Circle]other\")] void Menu(){}")]
    public void Invalid_declarations_fail_with_a_source_diagnostic(string source)
    {
        var error = Assert.Throws<ActionScriptException>(() => ActionScriptCompiler.AnalyzeMenus(source));
        Assert.Equal(ActionScriptStage.Compile, error.Stage); Assert.Equal("INVALID_MENU", error.Code);
        Assert.Equal(Strings.Get("Script_InvalidMenu"), error.Message); Assert.True(error.Line > 0); Assert.True(error.Column > 0);
    }

    [Fact]
    public void Attribute_values_are_csharp_constants_and_compile_diagnostics_retain_their_source_line()
    {
        const string source = "void Main(){}\n[ActionMenu(DateTime.Now.ToString())]\nvoid Menu(){}";
        var error = Assert.Throws<ActionScriptException>(() => ActionScriptCompiler.AnalyzeMenus(source));
        Assert.Equal("CS0182", error.Code); Assert.Equal(2, error.Line);
    }

    [Fact]
    public void A_menu_click_runs_only_its_void_method_without_main_arguments_or_a_form()
    {
        var action = ActionScriptTests.Script(Source); var result = new ActionRuntime().Run(action, Host(action), inputParameter: Leaf(action).Parameter);
        Assert.True(result.Completed, result.Failure?.Error); Assert.Null(result.ReturnValue);
        Assert.Equal(new[] { "contextMenu", "no input" }, result.ScriptLogs.Select(log => log.Message));
    }

    [Fact]
    public void Reserved_text_from_an_ordinary_entry_remains_literal_main_input()
    {
        var action = ActionScriptTests.Script("string Main(string quicker_in_param=\"\") => quicker_in_param;");
        const string input = "qk-script-menu:invalid";
        var result = new ActionRuntime().Run(action, Host(action) with { Invocation = new(ActionEntrySource.Hotkey) }, inputParameter: input);
        Assert.True(result.Completed, result.Failure?.Error); Assert.Equal(input, result.ReturnValue);
    }

    [Theory] [InlineData(0)] [InlineData(1)] [InlineData(2)] [InlineData(3)]
    public void Old_or_forged_menu_entries_cannot_run_changed_or_unrelated_bodies(int kind)
    {
        var action = ActionScriptTests.Script(Source); string token = Leaf(action).Parameter;
        if (kind == 0) ((ScriptOperation)action.Content).Source += "\n// saved change";
        if (kind == 1) action.Id = "different";
        if (kind == 2) action.Content = new UrlOperation { Url = "https://example.com" };
        if (kind == 3) token = token[..token.LastIndexOf(':')] + ":Main";
        int effects = 0;
        var error = Assert.Throws<ActionScriptException>(() => new ActionRuntime().Run(action, Host(action) with { OpenUrl = _ => effects++ }, inputParameter: token));
        Assert.Equal("INVALID_ARGUMENT", error.Code); Assert.Equal(Strings.Get("Script_MenuSourceChanged"), error.Message); Assert.Equal(0, effects);
    }

    [Fact]
    public void A_live_saved_source_authority_is_required_and_deletion_is_not_treated_as_a_draft()
    {
        var action = ActionScriptTests.Script(Source); string token = Leaf(action).Parameter;
        var error = Assert.Throws<ActionScriptException>(() => new ActionRuntime().Run(action, Host(action) with { ReadSavedScriptSource = null }, inputParameter: token));
        Assert.Equal("HOST_UNAVAILABLE", error.Code);
        error = Assert.Throws<ActionScriptException>(() => new ActionRuntime().Run(action, Host(action) with { ReadSavedScriptSource = _ => null }, inputParameter: token));
        Assert.Equal("INVALID_ARGUMENT", error.Code);
    }

    [Fact]
    public async Task A_save_during_preparation_is_rechecked_before_the_menu_body_runs()
    {
        var action = ActionScriptTests.Script(Source); string token = Leaf(action).Parameter;
        var result = await new ActionRuntime().RunAsync(action, Host(action), inputParameter: token, prepare: _ => {
            ((ScriptOperation)action.Content).Source += "\n// saved while preparing"; return Task.CompletedTask;
        }).WaitAsync(TimeSpan.FromSeconds(15));
        Assert.False(result.Completed); Assert.Equal("INVALID_ARGUMENT", result.Failure!.ScriptError!.Code); Assert.Empty(result.ScriptLogs);
    }

    [Fact]
    public void Method_execution_retains_cancellation_and_bounded_finally()
    {
        var action = ActionScriptTests.Script("void Main()=>throw new Exception();\n[ActionMenu(\"Wait\")] void Menu(){try{qk.Wait(1);}catch(Exception){qk.Log(\"caught\");}finally{qk.Log(\"finally\");}}");
        var result = new ActionRuntime().Run(action, Host(action) with { Wait = _ => false }, inputParameter: Leaf(action).Parameter);
        Assert.True(result.Cancelled); Assert.Equal("finally", Assert.Single(result.ScriptLogs).Message);
    }

    [Fact]
    public void Menu_runtime_errors_keep_the_helper_call_site()
    {
        var action = ActionScriptTests.Script("void Main(){}\n[ActionMenu(\"Broken\")]\nvoid Menu(){\nqk.Actions.Call(\"missing\");\n}");
        var result = new ActionRuntime().Run(action, Host(action), inputParameter: Leaf(action).Parameter);
        Assert.False(result.Completed); var error = result.Failure!.ScriptError!;
        Assert.Equal(4, error.Line); Assert.Equal("Actions.Call", error.OperationId);
    }

    [Fact]
    public void Selecting_a_menu_method_does_not_select_that_method_in_called_actions()
    {
        var child = ActionScriptTests.Script("string Main()=>\"child main\";\n[ActionMenu(\"Other\")] void Menu(){qk.Log(\"wrong\");}"); child.Id = "child";
        var action = ActionScriptTests.Script("void Main()=>throw new Exception();\n[ActionMenu(\"Call\")] void Menu(){qk.Log(qk.Actions.Call(\"child\") as string ?? \"bad\");}");
        var result = new ActionRuntime().Run(action, Host(action), new() { Actions = [action, child] }, Leaf(action).Parameter);
        Assert.True(result.Completed, result.Failure?.Error); Assert.Contains(result.ScriptLogs, log => log.Message == "child main");
        Assert.DoesNotContain(result.Events, item => !item.Success);
    }

    [Fact]
    public async Task Saved_library_and_two_panel_locations_reject_old_clicks_and_reopen_current_declarations()
    {
        string directory = Path.Combine(Path.GetTempPath(), "cw-declared-entry-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(directory);
        try
        {
            var action = ActionScriptTests.Script(Source); action.MenuDefinition = "Static|static";
            var library = new ActionLibrary(Path.Combine(directory, ActionLibrary.FileName));
            library.Save(new() { Actions = [action], PanelLocations = [new() { ActionId = action.Id }, new() { ActionId = action.Id }] });
            var runner = new RunOrchestrator(() => new(), () => directory, new AppDiagnostics(() => directory)) { ActionCatalog = () => library.Document };
            runner.ButtonStates.LoadPersistentState(Path.Combine(directory, ActionButtonStates.FileName)); runner.ButtonStates.SetContextMenu(action.Id, ActionScriptMenu.Parse("Dynamic|dynamic"));
            Task<ActionFlowResult>? selected = null;
            var tiles = ActionPanelBuilder.Build(() => library.Document, null, 0, _ => true, (_, _) => { }, _ => { }, _ => { }, _ => { }, new Dictionary<string, PanelUsageStore.TileUsage>(),
                runMenu: (current, _, input, _) => selected = runner.RunLibraryAsync(current.Action, Host(current.Action), document: current.Document, inputParameter: input), buttonState: runner.ButtonStates.For).SelectMany(page => page.Tiles).ToArray();
            Assert.Equal(new[] { "Tools", "Static", "Dynamic" }, tiles[1].ReadActionMenuItems!().Select(i => i.Title));
            string old = Assert.Single(tiles[0].ReadActionMenuItems!()[0].Children).Parameter;
            var draft = library.Draft(); ((ScriptOperation)draft.Actions[0].Content).Source = Source.Replace("no input", "updated"); draft.PanelLocations.RemoveAt(0); library.Save(draft); library = new ActionLibrary(Path.Combine(directory, ActionLibrary.FileName));
            tiles[1].OnActionMenuRun!(old, false); var error = await Assert.ThrowsAsync<ActionScriptException>(() => selected!); Assert.Equal("INVALID_ARGUMENT", error.Code);
            string fresh = Assert.Single(tiles[1].ReadActionMenuItems!()[0].Children).Parameter;
            tiles[1].OnActionMenuRun!(fresh, false); var result = await selected!.WaitAsync(TimeSpan.FromSeconds(15));
            Assert.True(result.Completed, result.Failure?.Error); Assert.Contains(result.ScriptLogs, log => log.Message == "updated");
        }
        finally { Directory.Delete(directory, true); }
    }
}
