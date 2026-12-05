using System.IO;
using System.Text.Json;
using Clockwork.Core;

namespace Clockwork.Tests.Core;

public class ActionExplorerPathTests
{
    internal static ActionProgram Program(string operation = "getPath")
    {
        var step = ActionModules.Create(ActionExplorerPath.Key); step.Inputs["operation"].Value = operation; step.Inputs["stopIfFail"].Value = "false";
        step.Outputs = new() { ["isSuccess"] = "ok", ["output"] = "current", ["allPathList"] = "all", ["lastPath"] = "last" };
        return new() { Variables = [new() { Name = "ok", Type = ActionValueType.Boolean }, new() { Name = "current", DefaultValue = "old" },
            new() { Name = "all", Type = ActionValueType.List }, new() { Name = "last", DefaultValue = "old last" }], Steps = [step] };
    }
    [Fact]
    public void Ports_defaults_choices_and_mode_conditions_match_the_independent_target_fixture()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory != null && !File.Exists(Path.Combine(directory.FullName, "app.Tests/Fixtures/QuickerExplorerPathContract.json"))) directory = directory.Parent;
        Assert.NotNull(directory); using var fixture = JsonDocument.Parse(File.ReadAllText(Path.Combine(directory.FullName, "app.Tests/Fixtures/QuickerExplorerPathContract.json")));
        var root = fixture.RootElement; var module = ActionModules.Get(ActionExplorerPath.Key);
        foreach (string direction in new[] { "inputs", "outputs" })
        {
            var targets = root.GetProperty(direction).EnumerateArray().ToArray(); var ports = direction == "inputs" ? module.Inputs : module.Outputs;
            Assert.Equal(targets.Select(p => p.GetProperty("key").GetString()), ports.Select(p => p.Key));
            foreach (var port in ports)
            {
                var target = targets.Single(t => t.GetProperty("key").GetString() == port.Key);
                Assert.Equal(target.GetProperty("type").GetString() switch { "Boolean" => ActionValueType.Boolean, "List" => ActionValueType.List, _ => ActionValueType.Text }, port.Type);
                if (direction == "inputs") Assert.Equal(target.GetProperty("defaultValue").GetString(), port.DefaultValue);
                foreach (string operation in ActionExplorerPath.Operations)
                {
                    var step = ActionModules.Create(ActionExplorerPath.Key); step.Inputs["operation"].Value = operation;
                    bool expected = !target.TryGetProperty("validForList", out var modes) || modes.EnumerateArray().Any(v => v.GetString() == operation);
                    Assert.Equal(expected, direction == "inputs" ? ActionModules.UsesInput(step, port.Key) : ActionModules.UsesOutput(step, port.Key));
                }
            }
        }
        Assert.Equal(root.GetProperty("selections").GetProperty("operation").GetProperty("items").EnumerateArray().Select(i => i.GetProperty("value").GetString()), ActionExplorerPath.Operations);
    }
    [Theory] [InlineData("getPath")] [InlineData("setPath")]
    public void Runtime_resolves_active_fields_and_commits_only_active_outputs(string operation)
    {
        var program = Program(operation); program.Steps[0].Inputs["path"].Value = operation == "getPath" ? "$= int.Parse(\"unused\").ToString()" : "$= @\"C:\\next\"";
        var result = ActionFlowRunner.Run(program, new() { OpenUrl = _ => { }, ExplorerPath = (request, cancel) => {
            Assert.Equal(new(operation, operation == "setPath" ? @"C:\next" : ""), request); Assert.False(cancel());
            return new(true, @"C:\current", [@"C:\current", @"D:\other"], @"D:\last");
        } });
        Assert.True(result.Completed, result.Failure?.Error); Assert.Equal(true, result.Variables["ok"]);
        Assert.Equal(operation == "getPath" ? @"C:\current" : "old", result.Variables["current"]);
        Assert.Equal(operation == "getPath" ? @"D:\last" : "old last", result.Variables["last"]);
    }
    [Fact]
    public void Getter_can_return_recent_and_all_paths_while_the_current_program_is_not_Explorer()
    {
        var result = ActionFlowRunner.Run(Program(), new() { OpenUrl = _ => { }, ExplorerPath = (_, _) => new(true, "", [@"D:\open"], @"D:\visited") });
        Assert.True(result.Completed); Assert.Equal("", result.Variables["current"]); Assert.Equal(@"D:\visited", result.Variables["last"]);
    }
    [Fact]
    public void Dynamic_operation_and_failure_policy_are_read_before_success_output_overwrites_the_policy()
    {
        var program = Program(); program.Steps[0].Inputs["operation"].Value = "$= \"setPath\""; program.Steps[0].Inputs["path"].Value = @"C:\next";
        program.Steps[0].Inputs["stopIfFail"].Variable = "ok"; program.Variables[0].DefaultValue = "true";
        var result = ActionFlowRunner.Run(program, new() { OpenUrl = _ => { }, ExplorerPath = (_, _) => new(false, "", [], "", "fixture") });
        Assert.False(result.Completed); Assert.Equal(false, result.Variables["ok"]); Assert.Equal("old", result.Variables["current"]);
    }
    [Fact]
    public void Invalid_dynamic_operation_is_located_without_entering_the_native_host()
    {
        var program = Program(); program.Steps[0].Inputs["operation"].Value = "$= \"bad\"";
        var result = ActionFlowRunner.Run(program, new() { OpenUrl = _ => { }, ExplorerPath = (_, _) => throw new Exception("must not run") });
        Assert.False(result.Completed); var error = Assert.IsType<ActionExpressionException>(Assert.Single(result.Events).ExpressionError);
        Assert.Equal("operation", error.Field); Assert.Equal(program.Steps[0].Id, error.StepId);
    }
    [Fact]
    public void Stop_after_native_completion_does_not_commit_outputs()
    {
        bool stopped = false;
        var result = ActionFlowRunner.Run(Program(), new() { OpenUrl = _ => { }, IsCancelled = () => stopped, ExplorerPath = (_, cancel) => { stopped = true; Assert.True(cancel()); return new(true, "new", [], "new"); } });
        Assert.True(result.Cancelled); Assert.Equal("old", result.Variables["current"]); Assert.Equal("old last", result.Variables["last"]);
    }
    [Fact]
    public void History_orders_real_visits_and_does_not_invent_a_path_for_an_unreadable_new_visit()
    {
        var history = new ExplorerPathHistory(); Assert.Equal("", history.LastPath);
        history.Begin(1); history.Observe(1, @"C:\first"); history.Begin(3); history.Observe(2, @"C:\late"); Assert.Equal(@"C:\first", history.LastPath);
        history.Observe(3, @"D:\latest"); history.Observe(1, @"C:\old"); Assert.Equal(@"D:\latest", history.LastPath);
        history.Observe(3, "search-ms:query=example"); Assert.Equal("search-ms:query=example", history.LastPath);
        history.Begin(4); history.Observe(4, ""); Assert.Equal("search-ms:query=example", history.LastPath);
    }
}
