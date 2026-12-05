using System.IO;
using Clockwork.Core;

namespace Clockwork.Tests.Core;

public class ActionMouseOriginTests
{
    [Theory] [InlineData(0, 0)] [InlineData(-1920, -400)] [InlineData(int.MaxValue, int.MinValue)]
    public void New_request_transport_roundtrips_the_senders_origin_without_changing_parameters(int x, int y)
    {
        string folder = Path.Combine(Path.GetTempPath(), "cw-origin-request-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(folder);
        try {
            string slot = Path.Combine(folder, "request.json"); var request = new ActionRunRequest { Identifier = "action", TargetWindow = 456, InputParameter = "  $= {raw} 中文  ", MouseOrigin = new(x, y) };
            Assert.True(RunRequest.Write(request, slot, () => { }, TimeSpan.Zero)); var loaded = RunRequest.Take(slot); Assert.Equal(request, loaded); Assert.Equal(new(x, y), loaded!.MouseOrigin); Assert.Equal(2, loaded.FormatVersion);
        } finally { Directory.Delete(folder, true); }
    }
    [Theory]
    [InlineData("{\"formatVersion\":1,\"identifier\":\"action\",\"mouseOrigin\":null}")]
    [InlineData("{\"identifier\":\"action\",\"mouseOrigin\":null}")]
    [InlineData("{\"formatVersion\":2,\"identifier\":\"action\"}")]
    [InlineData("{\"formatVersion\":2,\"identifier\":\"action\",\"mouseOrigin\":{\"x\":1}}")]
    [InlineData("{\"formatVersion\":2,\"identifier\":\"action\",\"mouseOrigin\":{\"x\":1,\"y\":2,\"z\":3}}")]
    public void Old_or_incomplete_origin_payloads_fail_without_late_capture(string json)
    {
        string folder = Path.Combine(Path.GetTempPath(), "cw-origin-invalid-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(folder);
        try { string slot = Path.Combine(folder, "request.json"); File.WriteAllText(slot, json); Assert.Throws<InvalidDataException>(() => RunRequest.Take(slot)); Assert.Null(RunRequest.Take(slot)); }
        finally { Directory.Delete(folder, true); }
    }
    [Fact]
    public async Task Detached_child_keeps_the_immutable_trigger_origin_outside_its_variable_frame()
    {
        var child = new ActionDefinition { Name = "child", Content = new UrlOperation { Url = "https://example.com" } };
        var call = ActionModules.Create("sys:runAction"); call.Inputs["actionId"].Value = child.Id; call.Inputs["wait"].Value = "false";
        var parent = new ActionDefinition { Name = "parent", Content = new ActionProgram { Steps = [call] } }; var document = new ActionLibraryDocument { Actions = [parent, child] };
        var runtime = new ActionRuntime(); var done = new TaskCompletionSource<ActionFlowResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        runtime.DetachedCompleted += (_, result) => done.TrySetResult(result);
        var invocation = new ActionInvocation(ActionEntrySource.Gesture, "stroke") { MouseOrigin = new(-40, 500) };
        var result = runtime.Run(parent, new() { Invocation = invocation, OpenUrl = _ => { } }, document);
        Assert.True(result.Completed); Assert.Same(invocation, result.Invocation); Assert.DoesNotContain("MouseOrigin", result.Variables.Keys);
        var nested = await done.Task.WaitAsync(TimeSpan.FromSeconds(10)); Assert.True(nested.Completed); Assert.Same(invocation, nested.Invocation); Assert.Equal(new(-40, 500), nested.Invocation!.MouseOrigin); Assert.False(runtime.IsRunning);
    }
    [Fact]
    public async Task Concurrent_invocations_do_not_overwrite_each_others_origin()
    {
        var action = new ActionDefinition { Name = "shared", Content = new UrlOperation { Url = "https://example.com" } }; var runtime = new ActionRuntime();
        Task<ActionFlowResult> Run(int x) => runtime.RunAsync(action, new() { Invocation = new(ActionEntrySource.Hotkey, x.ToString()) { MouseOrigin = new(x, -x) }, OpenUrl = _ => { } });
        var results = await Task.WhenAll(Run(100), Run(200)); Assert.Equal(new(100, -100), results[0].Invocation!.MouseOrigin); Assert.Equal(new(200, -200), results[1].Invocation!.MouseOrigin); Assert.False(runtime.IsRunning);
    }
}
