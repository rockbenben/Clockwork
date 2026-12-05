using System.IO;
using Clockwork.Core;
using Clockwork.Services;

namespace Clockwork.Tests.Core;

public class ActionEntryTests
{
    [Theory]
    [InlineData(true, false, null, "Run_Completed")]
    [InlineData(false, true, null, "Run_Cancelled")]
    [InlineData(true, false, "Custom message", null)]
    public void Manual_run_receipts_distinguish_completion_and_cancellation_and_preserve_custom_messages(
        bool completed, bool cancelled, string? message, string? expectedKey)
    {
        var result = new ActionFlowResult(completed, cancelled, new Dictionary<string, object>(), [], Message: message);
        Assert.Equal(expectedKey == null ? null : Clockwork.I18n.Strings.Get(expectedKey), App.ManualRunReceipt(result));
    }

    private static ActionDefinition Echo()
    {
        var stop = ActionModules.Create("sys:stop");
        stop.Inputs["return"].Value = "$= {quicker_in_param}";
        return new() { Name = "Exact name", Content = new ActionProgram { Steps = [stop] } };
    }

    private static RunOrchestrator Runner() => new(() => new(), () => Path.GetTempPath(),
        new AppDiagnostics(() => Path.GetTempPath()));

    [Theory]
    [InlineData(ActionEntrySource.Preview, true)]
    [InlineData(ActionEntrySource.Panel, true)]
    [InlineData(ActionEntrySource.Hotkey, true)]
    [InlineData(ActionEntrySource.CommandLine, false)]
    public async Task Entries_share_the_dataflow_and_keep_the_origin_outside_the_action_definition(ActionEntrySource source, bool interactive)
    {
        var invocation = new ActionInvocation(source, "position-or-rule", interactive);
        var action = Echo(); var document = new ActionLibraryDocument { Actions = [action] };
        var result = await Runner().RunLibraryAsync(action, new() { OpenUrl = _ => { }, Invocation = invocation },
            document: document, inputParameter: "  $= {missing} &中文  ");
        Assert.True(result.Completed);
        Assert.Equal("  $= {missing} &中文  ", result.ReturnValue);
        Assert.Equal(invocation, result.Invocation);
        Assert.Single(result.Events);
        Assert.Empty(((ActionProgram)action.Content).Variables);
    }

    [Fact]
    public async Task Delivered_request_uses_current_saved_definition_and_never_evaluates_its_parameter_as_an_expression()
    {
        var directory = Path.Combine(Path.GetTempPath(), "cw-entry-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            var library = new ActionLibrary(Path.Combine(directory, ActionLibrary.FileName));
            var action = Echo(); var draft = library.Draft(); draft.Actions.Add(action); library.Save(draft);
            var request = RunRequest.ParseActionArgs(["--run-action", action.Id, "--action-param", " $= throw new Exception() "])!;
            Assert.True(RunRequest.Write(request with { TargetWindow = 42 }, Path.Combine(directory, "request"), () => { }, TimeSpan.Zero));
            draft = library.Draft();
            ((ActionProgram)draft.Resolve(action.Id).Content).Steps[0].Inputs["return"].Value = "$= \"updated:\" + {quicker_in_param}";
            library.Save(draft);
            var received = RunRequest.Take(Path.Combine(directory, "request"))!;
            var document = new ActionLibrary(Path.Combine(directory, ActionLibrary.FileName)).Document;
            var result = await Runner().RunLibraryAsync(ActionRuntime.Resolve(document, received.Identifier),
                new() { OpenUrl = _ => { }, Invocation = new(ActionEntrySource.CommandLine, Interactive: false) },
                document: document, inputParameter: received.InputParameter);
            Assert.Equal(42, received.TargetWindow);
            Assert.True(result.Completed);
            Assert.Equal("updated: $= throw new Exception() ", result.ReturnValue);
            Assert.False(result.Invocation!.Interactive);
            Assert.Throws<InvalidOperationException>(() => ActionRuntime.Resolve(document, "exact name"));
        }
        finally { Directory.Delete(directory, true); }
    }

    [Fact]
    public async Task Detached_calls_inherit_origin_but_receive_their_own_input_parameter()
    {
        var child = Echo();
        var call = ActionModules.Create("sys:runAction");
        call.Inputs["actionId"].Value = child.Id;
        call.Inputs["wait"].Value = "false";
        call.Inputs["inputParam"].Value = "child";
        var parent = new ActionDefinition { Name = "parent", Content = new ActionProgram { Steps = [call] } };
        var runtime = new ActionRuntime();
        var complete = new TaskCompletionSource<ActionFlowResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        runtime.DetachedCompleted += (_, result) => complete.SetResult(result);
        var invocation = new ActionInvocation(ActionEntrySource.Panel, "location-1");
        var result = await runtime.RunAsync(parent, new() { OpenUrl = _ => { }, Invocation = invocation },
            new() { Actions = [parent, child] }, "parent");
        var detached = await complete.Task.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.True(result.Completed); Assert.True(detached.Completed);
        Assert.Equal(invocation, detached.Invocation);
        Assert.Equal("child", detached.ReturnValue);
        Assert.Equal("parent", result.Variables[ActionModules.InputParameterName]);
    }

    [Fact]
    public async Task External_text_can_feed_the_selection_search_flow_and_empty_input_falls_back_to_the_host()
    {
        var program = ActionModules.SearchSelection();
        program.Steps[0].Inputs["useActionParam"].Value = "true";
        var action = new ActionDefinition { Name = "search", Content = program };
        var opened = new List<string>(); int copies = 0;
        var host = new ActionFlowHost { OpenUrl = opened.Add,
            Invocation = new(ActionEntrySource.CommandLine, Interactive: false),
            ReadSelectedText = (_, _) => { copies++; return new(false, ""); } };
        var runner = Runner();
        var result = await runner.RunLibraryAsync(action, host, inputParameter: "中文 & $= {raw}");
        Assert.True(result.Completed); Assert.Equal(0, copies);
        Assert.Equal("https://www.google.com/search?q=" + Uri.EscapeDataString("中文 & $= {raw}"), opened.Single());
        opened.Clear();
        result = await runner.RunLibraryAsync(action, host, inputParameter: "");
        Assert.True(result.Completed); Assert.Equal(1, copies);
        Assert.Equal("https://www.google.com", opened.Single());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Parameter_selection_shares_trimming_and_multiple_outputs(bool trim)
    {
        var read = ActionModules.Create("sys:getSelectedText");
        read.Inputs["useActionParam"].Value = "true"; read.Inputs["trim"].Value = trim ? "true" : "false";
        read.Outputs["output"] = "text"; read.Outputs["outputEncoded"] = "encoded"; read.Outputs["isSuccess"] = "ok";
        var action = new ActionDefinition { Name = "selection", Content = new ActionProgram
        {
            Variables = [new() { Name = "text" }, new() { Name = "encoded" }, new() { Name = "ok", Type = ActionValueType.Boolean }], Steps = [read],
        } };
        var result = new ActionRuntime().Run(action, new() { OpenUrl = _ => { },
            ReadSelectedText = (_, _) => throw new Exception("parameter selection must not copy") }, inputParameter: "  a&b  ");
        var expected = trim ? "a&b" : "  a&b  ";
        Assert.True(result.Completed); Assert.Equal(true, result.Variables["ok"]);
        Assert.Equal(expected, result.Variables["text"]); Assert.Equal(Uri.EscapeDataString(expected), result.Variables["encoded"]);
    }

    [Fact]
    public void Receiving_a_parameter_does_not_implicitly_replace_selection_when_the_option_is_off()
    {
        var program = ActionModules.SearchSelection(); int copies = 0;
        var opened = new List<string>();
        var result = new ActionRuntime().Run(new() { Name = "search", Content = program }, new() { OpenUrl = opened.Add,
            ReadSelectedText = (_, _) => { copies++; return new(true, "selection"); } }, inputParameter: "parameter");
        Assert.True(result.Completed); Assert.Equal(1, copies);
        Assert.Equal("https://www.google.com/search?q=selection", opened.Single());
    }

    [Fact]
    public async Task Preparation_failure_retains_origin_and_finishes_the_admitted_run()
    {
        var runner = Runner(); var invocation = new ActionInvocation(ActionEntrySource.CommandLine, Interactive: false);
        var result = await runner.RunLibraryAsync(Echo(), new() { OpenUrl = _ => { }, Invocation = invocation },
            prepare: _ => Task.FromException(new IOException("prepare failed")));
        Assert.False(result.Completed); Assert.False(runner.IsRunning);
        Assert.Equal(invocation, result.Invocation);
        Assert.Equal("prepare failed", Assert.Single(result.Events).Error);
    }
}
