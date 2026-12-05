using System.IO;
using Clockwork.Core;

namespace Clockwork.Tests.Core;

public class ActionLaunchTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "cw-action-launch-" + Guid.NewGuid().ToString("N"));
    private string FilePath => Path.Combine(_folder, ActionLibrary.FileName);
    public ActionLaunchTests() => Directory.CreateDirectory(_folder);
    public void Dispose() => Directory.Delete(_folder, true);
    private static LaunchOperation Operation(string kind, string target) => kind switch {
        "startProgram" => new StartProgramOperation { Target = target, Arguments = "\"a b\"", WorkingDirectory = "work" },
        "openFile" => new OpenFileOperation { Target = target }, _ => new OpenFolderOperation { Target = target },
    };
    [Fact]
    public void Program_options_roundtrip_without_changing_missing_field_defaults()
    {
        var missing = System.Text.Json.JsonSerializer.Deserialize<StartProgramOperation>("{\"target\":\"tool.exe\"}", ConfigStore.JsonOptions)!;
        Assert.False(missing.RunAs); Assert.False(missing.ActivateIfRunning); Assert.Equal("0", missing.WindowStyle); Assert.Equal("", missing.AlternativePath);
        var library = new ActionLibrary(FilePath);
        library.Save(new() { Actions = [new() { Name = "launch", Content = new StartProgramOperation { Target = "tool.exe", RunAs = true,
            ActivateIfRunning = true, WindowStyle = "2", AlternativePath = @"D:\Tools\tool.exe" } }] });
        var saved = Assert.IsType<StartProgramOperation>(new ActionLibrary(FilePath).Document.Actions.Single().Content);
        var request = ActionLaunch.Request(saved); Assert.True(request.RunAs); Assert.True(request.ActivateIfRunning);
        Assert.Equal("2", request.WindowStyle); Assert.Equal(@"D:\Tools\tool.exe", request.AlternativePath);
    }

    [Fact]
    public void Unattended_launch_keeps_the_invocations_interactivity_at_the_native_boundary()
    {
        var action = new StartProgramOperation { Target = "tool.exe", RunAs = true };
        ActionLaunchRequest? request = null;
        var result = ActionFlowRunner.Run(action, new() { OpenUrl = _ => Assert.Fail("wrong backend"),
            Invocation = new(ActionEntrySource.Startup, Interactive: false), Launch = (value, _) => request = value });
        Assert.True(result.Completed); Assert.NotNull(request); Assert.False(request.Interactive);
        Assert.True(request.RunAs); Assert.True(request.UseStartupToken);
        var launcher = new Clockwork.Engine.ActionLauncher(Path.Combine(_folder, "Clockwork.exe"));
        var info = launcher.Prepare(request);
        Assert.False(info.UseShellExecute); Assert.Empty(info.Verb);
        Assert.Throws<InvalidOperationException>(() => launcher.Prepare(request with { UseStartupToken = false }));
    }
    [Theory]
    [InlineData("startProgram")] [InlineData("openFile")] [InlineData("openFolder")]
    public void New_bodies_roundtrip_and_both_references_resolve_the_latest_definition(string kind)
    {
        var action = new ActionDefinition { Name = kind, Content = Operation(kind, "first target") };
        var library = new ActionLibrary(FilePath); library.Save(new() { Actions = [action], PanelLocations = [new() { ActionId = action.Id }], HotkeyTriggers = [new() { ActionId = action.Id, Hotkey = "Ctrl+Alt+F9" }] });
        var edited = library.Draft(); ((LaunchOperation)edited.Resolve(action.Id).Content).Target = "second target"; library.Save(edited);
        var reloaded = new ActionLibrary(FilePath); var document = reloaded.Document; var requests = new List<ActionLaunchRequest>();
        var host = new ActionFlowHost { OpenUrl = _ => Assert.Fail("launch must not use the URL backend"), Launch = (r, _) => requests.Add(r) };
        foreach (var id in new[] { document.PanelLocations.Single().ActionId, document.HotkeyTriggers.Single().ActionId }) Assert.True(ActionLibrary.Run(document.Resolve(id), host, document).Completed);
        Assert.Equal(2, requests.Count); Assert.All(requests, r => Assert.Equal("second target", r.Target));
        if (kind == "startProgram") { Assert.All(requests, r => Assert.Equal("\"a b\"", r.Arguments)); Assert.All(requests, r => Assert.Equal("work", r.WorkingDirectory)); }
        document.PanelLocations.Clear(); reloaded.Save(document); Assert.Equal(action.Id, new ActionLibrary(FilePath).Document.HotkeyTriggers.Single().ActionId);
    }
    [Theory]
    [InlineData("startProgram")] [InlineData("openFile")] [InlineData("openFolder")]
    public void RunAction_and_frozen_appointments_keep_the_new_body_without_a_program_cast(string kind)
    {
        var child = new ActionDefinition { Name = "child", Content = Operation(kind, "target") }; var call = ActionModules.Create("sys:runAction"); call.Inputs["actionId"].Value = child.Id;
        var parent = new ActionDefinition { Name = "caller", Content = new ActionProgram { Steps = [call] } }; var document = new ActionLibraryDocument { Actions = [parent, child] };
        int dispatched = 0; var host = new ActionFlowHost { OpenUrl = _ => Assert.Fail("wrong backend"), Launch = (_, _) => dispatched++ };
        Assert.True(new ActionRuntime().Run(parent, host, document).Completed); Assert.Equal(1, dispatched);
        var now = new DateTime(2035, 1, 1); var reminder = ActionAppointment.Prepare(new(child, "raw input", now.AddHours(1), true), document, now);
        var frozen = new ActionReminderPlan(reminder, document); ((LaunchOperation)child.Content).Target = "later";
        Assert.Equal("target", ((LaunchOperation)frozen.Action.Content).Target); Assert.True(new ActionRuntime().Run(frozen.Action, host, frozen.Document).Completed); Assert.Equal(2, dispatched);
    }
    [Fact]
    public void Host_failure_and_unavailable_backend_are_reported_and_instances_are_removed()
    {
        var runtime = new ActionRuntime(); var action = new ActionDefinition { Name = "start", Content = new StartProgramOperation { Target = "tool.exe" } };
        var result = runtime.Run(action, new() { OpenUrl = _ => { }, Launch = (_, _) => throw new IOException("denied") });
        Assert.False(result.Completed); Assert.Equal("denied", Assert.Single(result.Events).Error); Assert.False(runtime.IsRunning);
        Assert.False(runtime.Run(action, new() { OpenUrl = _ => { } }).Completed);
    }
    [Fact]
    public void Cancellation_before_and_during_admission_does_not_become_a_success_or_an_error()
    {
        var action = new StartProgramOperation { Target = "tool.exe" }; bool cancelled = true; int calls = 0;
        var host = new ActionFlowHost { OpenUrl = _ => { }, IsCancelled = () => cancelled, Launch = (_, _) => { calls++; cancelled = true; throw new OperationCanceledException(); } };
        Assert.True(ActionFlowRunner.Run(action, host).Cancelled); Assert.Equal(0, calls);
        cancelled = false; Assert.True(ActionFlowRunner.Run(action, host).Cancelled); Assert.Equal(1, calls);
    }
    [Theory]
    [InlineData(0)] [InlineData(1)] [InlineData(2)]
    public void Invalid_field_prevents_saving_without_overwriting_the_previous_file(int field)
    {
        var library = new ActionLibrary(FilePath); library.Save(new()); string saved = File.ReadAllText(FilePath);
        var body = new StartProgramOperation { Target = field == 0 ? "" : "tool", Arguments = field == 1 ? "bad\narg" : "", WorkingDirectory = field == 2 ? "bad\0dir" : "" };
        Assert.Throws<InvalidDataException>(() => library.Save(new() { Actions = [new() { Name = "invalid", Content = body }] })); Assert.Equal(saved, File.ReadAllText(FilePath));
    }
}
