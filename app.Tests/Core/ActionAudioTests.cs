using System.IO;
using System.Text.Json;
using Clockwork.Core;

namespace Clockwork.Tests.Core;

public class ActionAudioTests
{
    internal static ActionProgram Body(string operation = "GetOutputDefaultDevice")
    {
        var step = ActionModules.Create(ActionAudio.Key); step.Inputs["operation"].Value = operation;
        step.Inputs["stopIfFail"].Value = "false"; step.Outputs["isSuccess"] = "ok";
        return new() { Variables = [new() { Name = "ok", Type = ActionValueType.Boolean, DefaultValue = "true" }], Steps = [step] };
    }
    internal static void Bind(ActionProgram body, string port, string name, ActionValueType type, string initial = "")
    {
        body.Variables.Add(new() { Name = name, Type = type, DefaultValue = initial }); body.Steps[0].Outputs[port] = name;
    }
    internal static ActionAudioDevice Device => new("speaker-id", "Speakers", "Active", "audio.dll,0", true, .5, .25);
    internal static ActionFlowHost Host(Func<ActionAudioRequest, Func<bool>, ActionAudioReply> audio) => new() { OpenUrl = _ => { }, AudioControl = audio };
    internal sealed class Owned : IDisposable
    {
        public int Disposals;
        public void Dispose() => Disposals++;
        public override string ToString() => "raw";
    }
    [Fact]
    public void Catalog_defaults_conditions_and_choices_match_the_independent_target_snapshot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory != null && !File.Exists(Path.Combine(directory.FullName, "app.Tests/Fixtures/QuickerAudioContract.json"))) directory = directory.Parent;
        Assert.NotNull(directory);
        using var json = JsonDocument.Parse(File.ReadAllText(Path.Combine(directory.FullName, "app.Tests/Fixtures/QuickerAudioContract.json")));
        var module = ActionModules.Get(ActionAudio.Key);
        ActionValueType Type(string value) => value switch { "Enum" or "Text" => ActionValueType.Text, "Boolean" => ActionValueType.Boolean, "Number" => ActionValueType.Number, "List" => ActionValueType.List, "Object" or "Any" => ActionValueType.Any, _ => throw new Exception(value) };
        foreach (string direction in new[] { "inputs", "outputs" })
        {
            var ports = direction == "inputs" ? module.Inputs : module.Outputs;
            var entries = json.RootElement.GetProperty(direction).EnumerateArray().ToArray();
            Assert.Equal(entries.Select(e => e.GetProperty("key").GetString()), ports.Select(p => p.Key));
            foreach (var port in ports)
            {
                var entry = entries.Single(e => e.GetProperty("key").GetString() == port.Key);
                Assert.Equal(Type(entry.GetProperty("type").GetString()!), port.Type);
                if (direction == "inputs") Assert.Equal(entry.GetProperty("defaultValue").GetString(), port.DefaultValue);
                foreach (string operation in ActionAudio.Operations)
                {
                    bool active = !entry.TryGetProperty("validForList", out var valid) || valid.EnumerateArray().Any(e => e.GetString() == operation);
                    Assert.Equal(active, direction == "inputs" ? ActionAudio.UsesInput(operation, port.Key) : ActionAudio.UsesOutput(operation, port.Key));
                }
            }
        }
        foreach (string field in new[] { "operation", "mute" })
            Assert.Equal(json.RootElement.GetProperty("selections").GetProperty(field).GetProperty("items").EnumerateArray().Select(e => e.GetProperty("value").GetString()), ActionAudio.Choices(field).Select(c => c.Key));
    }
    [Theory]
    [InlineData("SetDeviceVolume", "volume", "50")]
    [InlineData("SetDeviceVolume", "volume", "$= double.NaN")]
    [InlineData("SetDeviceVolume", "volume", "-0.01")]
    [InlineData("SetDeviceMute", "mute", "yes")]
    [InlineData("GetDeviceById", "id", "")]
    [InlineData("SetDefaultDeviceById", "id", "")]
    [InlineData("GetOutputDeviceList", "operation", "$= \"ConnectBluetoothDevice\"")]
    public void Invalid_active_fields_fail_before_the_host_and_have_an_exact_location(string operation, string field, string value)
    {
        var body = Body(operation); body.Steps[0].Inputs[field].Value = value; bool called = false;
        var result = ActionFlowRunner.Run(body, Host((_, _) => { called = true; return new(true, []); }));
        Assert.False(result.Completed); Assert.False(called); Assert.Equal(body.Steps[0].Id, result.Failure!.StepId);
        if (result.Failure.ExpressionError is { } error) Assert.Equal(field, error.Field); else Assert.Contains(field, result.Failure.Error);
        Assert.Equal(true, result.Variables["ok"]);
    }
    [Theory] [InlineData("SetDeviceMute")] [InlineData("SetDeviceVolume")] [InlineData("GetInputDeviceList")]
    public void Only_active_parameters_are_evaluated_and_empty_setter_ids_use_the_documented_default(string operation)
    {
        var body = Body(operation); var step = body.Steps[0];
        foreach (var field in step.Inputs.Keys.Where(field => !ActionAudio.UsesInput(operation, field))) step.Inputs[field].Value = "$= throw new Exception(\"unused\")";
        if (operation == "SetDeviceMute") { body.Variables.Add(new() { Name = "flag", Type = ActionValueType.Boolean, DefaultValue = "false" }); step.Inputs["mute"] = new() { Variable = "flag" }; }
        if (operation == "SetDeviceVolume") step.Inputs["volume"].Value = "$= .25 + .25";
        var result = ActionFlowRunner.Run(body, Host((request, _) => { Assert.Equal("", request.Id); Assert.False(request.WantsRaw); if (operation == "SetDeviceMute") Assert.Equal("false", request.Mute); if (operation == "SetDeviceVolume") Assert.Equal(.5, request.Volume); return new(true, []); }));
        Assert.True(result.Completed, result.Failure?.Error); Assert.Equal(true, result.Variables["ok"]);
    }
    [Fact]
    public void Query_outputs_are_typed_and_inactive_device_id_binding_is_untouched()
    {
        var body = Body("GetDeviceById"); body.Steps[0].Inputs["id"].Value = " speaker-id ";
        Bind(body, "deviceId", "id", ActionValueType.Text, "unchanged"); Bind(body, "deviceName", "name", ActionValueType.Text);
        Bind(body, "mute", "mute", ActionValueType.Boolean); Bind(body, "volume", "volume", ActionValueType.Number); Bind(body, "isPlaying", "playing", ActionValueType.Boolean);
        var result = ActionFlowRunner.Run(body, Host((request, _) => { Assert.Equal("speaker-id", request.Id); Assert.DoesNotContain("deviceId", request.Outputs); return new(true, [Device]); }));
        Assert.True(result.Completed, result.Failure?.Error); Assert.Equal("unchanged", result.Variables["id"]); Assert.Equal("Speakers", result.Variables["name"]);
        Assert.Equal(true, result.Variables["mute"]); Assert.Equal(.5, result.Variables["volume"]); Assert.Equal(true, result.Variables["playing"]);
    }
    [Theory] [InlineData(false)] [InlineData(true)]
    public void Failed_or_invalid_receipts_reset_active_bound_outputs_and_capture_the_stop_policy_first(bool invalid)
    {
        var body = Body(); Bind(body, "deviceName", "name", ActionValueType.Text, "old"); Bind(body, "volume", "volume", ActionValueType.Number, "1");
        body.Steps[0].Inputs["stopIfFail"] = new() { Variable = "ok" };
        var result = ActionFlowRunner.Run(body, Host((_, _) => invalid ? new(true, [Device with { Volume = 50 }]) : new(false, [], "denied")));
        Assert.False(result.Completed); Assert.Equal(false, result.Variables["ok"]); Assert.Equal("", result.Variables["name"]); Assert.Equal(0d, result.Variables["volume"]);
    }
    [Theory] [InlineData(true)] [InlineData(false)]
    public void Missing_or_throwing_host_reports_failure_without_fabricating_devices(bool missing)
    {
        var result = ActionFlowRunner.Run(Body(), new() { OpenUrl = _ => { }, AudioControl = missing ? null : (_, _) => throw new IOException("denied") });
        Assert.True(result.Completed); Assert.Equal(false, result.Variables["ok"]); Assert.False(Assert.Single(result.Events).Success);
    }
    [Fact]
    public void Device_list_flows_directly_into_selection_then_a_bound_volume_setter()
    {
        var body = Body("GetOutputDeviceList"); Bind(body, "deviceList", "devices", ActionValueType.List);
        body.Variables.Add(new() { Name = "selected" });
        var select = ActionModules.Create(ActionSelect.Key); select.Inputs["items"] = new() { Variable = "devices" }; select.Outputs["textValue"] = "selected";
        var set = ActionModules.Create(ActionAudio.Key); set.Inputs["operation"].Value = "SetDeviceVolume"; set.Inputs["id"] = new() { Variable = "selected" }; set.Inputs["volume"].Value = "$= .75";
        body.Steps.AddRange([select, set]); int calls = 0;
        var result = ActionFlowRunner.Run(body, new() { OpenUrl = _ => { }, AudioControl = (request, _) => { calls++; if (calls == 1) return new(true, [Device with { Name = "Speaker|line\nbreak" }]); Assert.Equal("speaker-id", request.Id); Assert.Equal(.75, request.Volume); return new(true, []); }, ReadSelection = (request, _) => { Assert.Equal("speaker-id", Assert.Single(request.Items).Value); Assert.Contains("Speaker｜line break", request.Items[0].Title); return new(true, [0]); } });
        Assert.True(result.Completed, result.Failure?.Error); Assert.Equal(2, calls); Assert.Equal("speaker-id", result.Variables["selected"]);
    }
    [Theory] [InlineData(false)] [InlineData(true)]
    public void Raw_ownership_transfers_only_after_a_successful_commit_and_cancellation_releases_it(bool cancel)
    {
        var body = Body(); Bind(body, "deviceObject", "raw", ActionValueType.Any); var owned = new Owned(); bool stop = false;
        var result = ActionFlowRunner.Run(body, new() { OpenUrl = _ => { }, IsCancelled = () => stop, AudioControl = (_, _) => { stop = cancel; return new(true, [Device], Raw: new(owned, [owned])); } });
        if (cancel) { Assert.True(result.Cancelled); Assert.Equal("", result.Variables["raw"]); Assert.Equal(1, owned.Disposals); }
        else { Assert.True(result.Completed, result.Failure?.Error); Assert.Same(owned, result.Variables["raw"]); Assert.Equal(0, owned.Disposals); ((IDisposable)result.Variables["raw"]).Dispose(); Assert.Equal(1, owned.Disposals); }
    }
    [Theory] [InlineData(true)] [InlineData(false)]
    public void Invalid_receipt_or_text_conversion_never_transfers_raw_ownership(bool invalid)
    {
        var body = Body(); Bind(body, "deviceObject", "raw", invalid ? ActionValueType.Any : ActionValueType.Text); var owned = new Owned();
        var result = ActionFlowRunner.Run(body, Host((_, _) => new(true, invalid ? [] : [Device], Raw: new(owned, [owned]))));
        Assert.True(result.Completed, result.Failure?.Error); Assert.Equal(1, owned.Disposals); Assert.Equal(invalid ? null : "raw", result.Variables["raw"]);
    }
    [Fact]
    public void Empty_lists_are_successful_and_raw_cleanup_drains_every_resource_once()
    {
        var body = Body("GetInputDeviceList"); Bind(body, "deviceList", "devices", ActionValueType.List);
        var result = ActionFlowRunner.Run(body, Host((_, _) => new(true, []))); Assert.Equal(true, result.Variables["ok"]); Assert.Empty((List<object>)result.Variables["devices"]);
        var owned = new Owned(); var raw = new ActionAudioRaw(owned, [owned, new FailingOwned()]); Assert.Throws<AggregateException>(raw.Dispose); raw.Dispose(); Assert.Equal(1, owned.Disposals);
    }
    private sealed class FailingOwned : IDisposable { public void Dispose() => throw new IOException("dispose failed"); }
    [Fact]
    public void Default_input_device_id_flows_into_microphone_mute_without_using_default_output()
    {
        var body = Body("GetInputDefaultDevice"); Bind(body, "deviceId", "id", ActionValueType.Text);
        var mute = ActionModules.Create(ActionAudio.Key); mute.Inputs["operation"].Value = "SetDeviceMute"; mute.Inputs["id"] = new() { Variable = "id" }; mute.Inputs["mute"].Value = "toggle"; body.Steps.Add(mute);
        int calls = 0;
        var result = ActionFlowRunner.Run(body, Host((request, _) => { if (++calls == 1) return new(true, [Device with { Id = "microphone" }]); Assert.Equal("microphone", request.Id); Assert.Equal("toggle", request.Mute); return new(true, []); }));
        Assert.True(result.Completed, result.Failure?.Error); Assert.Equal(2, calls);
    }
    [Fact]
    public void Raw_list_conversion_preserves_items_and_transfers_each_device_to_the_caller()
    {
        var body = Body("GetInputDeviceList"); Bind(body, "deviceObjectList", "raw", ActionValueType.List); var owned = new Owned();
        var values = new List<Owned> { owned };
        var result = ActionFlowRunner.Run(body, Host((_, _) => new(true, [Device], Raw: new(values, [owned]))));
        Assert.True(result.Completed, result.Failure?.Error); Assert.Same(owned, Assert.Single(Assert.IsType<List<Owned>>(result.Variables["raw"]))); Assert.Equal(0, owned.Disposals); owned.Dispose();
    }
}
