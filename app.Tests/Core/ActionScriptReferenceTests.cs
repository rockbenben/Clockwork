using Clockwork.Core;

namespace Clockwork.Tests.Core;

public class ActionScriptReferenceTests
{
    private static ActionDefinition Target(string id, string name) => new() { Id = id, Name = name, Content = new ActionProgram() };
    private static ActionDefinition Script(string source) => ActionScriptTests.Script(source);
    private static IEnumerable<ActionReference> Confirmed(ActionReferenceIndex index, string id) => index.ForAction(id).Where(r => r.Confidence == ActionReferenceConfidence.Confirmed);

    [Theory] [InlineData("Call")] [InlineData("Info")] [InlineData("GetRunningCount")] [InlineData("Stop")] [InlineData("ShowContextMenu")]
    public void Bound_constant_action_targets_are_confirmed_with_member_and_original_point(string member)
    {
        var target = Target("target-id", "target"); var source = Script("public static object Main(){\n    return qk.Actions." + member + "(action:\"target\");\n}");
        if (member is "Stop" or "ShowContextMenu") source.Content = new ScriptOperation { Source = "public static void Main(){\n    qk.Actions." + member + "(action:\"target\");\n}" };
        var index = new ActionReferenceIndex(new() { Actions = [source, target] }); var reference = Assert.Single(Confirmed(index, target.Id));
        Assert.Equal(source.Id, reference.SourceActionId); Assert.Equal(ActionReferenceKind.ActionCall, reference.Kind); Assert.Contains("Actions." + member, reference.Location); Assert.EndsWith(member is "Stop" or "ShowContextMenu" ? "2:5" : "2:12", reference.Location);
        Assert.Contains(index.ForAction(target.Id), r => r.Confidence == ActionReferenceConfidence.Dynamic);
    }

    [Fact]
    public void Aliases_constant_concatenation_named_arguments_and_access_modifiers_use_actual_binding()
    {
        var source = Script("public static object Main(){const string target=\"tar\"+\"get\";var actions=qk.Actions;return actions.Call(input:\"raw\",action:target);}"); var target = Target("id", "target");
        Assert.Single(Confirmed(new(new() { Actions = [source, target] }), target.Id));
    }

    [Fact]
    public void Action_id_precedes_another_actions_matching_name()
    {
        var first = Target("needle", "first"); var other = Target("other", "needle"); var source = Script("object Main()=>qk.Actions.Call(\"needle\");");
        var index = new ActionReferenceIndex(new() { Actions = [source, first, other] }); Assert.Single(Confirmed(index, first.Id)); Assert.Empty(Confirmed(index, other.Id));
    }

    [Fact]
    public void Ambiguous_action_names_only_mark_their_actual_candidates()
    {
        var first = Target("a", "duplicate"); var second = Target("b", "duplicate"); var unrelated = Target("c", "other"); var source = Script("object Main()=>qk.Actions.Call(\"duplicate\");");
        var index = new ActionReferenceIndex(new() { Actions = [source, first, second, unrelated] });
        foreach (var target in new[] { first, second }) { Assert.Empty(Confirmed(index, target.Id)); Assert.Contains(index.ForAction(target.Id), r => r.Confidence == ActionReferenceConfidence.Ambiguous && r.SourceActionId == source.Id); }
        Assert.DoesNotContain(index.ForAction(unrelated.Id), r => r.Confidence == ActionReferenceConfidence.Ambiguous);
    }

    [Fact]
    public void Public_subprogram_id_precedence_and_ambiguous_names_match_runtime_rules()
    {
        var first = new ActionSubprogram { Id = "needle", Name = "duplicate" }; var second = new ActionSubprogram { Id = "second", Name = "needle" }; var third = new ActionSubprogram { Id = "third", Name = "duplicate" };
        var byId = Script("object Main()=>qk.Actions.CallSubprogram(name:\"needle\");"); var ambiguous = Script("object Main()=>qk.Actions.CallSubprogram(\"duplicate\");");
        var index = new ActionReferenceIndex(new() { Actions = [byId, ambiguous], PublicSubprograms = [first, second, third] });
        Assert.Contains(index.ForSubprogram(first.Id, ActionSubprogramScope.Public), r => r.SourceActionId == byId.Id && r.Kind == ActionReferenceKind.SubprogramCall && r.Confidence == ActionReferenceConfidence.Confirmed);
        Assert.DoesNotContain(index.ForSubprogram(second.Id, ActionSubprogramScope.Public), r => r.Confidence is ActionReferenceConfidence.Confirmed or ActionReferenceConfidence.Ambiguous);
        foreach (var sub in new[] { first, third }) Assert.Contains(index.ForSubprogram(sub.Id, ActionSubprogramScope.Public), r => r.SourceActionId == ambiguous.Id && r.Confidence == ActionReferenceConfidence.Ambiguous);
    }

    [Theory]
    [InlineData("void Main(){ /* qk.Actions.Call(\"target\"); */ }")]
    [InlineData("string Main()=>\"qk.Actions.Call(\\\"target\\\")\";")]
    [InlineData("object Main(string target)=>qk.Actions.Call(target);")]
    [InlineData("object Main(){dynamic actions=qk.Actions;return actions.Call(\"target\");}")]
    [InlineData("object Main(){Func<string,string?,object?> call=qk.Actions.Call;return call(\"target\",null);}")]
    [InlineData("object Main(){System.Linq.Expressions.Expression<Func<object?>> tree=()=>qk.Actions.Call(\"target\");return tree;}")]
    [InlineData("string Main()=>nameof(qk.Actions.Call);")]
    [InlineData("object Main()=>qk.Actions.Call(123);")]
    [InlineData("unfinished source")]
    public void Data_unresolved_or_invalid_calls_do_not_claim_a_certain_dependency(string code)
    {
        var source = Script(code); var target = Target("id", "target"); var index = new ActionReferenceIndex(new() { Actions = [source, target] });
        Assert.Empty(Confirmed(index, target.Id)); Assert.Contains(index.ForAction(target.Id), r => r.SourceActionId == source.Id && r.Confidence == ActionReferenceConfidence.Dynamic);
    }

    [Fact]
    public void Valid_bound_declarations_in_an_unfinished_draft_can_still_be_indexed()
    {
        var source = Script("object Main(){MissingType unrelated;return qk.Actions.Call(\"target\");}"); var target = Target("id", "target");
        Assert.Single(Confirmed(new(new() { Actions = [source, target] }), target.Id));
    }

    [Theory] [InlineData("GetRunningCount")] [InlineData("ShowContextMenu")]
    public void Null_or_omitted_optional_targets_bind_to_the_invocations_owner(string member)
    {
        var source = Script("void Main(){qk.Actions." + member + "();qk.Actions." + member + "(action:null);}"); var other = Target("other", "other"); var index = new ActionReferenceIndex(new() { Actions = [source, other] });
        Assert.Equal(2, Confirmed(index, source.Id).Count()); Assert.Empty(Confirmed(index, other.Id));
    }

    [Theory] [InlineData("Call", true)] [InlineData("Info", false)] [InlineData("GetRunningCount", false)] [InlineData("Stop", false)] [InlineData("ShowContextMenu", false)]
    public void Only_execution_calls_follow_the_targets_public_subprogram_dependencies(string member, bool follows)
    {
        var sub = new ActionSubprogram { Id = "public", Name = "public" }; var call = ActionModules.Create("sys:subprogram"); call.SubprogramId = sub.Id; call.SubprogramScope = ActionSubprogramScope.Public;
        var target = Target("id", "target"); ((ActionProgram)target.Content).Steps.Add(call); var source = Script("void Main(){qk.Actions." + member + "(\"target\");}");
        var document = new ActionLibraryDocument { Actions = [source, target], PublicSubprograms = [sub] }; document.PanelLocations.Add(new() { ActionId = source.Id });
        var references = new ActionReferenceIndex(document).ForSubprogram(sub.Id, ActionSubprogramScope.Public);
        Assert.Equal(follows, references.Any(r => r.SourceActionId == source.Id && r.Indirect && r.Confidence == ActionReferenceConfidence.Confirmed));
        Assert.Equal(follows, references.Any(r => r.Kind == ActionReferenceKind.Panel && r.Indirect && r.Confidence == ActionReferenceConfidence.Confirmed));
    }

    [Theory] [InlineData(false)] [InlineData(true)]
    public void Template_and_private_reminder_sources_keep_confirmed_and_possible_references(bool template)
    {
        var source = Script("object Main()=>qk.Actions.Call(\"target\");"); var target = Target("id", "target"); var document = new ActionLibraryDocument { Actions = [target] };
        Reminder[] reminders = template ? [] : [new() { LibraryAction = new() { Snapshot = source } }]; if (template) document.Templates.Add(new() { Definition = source });
        var references = new ActionReferenceIndex(document, reminders).ForAction(target.Id);
        Assert.Contains(references, r => r.SourceActionId == source.Id && r.Confidence == ActionReferenceConfidence.Confirmed); Assert.Contains(references, r => r.SourceActionId == source.Id && r.Confidence == ActionReferenceConfidence.Dynamic);
    }

    [Fact]
    public void Rebuilding_the_index_after_a_source_edit_replaces_only_the_confirmed_targets()
    {
        var first = Target("first", "first"); var second = Target("second", "second"); var source = Script("object Main()=>qk.Actions.Call(\"first\");");
        var document = new ActionLibraryDocument { Actions = [source, first, second] }; var old = new ActionReferenceIndex(document); Assert.Single(Confirmed(old, first.Id));
        ((ScriptOperation)source.Content).Source = "object Main()=>qk.Actions.Call(\"second\");";
        var current = new ActionReferenceIndex(document); Assert.Empty(Confirmed(current, first.Id)); Assert.Single(Confirmed(current, second.Id)); Assert.Single(Confirmed(old, first.Id));
        Assert.Contains(current.ForAction(first.Id), r => r.Confidence == ActionReferenceConfidence.Dynamic);
    }

    [Fact]
    public void Reference_analysis_never_executes_main_or_helper_side_effects()
    {
        string key = "cw-reference-analysis-" + Guid.NewGuid().ToString("N");
        try
        {
            var source = Script("void Main(){AppDomain.CurrentDomain.SetData(\"" + key + "\",\"executed\");qk.Actions.Call(\"target\");}"); var target = Target("id", "target");
            Assert.Single(Confirmed(new(new() { Actions = [source, target] }), target.Id)); Assert.Null(AppDomain.CurrentDomain.GetData(key));
        }
        finally { AppDomain.CurrentDomain.SetData(key, null); }
    }
}
