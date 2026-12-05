using System.IO;
using Clockwork.Core;
using Clockwork.Native;
using Clockwork.Tests.Native;
using NAudio.CoreAudioApi;

namespace Clockwork.Tests.Core;

public class ActionAudioDefaultFlowTests
{
    private sealed class System : IActionAudioSystem
    {
        internal string Selected = "prior-input", State = "Active";
        internal Exception? Failure;
        internal Action? AfterSet;
        internal readonly List<ActionAudioDefaultTests.Endpoint> Endpoints = [];
        internal readonly List<ActionAudioDefaultTests.Policy> Policies = [];
        private ActionAudioDefaultTests.Endpoint Open(string id) { var endpoint = new ActionAudioDefaultTests.Endpoint { Value = id, Status = State }; Endpoints.Add(endpoint); return endpoint; }
        public IReadOnlyList<IActionAudioEndpoint> Devices(bool input, bool all) { Assert.True(input); return [Open("capture-id")]; }
        public IActionAudioEndpoint Device(string id) => Open(id);
        public IActionAudioEndpoint Default(bool input) { Assert.True(input); return Open(Selected); }
        public void SetDefault(string id, Action check) => ActionAudioDefault.Apply(id, Device, () => {
            var policy = new ActionAudioDefaultTests.Policy { Failure = Failure }; policy.OnSet = () => { if (Failure == null) Selected = policy.Id!; AfterSet?.Invoke(); }; Policies.Add(policy); return policy;
        }, check);
        public ActionAudioRaw Raw(IReadOnlyList<string> ids, bool list) => throw new Exception("raw output was not requested");
        public void Dispose() { }
    }
    private static ActionFlowHost Host(System system, Func<bool>? cancelled = null) => new()
    {
        OpenUrl = _ => { }, IsCancelled = cancelled ?? (() => false),
        AudioControl = (request, stop) => ActionAudioNative.Run(system, request, stop),
        ReadSelection = (request, _) => { Assert.Equal("capture-id", request.Items.Single().Value); return new(true, [0]); }
    };
    [Fact]
    public void A_saved_input_list_selection_and_default_set_feed_the_next_default_query()
    {
        var list = ActionModules.Create(ActionAudio.Key); list.Inputs["operation"].Value = "GetInputDeviceList"; list.Outputs["deviceList"] = "devices";
        var select = ActionModules.Create(ActionSelect.Key); select.Inputs["items"] = new() { Variable = "devices" }; select.Outputs["textValue"] = "selected";
        var set = ActionModules.Create(ActionAudio.Key); set.Inputs["operation"].Value = "SetDefaultDeviceById"; set.Inputs["id"].Value = "$= {selected}"; set.Outputs["isSuccess"] = "ok";
        foreach (var field in set.Inputs.Keys.Where(field => !ActionAudio.UsesInput("SetDefaultDeviceById", field))) set.Inputs[field].Value = "$= throw new Exception(\"inactive input\")";
        var query = ActionModules.Create(ActionAudio.Key); query.Inputs["operation"].Value = "GetInputDefaultDevice"; query.Outputs["deviceId"] = "current";
        var body = new ActionProgram { Variables = [new() { Name = "devices", Type = ActionValueType.List }, new() { Name = "selected" }, new() { Name = "current" }, new() { Name = "ok", Type = ActionValueType.Boolean }], Steps = [list, select, set, query] };
        string directory = Path.Combine(Path.GetTempPath(), "cw-audio-default-flow-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(directory);
        try
        {
            var action = new ActionDefinition { Name = "default input", Content = body }; string path = Path.Combine(directory, ActionLibrary.FileName); new ActionLibrary(path).Save(new() { Actions = [action] }); var document = new ActionLibrary(path).Document;
            using var system = new System(); var result = new ActionRuntime().Run(document.Resolve(action.Id), Host(system), document);
            Assert.True(result.Completed, result.Failure?.Error); Assert.Equal("capture-id", result.Variables["selected"]); Assert.Equal("capture-id", result.Variables["current"]); Assert.Equal(true, result.Variables["ok"]);
            Assert.Equal(Role.Multimedia, Assert.Single(system.Policies).Role); Assert.Equal(1, system.Policies[0].Disposals); Assert.All(system.Endpoints, endpoint => Assert.Equal(1, endpoint.Disposals));
        }
        finally { foreach (string file in Directory.GetFiles(directory)) File.Delete(file); Directory.Delete(directory); }
    }
    [Theory] [InlineData(true, true)] [InlineData(true, false)] [InlineData(false, true)] [InlineData(false, false)]
    public void Inactive_devices_and_failed_policy_calls_keep_the_module_failure_and_output_rules(bool stopOnFailure, bool inactive)
    {
        var body = ActionAudioTests.Body("SetDefaultDeviceById"); body.Steps[0].Inputs["id"].Value = "capture-id"; body.Steps[0].Inputs["stopIfFail"].Value = stopOnFailure ? "true" : "false";
        using var system = new System { State = inactive ? "Disabled" : "Active", Failure = inactive ? null : new UnauthorizedAccessException("owned policy failure") };
        var result = ActionFlowRunner.Run(body, Host(system)); Assert.Equal(!stopOnFailure, result.Completed); Assert.Equal(false, result.Variables["ok"]); Assert.Equal("prior-input", system.Selected);
        if (stopOnFailure) Assert.Equal(body.Steps[0].Id, result.Failure?.StepId);
        Assert.Equal(inactive ? 0 : 1, system.Policies.Count); Assert.All(system.Endpoints, endpoint => Assert.Equal(1, endpoint.Disposals)); Assert.All(system.Policies, policy => Assert.Equal(1, policy.Disposals));
    }
    [Fact]
    public void Stop_after_native_acceptance_keeps_the_effect_but_skips_output_commit()
    {
        bool stop = false; var body = ActionAudioTests.Body("SetDefaultDeviceById"); body.Steps[0].Inputs["id"].Value = "capture-id";
        using var system = new System { AfterSet = () => stop = true }; var result = ActionFlowRunner.Run(body, Host(system, () => stop));
        Assert.True(result.Cancelled); Assert.Equal("capture-id", system.Selected); Assert.Equal(true, result.Variables["ok"]); Assert.Equal(1, Assert.Single(system.Policies).Disposals); Assert.Equal(1, Assert.Single(system.Endpoints).Disposals);
    }
}
