using System.IO;
using Clockwork.Core;
using Clockwork.Services;

namespace Clockwork.Tests.Core;

public class ActionScriptStopOthersEntryTests : IDisposable
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(15);
    private const string Source = "string Main(){try{qk.Actions.StopOthers();return \"saved\";}catch(ActionApiException e){return e.Code.Value;}}";
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "cw-stop-others-entry-" + Guid.NewGuid().ToString("N"));
    private RunOrchestrator Runner() => new(() => new(), () => _directory, new AppDiagnostics(() => _directory));
    private ActionLibrary Library()
    {
        Directory.CreateDirectory(_directory); return new(Path.Combine(_directory, ActionLibrary.FileName));
    }
    public void Dispose() { if (Directory.Exists(_directory)) Directory.Delete(_directory, true); }

    [Theory]
    [InlineData(ActionEntrySource.Preview)]
    [InlineData(ActionEntrySource.Panel)]
    [InlineData(ActionEntrySource.Hotkey)]
    [InlineData(ActionEntrySource.Startup)]
    [InlineData(ActionEntrySource.Schedule)]
    [InlineData(ActionEntrySource.CommandLine)]
    public async Task Every_entry_uses_the_saved_catalog_and_existing_identity_survives_unsaved_source_edits(ActionEntrySource source)
    {
        var library = Library(); var action = ActionScriptTests.Script(Source);
        library.Save(new() { Actions = [action] });
        library = new(Path.Combine(_directory, ActionLibrary.FileName)); var runner = Runner(); runner.ActionCatalog = () => library.Document;
        var draft = library.Draft(); var modified = draft.Resolve(action.Id);
        modified.Name = "unsaved title edit"; ((ScriptOperation)modified.Content).Source = Source.Replace("\"saved\"", "\"edited saved\"");
        var result = await runner.RunLibraryAsync(modified, new() { OpenUrl = _ => { }, Invocation = new(source, "entry") }, document: draft).WaitAsync(Timeout);
        Assert.True(result.Completed, result.Failure?.Error); Assert.Equal("edited saved", result.ReturnValue);
        Assert.Equal(Source, ((ScriptOperation)library.Document.Resolve(action.Id).Content).Source);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_new_trial_definition_is_unsaved_even_if_the_draft_and_host_claim_its_id(bool hasCatalog)
    {
        var library = Library(); var saved = ActionScriptTests.Script("void Main(){}"); library.Save(new() { Actions = [saved] });
        var trial = ActionScriptTests.Script(Source); var draft = library.Draft(); draft.Actions.Add(trial);
        var runner = Runner(); if (hasCatalog) runner.ActionCatalog = () => library.Document;
        var result = await runner.RunLibraryAsync(trial, new() { OpenUrl = _ => { }, SavedActionIds = new HashSet<string> { trial.Id } }, document: draft).WaitAsync(Timeout);
        Assert.True(result.Completed, result.Failure?.Error); Assert.Equal("INVALID_ARGUMENT", result.ReturnValue);
        Assert.DoesNotContain(library.Document.Actions, value => value.Id == trial.Id);
    }

    [Fact]
    public async Task A_private_reminder_body_added_to_its_execution_catalog_is_not_a_saved_library_action()
    {
        var library = Library(); var saved = ActionScriptTests.Script("void Main(){}"); library.Save(new() { Actions = [saved] });
        var body = ActionScriptTests.Script(Source);
        var reminder = new Reminder { LibraryAction = new() { Snapshot = body } };
        var plan = new ActionReminderPlan(reminder, library.Document);
        Assert.Contains(plan.Document.Actions, action => action.Id == body.Id);
        var runner = Runner(); runner.ActionCatalog = () => library.Document;
        var result = await runner.RunLibraryAsync(plan.Action, new() { OpenUrl = _ => { } }, document: plan.Document).WaitAsync(Timeout);
        Assert.True(result.Completed, result.Failure?.Error); Assert.Equal("INVALID_ARGUMENT", result.ReturnValue);
    }

    [Fact]
    public async Task Identity_is_captured_at_admission_and_later_runs_observe_a_saved_deletion()
    {
        var library = Library(); var action = ActionScriptTests.Script(Source); library.Save(new() { Actions = [action] });
        var runner = Runner(); runner.ActionCatalog = () => library.Document;
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var pending = runner.RunLibraryAsync(action, new() { OpenUrl = _ => { } }, prepare: _ => release.Task, document: library.Document);
        try { library.Save(new()); }
        finally { release.TrySetResult(); }
        var result = await pending.WaitAsync(Timeout); Assert.True(result.Completed, result.Failure?.Error); Assert.Equal("saved", result.ReturnValue);
        result = await runner.RunLibraryAsync(action, new() { OpenUrl = _ => { } }, document: new() { Actions = [action] }).WaitAsync(Timeout);
        Assert.True(result.Completed, result.Failure?.Error); Assert.Equal("INVALID_ARGUMENT", result.ReturnValue);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Nested_draft_calls_use_saved_membership_instead_of_inheriting_the_parent_flag(bool childSaved)
    {
        var library = Library(); var child = ActionScriptTests.Script(Source); child.Name = "child";
        var parent = ActionScriptTests.Script("object Main()=>qk.Actions.Call(\"child\");");
        library.Save(new() { Actions = [childSaved ? child : parent] });
        var runner = Runner(); runner.ActionCatalog = () => library.Document;
        var result = await runner.RunLibraryAsync(parent, new() { OpenUrl = _ => { } }, document: new() { Actions = [parent, child] }).WaitAsync(Timeout);
        Assert.True(result.Completed, result.Failure?.Error); Assert.Equal(childSaved ? "saved" : "INVALID_ARGUMENT", result.ReturnValue);
    }
}
