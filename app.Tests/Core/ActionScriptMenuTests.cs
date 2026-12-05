using System.IO;
using System.Text.Json;
using Clockwork.Core;

namespace Clockwork.Tests.Core;

public class ActionScriptMenuTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "cw-script-menu-api-" + Guid.NewGuid().ToString("N"));
    private string FilePath => Path.Combine(_directory, ActionButtonStates.FileName);
    private ActionButtonStates States() { Directory.CreateDirectory(_directory); var states = new ActionButtonStates(); states.LoadPersistentState(FilePath); return states; }
    private static ActionDefinition Script(string? menu) => ActionScriptTests.Script("void Main()\n{\n qk.Actions.SetContextMenu(" + JsonSerializer.Serialize(menu) + ");\n}");
    private static ActionFlowHost Host(ActionDefinition action, ActionButtonStates states) => new() { OpenUrl = _ => { }, SavedActionIds = new HashSet<string> { action.Id }, SetActionContextMenu = states.SetContextMenu, ReadActionContextMenu = id => states.For(id).ContextMenu };
    public void Dispose() { if (Directory.Exists(_directory)) Directory.Delete(_directory, true); }

    [Fact]
    public void Flat_groups_icons_separators_and_literal_values_persist_with_their_actual_structure()
    {
        const string text = "[fa:Solid_Circle:#12abEF]Search (web)|  $= {raw}|tail  \r\n[+]Recent\r\n[-]First|one\r\n[-]----\r\n[-]Second|two\r\n----\r\nHome|";
        var action = Script(text); var states = States(); var result = new ActionRuntime().Run(action, Host(action, states));
        Assert.True(result.Completed, result.Failure?.Error); var menu = states.For(action.Id).ContextMenu!; Assert.Equal(text, menu.Definition);
        Assert.Equal(4, menu.Items.Count); Assert.Equal("Search (web)", menu.Items[0].Title); Assert.Empty(menu.Items[0].Tooltip);
        Assert.Equal("Solid_Circle", menu.Items[0].Icon); Assert.Equal("#12abEF", menu.Items[0].Color); Assert.Equal("  $= {raw}|tail  ", menu.Items[0].Parameter);
        Assert.True(menu.Items[1].IsGroup); Assert.Equal(3, menu.Items[1].Children.Count); Assert.True(menu.Items[1].Children[1].Separator);
        Assert.Equal("two", menu.Items[1].Children[2].Parameter); Assert.True(menu.Items[2].Separator); Assert.Empty(menu.Items[3].Parameter);
        var restored = new ActionButtonStates(); restored.LoadPersistentState(FilePath); Assert.Equal(text, restored.For(action.Id).ContextMenu!.Definition);
    }

    [Theory]
    [InlineData("|=expression")]
    [InlineData("  |=expression")]
    [InlineData("One|qk-script-menu:method")]
    [InlineData("[-]Orphan|value")]
    [InlineData("Title without value delimiter")]
    [InlineData("[+]   ")]
    [InlineData("[other]Title|value")]
    [InlineData("[fa:]Title|value")]
    [InlineData("[fa:Solid_Circle:#123]Title|value")]
    public void Invalid_and_reserved_menu_data_preserves_the_previous_file_and_value(string text)
    {
        var action = Script(text); var states = States(); states.SetContextMenu(action.Id, ActionScriptMenu.Parse("Old|old"));
        var old = states.For(action.Id).ContextMenu; var bytes = File.ReadAllBytes(FilePath);
        var result = new ActionRuntime().Run(action, Host(action, states)); var error = result.Failure!.ScriptError!;
        Assert.Equal("INVALID_ARGUMENT", error.Code); Assert.Equal("Actions.SetContextMenu", error.OperationId); Assert.Equal(3, error.Line);
        Assert.Same(old, states.For(action.Id).ContextMenu); Assert.Equal(bytes, File.ReadAllBytes(FilePath));
    }

    [Theory]
    [InlineData(100, false)]
    [InlineData(101, false)]
    [InlineData(100, true)]
    [InlineData(101, true)]
    public void The_hundred_line_limit_counts_blank_lines_as_well(int count, bool blank)
    {
        string text = blank ? new string('\n', count) : string.Join('\n', Enumerable.Range(0, count).Select(i => "Item " + i + "|" + i));
        var action = Script(text); var states = States(); var result = new ActionRuntime().Run(action, Host(action, states));
        Assert.Equal(count <= 100, result.Completed);
        if (count > 100) { Assert.Equal("LIMIT_EXCEEDED", result.Failure!.ScriptError!.Code); Assert.False(File.Exists(FilePath)); }
        else Assert.Equal(blank ? 0 : 100, states.For(action.Id).ContextMenu!.Items.Count);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    public void Clearing_or_empty_additional_menus_never_clear_the_static_definition_or_overlay(string? value)
    {
        var action = Script(value); action.MenuDefinition = "Static|static"; var states = States(); states.SetOverlay(action.Id, ActionOverlay.Parse("fa:Solid_Circle", "overlay"));
        states.SetContextMenu(action.Id, ActionScriptMenu.Parse("Old|old")); var result = new ActionRuntime().Run(action, Host(action, states));
        Assert.True(result.Completed, result.Failure?.Error); var loaded = new ActionButtonStates(); loaded.LoadPersistentState(FilePath);
        Assert.Equal(value, loaded.For(action.Id).ContextMenu?.Definition); Assert.NotNull(loaded.For(action.Id).Overlay);
        Assert.Equal("Static", Assert.Single(ActionMenu.Compose(action, loaded.For(action.Id).ContextMenu)).Title);
    }

    [Fact]
    public void Empty_groups_stay_groups_and_do_not_count_as_commands()
    {
        var group = Assert.Single(ActionScriptMenu.Parse("[+]Empty")!.Items); Assert.True(group.IsGroup); Assert.Empty(group.Children); Assert.False(ActionMenu.HasCommands([group]));
    }

    [Fact]
    public void Unsaved_and_absent_services_have_distinct_typed_errors()
    {
        var action = Script("One|1"); var states = States();
        var result = new ActionRuntime().Run(action, Host(action, states) with { SavedActionIds = null }, new() { Actions = [action] }); Assert.Equal("INVALID_ARGUMENT", result.Failure!.ScriptError!.Code);
        result = new ActionRuntime().Run(action, Host(action, states) with { SetActionContextMenu = null }); Assert.Equal("HOST_UNAVAILABLE", result.Failure!.ScriptError!.Code);
        result = ActionFlowRunner.Run(action.Content, Host(action, states)); Assert.Equal("HOST_UNAVAILABLE", result.Failure!.ScriptError!.Code);
    }

    [Fact]
    public void Host_failure_preserves_the_original_exception_and_call_site()
    {
        var action = Script("One|1"); var original = new IOException("menu write failure"); var result = new ActionRuntime().Run(action, Host(action, States()) with { SetActionContextMenu = (_, _) => throw original });
        var error = result.Failure!.ScriptError!; Assert.Equal("HOST_FAILED", error.Code); Assert.Equal("Actions.SetContextMenu", error.OperationId); Assert.Equal(3, error.Line);
        Assert.Same(original, Assert.IsType<ActionApiException>(error.InnerException).InnerException);
    }

    [Fact]
    public void Stopped_finally_cannot_even_clear_the_persisted_menu()
    {
        var action = ActionScriptTests.Script("void Main(){try{qk.Wait(100);}finally{qk.Actions.SetContextMenu(null);}}"); var states = States(); states.SetContextMenu(action.Id, ActionScriptMenu.Parse("Old|old"));
        var result = new ActionRuntime().Run(action, Host(action, states) with { Wait = _ => false });
        Assert.True(result.Cancelled); Assert.Equal("CAPABILITY_DENIED", result.Failure!.ScriptError!.Code); Assert.Contains(result.Events, item => item.CleanupFailed); Assert.Equal("Old|old", states.For(action.Id).ContextMenu!.Definition);
    }

    [Fact]
    public void Nested_calls_write_their_own_identity_and_static_items_precede_additional_items()
    {
        var child = Script("Child|child"); child.Name = "child"; child.MenuDefinition = "Static|static";
        var parent = ActionScriptTests.Script("void Main(){qk.Actions.SetContextMenu(\"Parent|parent\");qk.Actions.Call(\"child\");}"); var states = States();
        var result = new ActionRuntime().Run(parent, Host(parent, states) with { SavedActionIds = new HashSet<string> { parent.Id, child.Id } }, new() { Actions = [parent, child] });
        Assert.True(result.Completed, result.Failure?.Error); Assert.Equal("Parent|parent", states.For(parent.Id).ContextMenu!.Definition);
        Assert.Equal(new[] { "Static", "Child" }, ActionMenu.Compose(child, states.For(child.Id).ContextMenu).Select(item => item.Title));
    }
}
