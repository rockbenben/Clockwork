using System.IO;
using System.Text.Json;
using Clockwork.Core;

namespace Clockwork.Tests.Core;

public class ActionScheduledStepsTests
{
    internal static readonly DateTime Now = new(2026, 11, 12, 10, 0, 0);
    internal static (ActionDefinition Action, ActionProgramStep Block) Sample()
    {
        var read = ActionModules.Create("sys:getSelectedText"); read.Outputs["output"] = "query";
        var block = ActionModules.Create(ActionAppointment.StepsModule); block.Inputs["capture"].Value = "[\"query\"]";
        block.Inputs["inputParam"].Value = "raw";
        var open = ActionModules.Create("sys:openUrl"); open.Inputs["url"].Value = "$$https://example.com/{query}/{quicker_in_param}";
        block.Then.Add(open); block.Outputs["appointmentId"] = "receipt"; block.Outputs["isSuccess"] = "created";
        return (new() { Name = "Inline", Content = new ActionProgram
        {
            Variables = [new() { Name = "query", DefaultValue = "default" }, new() { Name = "receipt" },
                new() { Name = "created", Type = ActionValueType.Boolean }], Steps = [read, block],
        } }, block);
    }

    private static Reminder Create(ActionDefinition action, ActionLibraryDocument? catalog = null, string selection = "live")
    {
        Reminder? task = null;
        var result = new ActionRuntime().Run(action, new() { OpenUrl = _ => Assert.Fail("must not run the body at creation"), Now = () => Now,
            ReadSelectedText = (_, _) => new(true, selection), ScheduleAction = (request, _) =>
            { task = ActionAppointment.Prepare(request, catalog ?? new(), Now); return task.Id; } }, catalog);
        Assert.True(result.Completed, result.Events.LastOrDefault()?.Error); Assert.Equal(task!.Id, result.Variables["receipt"]);
        return task;
    }

    [Fact]
    public void Inline_body_and_selected_data_survive_save_reload_and_source_removal_without_running_early()
    {
        var (action, block) = Sample(); var document = new ActionLibraryDocument { Actions = [action] };
        var after = ActionModules.Create("sys:delay"); after.Inputs["delayMs"].Value = "0"; ((ActionProgram)action.Content).Steps.Add(after);
        var task = Create(action, document); var reference = task.LibraryAction!;
        Assert.Single(reference.CapturedVariables); Assert.Equal("live", reference.CapturedVariables["query"].GetString());
        Assert.Single(((ActionProgram)reference.Snapshot!.Content).Steps);
        block.Then.Clear(); document.Actions.Clear();
        var directory = Path.Combine(Path.GetTempPath(), "cw-inline-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(directory);
        try
        {
            var path = Path.Combine(directory, "settings.json"); ConfigStore.Write(new() { Reminders = [task] }, path);
            var plan = new ActionReminderPlan(ConfigStore.Read(path).Reminders.Single(), document); var opened = new List<string>();
            var result = new ActionRuntime().Run(plan.Action, new() { OpenUrl = opened.Add, InitialVariables = plan.InitialVariables }, plan.Document, plan.Reference.InputParameter);
            Assert.True(result.Completed); Assert.Equal("https://example.com/live/raw", Assert.Single(opened));
            Assert.Equal("", result.Variables["receipt"]); Assert.Equal(false, result.Variables["created"]);
        }
        finally { Directory.Delete(directory, true); }
    }

    [Fact]
    public void Captures_are_literal_data_and_override_defaults_before_dependent_defaults_initialize()
    {
        var (action, block) = Sample(); var task = Create(action, selection: "$= throw new Exception()");
        var body = (ActionProgram)task.LibraryAction!.Snapshot!.Content;
        body.Variables[0].DefaultValue = "$= int.Parse(\"bad\")";
        body.Variables.Add(new() { Name = "derived", DefaultValue = "$= {query} + \"!\"" });
        var plan = new ActionReminderPlan(task, new());
        var result = new ActionRuntime().Run(plan.Action, new() { OpenUrl = _ => { }, InitialVariables = plan.InitialVariables }, plan.Document);
        Assert.True(result.Completed, result.Events.LastOrDefault()?.Error); Assert.Equal("$= throw new Exception()!", result.Variables["derived"]);
    }

    [Fact]
    public void Nested_action_and_local_frames_do_not_inherit_the_private_roots_captured_values()
    {
        var localStop = ActionModules.Create("sys:stop"); localStop.Inputs["return"].Value = "$= {value}";
        var local = new ActionSubprogram { Name = "Local", Variables = [new() { Name = "value", DefaultValue = "local", IsOutput = true }], Steps = [localStop] };
        var childStop = ActionModules.Create("sys:stop"); childStop.Inputs["return"].Value = "$= {value}";
        var child = new ActionDefinition { Name = "Child", Content = new ActionProgram { Variables = [new() { Name = "value", DefaultValue = "child" }], Steps = [childStop] } };
        var callLocal = ActionModules.Create("sys:subprogram"); callLocal.SubprogramId = local.Id; callLocal.Outputs["output:value"] = "localResult";
        var callAction = ActionModules.Create("sys:runAction"); callAction.Inputs["actionId"].Value = child.Id; callAction.Outputs["output"] = "childResult";
        var root = new ActionDefinition { Name = "Root", Content = new ActionProgram { Variables = [new() { Name = "value" },
            new() { Name = "localResult" }, new() { Name = "childResult", Type = ActionValueType.Any }], Subprograms = [local], Steps = [callLocal, callAction] } };
        var result = new ActionRuntime().Run(root, new() { OpenUrl = _ => { }, InitialVariables = new Dictionary<string, object> { ["value"] = "captured" } }, new() { Actions = [root, child] });
        Assert.True(result.Completed); Assert.Equal("captured", result.Variables["value"]);
        Assert.Equal("local", result.Variables["localResult"]); Assert.Equal("child", result.Variables["childResult"]);
    }

    [Fact]
    public void Each_iteration_freezes_its_current_values_and_the_parent_continues_immediately()
    {
        var (action, block) = Sample(); var program = (ActionProgram)action.Content;
        program.Variables.Add(new() { Name = "index", Type = ActionValueType.Number });
        block.Inputs["capture"].Value = "[\"index\"]"; block.Inputs["afterMinutes"].Value = "$= {index} + 1";
        var repeat = ActionModules.Create("sys:repeat"); repeat.Inputs["count"].Value = "2"; repeat.Outputs["count"] = "index"; repeat.Then.Add(block);
        var after = ActionModules.Create("sys:openUrl"); after.Inputs["url"].Value = "https://example.com/after";
        program.Steps = [repeat, after]; var tasks = new List<Reminder>(); var opened = new List<string>();
        var result = new ActionRuntime().Run(action, new() { OpenUrl = opened.Add, Now = () => Now, Wait = _ => true,
            ScheduleAction = (request, _) => { var task = ActionAppointment.Prepare(request, new(), Now); tasks.Add(task); return task.Id; } });
        Assert.True(result.Completed); Assert.Equal("https://example.com/after", Assert.Single(opened));
        Assert.Equal(new[] { 0d, 1d }, tasks.Select(t => t.LibraryAction!.CapturedVariables["index"].GetDouble()));
        Assert.Equal(new[] { Now.AddMinutes(1), Now.AddMinutes(2) }, tasks.Select(t => t.ScheduledAt!.Value));
    }

    [Fact]
    public void Unsupported_or_unknown_capture_fails_without_submitting_and_obeys_failure_policy()
    {
        foreach (var capture in new[] { "[\"missing\"]", "[\"quicker_in_param\"]", "[42]", "[\"object\"]" })
        {
            var (action, block) = Sample(); var program = (ActionProgram)action.Content;
            program.Variables.Add(new() { Name = "object", Type = ActionValueType.Any, DefaultValue = "$= DateTime.Now" });
            block.Inputs["capture"].Value = capture; block.Inputs["stopIfFail"].Value = "false";
            var result = new ActionRuntime().Run(action, new() { OpenUrl = _ => { }, ReadSelectedText = (_, _) => new(true, "input"), Now = () => Now,
                ScheduleAction = (_, _) => throw new Exception("must not submit invalid data") });
            Assert.True(result.Completed); Assert.Equal(false, result.Variables["created"]); Assert.Equal("", result.Variables["receipt"]);
            Assert.Contains(result.Events, e => e.StepId == block.Id && !e.Success && !e.Error!.Contains("must not submit"));
        }
    }

    [Fact]
    public void Break_and_continue_cannot_cross_the_durable_body_boundary_but_its_own_loops_are_valid()
    {
        var (action, block) = Sample(); var repeat = ActionModules.Create("sys:repeat"); repeat.Then.Add(block);
        ((ActionProgram)action.Content).Steps = [repeat];
        foreach (var key in new[] { "sys:break", "sys:continue" })
        { block.Then = [ActionModules.Create(key)]; Assert.Throws<InvalidDataException>(() => ActionProgramValidator.Validate((ActionProgram)action.Content)); }
        var inner = ActionModules.Create("sys:repeat"); inner.Then.Add(ActionModules.Create("sys:break")); block.Then = [inner];
        ActionProgramValidator.Validate((ActionProgram)action.Content);
    }

    [Fact]
    public void Captured_collections_are_detached_json_data_and_invalid_clr_values_are_rejected()
    {
        var list = new List<object> { "$$literal", true, 2d, null! }; var map = new Dictionary<string, object> { ["items"] = list };
        var frozen = ActionCapturedValues.Freeze(map); list.Clear();
        var restored = Assert.IsType<Dictionary<string, object>>(ActionCapturedValues.Read(frozen));
        var items = Assert.IsType<List<object>>(restored["items"]); Assert.Equal(4, items.Count); Assert.Equal("$$literal", items[0]);
        items.Clear(); Assert.Equal(4, Assert.IsType<List<object>>(Assert.IsType<Dictionary<string, object>>(ActionCapturedValues.Read(frozen))["items"]).Count);
        Assert.Throws<InvalidDataException>(() => ActionCapturedValues.Freeze(double.NaN));
        var cycle = new List<object>(); cycle.Add(cycle); Assert.Throws<InvalidDataException>(() => ActionCapturedValues.Freeze(cycle));
        Assert.Throws<InvalidDataException>(() => ActionCapturedValues.Freeze(new object()));
        var reference = new ActionReminderReference { ActionId = "live", CapturedVariables = new() { ["value"] = JsonSerializer.SerializeToElement("x") } };
        Assert.Throws<InvalidDataException>(reference.Validate);
    }

    [Fact]
    public void Local_dependencies_freeze_with_the_body_while_public_definitions_remain_live_and_indexed()
    {
        var (action, block) = Sample();
        var open = ActionModules.Create("sys:openUrl"); open.Inputs["url"].Value = "https://example.com/local";
        var local = new ActionSubprogram { Name = "Local", Steps = [open] };
        var publicOpen = ActionModules.Create("sys:openUrl"); publicOpen.Inputs["url"].Value = "https://example.com/old";
        var shared = new ActionSubprogram { Name = "Shared", Steps = [publicOpen] };
        ((ActionProgram)action.Content).Subprograms.Add(local);
        var call = ActionModules.Create("sys:subprogram"); call.SubprogramId = local.Id;
        var callPublic = ActionModules.Create("sys:subprogram"); callPublic.SubprogramId = shared.Id; callPublic.SubprogramScope = ActionSubprogramScope.Public;
        block.Then = [call, callPublic]; var document = new ActionLibraryDocument { Actions = [action], PublicSubprograms = [shared] };
        var task = Create(action, document); document.Actions.Clear(); local.Steps.Clear(); publicOpen.Inputs["url"].Value = "https://example.com/new";
        var plan = new ActionReminderPlan(task, document); var opened = new List<string>();
        Assert.True(new ActionRuntime().Run(plan.Action, new() { OpenUrl = opened.Add, InitialVariables = plan.InitialVariables }, plan.Document).Completed);
        Assert.Equal(new[] { "https://example.com/local", "https://example.com/new" }, opened);
        Assert.Contains(new ActionReferenceIndex(document, [task]).ForSubprogram(shared.Id, ActionSubprogramScope.Public), r => r.Kind == ActionReferenceKind.Reminder);
    }

    [Theory]
    [InlineData(ActionSubprogramScope.Local)]
    [InlineData(ActionSubprogramScope.Public)]
    public void A_block_inside_a_subprogram_captures_that_frames_inputs_instead_of_its_callers(ActionSubprogramScope scope)
    {
        var (action, block) = Sample(); var program = (ActionProgram)action.Content;
        var declarations = ConfigStore.DeepClone(program.Variables); declarations[0].IsInput = true;
        var sub = new ActionSubprogram { Name = "Scheduling frame", Variables = declarations, Steps = [block] };
        var call = ActionModules.Create("sys:subprogram"); call.SubprogramId = sub.Id; call.SubprogramScope = scope;
        call.Inputs["input:query"] = new() { Value = "sub-input" };
        program.Steps = [call]; program.Variables[0].DefaultValue = "root";
        if (scope == ActionSubprogramScope.Local) program.Subprograms.Add(sub);
        var catalog = new ActionLibraryDocument { Actions = [action], PublicSubprograms = scope == ActionSubprogramScope.Public ? [sub] : [] };
        Reminder? task = null;
        var result = new ActionRuntime().Run(action, new() { OpenUrl = _ => Assert.Fail("not due"), Now = () => Now,
            ScheduleAction = (request, _) => { task = ActionAppointment.Prepare(request, catalog, Now); return task.Id; } }, catalog);
        Assert.True(result.Completed, result.Events.LastOrDefault()?.Error); Assert.Equal("root", result.Variables["query"]);
        Assert.Equal("sub-input", task!.LibraryAction!.CapturedVariables["query"].GetString());
        var plan = new ActionReminderPlan(task, catalog); var opened = new List<string>();
        Assert.True(new ActionRuntime().Run(plan.Action, new() { OpenUrl = opened.Add, InitialVariables = plan.InitialVariables }, plan.Document, plan.Reference.InputParameter).Completed);
        Assert.Equal("https://example.com/sub-input/raw", Assert.Single(opened));
    }
}
