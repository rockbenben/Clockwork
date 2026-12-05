using System.IO;
using System.Text.Json;
using Clockwork.Core;

namespace Clockwork.Tests.Core;

public class ActionSoundTests
{
    internal static ActionProgram Body(string type = "LOCAL", bool wait = true)
    {
        var step = ActionModules.Create(ActionSound.Key); step.Inputs["type"].Value = type; step.Inputs["wait"].Value = wait.ToString();
        step.Inputs["stopIfFail"].Value = "false"; step.Inputs["uri"].Value = "sample.wav"; step.Inputs["text"].Value = "Hello"; step.Outputs["isSuccess"] = "ok";
        return new() { Variables = [new() { Name = "ok", Type = ActionValueType.Boolean, DefaultValue = "true" }], Steps = [step] };
    }
    [Fact]
    public void Target_snapshot_pins_all_ports_defaults_conditions_and_choices()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory != null && !File.Exists(Path.Combine(directory.FullName, "app.Tests/Fixtures/QuickerSoundContract.json"))) directory = directory.Parent;
        Assert.NotNull(directory); using var json = JsonDocument.Parse(File.ReadAllText(Path.Combine(directory.FullName, "app.Tests/Fixtures/QuickerSoundContract.json")));
        var module = ActionModules.Get(ActionSound.Key);
        foreach (string direction in new[] { "inputs", "outputs" })
        {
            var ports = direction == "inputs" ? module.Inputs : module.Outputs; var entries = json.RootElement.GetProperty(direction).EnumerateArray().ToArray();
            Assert.Equal(entries.Select(e => e.GetProperty("key").GetString()), ports.Select(p => p.Key));
            foreach (var port in ports) {
                var entry = entries.Single(e => e.GetProperty("key").GetString() == port.Key);
                Assert.Equal(entry.GetProperty("type").GetString() switch { "Boolean" => ActionValueType.Boolean, "Number" => ActionValueType.Number, _ => ActionValueType.Text }, port.Type);
                if (direction == "inputs") {
                    Assert.Equal(entry.GetProperty("defaultValue").GetString(), port.DefaultValue);
                    Assert.Equal(entry.TryGetProperty("required", out var required) && required.GetBoolean(), port.Required);
                    foreach (string type in ActionSound.Types) Assert.Equal(!entry.TryGetProperty("validForList", out var valid) || valid.EnumerateArray().Any(e => e.GetString() == type), ActionModules.UsesInput(Body(type).Steps[0], port.Key));
                }
            }
        }
        foreach (string field in new[] { "type", "localSound" }) Assert.Equal(json.RootElement.GetProperty("selections").GetProperty(field).GetProperty("items").EnumerateArray().Select(e => e.GetProperty("value").GetString()), ActionSound.Choices(field).Select(c => c.Key));
    }
    [Theory] [InlineData("LOCAL")] [InlineData("EXTERN")] [InlineData("TTS")]
    public void Active_source_and_gain_are_resolved_once_while_inactive_inputs_are_ignored(string type)
    {
        var body = Body(type); var step = body.Steps[0]; step.Inputs["type"].Value = "$= \"" + type + "\"";
        foreach (var key in step.Inputs.Keys.Where(key => !ActionSound.UsesInput(type, key))) step.Inputs[key].Value = "$= int.Parse(\"unused\")";
        if (type != "TTS") step.Inputs["volumeGain"].Value = "$= 1.5 + .5";
        var result = ActionFlowRunner.Run(body, new() { OpenUrl = _ => { }, PlaySound = (request, cancel) => { Assert.False(cancel()); Assert.Equal(type, request.Type); Assert.Equal(type == "LOCAL" ? "info" : type == "EXTERN" ? "sample.wav" : "Hello", request.Source); Assert.Equal(type == "TTS" ? 1 : 2, request.Gain); return Task.CompletedTask; } });
        Assert.True(result.Completed, result.Failure?.Error); Assert.Equal(true, result.Variables["ok"]);
    }
    [Theory] [InlineData("")] [InlineData("1.0")] [InlineData("$= \"\"")] [InlineData("$= 1d")]
    public void Empty_or_default_gain_is_one_without_changing_the_empty_wait_metadata(string gain)
    {
        var body = Body(); body.Steps[0].Inputs["volumeGain"].Value = gain; body.Steps[0].Inputs["wait"].Value = "";
        var result = ActionFlowRunner.Run(body, new() { OpenUrl = _ => { }, PlaySound = (request, _) => { Assert.Equal(1, request.Gain); Assert.False(request.Wait); return Task.CompletedTask; } });
        Assert.True(result.Completed, result.Failure?.Error);
    }
    [Theory] [InlineData("$= 5")] [InlineData("$= -.1")] [InlineData("$= double.NaN")] [InlineData("$= double.PositiveInfinity")]
    public void Invalid_gain_has_a_field_location_and_never_starts_playback(string gain)
    {
        var body = Body(); body.Steps[0].Inputs["volumeGain"].Value = gain; bool started = false;
        var result = ActionFlowRunner.Run(body, new() { OpenUrl = _ => { }, PlaySound = (_, _) => { started = true; return Task.CompletedTask; } });
        Assert.False(result.Completed); Assert.False(started); Assert.Equal("volumeGain", result.Failure!.ExpressionError!.Field); Assert.Equal(true, result.Variables["ok"]);
    }
    [Theory] [InlineData(false)] [InlineData(true)]
    public void Failure_policy_is_resolved_before_a_failed_output_overwrites_it(bool wait)
    {
        var body = Body(wait: wait); body.Steps[0].Inputs["stopIfFail"] = new() { Variable = "ok" };
        var result = ActionFlowRunner.Run(body, new() { OpenUrl = _ => { }, PlaySound = (_, _) => throw new IOException("start failed") });
        Assert.False(result.Completed); Assert.Equal(false, result.Variables["ok"]); Assert.Equal("start failed", result.Failure!.Error);
    }
    [Fact]
    public void Stopping_after_start_prevents_late_success_outputs()
    {
        bool stop = false; var result = ActionFlowRunner.Run(Body(), new() { OpenUrl = _ => { }, IsCancelled = () => stop, PlaySound = (_, _) => { stop = true; throw new OperationCanceledException(); } });
        Assert.True(result.Cancelled); Assert.Equal(true, result.Variables["ok"]);
    }
    [Theory] [InlineData(false)] [InlineData(true)]
    public async Task Nonwaiting_playback_continues_the_flow_but_its_lifetime_observes_late_failure(bool stop)
    {
        var body = Body(wait: false); body.Steps[0].Inputs["stopIfFail"].Value = stop.ToString(); body.Steps.Add(ActionStepGroupTests.Open("after"));
        var pending = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously); var urls = new List<string>();
        var result = ActionFlowRunner.Run(body, new() { OpenUrl = urls.Add, PlaySound = (_, _) => pending.Task });
        Assert.True(result.Completed); Assert.Single(urls); Assert.Equal(true, result.Variables["ok"]); Assert.NotNull(result.BackgroundCompletion);
        pending.SetException(new IOException("device removed")); var final = await result.BackgroundCompletion.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(!stop, final.Completed); Assert.Contains(final.Events, e => !e.Success && e.StepId == body.Steps[0].Id && e.Error == "device removed");
        Assert.Equal(true, final.Variables["ok"]);
    }
    [Fact]
    public async Task Waiting_playback_blocks_following_steps_until_completion()
    {
        using var started = new ManualResetEventSlim(); var pending = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously); int opened = 0;
        var body = Body(); body.Steps.Add(ActionStepGroupTests.Open("after"));
        var task = Task.Run(() => ActionFlowRunner.Run(body, new() { OpenUrl = _ => Interlocked.Increment(ref opened), PlaySound = (_, _) => { started.Set(); return pending.Task; } }));
        try { Assert.True(started.Wait(TimeSpan.FromSeconds(10))); Assert.Equal(0, Volatile.Read(ref opened)); }
        finally { pending.TrySetResult(); }
        var result = await task.WaitAsync(TimeSpan.FromSeconds(10)); Assert.True(result.Completed); Assert.Equal(1, opened);
    }
    [Fact]
    public async Task Cleanup_failure_is_operational_even_when_background_errors_are_ignored()
    {
        var pending = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var result = ActionFlowRunner.Run(Body(wait: false), new() { OpenUrl = _ => { }, PlaySound = (_, _) => pending.Task });
        pending.SetException(new ActionSoundCleanupException(new IOException("release failed")));
        var final = await result.BackgroundCompletion!.WaitAsync(TimeSpan.FromSeconds(10)); Assert.False(final.Completed); Assert.True(final.Failure!.CleanupFailed);
    }
}
