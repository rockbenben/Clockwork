using System.IO;
using System.Text.Json;
using Clockwork.Core;

namespace Clockwork.Tests.Core;

public class ActionScriptActionsTests
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(15);
    private static TaskCompletionSource Gate() => new(TaskCreationOptions.RunContinuationsAsynchronously);
    private static ActionFlowHost Host() => new() { OpenUrl = _ => { } };
    private static ActionDefinition Query(string expression) => ActionScriptTests.Script("object Main()\n{\n return qk.Actions." + expression + ";\n}");

    [Theory] [InlineData(0)] [InlineData(1)] [InlineData(2)] [InlineData(3)] [InlineData(4)] [InlineData(5)]
    public void Info_reads_saved_definitions_of_every_body_type_and_returns_the_target_record_shape(int kind)
    {
        ActionContent[] bodies = [new UrlOperation { Url = "https://example.com" }, new StartProgramOperation { Target = "app.exe" },
            new OpenFileOperation { Target = @"C:\file" }, new OpenFolderOperation { Target = @"C:\folder" }, new ActionProgram(), new ScriptOperation { Source = "void Main() {}" }];
        var target = new ActionDefinition { Id = "target", Name = "shared", Icon = "E700", Description = ActionMetadataTests.Description, Content = bodies[kind] };
        var caller = ActionScriptTests.Script("ActionInfo? Main() => qk.Actions.Info(\"target\");");
        string directory = Path.Combine(Path.GetTempPath(), "cw-script-info-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(directory);
        try {
            string path = Path.Combine(directory, ActionLibrary.FileName); new ActionLibrary(path).Save(new() { Actions = [target, caller] });
            var saved = new ActionLibrary(path).Document;
            var result = new ActionRuntime().Run(saved.Resolve(caller.Id), Host(), saved); Assert.True(result.Completed, result.Failure?.Error);
            using var json = JsonDocument.Parse((string)result.ReturnValue!); var info = json.RootElement;
            Assert.Equal(6, info.EnumerateObject().Count()); Assert.Equal(target.Id, info.GetProperty("id").GetString());
            Assert.Equal(target.Name, info.GetProperty("title").GetString()); Assert.Equal(target.Icon, info.GetProperty("icon").GetString());
            Assert.Equal(target.Description, info.GetProperty("description").GetString());
            Assert.Equal(JsonValueKind.Null, info.GetProperty("sharedId").ValueKind); Assert.Equal(JsonValueKind.Null, info.GetProperty("sharedRevision").ValueKind);
        } finally { Directory.Delete(directory, true); }
    }

    [Theory] [InlineData("Info(\"missing\")", true)] [InlineData("GetRunningCount(\"missing\")", false)] [InlineData("Stop(\"missing\")", false)]
    public void Missing_local_targets_return_null_or_zero(string expression, bool info)
    {
        var result = new ActionRuntime().Run(Query(expression), Host()); Assert.True(result.Completed, result.Failure?.Error);
        if (info) Assert.Null(result.ReturnValue); else Assert.Equal(0, result.ReturnValue);
    }

    [Theory] [InlineData("Info")] [InlineData("GetRunningCount")] [InlineData("Stop")]
    public void Ambiguous_names_fail_at_the_call_site_and_an_exact_id_still_takes_priority(string method)
    {
        var first = new ActionDefinition { Id = "duplicate", Name = "duplicate", Content = new ActionProgram() };
        var second = new ActionDefinition { Name = "duplicate", Content = new ActionProgram() };
        var caller = Query(method + "(\"duplicate\")"); var doc = new ActionLibraryDocument { Actions = [first, second, caller] };
        var result = new ActionRuntime().Run(caller, Host(), doc); Assert.True(result.Completed, result.Failure?.Error);
        if (method == "Info") Assert.Contains("\"id\":\"duplicate\"", (string)result.ReturnValue!); else Assert.Equal(0, result.ReturnValue);
        first.Id = "other"; result = new ActionRuntime().Run(caller, Host(), doc);
        Assert.False(result.Completed); Assert.Equal("INVALID_ARGUMENT", result.Failure!.ScriptError!.Code); Assert.Equal(3, result.Failure.ScriptError.Line);
    }

    [Theory] [InlineData("Info(null!)")] [InlineData("Stop(null!)")]
    public void Null_required_identifiers_fail_without_becoming_a_current_action_alias(string expression)
    {
        var result = new ActionRuntime().Run(Query(expression), Host()); Assert.False(result.Completed);
        Assert.Equal("INVALID_ARGUMENT", result.Failure!.ScriptError!.Code); Assert.Equal(3, result.Failure.ScriptError.Line);
    }

    [Fact]
    public async Task Running_count_includes_the_current_instance_and_a_preparing_instance_by_id_or_exact_name()
    {
        var action = ActionScriptTests.Script("int Main(string quicker_in_param = \"\") => qk.Actions.GetRunningCount(qk.Context.Input);");
        var runtime = new ActionRuntime(); var release = Gate(); var first = runtime.RunAsync(action, Host(), prepare: _ => release.Task);
        try {
            foreach (var identifier in new[] { null, action.Id, action.Name }) {
                var result = await runtime.RunAsync(action, Host(), inputParameter: identifier).WaitAsync(Timeout);
                Assert.True(result.Completed, result.Failure?.Error); Assert.Equal(2, result.ReturnValue);
            }
        } finally { release.TrySetResult(); await first.WaitAsync(Timeout); }
        Assert.False(runtime.IsRunning);
    }

    [Fact]
    public async Task Info_uses_frozen_current_and_catalog_metadata_without_re_evaluating_descriptions()
    {
        var target = new ActionDefinition { Id = "target", Name = "before", Description = ActionMetadataTests.Description, Content = new ActionProgram() };
        var caller = ActionScriptTests.Script("object Main() => new { Self = qk.Actions.Info(qk.Context.ActionId), Other = qk.Actions.Info(\"target\") };");
        caller.Description = "current before"; var doc = new ActionLibraryDocument { Actions = [target, caller] };
        var result = await new ActionRuntime().RunAsync(caller, Host(), doc, prepare: _ => {
            caller.Description = "changed"; target.Description = "changed"; doc.Actions.Clear(); return Task.CompletedTask;
        }).WaitAsync(Timeout);
        Assert.True(result.Completed, result.Failure?.Error); using var json = JsonDocument.Parse((string)result.ReturnValue!);
        Assert.Equal("current before", json.RootElement.GetProperty("self").GetProperty("description").GetString());
        Assert.Equal(ActionMetadataTests.Description, json.RootElement.GetProperty("other").GetProperty("description").GetString());
    }

    [Fact]
    public async Task Stop_current_action_excludes_this_instance_but_stops_protected_other_instances()
    {
        var action = ActionScriptTests.Script("int Main() => qk.Actions.Stop(qk.Context.ActionId);"); action.RunOptions.IgnoreGlobalStop = true;
        var runtime = new ActionRuntime(); var release = Gate(); Func<bool>? cancelled = null;
        var first = runtime.RunAsync(action, Host(), prepare: stop => { cancelled = stop; return release.Task; });
        try {
            runtime.RequestGlobalStop(); Assert.False(cancelled!());
            var result = await runtime.RunAsync(action, Host()).WaitAsync(Timeout);
            Assert.True(result.Completed, result.Failure?.Error); Assert.Equal(1, result.ReturnValue); Assert.True(cancelled()); Assert.Equal(1, runtime.RunningCount(action.Id));
        } finally { release.TrySetResult(); Assert.True((await first.WaitAsync(Timeout)).Cancelled); }
        Assert.False(runtime.IsRunning);
    }

    [Theory] [InlineData(false)] [InlineData(true)]
    public async Task Targeted_stop_uses_id_or_exact_title_and_returns_before_cleanup_without_stopping_unrelated_actions(bool byId)
    {
        var target = new ActionDefinition { Name = "target", RunOptions = new() { IgnoreGlobalStop = true }, Content = new ActionProgram() };
        var unrelated = new ActionDefinition { Name = "other", Content = new ActionProgram() };
        var runtime = new ActionRuntime(); var release = Gate(); Func<bool>? stopped = null, otherStopped = null;
        var first = runtime.RunAsync(target, Host(), prepare: stop => { stopped = stop; return release.Task; });
        var other = runtime.RunAsync(unrelated, Host(), prepare: stop => { otherStopped = stop; return release.Task; });
        var caller = ActionScriptTests.Script("int Main(string quicker_in_param = \"\") => qk.Actions.Stop(quicker_in_param);");
        try {
            var result = await runtime.RunAsync(caller, Host(), new() { Actions = [target, unrelated, caller] }, byId ? target.Id : target.Name).WaitAsync(Timeout);
            Assert.True(result.Completed, result.Failure?.Error); Assert.Equal(1, result.ReturnValue); Assert.True(stopped!()); Assert.False(otherStopped!());
            Assert.False(first.IsCompleted); Assert.Equal(1, runtime.RunningCount(target.Id));
        } finally { release.TrySetResult(); await Task.WhenAll(first, other).WaitAsync(Timeout); }
        Assert.False(runtime.IsRunning);
    }

    [Theory] [InlineData("Info(\"x\")")] [InlineData("GetRunningCount()")] [InlineData("Stop(\"x\")")]
    public void These_methods_are_denied_during_stopped_cleanup(string expression)
    {
        var action = ActionScriptTests.Script("void Main() { try { qk.Wait(1); } finally { qk.Actions." + expression + "; } }");
        var result = new ActionRuntime().Run(action, Host() with { Wait = _ => false });
        Assert.True(result.Cancelled); Assert.Contains(result.Events, e => e.CleanupFailed);
    }

    [Theory] [InlineData("Info(\"x\")")] [InlineData("GetRunningCount()")] [InlineData("Stop(\"x\")")]
    public void A_bare_script_body_without_an_invocation_catalog_does_not_fabricate_action_information(string expression)
    {
        var result = ActionFlowRunner.Run(Query(expression).Content, Host()); Assert.False(result.Completed);
        Assert.Equal("HOST_UNAVAILABLE", result.Failure!.ScriptError!.Code);
    }

    [Fact]
    public void Stopping_the_waiting_parent_also_cancels_this_script_without_running_the_parent_tail()
    {
        var child = ActionScriptTests.Script("int Main(string quicker_in_param = \"\") => qk.Actions.Stop(quicker_in_param);");
        var parent = new ActionDefinition { Name = "parent" }; var call = ActionCallDebugTests.Call(child.Id); call.Inputs["inputParam"].Value = parent.Id;
        parent.Content = new ActionProgram { Steps = [call, ActionStepGroupTests.Open("must-not-run")] };
        var runtime = new ActionRuntime(); var result = runtime.Run(parent, new() { OpenUrl = _ => Assert.Fail("cancelled parent continued") },
            new() { Actions = [parent, child] });
        Assert.True(result.Cancelled); Assert.False(result.Completed); Assert.False(runtime.IsRunning);
    }

    [Fact]
    public void A_called_script_queries_itself_and_returns_information_to_the_composite_dataflow()
    {
        var child = ActionScriptTests.Script("object Main() => new { Info = qk.Actions.Info(qk.Context.ActionId), Count = qk.Actions.GetRunningCount() };");
        child.Description = "child description"; var call = ActionCallDebugTests.Call(child.Id); call.Outputs["output"] = "answer";
        var parent = new ActionDefinition { Name = "parent", Content = new ActionProgram { Variables = [new() { Name = "answer" }], Steps = [call] } };
        var result = new ActionRuntime().Run(parent, Host(), new() { Actions = [parent, child] }); Assert.True(result.Completed, result.Failure?.Error);
        using var json = JsonDocument.Parse((string)result.Variables["answer"]); Assert.Equal(1, json.RootElement.GetProperty("count").GetInt32());
        Assert.Equal(child.Id, json.RootElement.GetProperty("info").GetProperty("id").GetString());
        Assert.Equal(child.Description, json.RootElement.GetProperty("info").GetProperty("description").GetString());
    }
}
