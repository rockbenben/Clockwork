using System.IO;
using System.Text.Json;
using Clockwork.Core;

namespace Clockwork.Tests.Core;

public class ActionRunModuleTests
{
    internal static ActionProgram Body()
    {
        var step = ActionModules.Create(ActionRun.Key); step.Inputs["path"].Value = @"C:\Apps\tool.exe"; step.Outputs = new() { ["isSuccess"] = "isSuccess", ["pid"] = "pid" };
        return new() { Variables = ActionRun.Module.Outputs.Select(port => new ActionVariable { Name = port.Key, Type = port.Type, DefaultValue = port.Type == ActionValueType.Text ? "previous" : port.Type == ActionValueType.Integer ? "99" : "true" }).ToList(), Steps = [step] };
    }
    [Fact]
    public void Complete_catalog_and_selection_values_match_the_independent_target_snapshot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory); while (dir != null && !File.Exists(Path.Combine(dir.FullName, "app.Tests/Fixtures/QuickerRunContract.json"))) dir = dir.Parent; Assert.NotNull(dir);
        using var snapshot = JsonDocument.Parse(File.ReadAllText(Path.Combine(dir.FullName, "app.Tests/Fixtures/QuickerRunContract.json"))); var contract = snapshot.RootElement;
        Assert.Equal(ActionRun.Key, contract.GetProperty("key").GetString());
        foreach (string direction in new[] { "inputs", "outputs" }) {
            var ports = direction == "inputs" ? ActionRun.Module.Inputs : ActionRun.Module.Outputs; var expected = contract.GetProperty(direction).EnumerateArray().ToArray();
            Assert.Equal(expected.Select(port => port.GetProperty("key").GetString()), ports.Select(port => port.Key));
            foreach (var port in ports) {
                var entry = expected.Single(item => item.GetProperty("key").GetString() == port.Key); string type = entry.GetProperty("type").GetString()!;
                Assert.Equal(type == "Enum" ? ActionValueType.Text : Enum.Parse<ActionValueType>(type), port.Type);
                if (direction == "inputs") { Assert.Equal(entry.GetProperty("defaultValue").GetString(), port.DefaultValue); Assert.Equal(entry.TryGetProperty("required", out var required) && required.GetBoolean(), port.Required); }
            }
        }
        foreach (string field in new[] { "windowStyle", "outputEncoding" }) Assert.Equal(contract.GetProperty("selections").GetProperty(field).GetProperty("items").EnumerateArray().Select(item => item.GetProperty("value").GetString()), ActionModules.Choices(ActionRun.Key, field).Select(item => item.Key));
    }
    [Theory] [InlineData("path", "$= \"\"")] [InlineData("arg", "$= \"a\\0b\"")] [InlineData("windowStyle", "$= 4")]
    [InlineData("outputEncoding", "$= \"invalid\"")] [InlineData("envVariables", "NAME=one\nname=two")] [InlineData("activateWindowHotkey", "{UNKNOWN}")]
    [InlineData("password", "$= new string('x', 65537)")]
    public void Invalid_dynamic_parameters_fail_at_the_actual_field_before_native_admission(string field, string value)
    {
        var body = Body(); body.Steps[0].Inputs[field].Value = value; bool called = false;
        var result = ActionFlowRunner.Run(body, new() { OpenUrl = _ => { }, RunProcess = (_, _) => { called = true; return Task.FromResult(new ActionModuleResult(true, new())); } });
        Assert.False(result.Completed); Assert.False(called); Assert.Equal(field, result.Failure!.ExpressionError!.Field);
    }
    [Fact]
    public void A_required_literal_path_is_validated_and_old_boolean_hotkey_coercion_is_not_added()
    {
        var step = ActionModules.Create(ActionRun.Key); Assert.Equal("path", Assert.Throws<ActionExpressionException>(() => ActionProgramValidator.Validate(new() { Steps = [step] })).Field);
        Assert.Equal("false", ActionRun.Hotkey("false"));
    }
    [Fact]
    public async Task Direct_module_calls_share_validation_before_invoking_the_host()
    {
        bool called = false; var result = await ActionRun.Execute(new("", Password: "secret"), (_, _) => { called = true; return Task.FromResult(new ActionModuleResult(true, new())); }, () => false);
        Assert.False(result.Success); Assert.False(called);
    }
    [Fact]
    public void Bound_outputs_alone_drive_capture_and_automatic_waiting_and_invocation_interactivity_is_retained()
    {
        var body = Body(); body.Steps[0].Outputs["stdoutOnly"] = "stdoutOnly"; body.Steps[0].Outputs["stderr"] = ""; body.Steps[0].Inputs["waitExit"].Value = "$= false";
        ActionRunProcessRequest? captured = null; var result = ActionFlowRunner.Run(body, new() { OpenUrl = _ => { }, Invocation = new(Interactive: false), RunProcess = (request, _) => {
            captured = request; return Task.FromResult(new ActionModuleResult(true, new() { ["isSuccess"] = true, ["pid"] = 7L, ["stdoutOnly"] = "hello" }));
        } });
        Assert.True(result.Completed, result.Failure?.Error); Assert.NotNull(captured); Assert.True(captured.Capture); Assert.True(captured.AwaitExit); Assert.False(captured.WaitExit); Assert.False(captured.Interactive); Assert.DoesNotContain("stderr", captured.Outputs);
        Assert.Equal("hello", result.Variables["stdoutOnly"]); Assert.Equal("previous", result.Variables["stderr"]);
    }
    [Theory] [InlineData(true)] [InlineData(false)]
    public void Failure_commits_known_outputs_before_applying_the_previously_resolved_stop_policy(bool stop)
    {
        var body = Body(); body.Steps[0].Inputs["stopIfFail"] = new() { Variable = "isSuccess" }; body.Variables.Single(v => v.Name == "isSuccess").DefaultValue = stop.ToString().ToLowerInvariant();
        var result = ActionFlowRunner.Run(body, new() { OpenUrl = _ => { }, RunProcess = (_, _) => Task.FromResult(new ActionModuleResult(false, new() { ["isSuccess"] = false, ["pid"] = 7L }, "wait failed")) });
        Assert.Equal(!stop, result.Completed); Assert.Equal(false, result.Variables["isSuccess"]); Assert.Equal(7L, result.Variables["pid"]); Assert.Equal("previous", result.Variables["stdoutOnly"]);
    }
    [Fact]
    public void Cancellation_suppresses_late_outputs_and_missing_or_throwing_hosts_report_failure()
    {
        bool stop = false; var result = ActionFlowRunner.Run(Body(), new() { OpenUrl = _ => { }, IsCancelled = () => stop, RunProcess = (_, _) => { stop = true; return Task.FromResult(new ActionModuleResult(true, new() { ["pid"] = 7L })); } });
        Assert.True(result.Cancelled); Assert.Equal(99L, result.Variables["pid"]);
        result = ActionFlowRunner.Run(Body(), new() { OpenUrl = _ => { } }); Assert.False(result.Completed);
        result = ActionFlowRunner.Run(Body(), new() { OpenUrl = _ => { }, RunProcess = (_, _) => throw new IOException("start denied") }); Assert.False(result.Completed); Assert.Contains("start denied", result.Failure!.Error);
    }
    [Fact]
    public void Console_text_and_nonzero_exit_codes_can_drive_an_explicit_if_branch()
    {
        var body = Body(); body.Steps[0].Outputs["stdoutOnly"] = "stdoutOnly"; body.Steps[0].Outputs["exitCode"] = "exitCode";
        var branch = ActionModules.Create("sys:if"); branch.Inputs["condition"].Value = "$= {exitCode} == 7L && {stdoutOnly} == \"answer\""; branch.Then = [ActionStepGroupTests.Open("nonzero")]; body.Steps.Add(branch);
        var urls = new List<string>(); var result = ActionFlowRunner.Run(body, new() { OpenUrl = urls.Add, RunProcess = (_, _) => Task.FromResult(new ActionModuleResult(true, new() { ["isSuccess"] = true, ["stdoutOnly"] = "answer", ["exitCode"] = 7L })) });
        Assert.True(result.Completed, result.Failure?.Error); Assert.Equal(new[] { "https://example.com/nonzero" }, urls);
    }
}
