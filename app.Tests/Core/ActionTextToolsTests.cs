using System.IO;
using System.Text.Json;
using Clockwork.Core;

namespace Clockwork.Tests.Core;

public class ActionTextToolsTests
{
    [Theory] [InlineData("SelectActionId")] [InlineData("SelectActionName")]
    public void Action_picker_text_can_call_the_selected_definition_after_save_reload(string tool)
    {
        var body=ActionUserInputTests.Program();body.Steps[0].Inputs["texttools"].Value="$= \""+tool+"\"";
        var call=ActionModules.Create("sys:runAction");call.Inputs["actionId"].Variable="text";body.Steps.Add(call);
        var selected=new ActionDefinition{Name="Target | {literal}",Content=new UrlOperation{Url="https://example.com/picked"}};
        var action=new ActionDefinition{Name="Picker",Content=body};var document=new ActionLibraryDocument{Actions=[action,selected]};
        string directory=Path.Combine(Path.GetTempPath(),"cw-action-picker-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(directory);
        string path=Path.Combine(directory,ActionLibrary.FileName);
        try
        {
            new ActionLibrary(path).Save(document);document=new ActionLibrary(path).Document;
            var opened=new List<string>();var result=new ActionRuntime().Run(document.Resolve(action.Id),new(){OpenUrl=opened.Add,ReadUserInput=(request,_)=>{
                Assert.Empty(opened);Assert.Equal(tool,request.TextTools);Assert.NotNull(request.SelectableActions);
                var item=Assert.Single(request.SelectableActions(),i=>i.Value==selected.Id);Assert.Equal(selected.Name,item.Full);
                Assert.Equal(selected.Name,item.Title);Assert.Contains(selected.Id,item.SearchText);
                return new(true,tool=="SelectActionId"?item.Value:item.Full);
            }},document);
            Assert.True(result.Completed,result.Failure?.Error);Assert.Equal(new[]{"https://example.com/picked"},opened);
            Assert.Equal(tool=="SelectActionId"?selected.Id:selected.Name,result.Variables["text"]);
        }
        finally{if(File.Exists(path))File.Delete(path);Directory.Delete(directory);}
    }
    [Fact]
    public void Action_items_preserve_duplicate_names_and_copy_only_bounded_metadata()
    {
        var first=new ActionDefinition{Name="same | $= {literal}",Content=new ScriptOperation{Source="not executable C#"}};
        var second=new ActionDefinition{Name=first.Name};var document=new ActionLibraryDocument{Actions=[first,second]};
        var items=ActionTextTools.ActionItems(document);Assert.Equal(2,items.Count);Assert.Equal(new[]{first.Id,second.Id},items.Select(i=>i.Value));
        Assert.NotEqual(items[0].Title,items[1].Title);Assert.Equal(first.Name,items[0].Full);Assert.Equal(second.Id,items[1].Tooltip);
        first.Name="changed";document.Actions.Clear();Assert.Equal("same | $= {literal}",items[0].Full);Assert.Equal(2,items.Count);
        Assert.Empty(ActionTextTools.ActionItems(document));
        Assert.Throws<InvalidDataException>(()=>ActionTextTools.ActionItems(new(){Actions=[second,second]}));
        Assert.Throws<InvalidDataException>(()=>ActionTextTools.ActionItems(new(){Actions=[new(){Name=new string('x',262144)}]}));
    }
    [Fact]
    public void Input_without_an_action_context_reports_the_missing_catalog_when_the_tool_is_used()
    {
        var body=ActionUserInputTests.Program();body.Steps[0].Inputs["texttools"].Value="SelectActionId";
        var result=ActionFlowRunner.Run(body,new(){OpenUrl=_=>{},ReadUserInput=(request,_)=>{
            var error=Assert.Throws<InvalidOperationException>(()=>request.SelectableActions!());
            Assert.Equal(Clockwork.I18n.Strings.Get("Flow_ActionHostMissing"),error.Message);return new(true,"unchanged");
        }});Assert.True(result.Completed,result.Failure?.Error);Assert.Equal("unchanged",result.Variables["text"]);
    }
    [Fact]
    public void Target_tool_names_are_supported_or_explicitly_unavailable_and_unknown_names_are_invalid()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory != null && !File.Exists(Path.Combine(directory.FullName, "app.Tests/Fixtures/QuickerTextToolNames.json"))) directory = directory.Parent;
        Assert.NotNull(directory); using var fixture = JsonDocument.Parse(File.ReadAllText(Path.Combine(directory.FullName, "app.Tests/Fixtures/QuickerTextToolNames.json")));
        foreach (var item in fixture.RootElement.GetProperty("names").EnumerateArray())
        {
            string name = item.GetString()!;
            if (name is "Na" or "Custom" || ActionTextTools.Supported.Any(t => t.Key == name)) Assert.Equal(name, ActionTextTools.Names(name));
            else Assert.Throws<NotSupportedException>(() => ActionTextTools.Names(name));
        }
        Assert.Throws<InvalidDataException>(() => ActionTextTools.Names("selectsinglefile"));
        Assert.Throws<InvalidDataException>(() => ActionTextTools.Names("path"));
    }
    [Fact]
    public void Names_preserve_order_without_duplicate_buttons_and_Na_produces_no_tool()
    {
        var options = ActionTextTools.Parse("SelectSingleFile, Na, SelectSingleFolder,SelectSingleFile,ExtraSelectMenu", "");
        Assert.Equal(new[] { "SelectSingleFile", "SelectSingleFolder", "ExtraSelectMenu" }, options.Tools.Select(t => t.Key));
        Assert.Empty(ActionTextTools.Parse("Na", "").Tools);
    }
    [Theory] [InlineData("all", "new")] [InlineData("selected", "a新c")] [InlineData(@"\n", "abc\r\nnew")] [InlineData(",", "abc,new")] [InlineData(";", "abc;new")] [InlineData("unknown", "new")]
    public void Documented_modes_apply_with_unknown_modes_falling_back_to_all(string mode, string expected)
    {
        var options = ActionTextTools.Parse("SelectSingleFile", "ttmode:" + mode);
        Assert.Equal(expected, ActionTextTools.Apply(new("SelectSingleFile", "abc", 1, 1), mode == "selected" ? "新" : "new", options));
    }
    [Fact]
    public void Selection_offsets_are_UTF16_and_zero_length_selection_inserts_at_the_caret()
    {
        var options = ActionTextTools.Parse("SelectSingleFile", "ttmode:selected");
        Assert.Equal("aXb", ActionTextTools.Apply(new("SelectSingleFile", "a😀b", 1, 2), "X", options));
        Assert.Equal("aXbc", ActionTextTools.Apply(new("SelectSingleFile", "abc", 1, 0), "X", options));
        Assert.Equal("ac", ActionTextTools.Apply(new("SelectSingleFile", "abc", 1, 1), "", options));
    }
    [Fact]
    public void Append_separators_only_join_two_nonempty_values_and_the_last_mode_wins()
    {
        var options = ActionTextTools.Parse("SelectMultiFile", @"ttmode:\n");
        Assert.Equal("new", ActionTextTools.Apply(new("SelectMultiFile", "", 0, 0), "new", options));
        Assert.Equal("old", ActionTextTools.Apply(new("SelectMultiFile", "old", 0, 0), "", options));
        Assert.Equal("new", ActionTextTools.Apply(new("SelectMultiFile", "old", 0, 0), "new", ActionTextTools.Parse("SelectMultiFile", "ttmode:selected\r\nttmode:invalid")));
    }
    [Fact]
    public void Invalid_settings_positions_and_oversized_results_do_not_produce_partial_text()
    {
        Assert.Throws<InvalidDataException>(() => ActionTextTools.Extra("mode:all"));
        Assert.Equal("Subprogram", Assert.Single(ActionTextTools.Parse("", "texttool:[fa:Solid_Check]Run|Subprogram").Tools).Subprogram);
        Assert.Throws<InvalidDataException>(() => ActionTextTools.Names(new string('x', 65537)));
        Assert.Throws<InvalidDataException>(() => ActionTextTools.Apply(new("SelectSingleFile", "abc", 3, 1), "x", new([])));
        Assert.Throws<InvalidDataException>(() => ActionTextTools.Apply(new("SelectSingleFile", new string('a',262144), 0, 0), "x", new([], "append", ",")));
    }
    [Fact]
    public void Tool_settings_follow_the_dynamic_parameter_pipeline_instead_of_being_ignored()
    {
        var body = ActionUserInputTests.Program(); body.Steps[0].Inputs["texttools"].Value = "$= \"SelectSingleFile,SelectSingleFolder\"";
        body.Steps[0].Inputs["extraSettings"].Value = "$= \"ttmode:selected\"";
        var result = ActionFlowRunner.Run(body, new() { OpenUrl = _ => { }, ReadUserInput = (request, _) => {
            var options = ActionTextTools.Parse(request.TextTools, request.ExtraSettings);
            Assert.Equal(2, options.Tools.Count); Assert.Equal("selected", options.Replace); return new(true, "selected result");
        } });
        Assert.True(result.Completed, result.Failure?.Error); Assert.Equal("selected result", result.Variables["text"]);
    }
}
