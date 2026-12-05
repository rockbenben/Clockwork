using System.IO;
using System.Text.Json;
using Clockwork.Core;

namespace Clockwork.Tests.Core;

public class ActionStepGroupTests
{
    internal static ActionProgramStep Open(string url)
    {
        var step = ActionModules.Create("sys:openUrl"); step.Inputs["url"].Value = "https://example.com/" + url; return step;
    }
    private static ActionFlowHost Host(Action<string> open, Func<bool>? cancelled = null) => new() {
        OpenUrl = url => open(new Uri(url).AbsolutePath.TrimStart('/')), IsCancelled = cancelled ?? (() => false),
    };
    internal static ActionProgramStep Group(bool ignore = false, params ActionProgramStep[] steps)
    {
        var step = ActionModules.Create(ActionStepGroup.Key); step.Inputs["skipErr"].Value = ignore.ToString(); step.Then.AddRange(steps);
        step.Outputs["isSuccess"] = "ok"; step.Outputs["errorMessage"] = "error"; return step;
    }
    internal static ActionProgram Body(params ActionProgramStep[] steps) => new() {
        Variables = [new() { Name = "ok", Type = ActionValueType.Boolean, DefaultValue = "true" }, new() { Name = "error", DefaultValue = "old" }], Steps = steps.ToList(),
    };
    internal static ActionProgramStep Stop(bool error = false, bool force = false)
    {
        var step = ActionModules.Create("sys:stop"); step.Inputs["method"].Value = force ? "forcestop" : "default";
        step.Inputs["isError"].Value = error.ToString(); step.Inputs["return"].Value = "group-return"; step.Inputs["showMessage"].Value = "group-message"; return step;
    }
    [Fact]
    public void Complete_contract_matches_target_inputs_outputs_defaults_and_binding_modes()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory); while (directory != null && !File.Exists(Path.Combine(directory.FullName, "app.Tests/Fixtures/QuickerStepGroupContract.json"))) directory = directory.Parent; Assert.NotNull(directory);
        using var fixture = JsonDocument.Parse(File.ReadAllText(Path.Combine(directory.FullName, "app.Tests/Fixtures/QuickerStepGroupContract.json")));
        Assert.Equal(ActionStepGroup.Key, fixture.RootElement.GetProperty("key").GetString());
        foreach (var (key, ports) in new[] { ("inputs", ActionStepGroup.Module.Inputs), ("outputs", ActionStepGroup.Module.Outputs) })
        {
            Assert.Equal(fixture.RootElement.GetProperty(key).GetArrayLength(), ports.Length);
            foreach (var port in ports) {
                var expected = fixture.RootElement.GetProperty(key).EnumerateArray().Single(p => p.GetProperty("key").GetString() == port.Key);
                Assert.Equal(expected.GetProperty("type").GetString(), port.Type.ToString()); Assert.Equal(expected.TryGetProperty("defaultValue", out var value) ? value.GetString() : "", port.DefaultValue);
            }
        }
        Assert.All(ActionStepGroup.Module.Inputs, port => Assert.False(port.LiteralOnly));
        var unsupported = Group(); unsupported.Inputs["unknownScheduler"] = new() { Value = "true" };
        Assert.Throws<InvalidDataException>(() => ActionProgramValidator.Validate(Body(unsupported)));
    }
    [Fact]
    public void Sequential_children_run_in_order_and_write_both_status_outputs()
    {
        var group = Group(false, Open("first"), Open("second")); var calls = new List<string>();
        var result = ActionFlowRunner.Run(Body(group, Open("after")), Host(calls.Add));
        Assert.True(result.Completed); Assert.Equal(new[] { "first", "second", "after" }, calls); Assert.Equal(true, result.Variables["ok"]); Assert.Equal("", result.Variables["error"]);
        Assert.Equal(new[] { group.Id }, result.Events[0].GroupPath); Assert.Empty(result.Events[^2].GroupPath); Assert.Empty(result.Events[^1].GroupPath);
    }
    [Theory] [InlineData(true)] [InlineData(false)]
    public void Failure_skips_the_rest_of_the_group_and_only_ignore_continues_after_it(bool ignore)
    {
        var group = Group(ignore, Open("fail"), Open("unreachable")); var calls = new List<string>();
        var result = ActionFlowRunner.Run(Body(group, Open("after")), Host(value => { if (value == "fail") throw new InvalidOperationException("rejected"); calls.Add(value); }));
        Assert.Equal(ignore, result.Completed); Assert.Equal(ignore ? new[] { "after" } : Array.Empty<string>(), calls); Assert.Equal(false, result.Variables["ok"]); Assert.Equal("rejected", result.Variables["error"]);
        Assert.False(result.Stopped); Assert.False(result.Events[^ (ignore ? 2 : 1)].Success);
    }
    [Theory] [InlineData(true)] [InlineData(false)]
    public void Ignored_default_stop_does_not_leak_return_flags_or_message_outside_the_group(bool error)
    {
        var calls = new List<string>(); var group = Group(true, Stop(error), Open("unreachable"));
        var result = ActionFlowRunner.Run(Body(group, Open("after")), Host(calls.Add));
        Assert.True(result.Completed); Assert.False(result.Stopped); Assert.False(result.ForceStopped); Assert.Null(result.ReturnValue); Assert.Null(result.Message); Assert.Equal(new[] { "after" }, calls);
        Assert.Equal(!error, result.Variables["ok"]); Assert.Equal(error ? "group-return" : "", result.Variables["error"]);
    }
    [Theory] [InlineData(true)] [InlineData(false)]
    public void Without_ignore_default_stop_retains_the_containing_program_return_semantics(bool error)
    {
        var calls = new List<string>(); var result = ActionFlowRunner.Run(Body(Group(false, Stop(error)), Open("unreachable")), Host(calls.Add));
        Assert.Equal(!error, result.Completed); Assert.True(result.Stopped); Assert.False(result.ForceStopped); Assert.Equal("group-return", result.ReturnValue); Assert.Equal("group-message", result.Message); Assert.Empty(calls);
    }
    [Theory] [InlineData(true)] [InlineData(false)]
    public void Force_stop_escapes_nested_ignoring_groups_and_retains_the_return(bool error)
    {
        var inner = Group(true, Stop(error, force: true)); var outer = Group(true, inner, Open("inner-unreachable"));
        var result = ActionFlowRunner.Run(Body(outer, Open("outer-unreachable")), new() { OpenUrl = _ => Assert.Fail("force stop must escape") });
        Assert.True(result.ForceStopped); Assert.True(result.Stopped); Assert.Equal(!error, result.Completed); Assert.Equal("group-return", result.ReturnValue);
        Assert.Equal(new[] { outer.Id, inner.Id }, result.Events[0].GroupPath);
    }
    [Fact]
    public void Cancellation_is_never_swallowed_and_does_not_overwrite_group_outputs()
    {
        bool cancelled = false; var group = Group(true, Open("cancel"), Open("unreachable"));
        var result = ActionFlowRunner.Run(Body(group, Open("after")), Host(_ => cancelled = true, () => cancelled));
        Assert.True(result.Cancelled); Assert.False(result.Completed); Assert.Equal("old", result.Variables["error"]); Assert.Equal(true, result.Variables["ok"]);
    }
    [Theory] [InlineData("sys:break")] [InlineData("sys:continue")]
    public void Loop_control_crosses_the_group_boundary_but_remains_owned_by_the_loop(string mode)
    {
        var loop = ActionModules.Create("sys:repeat"); loop.Inputs["count"].Value = "2"; loop.Inputs["repeatDelayMs"].Value = "0";
        loop.Then.Add(Group(true, Open("before"), ActionModules.Create(mode), Open("group-unreachable"))); loop.Then.Add(Open("loop-unreachable"));
        var calls = new List<string>(); var result = ActionFlowRunner.Run(Body(loop, Open("after")), Host(calls.Add));
        Assert.True(result.Completed); Assert.Equal(mode == "sys:break" ? new[] { "before", "after" } : new[] { "before", "before", "after" }, calls); Assert.False(result.Stopped);
    }
    [Fact]
    public void A_handled_child_failure_is_visible_in_outputs_without_reinstating_its_stop_policy()
    {
        var fail = Open("fail"); fail.Inputs["stopIfFail"].Value = "false"; var group = Group(false, fail, Open("inside")); var calls = new List<string>();
        var result = ActionFlowRunner.Run(Body(group, Open("after")), Host(url => { if (url == "fail") throw new InvalidOperationException("handled"); calls.Add(url); }));
        Assert.True(result.Completed); Assert.Equal(false, result.Variables["ok"]); Assert.Equal("handled", result.Variables["error"]); Assert.Equal(new[] { "inside", "after" }, calls);
    }
    [Fact]
    public void Nested_debug_suppression_marks_only_descendant_records_and_keeps_failure_receipts()
    {
        var inner = Group(false, Open("fail")); inner.Inputs["skipWhenDebugging"].Value = "true"; var outer = Group(false, inner);
        var result = ActionFlowRunner.Run(Body(outer), new() { OpenUrl = _ => throw new InvalidOperationException("visible failure") });
        Assert.False(result.Completed); Assert.True(result.ShouldReportFailure); Assert.True(result.Events[0].SuppressDebug); Assert.False(result.Events[1].SuppressDebug); Assert.False(result.Events[2].SuppressDebug);
        Assert.Equal(new[] { outer.Id, inner.Id }, result.Events[0].GroupPath); Assert.Equal(new[] { outer.Id }, result.Events[1].GroupPath); Assert.Empty(result.Events[2].GroupPath);
    }
    [Fact]
    public void Disabled_groups_skip_every_child_and_keep_bound_variables_unchanged()
    {
        var group = Group(false, Open("unreachable")); group.Enabled = false;
        var result = ActionFlowRunner.Run(Body(group), new() { OpenUrl = _ => Assert.Fail("disabled body") });
        Assert.True(result.Completed); Assert.Empty(result.Events); Assert.Equal("old", result.Variables["error"]);
    }
    [Fact]
    public void Ignore_does_not_bypass_the_shared_step_budget()
    {
        var loop = ActionModules.Create("sys:repeat"); loop.Inputs["count"].Value = "-1"; loop.Inputs["repeatDelayMs"].Value = "0";
        var result = ActionFlowRunner.Run(Body(Group(true, loop), Open("unreachable")), new() { OpenUrl = _ => Assert.Fail("exhausted budget") });
        Assert.False(result.Completed); Assert.False(result.Cancelled); Assert.Equal(false, result.Variables["ok"]);
    }
    [Theory] [InlineData(true)] [InlineData(false)]
    public void Caught_default_stop_in_a_subprogram_and_force_stop_have_distinct_caller_boundaries(bool force)
    {
        var scoped = Body(Group(true, Stop(force: force)), Open("sub-after"));
        var sub = new ActionSubprogram { Name = "scoped", Variables = scoped.Variables, Steps = scoped.Steps };
        var call = ActionModules.Create("sys:subprogram"); call.SubprogramId = sub.Id;
        var body = Body(call, Open("root-after")); body.Subprograms.Add(sub); var calls = new List<string>();
        var result = ActionFlowRunner.Run(body, Host(calls.Add));
        Assert.True(result.Completed); Assert.Equal(force, result.ForceStopped); Assert.Equal(force, result.Stopped);
        Assert.Equal(force ? Array.Empty<string>() : new[] { "sub-after", "root-after" }, calls);
        Assert.Equal(force ? "group-return" : null, result.ReturnValue);
        Assert.Contains(result.Events, item => item.SubprogramId == sub.Id && item.GroupPath.Contains(scoped.Steps[0].Id));
    }
    [Fact]
    public void Group_flags_are_resolved_at_entry_and_child_assignment_does_not_change_the_current_policy()
    {
        var assign = ActionModules.Create(ActionAssignment.Key); assign.Inputs["input"].Value = "$= false"; assign.Outputs["output"] = "ignore";
        var group = Group(false, assign, Open("fail")); group.Inputs["skipErr"].Variable = "ignore"; group.Inputs["skipWhenDebugging"].Value = "$= {ignore}";
        var body = Body(group, Open("after")); body.Variables.Add(new() { Name = "ignore", Type = ActionValueType.Boolean, DefaultValue = "true" }); var calls = new List<string>();
        var result = ActionFlowRunner.Run(body, Host(url => { if (url == "fail") throw new InvalidOperationException("failed"); calls.Add(url); }));
        Assert.True(result.Completed); Assert.Equal(false, result.Variables["ignore"]); Assert.Equal(new[] { "after" }, calls); Assert.True(result.Events[0].SuppressDebug);
    }
    [Fact]
    public void A_cleanup_failure_is_not_reclassified_as_cancellation_by_the_group_boundary()
    {
        bool cancelled = false; var input = ActionModules.Create(ActionKeyInput.Key); input.Inputs["keys"].Value = new ActionKeyboardChord([], [65]).Serialize();
        var result = ActionFlowRunner.Run(Body(Group(false, input)), Host(_ => { }, () => cancelled) with {
            CreateKeyInput = _ => { cancelled = true; throw new ActionKeyInputCleanupException(new InvalidOperationException("release failed")); },
        });
        Assert.False(result.Completed); Assert.False(result.Cancelled); Assert.True(result.ShouldReportFailure); Assert.Equal(false, result.Variables["ok"]); Assert.Contains("release failed", (string)result.Variables["error"]);
    }
}
