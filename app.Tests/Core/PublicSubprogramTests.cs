using System.IO;
using Clockwork.Core;

namespace Clockwork.Tests.Core;

public class PublicSubprogramTests
{
    private static ActionProgramStep Call(ActionSubprogram sub, ActionSubprogramScope scope = ActionSubprogramScope.Public)
    {
        var step = ActionModules.Create("sys:subprogram"); step.SubprogramId = sub.Id; step.SubprogramScope = scope; return step;
    }

    private static ActionSubprogram Shared(double factor = 2)
    {
        var repeat = ActionModules.Create("sys:repeat"); repeat.Inputs["startIndex"].Value = "$= {input} * " + factor;
        repeat.Inputs["repeatDelayMs"].Value = "0"; repeat.Outputs["count"] = "answer";
        return new() { Name = "shared", Variables = [new() { Name = "input", Type = ActionValueType.Number, DefaultValue = "3", IsInput = true },
            new() { Name = "answer", Type = ActionValueType.Number, IsOutput = true }], Steps = [repeat] };
    }

    private static ActionDefinition Caller(ActionSubprogram sub, string input)
    {
        var call = Call(sub); call.Inputs["input:input"] = new() { Value = input }; call.Outputs["output:answer"] = "answer";
        return new() { Name = "caller", Content = new ActionProgram { Variables = [new() { Name = "answer", Type = ActionValueType.Number }], Steps = [call] } };
    }

    [Fact]
    public void Public_definitions_are_shared_by_actions_but_each_call_has_its_own_frame()
    {
        var sub = Shared(); var one = Caller(sub, "2"); var two = Caller(sub, "5"); two.Name = "other";
        var document = new ActionLibraryDocument { Actions = [one, two], PublicSubprograms = [sub] };
        document.Validate(); var runtime = new ActionRuntime();
        Assert.Equal(4d, runtime.Run(one, new() { OpenUrl = _ => { } }, document).Variables["answer"]);
        Assert.Equal(10d, runtime.Run(two, new() { OpenUrl = _ => { } }, document).Variables["answer"]);
        ((ActionProgram)one.Content).Steps[0].Inputs.Remove("input:input");
        Assert.Equal(6d, runtime.Run(one, new() { OpenUrl = _ => { } }, document).Variables["answer"]);
        sub.Steps[0].Inputs["startIndex"].Value = "$= {input} * 3";
        Assert.Equal(15d, runtime.Run(two, new() { OpenUrl = _ => { } }, document).Variables["answer"]);
    }

    [Fact]
    public void Local_and_public_definitions_with_the_same_identity_are_resolved_by_scope()
    {
        var local = Shared(10); var shared = Shared(20); shared.Id = local.Id;
        var localCall = Call(local, ActionSubprogramScope.Local); localCall.Outputs["output:answer"] = "local";
        var publicCall = Call(shared); publicCall.Outputs["output:answer"] = "public";
        var action = new ActionDefinition { Name = "scopes", Content = new ActionProgram
            { Variables = [new() { Name = "local", Type = ActionValueType.Number }, new() { Name = "public", Type = ActionValueType.Number }],
              Subprograms = [local], Steps = [localCall, publicCall] } };
        var document = new ActionLibraryDocument { Actions = [action], PublicSubprograms = [shared] }; document.Validate();
        var result = new ActionRuntime().Run(action, new() { OpenUrl = _ => { } }, document);
        Assert.True(result.Completed); Assert.Equal(30d, result.Variables["local"]); Assert.Equal(60d, result.Variables["public"]);
        Assert.Contains(result.Events, e => e.SubprogramScope == ActionSubprogramScope.Local);
        Assert.Contains(result.Events, e => e.SubprogramScope == ActionSubprogramScope.Public);
    }

    [Fact]
    public void Public_subprograms_cannot_resolve_the_callers_private_definitions()
    {
        var local = Shared(); var shared = new ActionSubprogram { Name = "invalid dependency", Steps = [Call(local, ActionSubprogramScope.Local)] };
        var action = new ActionDefinition { Name = "caller", Content = new ActionProgram { Subprograms = [local], Steps = [Call(shared)] } };
        var document = new ActionLibraryDocument { Actions = [action], PublicSubprograms = [shared] };
        Assert.Throws<InvalidDataException>(() => document.Validate());
        var result = new ActionRuntime().Run(action, new() { OpenUrl = _ => Assert.Fail("invalid dependency must not execute") }, document);
        Assert.False(result.Completed);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Public_return_and_force_stop_preserve_the_current_action_boundary(bool force)
    {
        var stop = ActionModules.Create("sys:stop"); stop.Inputs["method"].Value = force ? "forcestop" : "default";
        var inner = new ActionSubprogram { Name = "inner", Steps = [stop] };
        var outer = new ActionSubprogram { Name = "outer", Steps = [Call(inner)] };
        var open = ActionModules.Create("sys:openUrl"); open.Inputs["url"].Value = "https://example.com/after";
        var action = new ActionDefinition { Name = "caller", Content = new ActionProgram { Steps = [Call(outer), open] } };
        var opened = new List<string>();
        var result = new ActionRuntime().Run(action, new() { OpenUrl = opened.Add }, new() { PublicSubprograms = [inner, outer] });
        Assert.True(result.Completed); Assert.Equal(force, result.ForceStopped); Assert.Equal(force ? 0 : 1, opened.Count);
        Assert.Contains(result.Events, e => e.SubprogramId == inner.Id && e.SubprogramScope == ActionSubprogramScope.Public);
    }

    [Fact]
    public void Public_expression_errors_keep_scope_and_unrelated_unfinished_definitions_do_not_run()
    {
        var shared = Shared(); shared.Variables[0].DefaultValue = "$= int.Parse(\"invalid\")";
        var action = Caller(shared, "2"); ((ActionProgram)action.Content).Steps[0].Inputs.Remove("input:input");
        var document = new ActionLibraryDocument { PublicSubprograms = [shared] };
        var result = new ActionRuntime().Run(action, new() { OpenUrl = _ => { } }, document);
        var error = Assert.IsType<ActionExpressionException>(result.Events.Last().ExpressionError);
        Assert.Equal(shared.Id, error.SubprogramId); Assert.Equal(ActionSubprogramScope.Public, error.SubprogramScope);
        Assert.Equal(action.Id, error.ActionId);
        shared.Steps.Add(new() { Module = "not-implemented" });
        var simple = new ActionDefinition { Name = "unrelated", Content = new UrlOperation { Url = "https://example.com" } };
        Assert.True(new ActionRuntime().Run(simple, new() { OpenUrl = _ => { } }, document).Completed);
        Assert.Throws<InvalidDataException>(() => document.Validate());
    }

    [Fact]
    public async Task In_flight_calls_use_their_catalog_snapshot_and_later_runs_see_edits()
    {
        using var ready = new ManualResetEventSlim(); using var release = new ManualResetEventSlim();
        var shared = Shared(); var action = Caller(shared, "4");
        ((ActionProgram)action.Content).Steps.Insert(0, ActionModules.Create("sys:getSelectedText"));
        var document = new ActionLibraryDocument { PublicSubprograms = [shared] }; var runtime = new ActionRuntime();
        var running = runtime.RunAsync(action, new() { OpenUrl = _ => { }, ReadSelectedText = (_, _) =>
            { ready.Set(); Assert.True(release.Wait(TimeSpan.FromSeconds(10))); return new(true, "text"); } }, document);
        try
        {
            Assert.True(ready.Wait(TimeSpan.FromSeconds(10))); shared.Steps[0].Inputs["startIndex"].Value = "$= {input} * 3";
            release.Set(); Assert.Equal(8d, (await running.WaitAsync(TimeSpan.FromSeconds(10))).Variables["answer"]);
            Assert.Equal(12d, runtime.Run(action, new() { OpenUrl = _ => { }, ReadSelectedText = (_, _) => new(true, "text") }, document).Variables["answer"]);
        }
        finally { release.Set(); runtime.CancelAll(); }
    }

    [Fact]
    public void Promotion_rewrites_owned_calls_and_rejects_private_dependencies_without_mutation()
    {
        var source = Shared(); var self = Call(source, ActionSubprogramScope.Local); source.Steps.Add(self);
        var call = Call(source, ActionSubprogramScope.Local);
        var owner = new ActionProgram { Subprograms = [source], Steps = [call] }; var shared = new List<ActionSubprogram>();
        ActionSubprogramTransfers.PromoteToPublic(owner, source, shared);
        Assert.Empty(owner.Subprograms); Assert.Equal(source.Id, Assert.Single(shared).Id);
        Assert.Equal(ActionSubprogramScope.Public, call.SubprogramScope);
        Assert.Equal(ActionSubprogramScope.Public, shared[0].Steps.Last().SubprogramScope);
        Assert.Equal(ActionSubprogramScope.Local, self.SubprogramScope);
        var dependency = Shared(); var dependent = Shared(); dependent.Steps.Add(Call(dependency, ActionSubprogramScope.Local));
        owner = new() { Subprograms = [dependency, dependent], Steps = [Call(dependent, ActionSubprogramScope.Local)] }; shared = [];
        Assert.Throws<InvalidOperationException>(() => ActionSubprogramTransfers.PromoteToPublic(owner, dependent, shared));
        Assert.Empty(shared); Assert.Equal(2, owner.Subprograms.Count); Assert.Equal(ActionSubprogramScope.Local, owner.Steps[0].SubprogramScope);
    }

    [Fact]
    public void Copying_to_local_redirects_self_calls_and_preserves_other_public_dependencies()
    {
        var dependency = Shared(); var source = Shared(); source.Steps = [Call(source), Call(dependency)];
        var owner = new ActionProgram(); var copy = ActionSubprogramTransfers.CopyToLocal(source, owner);
        Assert.NotEqual(source.Id, copy.Id); Assert.NotEqual(source.Steps[0].Id, copy.Steps[0].Id);
        Assert.Equal(copy.Id, copy.Steps[0].SubprogramId); Assert.Equal(ActionSubprogramScope.Local, copy.Steps[0].SubprogramScope);
        Assert.Equal(dependency.Id, copy.Steps[1].SubprogramId); Assert.Equal(ActionSubprogramScope.Public, copy.Steps[1].SubprogramScope);
        copy.Variables[0].Name = "changed"; Assert.Equal("input", source.Variables[0].Name);
        Assert.Equal(ActionSubprogramScope.Public, source.Steps[0].SubprogramScope);
    }

    [Fact]
    public void Persistence_roundtrips_shared_definitions_and_explicit_call_scopes()
    {
        var directory = Path.Combine(Path.GetTempPath(), "cw-public-" + Guid.NewGuid()); Directory.CreateDirectory(directory);
        try
        {
            var shared = Shared(); var action = Caller(shared, "2");
            var library = new ActionLibrary(Path.Combine(directory, ActionLibrary.FileName));
            var draft = library.Draft(); draft.Actions.Add(action); draft.PublicSubprograms.Add(shared); library.Save(draft);
            var loaded = new ActionLibrary(Path.Combine(directory, ActionLibrary.FileName)).Document;
            Assert.Equal(shared.Id, loaded.PublicSubprograms[0].Id);
            Assert.Equal(ActionSubprogramScope.Public, ((ActionProgram)loaded.Actions[0].Content).Steps[0].SubprogramScope);
            Assert.Equal(4d, new ActionRuntime().Run(loaded.Actions[0], new() { OpenUrl = _ => { } }, loaded).Variables["answer"]);
        }
        finally { Directory.Delete(directory, true); }
    }
}
