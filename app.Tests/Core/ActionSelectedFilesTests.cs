using System.IO;
using System.Text.Json;
using Clockwork.Core;
using Clockwork.Engine;

namespace Clockwork.Tests.Core;

public class ActionSelectedFilesTests
{
    internal static ActionProgram Program(string operation = "getSelection")
    {
        var step = ActionModules.Create(ActionSelectedFiles.Key); step.Inputs["operation"].Value = operation; step.Inputs["stopIfFail"].Value = "false";
        step.Outputs = new() { ["isSuccess"] = "ok", ["files"] = "files", ["firstFile"] = "first", ["fileNames"] = "names", ["firstFileName"] = "name", ["fileCount"] = "count" };
        return new() { Variables = [new() { Name = "ok", Type = ActionValueType.Boolean }, new() { Name = "files", Type = ActionValueType.List, DefaultValue = "old" },
            new() { Name = "first", DefaultValue = "old" }, new() { Name = "names", Type = ActionValueType.List }, new() { Name = "name" }, new() { Name = "count", Type = ActionValueType.Integer }], Steps = [step] };
    }
    [Fact]
    public void Catalog_ports_defaults_choices_and_conditions_match_independent_target_metadata()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory != null && !File.Exists(Path.Combine(directory.FullName, "app.Tests/Fixtures/QuickerSelectedFilesContract.json"))) directory = directory.Parent;
        Assert.NotNull(directory); using var fixture = JsonDocument.Parse(File.ReadAllText(Path.Combine(directory.FullName, "app.Tests/Fixtures/QuickerSelectedFilesContract.json")));
        var root = fixture.RootElement; var module = ActionModules.Get(ActionSelectedFiles.Key);
        ActionValueType Type(JsonElement port) => port.GetProperty("type").GetString() switch { "Integer" => ActionValueType.Integer, "Boolean" => ActionValueType.Boolean, "List" => ActionValueType.List, _ => ActionValueType.Text };
        foreach (string direction in new[] { "inputs", "outputs" })
        {
            var target = root.GetProperty(direction).EnumerateArray().ToArray(); var ports = direction == "inputs" ? module.Inputs : module.Outputs;
            Assert.Equal(target.Select(p => p.GetProperty("key").GetString()), ports.Select(p => p.Key));
            foreach (var port in ports)
            {
                var definition = target.Single(t => t.GetProperty("key").GetString() == port.Key); Assert.Equal(Type(definition), port.Type);
                if (direction == "inputs") Assert.Equal(definition.GetProperty("defaultValue").GetString(), port.DefaultValue);
                foreach (string operation in ActionSelectedFiles.Operations)
                {
                    bool expected = !definition.TryGetProperty("validForList", out var modes) || modes.EnumerateArray().Any(v => v.GetString() == operation);
                    var step = ActionModules.Create(ActionSelectedFiles.Key); step.Inputs["operation"].Value = operation;
                    Assert.Equal(expected, direction == "inputs" ? ActionModules.UsesInput(step, port.Key) : ActionModules.UsesOutput(step, port.Key));
                }
            }
        }
        foreach (string key in new[] { "operation", "sortType" }) Assert.Equal(root.GetProperty("selections").GetProperty(key).GetProperty("items").EnumerateArray().Select(v => v.GetProperty("value").GetString()), ActionModules.Choices(ActionSelectedFiles.Key, key).Select(v => v.Key));
    }
    [Theory] [InlineData("getSelection")] [InlineData("setSelection")]
    public void Runtime_uses_only_active_parameters_and_writes_only_applicable_outputs(string operation)
    {
        var program = Program(operation); var step = program.Steps[0];
        if (operation == "getSelection") { step.Inputs["pathList"].Value = "$= int.Parse(\"unused\").ToString()"; step.Inputs["winHandle"].Value = "$= long.Parse(\"unused\")"; }
        else { step.Inputs["waitMs"].Value = "$= long.Parse(\"unused\")"; step.Inputs["sortType"].Value = "$= int.Parse(\"unused\").ToString()"; step.Inputs["pathList"].Value = "$= \"regex:txt$\""; }
        var result = ActionFlowRunner.Run(program, new() { OpenUrl = _ => { }, SelectFiles = (request, cancelled) => {
            Assert.Equal(new(operation, operation == "getSelection" ? 200 : 0, operation == "getSelection" ? "Default" : "Origin", operation == "getSelection" ? "" : "regex:txt$", 0), request);
            Assert.False(cancelled()); return new(true, [@"C:\one.txt", @"C:\folder"], 7);
        } });
        Assert.True(result.Completed, result.Failure?.Error); Assert.Equal(true, result.Variables["ok"]); Assert.Equal(operation == "getSelection" ? 2L : 7L, result.Variables["count"]);
        Assert.Equal(operation == "getSelection" ? @"C:\one.txt" : "old", result.Variables["first"]);
        if (operation == "getSelection") Assert.Equal(new object[] { "one.txt", "folder" }, Assert.IsAssignableFrom<IReadOnlyList<object>>(result.Variables["names"]));
    }
    [Theory] [InlineData("operation", "$= \"bad\"")] [InlineData("sortType", "$= \"bad\"")] [InlineData("waitMs", "$= -1L")]
    public void Invalid_dynamic_options_are_located_before_native_host_access(string field, string expression)
    {
        var program = Program(); program.Steps[0].Inputs[field].Value = expression; int calls = 0;
        var result = ActionFlowRunner.Run(program, new() { OpenUrl = _ => { }, SelectFiles = (_, _) => { calls++; return new(true, []); } });
        Assert.False(result.Completed); var error = Assert.IsType<ActionExpressionException>(Assert.Single(result.Events).ExpressionError);
        Assert.Equal(field, error.Field); Assert.Equal(program.Steps[0].Id, error.StepId); Assert.Equal(0, calls); Assert.Equal("old", result.Variables["first"]);
    }
    [Fact]
    public void Dynamic_operation_reuses_bindings_and_stop_policy_is_read_before_its_output_changes()
    {
        var program = Program(); program.Variables.Add(new() { Name = "operation", DefaultValue = "setSelection" }); program.Steps[0].Inputs["operation"].Variable = "operation";
        program.Variables.Single(v => v.Name == "ok").DefaultValue = "true"; program.Steps[0].Inputs["stopIfFail"].Variable = "ok";
        var result = ActionFlowRunner.Run(program, new() { OpenUrl = _ => { }, SelectFiles = (request, _) => { Assert.Equal("setSelection", request.Operation); return new(false, ["stale"], 99); } });
        Assert.False(result.Completed); Assert.Equal(false, result.Variables["ok"]); Assert.Equal(0L, result.Variables["count"]); Assert.Equal("old", result.Variables["first"]);
    }
    [Fact]
    public void Cancellation_preserves_all_outputs()
    {
        bool stopped = false; var result = ActionFlowRunner.Run(Program(), new() { OpenUrl = _ => { }, IsCancelled = () => stopped, SelectFiles = (_, cancel) => { stopped = true; Assert.True(cancel()); return new(true, [@"C:\new.txt"]); } });
        Assert.True(result.Cancelled); Assert.Equal("old", result.Variables["first"]); Assert.Equal(0L, result.Variables["count"]);
    }
    [Fact]
    public void Filename_full_path_regex_and_pinyin_rules_match_only_existing_view_items()
    {
        var match = ActionSelectedFiles.Rules("one.txt\nC:\\view\\two.txt\nregex:^three[0-9]\\.txt$\npinyin:zhongw srf");
        foreach (string path in new[] { @"C:\view\ONE.TXT", @"C:\view\two.txt", @"C:\view\three2.txt", @"C:\view\中文输入法.txt" }) Assert.True(match(path), path);
        Assert.False(match(@"C:\elsewhere\two.txt")); Assert.False(match(@"C:\view\three2.exe")); Assert.False(ActionSelectedFiles.Rules("")(@"C:\view\one.txt"));
        Assert.Throws<System.Text.RegularExpressions.RegexParseException>(() => ActionSelectedFiles.Rules("regex:["));
    }
    [Theory] [InlineData("zhongwen")] [InlineData("zwsrf")] [InlineData("zhongwsrf")] [InlineData("srf zw")] [InlineData("中文")]
    public void Pinyin_filter_supports_full_initial_literal_and_mixed_words(string query) => Assert.True(ActionPinyin.Match("中文输入法.txt", query));
    [Theory]
    [InlineData("Default", "a2.txt,a10.txt,b.txt")]
    [InlineData("FileNameNature", "a2.txt,a10.txt,b.txt")]
    [InlineData("FileName", "a10.txt,a2.txt,b.txt")]
    [InlineData("Origin", "b.txt,a10.txt,a2.txt")]
    [InlineData("FileSizeAsc", "a2.txt,a10.txt,b.txt")]
    [InlineData("FileSizeDesc", "b.txt,a10.txt,a2.txt")]
    [InlineData("CreationTimeAsc", "a2.txt,a10.txt,b.txt")]
    [InlineData("CreationTimeDesc", "b.txt,a10.txt,a2.txt")]
    [InlineData("LastAccessTimeAsc", "a2.txt,a10.txt,b.txt")]
    [InlineData("LastAccessTimeDesc", "b.txt,a10.txt,a2.txt")]
    [InlineData("LastWriteTimeAsc", "a2.txt,a10.txt,b.txt")]
    [InlineData("LastWriteTimeDesc", "b.txt,a10.txt,a2.txt")]
    public void All_sort_modes_leave_folder_slots_in_place_and_sort_files_stably(string mode, string expected)
    {
        string[] paths = [@"C:\b.txt", @"C:\folder", @"C:\a10.txt", @"C:\a2.txt"];
        var result = ActionSelectedFiles.Sort(paths, mode, path => {
            int rank = path.EndsWith("b.txt") ? 3 : path.EndsWith("a10.txt") ? 2 : 1; var date = DateTime.UnixEpoch.AddDays(rank);
            return new(path.EndsWith("folder"), rank, date, date, date);
        }, ActionFileSelection.NaturalCompare, () => { });
        Assert.Equal(@"C:\folder", result[1]); Assert.Equal(expected.Split(','), result.Where(p => !p.EndsWith("folder")).Select(Path.GetFileName));
    }
    [Theory] [InlineData(false)] [InlineData(true)]
    public void Shell_unavailability_falls_back_to_copy_but_a_known_empty_selection_does_not(bool unavailable)
    {
        int copies = 0; var result = ActionFileSelection.Read(new("getSelection", 200, "Origin", "", 0), () => unavailable ? null : [], () => { copies++; return [@"C:\new.txt"]; }, _ => throw new Exception("unused metadata"), (_, _) => throw new Exception("unused sort"), () => false);
        Assert.Equal(unavailable, result.Success); Assert.Equal(unavailable ? 1 : 0, copies);
    }
    [Fact]
    public void Shell_failure_can_fallback_but_stop_never_enters_copy()
    {
        var request = new ActionSelectedFilesRequest("getSelection", 200, "Origin", "", 0);
        var result = ActionFileSelection.Read(request, () => throw new IOException("provider"), () => [@"C:\one.txt"], _ => throw new Exception(), (_, _) => 0, () => false);
        Assert.True(result.Success);
        Assert.Throws<OperationCanceledException>(() => ActionFileSelection.Read(request, () => throw new OperationCanceledException(), () => throw new Exception("must not copy"), _ => throw new Exception(), (_, _) => 0, () => false));
    }
    [Fact]
    public void Stop_inside_the_sort_comparer_remains_cancellation()
    {
        int metadataReads = 0;
        Assert.Throws<OperationCanceledException>(() => ActionSelectedFiles.Sort([@"C:\two.txt", @"C:\one.txt"], "Default", _ => {
            metadataReads++; return new(false, 0, default, default, default);
        }, ActionFileSelection.NaturalCompare, () => { if (metadataReads == 2) throw new OperationCanceledException(); }));
    }
}
