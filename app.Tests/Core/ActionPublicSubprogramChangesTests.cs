using Clockwork.Core;

namespace Clockwork.Tests.Core;

public class ActionPublicSubprogramChangesTests
{
    internal static ActionLibraryDocument Document()
    {
        var assign = ActionModules.Create(ActionAssignment.Key); assign.Inputs["input"].Variable = "value"; assign.Outputs["output"] = "answer";
        var shared = new ActionSubprogram { Name = "Shared", Variables = [
            new() { Name = "value", Type = ActionValueType.Number, DefaultValue = "1", IsInput = true },
            new() { Name = "answer", Type = ActionValueType.Number, IsOutput = true }, new() { Name = "private", DefaultValue = "internal" }
        ], Steps = [assign] };
        ActionDefinition Caller(string name)
        {
            var call = Call(shared.Id); call.Inputs["input:value"] = new() { Value = "4" }; call.Outputs["output:answer"] = "result";
            return new() { Name = name, Content = new ActionProgram { Variables = [new() { Name = "result", Type = ActionValueType.Number }], Steps = [call] } };
        }
        return new() { PublicSubprograms = [shared], Actions = [Caller("Caller A"), Caller("Caller B")] };
    }
    internal static ActionProgramStep Call(string id)
    {
        var call = ActionModules.Create("sys:subprogram"); call.SubprogramId = id; call.SubprogramScope = ActionSubprogramScope.Public; return call;
    }
    [Theory]
    [InlineData("input-name")] [InlineData("output-name")] [InlineData("input-type")] [InlineData("output-type")]
    [InlineData("input-flag")] [InlineData("output-flag")] [InlineData("input-default")] [InlineData("sub-name")]
    public void Changed_public_boundary_reports_each_caller_once_without_rewriting_its_bindings(string edit)
    {
        var before = Document(); var after = ConfigStore.DeepClone(before); var sub = after.PublicSubprograms[0];
        switch (edit)
        {
            case "input-name": sub.Variables[0].Name = "renamed"; break;
            case "output-name": sub.Variables[1].Name = "renamed"; break;
            case "input-type": sub.Variables[0].Type = ActionValueType.Integer; break;
            case "output-type": sub.Variables[1].Type = ActionValueType.Text; break;
            case "input-flag": sub.Variables[0].IsInput = false; break;
            case "output-flag": sub.Variables[1].IsOutput = false; break;
            case "input-default": sub.Variables[0].DefaultValue = "$= throw new Exception(\"must not evaluate\")"; break;
            case "sub-name": sub.Name = "Renamed"; break;
        }
        var change = Assert.Single(ActionPublicSubprogramChanges.Find(before, after));
        Assert.Equal(sub.Id, change.Id); Assert.Equal(sub.Name, change.Name); Assert.Equal(2, change.References.Count);
        Assert.All(change.References, r => { Assert.Equal(ActionReferenceConfidence.Confirmed, r.Confidence); Assert.False(r.Indirect); });
        Assert.Equal(new[] { "Caller A", "Caller B" }, change.References.Select(r => r.SourceName));
        Assert.All(after.Actions, a => {
            var call = ((ActionProgram)a.Content).Steps[0]; Assert.Equal("4", call.Inputs["input:value"].Value); Assert.Equal("result", call.Outputs["output:answer"]);
        });
        Assert.Equal("value", before.PublicSubprograms[0].Variables[0].Name); Assert.Equal("1", before.PublicSubprograms[0].Variables[0].DefaultValue);
    }
    [Fact]
    public void Reordering_private_edits_body_edits_and_output_defaults_do_not_change_the_boundary()
    {
        var before = Document(); var after = ConfigStore.DeepClone(before); var sub = after.PublicSubprograms[0];
        sub.Variables.Reverse(); var local = sub.Variables.Single(v => v.Name == "private"); local.Name = "implementation"; local.Type = ActionValueType.Integer;
        sub.Variables.Single(v => v.IsOutput).DefaultValue = "42"; sub.Steps.Clear();
        Assert.Empty(ActionPublicSubprogramChanges.Find(before, after));
        sub.Variables.Single(v => v.IsInput).DefaultValue = "2"; Assert.Single(ActionPublicSubprogramChanges.Find(before, after));
        sub.Variables.Single(v => v.IsInput).DefaultValue = "1"; Assert.Empty(ActionPublicSubprogramChanges.Find(before, after));
    }
    [Fact]
    public void Table_schema_changes_are_reported_without_evaluating_column_expressions()
    {
        var before = Document(); before.PublicSubprograms[0].Variables[0].Type = ActionValueType.Table;
        before.PublicSubprograms[0].Variables[0].TableColumns = [new() { Name = "first" }];
        var after = ConfigStore.DeepClone(before); after.PublicSubprograms[0].Variables[0].TableColumns![0].Expression = "not evaluated";
        Assert.Single(ActionPublicSubprogramChanges.Find(before, after));
    }
    [Fact]
    public void Renamed_named_text_tool_retains_the_old_call_site_and_unknown_dynamic_calls_remain_uncertain()
    {
        var before = Document(); var input = ActionModules.Create(ActionUserInput.Key); input.Inputs["texttools"].Value = "Custom";
        input.Inputs["extraSettings"].Value = "texttool:Shared|operation=sp&spname=Shared";
        var dynamic = ActionModules.Create("sys:runAction"); dynamic.Inputs["actionId"].Value = "$= {target}";
        before.Actions.Add(new() { Name = "Named tool", Content = new ActionProgram { Steps = [input, dynamic] } });
        var after = ConfigStore.DeepClone(before); after.PublicSubprograms[0].Name = "New name";
        var change = Assert.Single(ActionPublicSubprogramChanges.Find(before, after));
        Assert.Contains(change.References, r => r.Location == input.Id && r.Confidence == ActionReferenceConfidence.Confirmed);
        Assert.Single(change.References, r => r.Location == dynamic.Id && r.Confidence == ActionReferenceConfidence.Dynamic);
        Assert.Equal("texttool:Shared|operation=sp&spname=Shared", ((ActionProgram)after.Actions[2].Content).Steps[0].Inputs["extraSettings"].Value);
    }
    [Fact]
    public void Public_callers_templates_private_reminders_and_before_only_calls_are_included()
    {
        var before = Document(); var target = before.PublicSubprograms[0];
        var nested = Call(target.Id); before.PublicSubprograms.Add(new() { Name = "Other shared", Steps = [nested] });
        var templateCall = Call(target.Id); before.Templates.Add(new() { Key = "search", Definition = new() { Name = "Template", Content = new ActionProgram { Steps = [templateCall] } } });
        var snapshotCall = Call(target.Id); var reminder = new Reminder { Message = "private reminder", LibraryAction = new() {
            Snapshot = new() { Name = "Snapshot", Content = new ActionProgram { Steps = [snapshotCall] } }
        } };
        var after = ConfigStore.DeepClone(before); after.PublicSubprograms[0].Variables[0].DefaultValue = "3";
        after.PublicSubprograms[1].Steps.Clear();
        var change = Assert.Single(ActionPublicSubprogramChanges.Find(before, after, [reminder]));
        foreach (var call in new[] { nested, templateCall, snapshotCall }) Assert.Contains(change.References, r => r.Location == call.Id && r.Confidence == ActionReferenceConfidence.Confirmed);
    }
    [Fact]
    public void Missing_output_reports_the_step_and_its_owning_public_subprogram()
    {
        var doc = Document();
        var shared = doc.PublicSubprograms.Single();
        shared.Variables.Single(v => v.IsOutput).IsOutput = false;
        var call = Call(shared.Id);
        call.Outputs["output:answer"] = "result";
        var owner = new ActionSubprogram { Name = "Outer", Variables = [new() { Name = "result" }], Steps = [call] };
        doc.PublicSubprograms.Add(owner);
        var error = Assert.Throws<System.IO.InvalidDataException>(() => ActionProgramValidator.ValidatePublicSubprograms(doc.PublicSubprograms));
        var diagnostic = Assert.IsType<ActionExpressionException>(ActionProgramValidator.Diagnostic(error));
        Assert.Equal(call.Id, diagnostic.StepId);
        Assert.Equal("output:answer", diagnostic.Field);
        Assert.Equal(owner.Id, diagnostic.SubprogramId);
        Assert.Equal(ActionSubprogramScope.Public, diagnostic.SubprogramScope);
    }

    [Fact]
    public void Repair_targets_the_stored_branch_and_never_overwrites_an_existing_binding()
    {
        var doc = Document();
        var target = doc.PublicSubprograms.Single();
        target.Variables[1].Name = "renamed";
        target.Variables.Add(new() { Name = "occupied", IsOutput = true });
        var body = (ActionProgram)doc.Actions[0].Content;
        var branch = ActionModules.Create("sys:if");
        var first = body.Steps[0];
        first.Outputs["output:occupied"] = "keep";
        var second = ConfigStore.DeepClone(first);
        second.Id = Guid.NewGuid().ToString();
        branch.Then.Add(first); branch.Else.Add(second); body.Steps = [branch];
        var template = new ActionDefinition { Name = "Template", Content = ConfigStore.DeepClone(body) };
        doc.Templates.Add(new() { Key = "custom.template", Definition = template });
        var destination = ConfigStore.DeepClone(doc);
        var repairs = new PublicCallRepairs(doc);
        var refs = new ActionReferenceIndex(doc).ForSubprogram(target.Id, ActionSubprogramScope.Public);
        var row = refs.Single(r => r.SourceActionId == template.Id && r.Location == second.Id);
        Assert.NotEqual(row.LocationLabel, refs.Single(r => r.SourceActionId == template.Id && r.Location == first.Id).LocationLabel);
        var (site, step, sub) = repairs.Resolve(row)!.Value;
        var missing = Assert.Single(MissingCallBinding.Find(step, sub));
        Assert.True(missing.Output);
        Assert.Equal(new[] { "renamed" }, missing.Replacements(step, sub));
        missing.Replace(step, sub, "occupied");
        Assert.Equal("keep", step.Outputs["output:occupied"]);
        Assert.Equal("result", step.Outputs["output:answer"]);
        missing.Replace(step, sub, "renamed");
        repairs.Edited.Add(site); repairs.CopyTo(destination);
        Assert.Equal("result", site.Locate(destination)!.Outputs["output:renamed"]);
        Assert.Equal("result", ((ActionProgram)destination.Actions[0].Content).Steps[0].Else[0].Outputs["output:answer"]);
        Assert.Equal("result", ((ActionProgram)destination.Templates[0].Definition.Content).Steps[0].Then[0].Outputs["output:answer"]);
        Assert.Null(repairs.Resolve(row with { PublicTargetId = "other" }));
        Assert.Null(repairs.Resolve(row with { Indirect = true }));
    }

    [Fact]
    public void New_deleted_and_unreferenced_definitions_do_not_fabricate_callers()
    {
        var before = Document(); var after = ConfigStore.DeepClone(before);
        after.PublicSubprograms.Add(new() { Name = "New" }); Assert.Empty(ActionPublicSubprogramChanges.Find(before, after));
        after.PublicSubprograms[0].Variables[0].DefaultValue = "2"; after.Actions.Clear(); before.Actions.Clear();
        Assert.Empty(Assert.Single(ActionPublicSubprogramChanges.Find(before, after)).References);
        after.PublicSubprograms.RemoveAt(0); Assert.Empty(ActionPublicSubprogramChanges.Find(before, after));
    }
}
