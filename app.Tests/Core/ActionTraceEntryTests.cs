using System.IO;
using System.Text.Json;
using Clockwork.Core;
using Clockwork.Services;

namespace Clockwork.Tests.Core;

public class ActionTraceEntryTests
{
    [Theory] [InlineData(ActionEntrySource.Panel)] [InlineData(ActionEntrySource.CommandLine)]
    public async Task Entry_capture_is_transient_runs_once_and_does_not_start_a_breakpoint_controller(ActionEntrySource source)
    {
        var step = ActionStepGroupTests.Open("entry-secret"); var action = new ActionDefinition { Name = "entry", Content = new ActionProgram { Steps = [step] } };
        var invocation = new ActionInvocation(source, "origin", false) { RecordParameters = true, MouseOrigin = new(-200, 30) };
        int calls = 0; ActionTraceReport? report = null;
        var runner = new RunOrchestrator(() => new(), () => Path.GetTempPath(), new AppDiagnostics(() => Path.GetTempPath()));
        var result = await runner.RunLibraryAsync(action, new() { Invocation = invocation, OpenUrl = _ => calls++, ReportTrace = value => report = value });
        Assert.True(result.Completed); Assert.Equal(1, calls); Assert.Equal(invocation, result.Invocation); Assert.NotNull(report);
        Assert.Contains(report.Trace.Snapshot(), r => r.Context.StepId == step.Id && r.Value?.Preview == "https://example.com/entry-secret");
        Assert.DoesNotContain("recordParameters", JsonSerializer.Serialize(action, ConfigStore.JsonOptions));
    }

    [Theory] [InlineData("--debug-action")] [InlineData("--DEBUG-ACTION")]
    public void Command_parser_preserves_raw_input_and_the_debug_mode(string option)
    {
        var request = RunRequest.ParseActionArgs([option, "Exact name", "--action-param", " $= {not an expression} &中文 "])!;
        Assert.True(request.Debug); Assert.Equal("Exact name", request.Identifier); Assert.Equal(" $= {not an expression} &中文 ", request.InputParameter);
        Assert.True(RunRequest.ParseActionArgs([option + "=id"])!.Debug);
        Assert.False(RunRequest.ParseActionArgs(["--run-action=id"])!.Debug);
    }

    [Theory]
    [InlineData("--debug-action")]
    [InlineData("--debug-action= ")]
    [InlineData("--debug-actions=id")]
    [InlineData("--debug-action=id", "--run-action=other")]
    [InlineData("--debug-action=id", "--debug-action=again")]
    public void Ambiguous_or_incomplete_debug_commands_are_rejected(params string[] args)
        => Assert.Throws<InvalidDataException>(() => RunRequest.ParseActionArgs(args));

    [Fact]
    public void Private_request_roundtrip_preserves_capture_and_the_mouse_snapshot()
    {
        var directory = Path.Combine(Path.GetTempPath(), "cw-trace-entry-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(directory);
        try {
            string path = Path.Combine(directory, "request.json"); var request = RunRequest.ParseActionArgs(["--debug-action=id", "--action-param=raw"])! with { TargetWindow = 42, MouseOrigin = new(-50, 75) };
            Assert.True(RunRequest.Write(request, path, () => { }, TimeSpan.Zero));
            var delivered = RunRequest.Take(path); Assert.Equal(request, delivered); Assert.Null(RunRequest.Take(path));
        } finally { Directory.Delete(directory, true); }
    }
}
