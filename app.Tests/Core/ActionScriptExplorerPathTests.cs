using Clockwork.Core;

namespace Clockwork.Tests.Core;

public class ActionScriptExplorerPathTests
{
    [Theory] [InlineData("")] [InlineData(@"C:\folder")] [InlineData(@"C:\Users\test\Desktop")]
    public void Getter_requests_only_current_path_and_allows_desktop_with_null_for_other_programs(string path)
    {
        var result = new ActionRuntime().Run(ActionScriptTests.Script("string Main() => qk.Files.GetExplorerPath();"), new() { OpenUrl = _ => { }, ExplorerPath = (request, cancel) => {
            Assert.Equal(new("getPath", IncludeAll: false, IncludeDesktop: true), request); Assert.False(cancel()); return new(true, path, [], "");
        } });
        Assert.True(result.Completed, result.Failure?.Error); Assert.Equal(path.Length == 0 ? null : path, result.ReturnValue);
    }
    [Fact]
    public void Explicit_Win_targets_the_context_window_without_exposing_a_new_public_handle_property()
    {
        var result = new ActionRuntime().Run(ActionScriptTests.Script("void Main() => qk.Files.SetExplorerPath(@\"C:\\next\", qk.Context.ActiveWindow);"), new() {
            OpenUrl = _ => { }, Invocation = new() { ScriptOrigin = new(ActiveWindow: new(42, "owned context", "explorer", () => true)) },
            ExplorerPath = (request, _) => { Assert.Equal(new("setPath", @"C:\next", 42, IncludeAll: false), request); return new(true, "", [], ""); },
        });
        Assert.True(result.Completed, result.Failure?.Error);
    }
    [Theory] [InlineData("FILE_NOT_FOUND")] [InlineData("EXPLORER_NOT_FOUND")]
    public void Setter_preserves_native_error_code_and_script_source_location(string code)
    {
        var result = new ActionRuntime().Run(ActionScriptTests.Script("void Main()\n{\n qk.Files.SetExplorerPath(@\"C:\\next\");\n}"), new() { OpenUrl = _ => { }, ExplorerPath = (_, _) => new(false, "", [], "", "fixture", code) });
        Assert.False(result.Completed); Assert.Equal(code, result.Failure!.ScriptError!.Code); Assert.Equal(3, result.Failure.ScriptError.Line);
    }
    [Fact]
    public void Lost_window_and_missing_host_fail_before_any_navigation()
    {
        bool available = true;
        var result = new ActionRuntime().Run(ActionScriptTests.Script("void Main() { var window=qk.Context.ActiveWindow; qk.Log(\"close\"); qk.Files.SetExplorerPath(@\"C:\\next\", window); }"), new() {
            OpenUrl = _ => { }, Invocation = new() { ScriptOrigin = new(ActiveWindow: new(42, "lost", "explorer", () => available)) }, ScriptLog = _ => available = false,
            ExplorerPath = (_, _) => throw new Exception("must not run"),
        });
        Assert.False(result.Completed); Assert.Equal("WINDOW_NOT_FOUND", result.Failure!.ScriptError!.Code);
        result = new ActionRuntime().Run(ActionScriptTests.Script("string Main() => qk.Files.GetExplorerPath();"), new() { OpenUrl = _ => { } });
        Assert.Equal("HOST_UNAVAILABLE", result.Failure!.ScriptError!.Code);
    }
    [Fact]
    public void Stopped_cleanup_cannot_read_or_navigate_Explorer()
    {
        int calls = 0;
        var result = new ActionRuntime().Run(ActionScriptTests.Script("void Main() { try { qk.Wait(100); } finally { qk.Files.GetExplorerPath(); } }"), new() { OpenUrl = _ => { }, Wait = _ => false, ExplorerPath = (_, _) => { calls++; return new(true, "", [], ""); } });
        Assert.True(result.Cancelled); Assert.True(result.Events.Single().CleanupFailed); Assert.Equal(0, calls);
    }
}
