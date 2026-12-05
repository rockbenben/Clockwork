using System.IO;
using Clockwork.Core;

namespace Clockwork.Tests.Core;

public class ActionAppointmentTests
{
    private static readonly DateTime Now = new(2026, 11, 12, 10, 0, 0);
    internal static (ActionLibraryDocument Document, ActionDefinition Caller, ActionDefinition Target) Sample()
    {
        var target = new ActionDefinition { Name = "Target", Content = new UrlOperation { Url = "https://example.com/original" } };
        var schedule = ActionModules.Create(ActionAppointment.Module); schedule.Inputs["actionId"].Value = target.Id;
        schedule.Outputs = new() { ["appointmentId"] = "appointment", ["isSuccess"] = "scheduled" };
        var caller = new ActionDefinition { Name = "Caller", Content = new ActionProgram { Variables = [new() { Name = "appointment" },
            new() { Name = "scheduled", Type = ActionValueType.Boolean, DefaultValue = "false" }], Steps = [schedule] } };
        return (new() { Actions = [caller, target] }, caller, target);
    }

    [Fact]
    public void Time_modes_are_local_future_values_with_explicit_integer_and_range_rules()
    {
        Assert.Equal(Now.AddMinutes(3), ActionAppointment.DueAt("after", 3, "ignored", Now));
        Assert.Equal(Now.AddMinutes(2), ActionAppointment.DueAt("at", 0, "2026-11-12 10:02", Now));
        Assert.Equal(Now.AddSeconds(1), ActionAppointment.DueAt("at", 0, "2026-11-12 10:00:01", Now));
        foreach (double invalid in new[] { 0, -1, 1.5, 10081, double.NaN, double.PositiveInfinity })
            Assert.Throws<InvalidDataException>(() => ActionAppointment.DueAt("after", invalid, "", Now));
        foreach (var invalid in new[] { "", "2026-11-12 10:00", "2026-11-11 10:00", "2026-11-12T11:00:00Z" })
            Assert.Throws<InvalidDataException>(() => ActionAppointment.DueAt("at", 0, invalid, Now));
        Assert.Throws<InvalidDataException>(() => ActionAppointment.DueAt("unknown", 1, "", Now));
    }

    [Fact]
    public void Loop_inputs_are_evaluated_per_appointment_and_both_outputs_are_bound()
    {
        var (document, caller, _) = Sample(); var program = (ActionProgram)caller.Content;
        program.Variables.Add(new() { Name = "index", Type = ActionValueType.Number, DefaultValue = "0" });
        var schedule = program.Steps[0]; schedule.Inputs["afterMinutes"].Value = "$= {index} + 1";
        schedule.Inputs["inputParam"].Value = "$$raw={index}";
        var repeat = ActionModules.Create("sys:repeat"); repeat.Inputs["count"].Value = "2"; repeat.Outputs["count"] = "index";
        repeat.Then.Add(schedule); program.Steps = [repeat]; var requests = new List<ActionAppointmentRequest>();
        var result = new ActionRuntime().Run(caller, new() { OpenUrl = _ => Assert.Fail("not due"), Now = () => Now, Wait = _ => true,
            ScheduleAction = (request, _) => { requests.Add(request); return "task-" + requests.Count; } }, document);
        Assert.True(result.Completed); Assert.Equal(new[] { Now.AddMinutes(1), Now.AddMinutes(2) }, requests.Select(r => r.DueAt));
        Assert.Equal(new[] { "raw=0", "raw=1" }, requests.Select(r => r.InputParameter));
        Assert.Equal("task-2", result.Variables["appointment"]); Assert.Equal(true, result.Variables["scheduled"]);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Save_failure_has_no_success_receipt_and_obeys_step_failure_policy(bool stop)
    {
        var (document, caller, _) = Sample(); var program = (ActionProgram)caller.Content;
        program.Steps[0].Inputs["stopIfFail"].Value = stop.ToString();
        var open = ActionModules.Create("sys:openUrl"); open.Inputs["url"].Value = "https://example.com/after"; program.Steps.Add(open);
        int effects = 0;
        var result = new ActionRuntime().Run(caller, new() { OpenUrl = _ => effects++, Now = () => Now,
            ScheduleAction = (_, _) => throw new IOException("disk full") }, document);
        Assert.Equal(!stop, result.Completed); Assert.Equal(stop ? 0 : 1, effects);
        Assert.Equal(false, result.Variables["scheduled"]); Assert.Equal("", result.Variables["appointment"]);
        Assert.Contains(result.Events, e => !e.Success && e.Error == "disk full");
    }

    [Fact]
    public void Expressions_keep_the_schedule_or_delay_field_and_step_location()
    {
        var (document, caller, _) = Sample(); var schedule = ((ActionProgram)caller.Content).Steps[0];
        schedule.Inputs["afterMinutes"].Value = "$= 1.5";
        var result = new ActionRuntime().Run(caller, new() { OpenUrl = _ => { }, Now = () => Now }, document);
        var failure = Assert.Single(result.Events).ExpressionError!; Assert.NotNull(failure);
        Assert.Equal(schedule.Id, failure.StepId); Assert.Equal("afterMinutes", failure.Field);
        var delay = ActionModules.Create("sys:delay"); delay.Inputs["delayMs"].Value = "$= 1.5";
        caller.Content = new ActionProgram { Steps = [delay] };
        result = new ActionRuntime().Run(caller, new() { OpenUrl = _ => { } }, document);
        Assert.Equal(delay.Id, Assert.Single(result.Events).ExpressionError!.StepId);
        Assert.Equal("delayMs", result.Events[0].ExpressionError!.Field);
    }

    [Fact]
    public void Delay_is_an_in_session_wait_and_cancellation_prevents_the_following_side_effect()
    {
        var delay = ActionModules.Create("sys:delay"); delay.Inputs["delayMs"].Value = "$= 40 + 2";
        var open = ActionModules.Create("sys:openUrl"); open.Inputs["url"].Value = "https://example.com";
        bool stopped = false; var waits = new List<int>();
        var result = ActionFlowRunner.Run(new ActionProgram { Steps = [delay, open] }, new()
        {
            OpenUrl = _ => Assert.Fail("cancelled wait"), IsCancelled = () => stopped,
            Wait = ms => { waits.Add(ms); stopped = true; return false; },
            ScheduleAction = (_, _) => throw new Exception("a delay must not create a durable task"),
        });
        Assert.True(result.Cancelled); Assert.Equal(new[] { 42 }, waits);
    }

    [Fact]
    public void Reference_and_snapshot_reload_have_different_definition_and_deletion_dependencies()
    {
        var (document, _, target) = Sample();
        var reference = ActionAppointment.Prepare(new(target, "raw", Now.AddMinutes(1), false, AfterDelayMs: 150), document, Now);
        var snapshot = ActionAppointment.Prepare(new(target, "raw", Now.AddMinutes(1), true), document, Now);
        Assert.Equal(target.Id, reference.LibraryAction!.ActionId); Assert.Equal("", snapshot.LibraryAction!.ActionId);
        Assert.NotEqual(target.Id, snapshot.LibraryAction.Snapshot!.Id);
        ((UrlOperation)target.Content).Url = "https://example.com/new";
        var shared = new ActionReminderPlan(ConfigStore.DeepClone(reference), document);
        Assert.Equal("https://example.com/new", ((UrlOperation)shared.Action.Content).Url);
        Assert.Equal(150, shared.Reference.AfterDelayMs);
        Assert.Equal(0, snapshot.LibraryAction.AfterDelayMs);
        document.Actions.Remove(target);
        Assert.Throws<InvalidOperationException>(() => new ActionReminderPlan(reference, document));
        var restored = ConfigStore.DeepClone(snapshot); var plan = new ActionReminderPlan(restored, document);
        var opened = new List<string>(); Assert.True(new ActionRuntime().Run(plan.Action, new() { OpenUrl = opened.Add }, plan.Document).Completed);
        Assert.Equal("https://example.com/original", Assert.Single(opened));
        Assert.DoesNotContain(new ActionReferenceIndex(document, [restored]).ForAction(target.Id), r => r.Kind == ActionReferenceKind.Reminder);
    }

    [Theory]
    [InlineData(true, "original")]
    [InlineData(false, "changed")]
    public void An_appointment_freezes_template_settings_before_the_time_picker_only_when_requested(bool freeze, string expected)
    {
        var (catalog, caller, target) = Sample();
        var key = "custom." + Guid.NewGuid().ToString("N");
        var value = new ActionVariable { Name = "setting", SettingLabel = "Value", DefaultValue = "original" };
        catalog.Templates.Add(new() { Key = key, Definition = new() { Name = "Template", Content = new ActionProgram { Variables = [value] } } });
        target.Content = new ActionTemplateCall { Key = key };
        var step = ((ActionProgram)caller.Content).Steps.Single();
        step.Inputs["mode"].Value = "ask";
        step.Inputs["freezeDefinition"].Value = freeze ? "true" : "false";
        Reminder? saved = null;
        var result = ActionLibrary.Run(caller, new() { OpenUrl = _ => Assert.Fail(), Now = () => Now,
            PickAppointmentTiming = (_, _) => { value.DefaultValue = "changed"; return ActionAppointmentTiming.NewSeed(Now); },
            ScheduleAction = (request, _) => { saved = ActionAppointment.Prepare(request, catalog, Now); return saved.Id; } }, catalog);
        Assert.True(result.Completed, result.Failure?.Error);
        var plan = new ActionReminderPlan(saved!, catalog);
        var due = ActionLibrary.Run(plan.Action, new() { OpenUrl = _ => Assert.Fail() }, plan.Document);
        Assert.Equal(expected, due.Variables["setting"]);
    }

    [Fact]
    public void A_snapshot_keeps_local_definitions_but_public_dependencies_remain_live_and_indexed()
    {
        var (document, _, target) = Sample();
        var open = ActionModules.Create("sys:openUrl"); open.Inputs["url"].Value = "https://example.com/public";
        var shared = new ActionSubprogram { Name = "Shared", Steps = [open] }; document.PublicSubprograms.Add(shared);
        var call = ActionModules.Create("sys:subprogram"); call.SubprogramId = shared.Id; call.SubprogramScope = ActionSubprogramScope.Public;
        target.Content = new ActionProgram { Steps = [call], Subprograms = [new() { Name = "Local" }] };
        var snapshot = ActionAppointment.Prepare(new(target, "captured", Now.AddMinutes(1), true), document, Now);
        document.Actions.Remove(target); open.Inputs["url"].Value = "https://example.com/live";
        var plan = new ActionReminderPlan(snapshot, document); var opened = new List<string>();
        Assert.True(new ActionRuntime().Run(plan.Action, new() { OpenUrl = opened.Add }, plan.Document, plan.Reference.InputParameter).Completed);
        Assert.Equal("https://example.com/live", Assert.Single(opened)); Assert.Single(((ActionProgram)plan.Action.Content).Subprograms);
        var references = new ActionReferenceIndex(document, [snapshot]).ForSubprogram(shared.Id, ActionSubprogramScope.Public);
        Assert.Contains(references, r => r.Kind == ActionReferenceKind.Reminder && r.Indirect);
        document.PublicSubprograms.Clear();
        Assert.Throws<InvalidDataException>(() => ActionAppointment.Prepare(new(plan.Action, "", Now.AddMinutes(1), true), document, Now));
    }

    [Fact]
    public void Unused_timing_fields_are_not_evaluated_and_nested_action_calls_keep_the_scheduling_host()
    {
        var (document, caller, target) = Sample(); var schedule = ((ActionProgram)caller.Content).Steps[0];
        schedule.Inputs["at"].Value = "$= invalid unused input";
        var invoke = ActionModules.Create("sys:runAction"); invoke.Inputs["actionId"].Value = caller.Id;
        var parent = new ActionDefinition { Name = "Parent", Content = new ActionProgram { Steps = [invoke] } }; document.Actions.Add(parent);
        int scheduled = 0;
        var result = new ActionRuntime().Run(parent, new() { OpenUrl = _ => Assert.Fail("not due"), Now = () => Now,
            ScheduleAction = (request, _) => { Assert.Equal(target.Id, request.Target.Id); scheduled++; return "saved"; } }, document);
        Assert.True(result.Completed); Assert.Equal(1, scheduled);
        Assert.Contains(new ActionReferenceIndex(document).ForAction(target.Id), r => r.SourceActionId == caller.Id);
    }

    [Fact]
    public void A_private_copy_does_not_make_explicit_calls_to_the_live_source_name_ambiguous()
    {
        var (document, _, target) = Sample();
        var call = ActionModules.Create("sys:runAction"); call.Inputs["actionId"].Value = target.Name;
        target.Content = new ActionProgram { Steps = [call] };
        var task = ActionAppointment.Prepare(new(target, "", Now.AddMinutes(1), true), document, Now);
        target.Content = new UrlOperation { Url = "https://example.com/live-source" };
        var plan = new ActionReminderPlan(task, document); var opened = new List<string>();
        Assert.True(new ActionRuntime().Run(plan.Action, new() { OpenUrl = opened.Add }, plan.Document).Completed);
        Assert.Equal("https://example.com/live-source", Assert.Single(opened));
        Assert.Contains(new ActionReferenceIndex(document, [task]).ForAction(target.Id), r => r.Kind == ActionReferenceKind.Reminder && r.Indirect);
    }

    [Fact]
    public void Reference_queries_use_the_private_editor_draft_instead_of_adding_its_stored_root_twice()
    {
        var (document, _, target) = Sample(); var dependency = new ActionDefinition { Name = "Dependency", Content = new UrlOperation { Url = "https://example.com" } };
        document.Actions.Add(dependency);
        var task = ActionAppointment.Prepare(new(target, "", Now.AddMinutes(1), true), document, Now);
        var editing = ConfigStore.DeepClone(task.LibraryAction!.Snapshot!);
        var call = ActionModules.Create("sys:runAction"); call.Inputs["actionId"].Value = dependency.Id;
        editing.Content = new ActionProgram { Steps = [call] }; document.Actions.Add(editing);
        var index = new ActionReferenceIndex(document, [task]);
        Assert.Contains(index.ForAction(dependency.Id), r => r.Kind == ActionReferenceKind.Reminder && r.Indirect && r.Location.Contains(task.Id));
    }
}
