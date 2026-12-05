using System.IO;
using System.Text.Json;
using Clockwork.Core;

namespace Clockwork.Tests.Core;

public class ActionScriptSelectedFilesTests
{
    [Fact]
    public void Script_uses_shared_file_selection_and_limits_returned_paths_to_256()
    {
        var result = new ActionRuntime().Run(ActionScriptTests.Script("string[] Main() => qk.Selection.GetFiles();"), new() { OpenUrl = _ => { }, SelectFiles = (request, cancel) => {
            Assert.Equal(new("getSelection", 200, "Default", "", 0), request); Assert.False(cancel()); return new(true, Enumerable.Range(0, 300).Select(i => @"C:\file" + i).ToArray());
        } });
        Assert.True(result.Completed, result.Failure?.Error); using var json = JsonDocument.Parse(Assert.IsType<string>(result.ReturnValue)); Assert.Equal(256, json.RootElement.GetArrayLength());
    }
    [Fact]
    public void Action_file_paths_take_priority_over_native_retrieval()
    {
        string directory = Path.Combine(Path.GetTempPath(), "cw-file-params-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(directory);
        try
        {
            string path = Path.Combine(directory, "space name.txt"); File.WriteAllText(path, "fixture");
            var result = new ActionRuntime().Run(ActionScriptTests.Script("string[] Main() => qk.Selection.GetFiles();"), new() { OpenUrl = _ => { }, SelectFiles = (_, _) => throw new Exception("must bypass") }, inputParameter: JsonSerializer.Serialize(new[] { path, directory }));
            Assert.True(result.Completed, result.Failure?.Error); Assert.Equal(new[] { path, directory }, JsonSerializer.Deserialize<string[]>(Assert.IsType<string>(result.ReturnValue)));
        }
        finally { Directory.Delete(directory, true); }
    }
    [Fact]
    public void Text_parameter_falls_back_and_unavailable_input_returns_empty_array()
    {
        var result = new ActionRuntime().Run(ActionScriptTests.Script("string[] Main() => qk.Selection.GetFiles();"), new() { OpenUrl = _ => { }, SelectFiles = (_, _) => throw new ActionSelectionException("INPUT_UNAVAILABLE", "fixture") }, inputParameter: "ordinary search text");
        Assert.True(result.Completed, result.Failure?.Error); Assert.Equal("[]", result.ReturnValue);
    }
    [Fact]
    public void Text_and_file_selection_share_the_sixteen_call_quota_and_source_errors()
    {
        int calls = 0; var result = new ActionRuntime().Run(ActionScriptTests.Script("void Main()\n{\n for(int i=0;i<8;i++) { qk.Selection.GetText(); qk.Selection.GetFiles(); }\n qk.Selection.GetFiles();\n}"), new() { OpenUrl = _ => { }, ReadScriptSelectionText = (_, _, _, _) => { calls++; return null; }, SelectFiles = (_, _) => { calls++; return new(false, []); } });
        Assert.False(result.Completed); Assert.Equal(16, calls); Assert.Equal("LIMIT_EXCEEDED", result.Failure!.ScriptError!.Code); Assert.Equal(4, result.Failure.ScriptError.Line);
    }
    [Fact]
    public void Explicit_stop_propagates_and_stopped_cleanup_cannot_start_file_selection()
    {
        int calls = 0; bool stopped = false;
        var result = new ActionRuntime().Run(ActionScriptTests.Script("void Main() { try { qk.Selection.GetFiles(); } finally { qk.Selection.GetFiles(); } }"), new() { OpenUrl = _ => { }, IsCancelled = () => stopped, SelectFiles = (_, cancel) => { calls++; stopped = true; Assert.True(cancel()); return new(false, []); } });
        Assert.True(result.Cancelled); Assert.True(result.Events.Single().CleanupFailed); Assert.Equal(1, calls);
    }
}
