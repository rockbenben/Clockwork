using System.IO;
using System.Text.Json;
using Clockwork.Core;
using Clockwork.I18n;

namespace Clockwork.Tests.Core;

public class ActionAppointmentTimingTests
{
    private static readonly DateTime Now = new(2026, 11, 12, 10, 0, 0);

    [Fact]
    public void Timing_projection_keeps_scheduling_fields_and_excludes_actions_identity_and_notifications()
    {
        var source = new Reminder { Trigger = "busy", BusyMinutes = 42, Days = [1, 7], RecurType = "monthly", MonthlyDay = 31,
            IntervalMinutes = 15, IntervalUntil = "23:00", UntilDate = "2026-12-31", DelaySeconds = 3, RandomDelaySeconds = 5,
            GraceMinutes = 7, CatchUpIfMissed = true, LibraryAction = new() { ActionId = "must-not-copy" }, Sound = true, Speak = true,
            Message = "not-timing", Id = "source", ScheduledAt = Now };
        var timing = ActionAppointmentTiming.FromReminder(source); timing.Validate(); var result = timing.ToReminder(); source.Days.Clear();
        Assert.Equal(new[] { 1, 7 }, result.Days); Assert.Equal("busy", result.Trigger); Assert.Equal(42, result.BusyMinutes);
        Assert.Equal(15, result.IntervalMinutes); Assert.Equal("23:00", result.IntervalUntil); Assert.Equal("2026-12-31", result.UntilDate);
        Assert.Equal(3, result.DelaySeconds); Assert.Equal(5, result.RandomDelaySeconds); Assert.Equal(7, result.GraceMinutes); Assert.True(result.CatchUpIfMissed);
        Assert.Null(result.ScheduledAt); Assert.Null(result.LibraryAction); Assert.NotEqual("source", result.Id);
        Assert.False(result.Sound); Assert.False(result.Speak); Assert.Empty(result.Message);
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<ActionAppointmentTiming>("{\"LibraryAction\":{}}"));
    }

    [Fact]
    public void Invalid_rules_fail_explicitly_and_single_run_rules_must_still_be_in_the_future_at_commit()
    {
        Action<ActionAppointmentTiming>[] corrupt = [t => t.Trigger = "unknown", t => t.Days = [8], t => t.Time = "29:00",
            t => t.RecurType = "unknown", t => t.RecurType = "once", t => t.UntilDate = "bad", t => t.GraceMinutes = -1,
            t => { t.RecurType = "monthly"; t.MonthlyDay = 32; }, t => { t.RecurType = "everyNDays"; t.IntervalDays = 0; },
            t => { t.Trigger = "lowBattery"; t.BatteryPercent = 101; }, t => { t.Trigger = "startup"; t.StartupHourMode = "unknown"; }];
        foreach (var change in corrupt) { var timing = new ActionAppointmentTiming { Time = "09:00" }; change(timing); Assert.Throws<InvalidDataException>(() => timing.Validate(Now)); }
        var once = ActionAppointmentTiming.NewSeed(Now); once.Validate(Now); Assert.Throws<InvalidDataException>(() => once.Validate(Now.AddHours(2)));
        once.ScheduledAt = Now.AddHours(2); Assert.Throws<InvalidDataException>(() => once.Validate(Now));
    }

    [Fact]
    public void Calendar_rules_roundtrip_and_the_existing_engine_keeps_month_end_and_interval_semantics()
    {
        var target = new ActionDefinition { Name = "Calendar", Content = new UrlOperation { Url = "https://example.com" } };
        var timing = new ActionAppointmentTiming { Time = "10:00", RecurType = "monthly", MonthlyDay = 31, IntervalMinutes = 20, IntervalUntil = "12:00" };
        var task = ActionAppointment.Prepare(new(target, "raw", Now, true, Timing: timing), new(), Now);
        var restored = ConfigStore.DeepClone(new RootConfig { Reminders = [task] }).Reminders.Single();
        Assert.Null(restored.ScheduledAt); Assert.Equal(20, restored.IntervalMinutes);
        Assert.True(ReminderEngine.IsRecurrenceDueToday(restored, new(2026, 11, 30))); Assert.False(ReminderEngine.IsRecurrenceDueToday(restored, new(2026, 11, 29)));
        timing.RecurType = "everyNDays"; timing.IntervalDays = 3; timing.AnchorDate = "2026-11-12";
        task = ActionAppointment.Prepare(new(target, "", Now, true, Timing: timing), new(), Now);
        Assert.True(ReminderEngine.IsRecurrenceDueToday(task, Now.AddDays(3))); Assert.False(ReminderEngine.IsRecurrenceDueToday(task, Now.AddDays(2)));
    }

    [Fact]
    public void Rule_mode_ignores_unused_dynamic_time_fields_and_saves_an_independent_rule_per_iteration()
    {
        var (catalog, action, _) = ActionAppointmentTests.Sample(); var program = (ActionProgram)action.Content; var schedule = program.Steps[0];
        schedule.Inputs["mode"].Value = "rule"; schedule.Timing = new() { RecurType = "daily", Days = [1, 2] };
        schedule.Inputs["afterMinutes"].Value = "$= invalid ignored"; schedule.Inputs["at"].Value = "$= also ignored";
        var repeat = ActionModules.Create("sys:repeat"); repeat.Inputs["count"].Value = "2"; repeat.Then.Add(schedule); program.Steps = [repeat];
        var tasks = new List<Reminder>();
        var result = new ActionRuntime().Run(action, new() { OpenUrl = _ => Assert.Fail("not due"), Now = () => Now, Wait = _ => true,
            ScheduleAction = (request, _) => { var task = ActionAppointment.Prepare(request, catalog, Now); tasks.Add(task); return task.Id; } }, catalog);
        Assert.True(result.Completed, result.Events.LastOrDefault()?.Error); Assert.Equal(2, tasks.Count); tasks[0].Days.Clear();
        Assert.Equal(new[] { 1, 2 }, tasks[1].Days); Assert.NotEqual(tasks[0].Id, tasks[1].Id);
    }

    [Fact]
    public void A_runtime_choice_freezes_selected_data_before_the_modal_wait_and_keeps_the_returned_rule_isolated()
    {
        var key = "cw-timing-data-" + Guid.NewGuid().ToString("N"); var mutable = new List<object> { "before" };
        AppDomain.CurrentDomain.SetData(key, mutable);
        try
        {
            var (action, block) = ActionScheduledStepsTests.Sample(); var program = (ActionProgram)action.Content;
            program.Variables.Add(new() { Name = "data", Type = ActionValueType.Any, DefaultValue = "$= AppDomain.CurrentDomain.GetData(\"" + key + "\")" });
            block.Inputs["capture"].Value = "[\"data\"]"; block.Inputs["mode"].Value = "ask";
            Reminder? task = null; var chosen = new ActionAppointmentTiming { Trigger = "unlock", Days = [1, 2] };
            var result = new ActionRuntime().Run(action, new() { OpenUrl = _ => Assert.Fail("not due"), Now = () => Now,
                ReadSelectedText = (_, _) => new(true, "q"), PickAppointmentTiming = (seed, _) => { mutable.Clear(); return chosen; },
                ScheduleAction = (request, _) => { task = ActionAppointment.Prepare(request, new(), Now); return task.Id; } });
            Assert.True(result.Completed, result.Events.LastOrDefault()?.Error); chosen.Days.Clear();
            Assert.Equal(new[] { 1, 2 }, task!.Days); Assert.Equal("unlock", task.Trigger);
            Assert.Equal("before", task.LibraryAction!.CapturedVariables["data"][0].GetString()); Assert.False(task.LibraryAction.RequireConfirmation);
        }
        finally { AppDomain.CurrentDomain.SetData(key, null); }
    }

    [Fact]
    public void User_cancel_stops_the_current_flow_even_when_scheduling_failure_would_otherwise_continue()
    {
        var (catalog, action, _) = ActionAppointmentTests.Sample(); var program = (ActionProgram)action.Content;
        program.Steps[0].Inputs["mode"].Value = "ask"; program.Steps[0].Inputs["stopIfFail"].Value = "false";
        program.Steps.Add(ActionModules.Create("sys:openUrl"));
        var result = new ActionRuntime().Run(action, new() { OpenUrl = _ => Assert.Fail("cancelled"),
            PickAppointmentTiming = (_, _) => null, ScheduleAction = (_, _) => throw new Exception("must not save") }, catalog);
        Assert.True(result.Cancelled); Assert.False(result.Completed); Assert.Empty(result.Events);
    }

    [Fact]
    public void Unattended_invocations_never_open_a_picker_or_create_a_task_and_report_the_step_failure()
    {
        var (catalog, action, _) = ActionAppointmentTests.Sample(); var step = ((ActionProgram)action.Content).Steps[0]; step.Inputs["mode"].Value = "ask";
        var result = new ActionRuntime().Run(action, new() { OpenUrl = _ => { }, Invocation = new(ActionEntrySource.Schedule, Interactive: false),
            PickAppointmentTiming = (_, _) => throw new Exception("UI must not open"), ScheduleAction = (_, _) => throw new Exception("must not save") }, catalog);
        Assert.False(result.Completed); Assert.False(result.Cancelled); var failure = Assert.Single(result.Events);
        Assert.Equal(step.Id, failure.StepId); Assert.Equal(Strings.Get("Flow_ScheduleNoInteraction"), failure.Error);
    }

    [Fact]
    public void Nested_action_calls_inherit_the_picker_and_cancellation_after_choice_prevents_submission()
    {
        var (catalog, action, _) = ActionAppointmentTests.Sample(); var step = ((ActionProgram)action.Content).Steps[0]; step.Inputs["mode"].Value = "ask";
        var call = ActionModules.Create("sys:runAction"); call.Inputs["actionId"].Value = action.Id;
        var parent = new ActionDefinition { Name = "Parent", Content = new ActionProgram { Steps = [call] } }; catalog.Actions.Add(parent);
        bool cancelled = false; int picks = 0;
        var result = new ActionRuntime().Run(parent, new() { OpenUrl = _ => { }, IsCancelled = () => cancelled,
            PickAppointmentTiming = (_, _) => { picks++; cancelled = true; return ActionAppointmentTiming.NewSeed(Now); },
            ScheduleAction = (_, _) => throw new Exception("cancelled before commit") }, catalog);
        Assert.True(result.Cancelled); Assert.Equal(1, picks);
    }

    [Fact]
    public void A_missing_rule_or_an_invalid_choice_fails_honestly_without_submission()
    {
        var (catalog, action, _) = ActionAppointmentTests.Sample(); var step = ((ActionProgram)action.Content).Steps[0]; step.Inputs["mode"].Value = "rule";
        Assert.Throws<InvalidDataException>(() => ActionProgramValidator.Validate((ActionProgram)action.Content));
        step.Inputs["mode"].Value = "ask";
        var result = new ActionRuntime().Run(action, new() { OpenUrl = _ => { }, Now = () => Now,
            PickAppointmentTiming = (_, _) => new() { RecurType = "once", OnceDate = "2020-01-01" },
            ScheduleAction = (_, _) => throw new Exception("must not submit") }, catalog);
        Assert.False(result.Completed); Assert.Equal(false, result.Variables["scheduled"]); Assert.Equal("", result.Variables["appointment"]);
        Assert.DoesNotContain("must not submit", Assert.Single(result.Events).Error);
    }
}
