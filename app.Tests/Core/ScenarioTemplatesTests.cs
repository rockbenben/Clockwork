using Clockwork.Core;
using Clockwork.I18n;

namespace Clockwork.Tests.Core;

public class ScenarioTemplatesTests
{
    private sealed class SystemSource(List<string> operations) : IActionSystemOperations {
        public long RecycleItems() => 0; public void Execute(string operation) => operations.Add(operation); public void Dispose() { }
    }
    private sealed class Windows(List<long> closed) : IActionWindowOperations {
        public ActionModuleResult Execute(ActionWindowOperationCommand command, Func<bool> cancelled) {
            Assert.Equal("close", command.Type); closed.Add(command.Handle); return new(true, new());
        }
    }
    [Fact]
    public void Catalog_keeps_the_current_business_scenarios_and_localized_descriptions()
    {
        var all = ScenarioTemplates.All();
        Assert.Equal(new[] { "closeProgram", "hibernate", "lockScreen", "meetingMode", "monitorOff", "mute", "openProgram", "openSite", "openThenRun", "restart", "runCommand", "shutdown", "sleep", "unmute" }, all.Select(s => s.Key).Order());
        foreach (var scenario in all) {
            Assert.False(string.IsNullOrWhiteSpace(scenario.Desc)); Assert.Equal(scenario.Name, scenario.Action.Name);
            Assert.True(ReminderEditorTime(scenario.Time));
            if (scenario.Key is not ("openProgram" or "openSite")) ActionLibraryDocument.ValidateContent(scenario.Action.Content);
        }
        static bool ReminderEditorTime(string value) => System.Text.RegularExpressions.Regex.IsMatch(value, ReminderEngine.HhmmPattern);
    }
    [Fact]
    public void Instances_own_private_bodies_without_creating_shared_groups_or_aliases()
    {
        var source = ScenarioTemplates.All().Single(s => s.Key == "openThenRun");
        var (one, first) = ScenarioTemplates.Instantiate(source); var (two, second) = ScenarioTemplates.Instantiate(source);
        Assert.NotEqual(one.Id, two.Id); Assert.NotEqual(first.Id, second.Id);
        Assert.NotEqual(((ActionProgram)one.Content).Steps[0].Id, ((ActionProgram)two.Content).Steps[0].Id);
        Assert.Same(one, first.LibraryAction!.Snapshot); Assert.Equal("", first.LibraryAction.ActionId);
        Assert.False(first.LibraryAction.RequireConfirmation); Assert.Equal(first.Message, one.Name);
        ((ActionProgram)one.Content).Steps.Clear(); Assert.NotEmpty(((ActionProgram)source.Action.Content).Steps);
    }
    [Theory]
    [InlineData(22, 59, "2026-11-09")]
    [InlineData(23, 0, "2026-11-10")]
    [InlineData(23, 59, "2026-11-10")]
    public void One_off_templates_choose_the_next_occurrence(int hour, int minute, string date)
    {
        var (_, reminder) = ScenarioTemplates.Instantiate(ScenarioTemplates.All().Single(s => s.Key == "shutdown"), new(2026, 11, 9, hour, minute, 0));
        Assert.Equal(date, reminder.OnceDate); Assert.Equal("once", reminder.RecurType); Assert.Equal("23:00", reminder.Time);
    }
    [Theory]
    [InlineData("shutdown")][InlineData("restart")][InlineData("sleep")][InlineData("hibernate")][InlineData("lockScreen")][InlineData("monitorOff")]
    public void System_templates_use_the_shared_runtime_and_explicit_unattended_permissions(string key)
    {
        var (action, _) = ScenarioTemplates.Instantiate(ScenarioTemplates.All().Single(s => s.Key == key)); var requests = new List<string>();
        var host = new ActionFlowHost { OpenUrl = _ => Assert.Fail("unexpected URL"), Invocation = new(ActionEntrySource.Schedule, Interactive: false), CreateSystemOperations = _ => new SystemSource(requests) };
        Assert.True(new ActionRuntime().Run(action, host).Completed); Assert.Equal(key, Assert.Single(requests));
        if (key is "shutdown" or "restart") {
            ((ActionProgram)action.Content).Steps[0].Inputs["allowUnattended"].Value = "false"; requests.Clear();
            Assert.False(new ActionRuntime().Run(action, host).Completed); Assert.Empty(requests);
        }
    }
    [Fact]
    public void Meeting_mutes_the_microphone_and_sets_playback_volume_without_using_a_default_device_setter()
    {
        var (action, _) = ScenarioTemplates.Instantiate(ScenarioTemplates.All().Single(s => s.Key == "meetingMode"));
        var audio = new List<ActionAudioRequest>(); var system = new List<string>();
        var result = new ActionRuntime().Run(action, new() { OpenUrl = _ => Assert.Fail("unexpected URL"),
            CreateSystemOperations = _ => new SystemSource(system), AudioControl = (request, _) => {
                audio.Add(request); return new(true, [new("mic", "Microphone", "Active")]);
            } });
        Assert.True(result.Completed); Assert.Equal(new[] { "GetInputDefaultDevice", "SetDeviceMute", "SetDeviceMute", "SetDeviceVolume" }, audio.Select(a => a.Operation));
        Assert.Equal("mic", audio[1].Id); Assert.Equal("true", audio[1].Mute);
        Assert.Equal("", audio[2].Id); Assert.Equal("false", audio[2].Mute); Assert.Equal(0.7, audio[3].Volume);
        Assert.Equal(new[] { "notificationsOff", "showDesktop" }, system);
    }
    [Fact]
    public void Close_program_rejects_an_empty_filter_before_querying_and_closes_only_matching_visible_windows()
    {
        var (action, _) = ScenarioTemplates.Instantiate(ScenarioTemplates.All().Single(s => s.Key == "closeProgram"));
        var empty = new ActionRuntime().Run(action, new() { OpenUrl = _ => { }, CreateWindowInformation = () => throw new Exception("must not query with an empty process") });
        Assert.False(empty.Completed); Assert.Contains(Strings.Get("Val_TargetRequired"), empty.Failure!.Error);
        ((ActionProgram)action.Content).Variables.Single(v => v.Name == "process").DefaultValue = "App";
        var source = new ActionWindowInformationTests.Source(); source.Nodes[5] = ActionWindowInformationTests.Source.Node(5, "Second", "Frame", 42, 0); source.Top = [4, 1, 5];
        var closed = new List<long>();
        var result = new ActionRuntime().Run(action, new() { OpenUrl = _ => { }, CreateWindowInformation = () => source, CreateWindowOperations = () => new Windows(closed) });
        Assert.True(result.Completed); Assert.Equal(new long[] { 1, 5 }, closed);
        source.Top.Clear();
        var missing = new ActionRuntime().Run(action, new() { OpenUrl = _ => { }, CreateWindowInformation = () => source, CreateWindowOperations = () => new Windows(closed) });
        Assert.True(missing.Completed); Assert.Equal(new long[] { 1, 5 }, closed);
    }
}
