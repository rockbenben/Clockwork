using System.IO;
using Clockwork.Core;
using Clockwork.I18n;

namespace Clockwork.Tests.Core;

public class ActionMenuTests
{
    [Fact]
    public void Modern_indentation_icons_tooltips_comments_and_raw_parameters_are_preserved()
    {
        var items = ActionMenu.Parse("//// comment\n[fa:Light_Cog:#FF0000]Settings(help)\n  Search|  $= {query}|tail  \n    (Details)|\n  Home|home\n----\nRun|plain");
        Assert.Equal(3, items.Count); var settings = items[0];
        Assert.Equal("Settings", settings.Title); Assert.Equal("help", settings.Tooltip);
        Assert.Equal("Light_Cog", settings.Icon); Assert.Equal("#FF0000", settings.Color);
        Assert.Equal(2, settings.Children.Count); Assert.Equal("  $= {query}|tail  ", settings.Children[0].Parameter);
        Assert.Equal("Details", Assert.Single(settings.Children[0].Children).Tooltip);
        Assert.True(items[1].Separator); Assert.Equal(6, items[1].Line); Assert.Equal("plain", items[2].Parameter);
        Assert.Single(ActionMenu.Parse("Parent\n\tChild|p")[0].Children);
        Assert.Empty(ActionMenu.Parse("\r\n //// comment\r\n"));
    }

    [Theory]
    [InlineData("Parent\n \tChild", 2)] [InlineData("Parent\n  Child\n\tPeer", 3)]
    [InlineData("  No parent", 1)] [InlineData("Parent\n    Child\n  Bad dedent", 3)]
    [InlineData("----\n  Child", 2)] [InlineData("Valid\n[+]Old format", 2)]
    [InlineData("[-]Old child", 1)] [InlineData("[fa:Flag:#ZZ0000]Title", 1)]
    [InlineData("[fa:]Title", 1)] [InlineData("|parameter", 1)]
    public void Malformed_lines_are_reported_at_the_actual_line(string text, int line)
    {
        var ex = Assert.Throws<InvalidDataException>(() => ActionMenu.Parse(text));
        Assert.Equal(Strings.Lf("ActionMenu_InvalidLine", line), ex.Message);
    }

    [Fact]
    public void Menu_text_is_stored_on_the_definition_and_validated_on_save_but_unrelated_drafts_can_run()
    {
        var document = new ActionLibraryDocument { Actions = [new() { Name = "one", MenuDefinition = "Run|x", Content = new UrlOperation { Url = "https://example.com" } }] };
        document.Validate(); var copy = ConfigStore.DeepClone(document); document.Actions[0].MenuDefinition = "Changed|y";
        Assert.Equal("Run|x", copy.Actions[0].MenuDefinition);
        copy.Actions[0].MenuDefinition = "[+]legacy";
        copy.Validate(false); Assert.Throws<InvalidDataException>(() => copy.Validate());
        Assert.Empty(ActionMenu.Parse(new ActionDefinition().MenuDefinition));
    }

    internal static ActionProgramStep Show(string id, string only = "false")
    {
        var step = ActionModules.Create("sys:runAction"); step.Inputs["type"].Value = "ShowActionContextMenu";
        step.Inputs["actionId"].Value = id; step.Inputs["onlyCustomMenu"].Value = only;
        return step;
    }

    [Theory] [InlineData("")] [InlineData("----")] [InlineData("Group\n  ----")]
    public void Empty_custom_only_menus_fail_honestly_without_opening_a_popup(string definition)
    {
        var target = new ActionDefinition { Name = "target", MenuDefinition = definition, Content = new UrlOperation { Url = "https://example.com" } };
        var show = Show(target.Id, "true"); var parent = new ActionDefinition { Name = "parent", Content = new ActionProgram { Steps = [show] } };
        var result = new ActionRuntime().Run(parent, new() { OpenUrl = _ => { }, ShowActionMenu = (_, _) => throw new InvalidOperationException("empty popup") }, new() { Actions = [target] });
        Assert.False(result.Completed); Assert.Equal(show.Id, result.Failure!.StepId); Assert.Equal(Strings.Get("ActionMenu_Empty"), result.Failure.Error);
    }

    [Fact]
    public void Panel_default_debug_keeps_position_parameter_and_stale_menu_callbacks_cannot_run_removed_positions()
    {
        var document = ActionPanelTests.Sample(); document.Actions[0].MenuDefinition = "Custom|menu";
        var calls = new List<(string, bool)>();
        var pages = Clockwork.Services.ActionPanelBuilder.Build(() => document, "code", 42, _ => true, (_, _) => { }, _ => { }, _ => { }, _ => { }, new Dictionary<string, PanelUsageStore.TileUsage>(),
            (_, target, parameter, debug) => { Assert.Equal(42, target); calls.Add((parameter, debug)); });
        var tile = Assert.Single(Assert.Single(pages).Tiles); tile.OnDebugRun!(); tile.OnActionMenuRun!("", false);
        Assert.Equal(new[] { ("global", true), ("", false) }, calls);
        document.PanelLocations.Clear(); tile.OnDebugRun(); tile.OnActionMenuRun("stale", true); Assert.Equal(2, calls.Count);
    }

    [Fact]
    public void Showing_a_menu_resolves_a_snapshot_and_does_not_execute_the_action()
    {
        var target = new ActionDefinition { Name = "target", MenuDefinition = "Search|  $= raw|value  ", Content = new UrlOperation { Url = "https://example.com" } };
        var show = Show(target.Id, "$= {only}"); show.Outputs["isSuccess"] = "shown";
        show.Inputs["inputParam"].Value = "$= bad("; show.Inputs["debug"].Value = "$= bad(";
        var parent = new ActionDefinition { Name = "parent", Content = new ActionProgram { Variables = [new() { Name = "only", Type = ActionValueType.Boolean, DefaultValue = "true" }, new() { Name = "shown", Type = ActionValueType.Boolean }], Steps = [show] } };
        ActionMenuRequest? opened = null;
        var result = new ActionRuntime().Run(parent, new() { OpenUrl = _ => Assert.Fail("show executed target"), ShowActionMenu = (request, cancelled) =>
        {
            Assert.False(cancelled()); opened = request; target.MenuDefinition = "Changed|later"; return true;
        } }, new() { Actions = [target] });
        Assert.True(result.Completed); Assert.True((bool)result.Variables["shown"]);
        Assert.NotNull(opened); Assert.True(opened.OnlyCustom); Assert.Equal("Search|  $= raw|value  ", opened.Action.MenuDefinition);
        Assert.Equal("  $= raw|value  ", Assert.Single(opened.Items).Parameter);
        Assert.Same(opened.Action, opened.Document.Resolve(target.Id));
        Assert.Single(new ActionReferenceIndex(opened.Document).ForAction(target.Id), r => r.Kind == ActionReferenceKind.ActionCall);
    }

    [Theory] [InlineData(true)] [InlineData(false)]
    public void Host_refusal_or_absence_is_a_located_failure_and_can_be_handled(bool present)
    {
        var target = new ActionDefinition { Name = "target", MenuDefinition = "Run|x", Content = new UrlOperation { Url = "https://example.com" } };
        var show = Show(target.Id); show.Inputs["stopIfFail"].Value = "false";
        var parent = new ActionDefinition { Name = "parent", Content = new ActionProgram { Steps = [show] } };
        var result = new ActionRuntime().Run(parent, new() { OpenUrl = _ => { }, ShowActionMenu = present ? (_, _) => false : null }, new() { Actions = [target] });
        Assert.True(result.Completed); var failure = Assert.Single(result.Events); Assert.False(failure.Success); Assert.Equal(show.Id, failure.StepId);
        if (!present) Assert.Equal(Strings.Get("Flow_OpUnavailable"), failure.Error);
    }

    [Fact]
    public void Bad_menu_and_dynamic_flag_errors_keep_action_and_step_locations()
    {
        var target = new ActionDefinition { Name = "target", MenuDefinition = "Good\n[+]legacy", Content = new UrlOperation { Url = "https://example.com" } };
        var show = Show(target.Id); var parent = new ActionDefinition { Name = "parent", Content = new ActionProgram { Steps = [show] } };
        var runtime = new ActionRuntime(); var host = new ActionFlowHost { OpenUrl = _ => { }, ShowActionMenu = (_, _) => throw new InvalidOperationException("invalid menu reached host") };
        var document = new ActionLibraryDocument { Actions = [target] };
        var result = runtime.Run(parent, host, document); Assert.False(result.Completed);
        Assert.Equal(show.Id, result.Failure!.StepId); Assert.Equal(Strings.Lf("ActionMenu_InvalidLine", 2), result.Failure.Error);
        show.Inputs["onlyCustomMenu"].Value = "$= 42";
        var expression = runtime.Run(parent, host, document); Assert.False(expression.Completed);
        Assert.Equal(show.Id, expression.Failure!.StepId); Assert.NotNull(expression.Failure.ExpressionError);
        Assert.Equal("onlyCustomMenu", expression.Failure.ExpressionError.Field);
    }
}
