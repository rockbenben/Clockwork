using System.IO;
using Clockwork.Core;

namespace Clockwork.Tests.Core;

public class ActionReferenceTests
{
    [Theory]
    [InlineData("int Main() => 1;")]
    [InlineData("object Main() => qk.Actions.Call(\"target\");")]
    [InlineData("object Main() { var actions = qk.Actions; return actions.Call(qk.Context.Input!); }")]
    [InlineData("unfinished source")]
    public void Script_sources_keep_conservative_possible_references_without_execution(string source)
    {
        var target = Action("target"); var script = ActionScriptTests.Script(source);
        var shared = new ActionSubprogram { Name = "public" };
        var index = new ActionReferenceIndex(new() { Actions = [target, script], PublicSubprograms = [shared] });
        var reference = Assert.Single(index.ForAction(target.Id), r => r.Confidence == ActionReferenceConfidence.Dynamic);
        Assert.Equal(ActionReferenceKind.ActionCall, reference.Kind); Assert.Equal(ActionReferenceConfidence.Dynamic, reference.Confidence);
        Assert.Equal(script.Id, reference.SourceActionId); Assert.Equal(script.Name, reference.SourceName);
        Assert.Contains(index.ForSubprogram(shared.Id, ActionSubprogramScope.Public), r => r.SourceActionId == script.Id && r.Confidence == ActionReferenceConfidence.Dynamic);
    }

    [Fact]
    public void Private_reminder_scripts_remain_visible_as_possible_callers()
    {
        var target = Action("target"); var script = ActionScriptTests.Script("object Main() => qk.Actions.Call(\"target\");");
        var reminder = new Reminder { LibraryAction = new() { Snapshot = script } };
        var references = new ActionReferenceIndex(new() { Actions = [target] }, [reminder]).ForAction(target.Id);
        Assert.Contains(references, r => r.SourceActionId == script.Id && r.Confidence == ActionReferenceConfidence.Dynamic);
    }

    private static ActionProgramStep Sub(ActionSubprogram target, ActionSubprogramScope scope = ActionSubprogramScope.Public)
    { var step = ActionModules.Create("sys:subprogram"); step.SubprogramId = target.Id; step.SubprogramScope = scope; return step; }
    private static ActionProgramStep Run(string target, string operation = "StartAction")
    { var step = ActionModules.Create("sys:runAction"); step.Inputs["type"].Value = operation; step.Inputs["actionId"].Value = target; return step; }
    private static ActionDefinition Action(string name, params ActionProgramStep[] steps)
        => new() { Name = name, Content = new ActionProgram { Steps = steps.ToList() } };

    [Fact]
    public void References_include_locations_hotkeys_disabled_nested_calls_and_local_definitions()
    {
        var target = Action("target"); var call = Run(target.Id); call.Enabled = false;
        var branch = ActionModules.Create("sys:if"); branch.Else.Add(call);
        var caller = Action("caller", branch);
        var subCall = Run(target.Name); var local = new ActionSubprogram { Name = "local", Steps = [subCall] };
        ((ActionProgram)caller.Content).Subprograms.Add(local);
        var document = new ActionLibraryDocument { Actions = [target, caller],
            PanelLocations = [new() { ActionId = target.Id }], HotkeyTriggers = [new() { ActionId = target.Id, Hotkey = "Ctrl+F8" }] };
        var references = new ActionReferenceIndex(document).ForAction(target.Id);
        Assert.Equal(4, references.Count); Assert.All(references, r => Assert.Equal(ActionReferenceConfidence.Confirmed, r.Confidence));
        Assert.Contains(references, r => r.Location == call.Id && r.SourceActionId == caller.Id);
        Assert.Contains(references, r => r.Location == subCall.Id && r.SourceSubprogramId == local.Id);
        Assert.Contains(references, r => r.Kind == ActionReferenceKind.Panel); Assert.Contains(references, r => r.Kind == ActionReferenceKind.Hotkey);
    }

    [Fact]
    public void Indirect_users_follow_execution_edges_and_cycles_but_not_stop_or_count_commands()
    {
        var leaf = new ActionSubprogram { Name = "leaf" }; var middle = new ActionSubprogram { Name = "middle", Steps = [Sub(leaf)] };
        leaf.Steps.Add(Sub(middle));
        var target = Action("target", Sub(middle)); var caller = Action("caller", Run(target.Id)); var stopper = Action("stopper", Run(target.Id, "StopAction"));
        var document = new ActionLibraryDocument { Actions = [target, caller, stopper], PublicSubprograms = [leaf, middle] };
        var references = new ActionReferenceIndex(document).ForSubprogram(leaf.Id, ActionSubprogramScope.Public);
        Assert.Contains(references, r => r.SourceSubprogramId == middle.Id && !r.Indirect);
        Assert.Contains(references, r => r.SourceActionId == target.Id && r.Indirect);
        Assert.Contains(references, r => r.SourceActionId == caller.Id && r.Indirect);
        Assert.DoesNotContain(references, r => r.SourceActionId == stopper.Id);
    }

    [Fact]
    public void Scope_identity_is_explicit_and_ownership_alone_is_not_a_local_call_reference()
    {
        var local = new ActionSubprogram { Name = "same" }; var shared = new ActionSubprogram { Name = "same", Id = local.Id };
        var localCall = Sub(local, ActionSubprogramScope.Local); var publicCall = Sub(shared);
        var owner = Action("owner", localCall, publicCall); ((ActionProgram)owner.Content).Subprograms.Add(local);
        var document = new ActionLibraryDocument { Actions = [owner], PublicSubprograms = [shared] };
        var index = new ActionReferenceIndex(document);
        Assert.Equal(localCall.Id, Assert.Single(index.ForSubprogram(local.Id, ActionSubprogramScope.Local, owner.Id)).Location);
        Assert.Equal(publicCall.Id, Assert.Single(index.ForSubprogram(shared.Id, ActionSubprogramScope.Public)).Location);
        ((ActionProgram)owner.Content).Steps.Clear();
        Assert.Empty(new ActionReferenceIndex(document).ForSubprogram(local.Id, ActionSubprogramScope.Local, owner.Id));
    }

    [Fact]
    public void Dynamic_and_ambiguous_targets_are_reported_without_evaluating_expressions()
    {
        var directory = Path.Combine(Path.GetTempPath(), "cw-reference-" + Guid.NewGuid()); Directory.CreateDirectory(directory);
        try
        {
            var marker = Path.Combine(directory, "must-not-exist");
            var dynamic = Run("$= File.CreateText(" + System.Text.Json.JsonSerializer.Serialize(marker) + ").ToString()");
            var ambiguous = Run("duplicate"); var one = Action("duplicate"); var two = Action("duplicate"); var other = Action("other");
            var source = Action("source", dynamic, ambiguous);
            var document = new ActionLibraryDocument { Actions = [one, two, other, source] };
            var references = new ActionReferenceIndex(document).ForAction(one.Id);
            Assert.DoesNotContain(references, r => r.Confidence == ActionReferenceConfidence.Confirmed);
            Assert.Contains(references, r => r.Location == dynamic.Id && r.Confidence == ActionReferenceConfidence.Dynamic);
            Assert.Contains(references, r => r.Location == ambiguous.Id && r.Confidence == ActionReferenceConfidence.Ambiguous);
            Assert.DoesNotContain(new ActionReferenceIndex(document).ForAction(other.Id), r => r.Confidence == ActionReferenceConfidence.Ambiguous);
            Assert.False(File.Exists(marker));
        }
        finally { Directory.Delete(directory, true); }
    }

    [Fact]
    public void Id_precedence_and_default_operation_match_runtime_resolution()
    {
        var target = Action("target"); var misleading = Action(target.Id);
        var call = Run(target.Id); call.Inputs.Remove("type"); var source = Action("source", call);
        var document = new ActionLibraryDocument { Actions = [target, misleading, source] }; var index = new ActionReferenceIndex(document);
        Assert.Equal(call.Id, Assert.Single(index.ForAction(target.Id)).Location);
        Assert.Empty(index.ForAction(misleading.Id));
    }

    [Fact]
    public void One_index_uses_a_consistent_snapshot_of_entries_and_bodies()
    {
        var target = Action("target"); var source = Action("source", Run(target.Id));
        var trigger = new ActionHotkeyTrigger { ActionId = target.Id, Hotkey = "Ctrl+F8" };
        var document = new ActionLibraryDocument { Actions = [target, source], HotkeyTriggers = [trigger] };
        var index = new ActionReferenceIndex(document);
        ((ActionProgram)source.Content).Steps.Clear(); trigger.Hotkey = "Ctrl+F9";
        var before = index.ForAction(target.Id);
        Assert.Equal(2, before.Count); Assert.Contains(before, r => r.SourceName.EndsWith(" · Ctrl+F8", StringComparison.Ordinal));
        var after = new ActionReferenceIndex(document).ForAction(target.Id);
        Assert.EndsWith(" · Ctrl+F9", Assert.Single(after).SourceName);
    }
}
