using System.IO;
using Clockwork.Core;

namespace Clockwork.Tests.Core;

public class ActionScriptStateTests
{
    private static ActionFlowHost Host(params string[] saved) => new() { OpenUrl = _ => { }, SavedActionIds = saved.ToHashSet(StringComparer.Ordinal) };
    private static ActionDefinition Script(string source, string id = "state") => new() { Id = id, Name = id, Content = new ScriptOperation { Source = source } };
    [Fact]
    public async Task Saved_states_roundtrip_across_invocations_and_keep_action_namespaces_separate()
    {
        var runtime = new ActionRuntime();
        var write = await runtime.RunAsync(Script("void Main(){qk.State.Set(\"n\",7);qk.State.SetText(\"text\",\"raw\");qk.State.SetGlobal(\"global\",true);}"), Host("state")); Assert.True(write.Completed, write.Failure?.Error);
        var read = await runtime.RunAsync(Script("object Main()=>new{n=qk.State.Get<int>(\"n\"),text=qk.State.GetText(\"text\"),global=qk.State.GetGlobal<bool>(\"global\")};"), Host("state"));
        Assert.True(read.Completed, read.Failure?.Error); Assert.Equal("{\"n\":7,\"text\":\"raw\",\"global\":true}", read.ReturnValue);
        var other = await runtime.RunAsync(Script("object Main()=>new{n=qk.State.Get<int>(\"n\",99),global=qk.State.GetGlobal<bool>(\"global\")};", "other"), Host("other"));
        Assert.Equal("{\"n\":99,\"global\":true}", other.ReturnValue);
    }
    [Fact]
    public async Task Unsaved_writes_and_tombstones_are_visible_only_in_the_current_root()
    {
        var runtime = new ActionRuntime(); runtime.StateValues.Set("draft", "local", "real"); runtime.StateValues.Set(null, "global", "\"real\"");
        var trial = await runtime.RunAsync(Script("object Main(){var before=qk.State.GetText(\"local\");qk.State.SetText(\"local\",\"draft\");qk.State.RemoveGlobal(\"global\");return new{before,after=qk.State.GetText(\"local\"),global=qk.State.GetGlobal<string>(\"global\",\"missing\")};}", "draft"), Host());
        Assert.True(trial.Completed, trial.Failure?.Error); Assert.Equal("{\"before\":\"real\",\"after\":\"draft\",\"global\":\"missing\"}", trial.ReturnValue);
        Assert.Equal("real", runtime.StateValues.Get("draft", "local")); Assert.Equal("\"real\"", runtime.StateValues.Get(null, "global"));
        var next = await runtime.RunAsync(Script("string Main()=>qk.State.GetText(\"local\");", "draft"), Host()); Assert.Equal("real", next.ReturnValue);
    }
    [Fact]
    public async Task Json_and_raw_text_share_storage_without_double_encoding()
    {
        var runtime = new ActionRuntime();
        var run = await runtime.RunAsync(Script("object Main(){qk.State.Set(\"point\",new Pt(1,2));qk.State.SetText(\"number\",\"123\");qk.State.Set(\"null\",null);return new{point=qk.State.Get<Pt>(\"point\"),number=qk.State.Get<int>(\"number\"),raw=qk.State.GetText(\"point\"),nil=qk.State.Get<string>(\"null\",\"fallback\")};}"), Host("state"));
        Assert.True(run.Completed, run.Failure?.Error); Assert.Equal("{\"point\":{\"x\":1,\"y\":2},\"number\":123,\"raw\":\"{\\u0022x\\u0022:1,\\u0022y\\u0022:2}\",\"nil\":null}", run.ReturnValue);
    }
    [Theory]
    [InlineData("SetText(\"key\",\"*NULL*\")", "INVALID_ARGUMENT")]
    [InlineData("SetGlobalText(\"key\",null)", "INVALID_ARGUMENT")]
    [InlineData("Get<int>(null)", "INVALID_ARGUMENT")]
    [InlineData("GetGlobal<Win>(\"key\")", "CODEC_UNSUPPORTED")]
    [InlineData("Set(\"key\",qk.Context)", "CODEC_UNSUPPORTED")]
    [InlineData("Set(\"key\",new int[10001])", "LIMIT_EXCEEDED")]
    public async Task Invalid_state_values_report_the_api_member_and_original_call_position(string call, string code)
    {
        string source = "void Main(){\n    Access()." + call + ";\n}\nActionScriptState Access(){qk.Log(\"receiver\");return qk.State;}";
        var result = await new ActionRuntime().RunAsync(Script(source), Host("state")); var error = result.Failure?.ScriptError;
        Assert.NotNull(error); Assert.Equal(code, error.Code); Assert.Equal(2, error.Line); Assert.Equal(5, error.Column); Assert.Equal("State." + call.Split('(', '<')[0], error.OperationId);
    }
    [Fact]
    public async Task Remove_is_idempotent_and_missing_defaults_do_not_overwrite_storage()
    {
        var runtime = new ActionRuntime();
        var result = await runtime.RunAsync(Script("object Main(){qk.State.SetGlobalText(\"g\",\"text\");var text=qk.State.GetGlobalText(\"g\");qk.State.RemoveGlobal(\"g\");qk.State.RemoveGlobal(\"g\");qk.State.Remove(\"absent\");return new{text,missing=qk.State.GetText(\"absent\"),fallback=qk.State.Get<int>(\"absent\",17)};}"), Host("state"));
        Assert.True(result.Completed, result.Failure?.Error); Assert.Null(runtime.StateValues.Get(null, "g")); Assert.Null(runtime.StateValues.Get("state", "absent")); Assert.Contains("\"fallback\":17", (string)result.ReturnValue!);
    }

    [Theory] [InlineData("not-json")] [InlineData("\"string\"")] [InlineData("null")]
    public async Task Invalid_typed_reads_have_the_target_value_error_and_preserve_raw_state(string raw)
    {
        var runtime = new ActionRuntime(); runtime.StateValues.Set("state", "value", raw);
        var result = await runtime.RunAsync(Script("int Main(){\n return Access().Get<int>(\"value\",7);\n}\nActionScriptState Access(){qk.Log(\"receiver\");return qk.State;}"), Host("state"));
        Assert.Equal("CODEC_VALUE_INVALID", result.Failure?.ScriptError?.Code); Assert.Equal("State.Get", result.Failure?.ScriptError?.OperationId);
        Assert.Equal(2, result.Failure?.ScriptError?.Line); Assert.Equal(9, result.Failure?.ScriptError?.Column); Assert.Equal(raw, runtime.StateValues.Get("state", "value"));
        Assert.IsType<ActionApiException>(result.Failure?.ScriptError?.InnerException);
    }
    [Fact]
    public async Task Stopped_finally_can_persist_and_read_state_without_suppressing_cancellation()
    {
        var runtime = new ActionRuntime(); var host = Host("state") with { Wait = _ => false };
        var result = await runtime.RunAsync(Script("void Main(){try{qk.Wait(1);}finally{qk.State.Set(\"cleanup\",true);qk.Log(qk.State.Get<bool>(\"cleanup\").ToString());}}"), host);
        Assert.True(result.Cancelled); Assert.Equal("true", runtime.StateValues.Get("state", "cleanup")); Assert.Contains(result.ScriptLogs, log => log.Message == "True");
    }
    [Fact]
    public async Task Root_trial_overlay_is_shared_by_waited_action_calls_and_never_leaks_to_a_later_root()
    {
        var child = Script("string Main()=>qk.State.GetGlobalText(\"global\");", "child");
        var caller = Script("object Main(){qk.State.SetGlobalText(\"global\",\"trial\");return qk.Actions.Call(\"child\");}", "draft");
        var runtime = new ActionRuntime(); runtime.StateValues.Set(null, "global", "real");
        var result = await runtime.RunAsync(caller, Host("child"), new() { Actions = [caller, child] });
        Assert.True(result.Completed, result.Failure?.Error); Assert.Equal("trial", result.ReturnValue);
        var next = await runtime.RunAsync(child, Host("child")); Assert.Equal("real", next.ReturnValue);
    }
    [Fact]
    public async Task A_failed_store_load_is_an_explicit_unavailable_host_with_the_original_cause()
    {
        string directory = Path.Combine(Path.GetTempPath(), "cw-state-unavailable-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(directory);
        string path = Path.Combine(directory, ActionStateValues.FileName); File.WriteAllText(path, "invalid"); var runtime = new ActionRuntime();
        try
        {
            var original = Assert.ThrowsAny<Exception>(() => runtime.StateValues.Load(path));
            var result = await runtime.RunAsync(Script("object Main()=>qk.State.GetText(\"key\");"), Host("state"));
            var error = Assert.IsType<ActionApiException>(result.Failure?.ScriptError?.InnerException); Assert.Equal(ActionErrorCode.HostUnavailable, error.Code); Assert.Same(original, error.InnerException); Assert.Equal("invalid", File.ReadAllText(path));
        }
        finally { runtime.StateValues.Retire(); File.Delete(path); Directory.Delete(directory); }
    }
    [Fact]
    public async Task Persistent_json_state_survives_a_fresh_runtime_loading_the_same_isolated_file()
    {
        string directory = Path.Combine(Path.GetTempPath(), "cw-state-sdk-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(directory); string path = Path.Combine(directory, ActionStateValues.FileName);
        var first = new ActionRuntime(); var second = new ActionRuntime();
        try
        {
            first.StateValues.Load(path); var write = await first.RunAsync(Script("void Main(){qk.State.Set(\"points\",new List<Pt>{new(1,2),new(3,4)});qk.State.SetGlobalText(\"global\",\"raw\");}"), Host("state")); Assert.True(write.Completed, write.Failure?.Error); first.StateValues.Flush();
            second.StateValues.Load(path); var read = await second.RunAsync(Script("object Main()=>new{points=qk.State.Get<List<Pt>>(\"points\"),global=qk.State.GetGlobalText(\"global\")};"), Host("state"));
            Assert.True(read.Completed, read.Failure?.Error); Assert.Equal("{\"points\":[{\"x\":1,\"y\":2},{\"x\":3,\"y\":4}],\"global\":\"raw\"}", read.ReturnValue);
        }
        finally { first.StateValues.Retire(); second.StateValues.Retire(); foreach (string file in Directory.GetFiles(directory)) File.Delete(file); Directory.Delete(directory); }
    }
}
