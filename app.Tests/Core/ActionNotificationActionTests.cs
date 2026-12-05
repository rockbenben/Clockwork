using System.IO;
using System.Text.Json;
using Clockwork.Core;
using Clockwork.Engine;
using Clockwork.Services;

namespace Clockwork.Tests.Core;

public class ActionNotificationActionTests
{
    internal static ActionNotificationCommand Command(string action, string data, bool json = false)
        => Assert.Single(ActionNotification.Click("@button\n" + (json
            ? JsonSerializer.Serialize(new[] { new { Title = "Run", Operation = "action", Action = action, Data = data } })
            : "Run|operation=action&action=" + Uri.EscapeDataString(action) + "&data=" + Uri.EscapeDataString(data)), "message").Buttons).Command;
    internal static ActionDefinition Script(string source = "string Main(string quicker_in_param=\"\", int count=7) => qk.Context.Input + \"|\" + quicker_in_param + \"|\" + count + \"|\" + (qk.Context.Text ?? \"<null>\") + \"|\" + qk.Context.Trigger;")
        => new() { Id = "target", Name = "Target name", Content = new ScriptOperation { Source = source } };

    [Theory]
    [InlineData("target", false)] [InlineData("target", true)] [InlineData("Target name", false)] [InlineData("Target name", true)] [InlineData("_this_", false)] [InlineData("_this_", true)]
    public void Target_selection_and_decoding_deliver_the_original_data_once_with_a_fresh_notification_origin(string identifier, bool json)
    {
        const string data = "  a&b=c+d %20 中文🙂\r\n$= {variable}  "; var target = Script(); var document = new ActionLibraryDocument { Actions = [target] };
        var request = ActionNotificationTests.Request() with { SourceActionId = target.Id }; int calls = 0;
        ActionNotificationAction.Execute(request, Command(identifier, data, json), document, (id, invocation, input) => {
            calls++; Assert.Equal(target.Id, id); Assert.Equal(data, input); Assert.Equal(ActionEntrySource.Notification, invocation.Source);
            Assert.Equal(target.Id, invocation.SourceId); Assert.True(invocation.Interactive); Assert.Null(invocation.Text); Assert.Null(invocation.ScriptOrigin);
        }); Assert.Equal(1, calls);
    }
    [Theory] [InlineData("")] [InlineData("$= 1 + 1")] [InlineData("a&b=+%20\r\n中文🙂")]
    [InlineData("qk-script-menu:not-a-menu")] [InlineData("{\"count\":42}")]
    public void Script_input_stays_literal_and_does_not_replace_context_text_or_open_a_parameter_form(string data)
    {
        var target = Script(); var document = new ActionLibraryDocument { Actions = [target] }; ActionFlowResult? result = null;
        ActionNotificationAction.Execute(ActionNotificationTests.Request(), Command(target.Id, data), document, (id, invocation, input) => {
            result = new ActionRuntime().Run(document.Resolve(id), new() { OpenUrl = _ => Assert.Fail("no browser"), Invocation = invocation,
                PromptScriptParameters = true, ReadScriptParameters = (_, _) => throw new Exception("notification must not open a parameter form") }, document, input);
        });
        Assert.NotNull(result); Assert.True(result.Completed, result.Failure?.Error); Assert.Equal(data + "|" + data + "|7|<null>|other", result.ReturnValue);
    }
    [Fact]
    public void Graphical_actions_receive_raw_input_in_new_variable_frames_for_each_click()
    {
        var stop = ActionModules.Create("sys:stop"); stop.Inputs["return"].Variable = ActionModules.InputParameterName;
        var target = new ActionDefinition { Name = "graph", Content = new ActionProgram { Variables = [new() { Name = "local", DefaultValue = "fresh" }], Steps = [stop] } };
        var document = new ActionLibraryDocument { Actions = [target] }; var results = new List<ActionFlowResult>(); var runtime = new ActionRuntime();
        foreach (string data in new[] { "$= literal", "second\r\n+%20" })
            ActionNotificationAction.Execute(ActionNotificationTests.Request(), Command(target.Id, data), document, (id, invocation, input) => results.Add(runtime.Run(document.Resolve(id), new() { OpenUrl = _ => { }, Invocation = invocation }, document, input)));
        Assert.All(results, result => { Assert.True(result.Completed, result.Failure?.Error); Assert.Equal("fresh", result.Variables["local"]); });
        Assert.Equal("$= literal", results[0].ReturnValue); Assert.Equal("second\r\n+%20", results[1].ReturnValue); Assert.NotSame(results[0].Variables, results[1].Variables);
    }
    [Fact]
    public void Raw_data_does_not_satisfy_an_unrelated_required_Main_parameter()
    {
        var target = Script("int Main(int count, string quicker_in_param=\"\") => count;"); var document = new ActionLibraryDocument { Actions = [target] }; ActionFlowResult? result = null;
        ActionNotificationAction.Execute(ActionNotificationTests.Request(), Command(target.Id, "42"), document, (id, invocation, input) => result = new ActionRuntime().Run(document.Resolve(id),
            new() { OpenUrl = _ => { }, Invocation = invocation, ReadScriptParameters = (_, _) => throw new Exception("no form") }, document, input));
        Assert.NotNull(result); Assert.False(result.Completed); Assert.Equal("INPUT_MISSING", result.Failure!.ScriptError!.Code);
    }
    [Fact]
    public void Current_ID_wins_over_another_actions_equal_name_and_replacement_is_resolved_at_click()
    {
        var target = Script(); var command = Command(target.Id, "raw"); var request = ActionNotificationTests.Request();
        var document = new ActionLibraryDocument { Actions = [new() { Id = "other", Name = target.Id, Content = new ActionProgram() }, target] };
        ActionNotificationAction.Execute(request, command, document, (id, _, _) => Assert.Equal(target.Id, id));
        document.Actions.Remove(target); var replacement = Script(); replacement.Name = "New title"; document.Actions.Add(replacement);
        ActionNotificationAction.Execute(request, command, document, (id, _, _) => Assert.Same(replacement, document.Resolve(id)));
    }
    [Theory] [InlineData("missing")] [InlineData("ambiguous")] [InlineData("deleted-current")]
    public void An_unresolvable_target_never_dispatches_or_reuses_the_old_action(string mode)
    {
        var document = new ActionLibraryDocument(); var request = ActionNotificationTests.Request(); string identifier = "missing";
        if (mode == "ambiguous") { var one = Script(); var two = Script(); two.Id = "other"; document.Actions.AddRange([one, two]); identifier = one.Name; }
        if (mode == "deleted-current")
        {
            identifier = "_this_";
            document.Actions.Add(new() { Name = request.SourceActionId, Content = new ActionProgram() });
        }
        int dispatched = 0;
        Assert.Throws<InvalidDataException>(() => ActionNotificationAction.Execute(request, Command(identifier, "raw"), document, (_, _, _) => dispatched++));
        Assert.Equal(0, dispatched);
    }
    [Fact]
    public void Immediate_host_failure_is_not_swallowed_by_the_route()
    {
        var target = Script(); var failure = new IOException("start failed");
        Assert.Same(failure, Assert.Throws<IOException>(() => ActionNotificationAction.Execute(ActionNotificationTests.Request(), Command(target.Id, "raw"),
            new() { Actions = [target] }, (_, _, _) => throw failure)));
    }
    [Fact]
    public async Task Stored_bound_payload_runs_after_the_original_runtime_is_retired()
    {
        string directory = Path.Combine(Path.GetTempPath(), "cw-notify-action-test-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(directory);
        var runtime = new ActionRuntime(); RunOrchestrator? runner = null;
        try
        {
            const string raw = "  +%20&=\r\n$= literal 中文🙂  "; var target = Script(); var step = ActionNotificationTests.Step(); step.Inputs["clickAction"].Variable = "buttons";
            var owner = new ActionDefinition { Name = "owner", Content = new ActionProgram { Variables = [new() { Name = "buttons", DefaultValue = "@button\nRun|operation=action&action=target&data=" + Uri.EscapeDataString(raw) }], Steps = [step] } };
            string path = Path.Combine(directory, ActionLibrary.FileName); var library = new ActionLibrary(path); library.Save(new() { Actions = [owner, target] }); var document = new ActionLibrary(path).Document;
            ActionNotificationRequest? request = null; var source = await runtime.RunAsync(document.Resolve(owner.Id), new() { OpenUrl = _ => { }, ShowNotification = (value, _) => request = value }, document);
            Assert.True(source.Completed); Assert.NotNull(request); var snapshot = ActionNotificationSnapshot.Capture(request, DateTime.Now, 0, "TopLeft", 1); runtime.StateValues.Retire();
            runner = new(() => new(), () => directory, new AppDiagnostics(() => directory)) { ActionCatalog = () => document };
            Task<ActionFlowResult>? pending = null;
            ActionNotificationAction.Execute(snapshot.Request, Assert.Single(snapshot.Request.Click.Buttons).Command, document, (id, invocation, input) => pending = runner.RunLibraryAsync(document.Resolve(id),
                new() { OpenUrl = _ => Assert.Fail("no browser"), Invocation = invocation, ReadScriptParameters = (_, _) => throw new Exception("no form") }, document: document, inputParameter: input));
            Assert.NotNull(pending); var result = await pending.WaitAsync(TimeSpan.FromSeconds(10));
            Assert.True(result.Completed, result.Failure?.Error); Assert.Equal(raw + "|" + raw + "|7|<null>|other", result.ReturnValue);
            Assert.Equal(ActionEntrySource.Notification, result.Invocation!.Source); Assert.Equal(owner.Id, result.Invocation.SourceId);
        }
        finally { runner?.Retire(); runtime.StateValues.Retire(); foreach (string path in Directory.GetFiles(directory)) File.Delete(path); Directory.Delete(directory); }
    }
}
