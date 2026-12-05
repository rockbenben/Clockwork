using System.IO;
using Clockwork.Core;

namespace Clockwork.Tests.Core;

public class ActionReminderTests
{
    internal static (ActionLibraryDocument Document, Reminder Reminder) Sample(bool confirm = false)
    {
        var action = new ActionDefinition { Name = "Shared action", Content = new UrlOperation { Url = "https://example.com/original" } };
        return (new() { Actions = [action], PanelLocations = [new() { ActionId = action.Id }],
                HotkeyTriggers = [new() { ActionId = action.Id, Hotkey = "Ctrl+Alt+F9" }] },
            new() { Message = "Scheduled reference", LibraryAction = new() { ActionId = action.Id,
                InputParameter = "  $= {raw}  ", RequireConfirmation = confirm } });
    }

    [Fact]
    public void Each_due_plan_uses_current_definitions_and_freezes_the_entire_invocation_before_confirmation()
    {
        var (document, reminder) = Sample(true); var plan = new ActionReminderPlan(reminder, document);
        reminder.LibraryAction!.InputParameter = "next";
        ((UrlOperation)document.Actions[0].Content).Url = "https://example.com/next";
        var next = new ActionReminderPlan(reminder, document); document.Actions.Clear();
        Assert.Equal("  $= {raw}  ", plan.Reference.InputParameter); Assert.True(plan.Reference.RequireConfirmation);
        Assert.Equal("next", next.Reference.InputParameter); Assert.Equal(reminder.Id, plan.ReminderId);
        var opened = new List<string>(); var runtime = new ActionRuntime();
        Assert.True(runtime.Run(plan.Action, new() { OpenUrl = opened.Add }, plan.Document).Completed);
        Assert.True(runtime.Run(next.Action, new() { OpenUrl = opened.Add }, next.Document).Completed);
        Assert.Equal(new[] { "https://example.com/original", "https://example.com/next" }, opened);
    }

    [Fact]
    public void References_reject_multiline_parameters_and_missing_ids_without_name_fallback()
    {
        var (document, reminder) = Sample();
        foreach (var input in new string?[] { "a\nb", "a\rb", null })
        {
            reminder.LibraryAction!.InputParameter = input!;
            Assert.Throws<InvalidDataException>(() => new ActionReminderPlan(reminder, document));
        }
        reminder.LibraryAction!.InputParameter = ""; reminder.LibraryAction.ActionId = document.Actions[0].Name;
        Assert.Throws<InvalidOperationException>(() => new ActionReminderPlan(reminder, document));
    }

    [Theory]
    [InlineData("scheduledAction", "{}")]
    [InlineData("scheduledSteps", "[]")]
    [InlineData("scheduledTexts", "{}")]
    [InlineData("scheduledLists", "{}")]
    [InlineData("scheduledRepeat", "1")]
    [InlineData("scheduledRepeatDelayMs", "0")]
    [InlineData("silentGroupId", "\"old\"")]
    [InlineData("onYes", "{}")]
    public void Retired_execution_fields_are_rejected_even_when_empty_and_the_original_file_is_preserved(string field, string value)
    {
        var json = "{\"reminders\":[{\"message\":\"keep\",\"" + field + "\":" + value + "}]}";
        Assert.Throws<System.Text.Json.JsonException>(() => System.Text.Json.JsonSerializer.Deserialize<RootConfig>(json, ConfigStore.JsonOptions));
        var path = Path.Combine(Path.GetTempPath(), "cw-retired-reminder-" + Guid.NewGuid().ToString("N") + ".json");
        try
        {
            File.WriteAllText(path, json);
            _ = ConfigStore.Read(path, out var normalized, out var unreadable);
            Assert.True(unreadable); Assert.False(normalized); Assert.Equal(json, File.ReadAllText(path));
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void Missing_optional_notification_fields_keep_their_defaults_without_creating_an_action()
    {
        var reminder = System.Text.Json.JsonSerializer.Deserialize<Reminder>("{\"message\":\"plain\"}", ConfigStore.JsonOptions)!;
        Assert.Null(reminder.LibraryAction); Assert.Null(reminder.ScheduledAt); Assert.Equal("plain", reminder.Message);
        Assert.False(reminder.Sound); Assert.False(reminder.Speak); Assert.Equal(0, reminder.RepeatMinutes);
        Assert.Equal(Reminder.DefaultTime, reminder.Time);
    }

    [Fact]
    public void Config_reload_and_reference_removal_keep_other_entries_and_disabled_references_protect_the_action()
    {
        var directory = Path.Combine(Path.GetTempPath(), "cw-reminder-reference-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(directory);
        try
        {
            var (document, reminder) = Sample(true); reminder.Enabled = false;
            var library = new ActionLibrary(Path.Combine(directory, ActionLibrary.FileName)); library.Save(document);
            var config = new RootConfig { Reminders = [reminder] }; var path = Path.Combine(directory, "settings.json"); ConfigStore.Write(config, path);
            var restored = ConfigStore.Read(path).Reminders.Single(); Assert.Equal(reminder.Id, restored.Id); Assert.False(restored.Enabled);
            Assert.True(restored.LibraryAction!.RequireConfirmation); Assert.Equal("  $= {raw}  ", restored.LibraryAction.InputParameter);
            var index = new ActionReferenceIndex(library.Document, [restored]);
            Assert.Single(index.ForAction(document.Actions[0].Id), r => r.Kind == ActionReferenceKind.Reminder);
            restored.LibraryAction = null;
            Assert.Single(index.ForAction(document.Actions[0].Id), r => r.Kind == ActionReferenceKind.Reminder);
            Assert.DoesNotContain(new ActionReferenceIndex(library.Document, [restored]).ForAction(document.Actions[0].Id), r => r.Kind == ActionReferenceKind.Reminder);
            Assert.Single(library.Document.Actions); Assert.Single(library.Document.PanelLocations); Assert.Single(library.Document.HotkeyTriggers);
        }
        finally { Directory.Delete(directory, true); }
    }

    [Fact]
    public void Durable_once_delivery_is_consumed_independently_of_execution_and_does_not_fire_twice_after_reload()
    {
        var (_, reminder) = Sample(); var now = new DateTime(2026, 11, 12, 10, 0, 0);
        reminder.RecurType = "once"; reminder.OnceDate = ReminderEngine.DateKey(now); reminder.ScheduledAt = now;
        var state = new ReminderState();
        var decision = ReminderEngine.Decide(reminder, now, now.AddHours(-1), state);
        Assert.Equal("arm", decision.Action);
        state.PendingFireAt = decision.Base; state.PendingForDate = ReminderEngine.DateKey(now);
        Assert.Equal("fire", ReminderEngine.Decide(reminder, now.AddSeconds(1), now.AddHours(-1), state).Action);
        ReminderEngine.UpdateAfterFire(reminder, now, "ok", state);
        Assert.True(ReminderEngine.ShouldDisableAfterOnce(reminder, state));
        var path = Path.Combine(Path.GetTempPath(), "cw-reminder-state-" + Guid.NewGuid().ToString("N") + ".json");
        try
        {
            ReminderStateStore.Save(path, new Dictionary<string, ReminderState> { [reminder.Id] = state }, durable: true);
            var restored = ReminderStateStore.Load(path)[reminder.Id];
            Assert.Equal("none", ReminderEngine.Decide(reminder, now.AddSeconds(30), now, restored).Action);
        }
        finally { File.Delete(path); }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void One_off_grace_allows_the_configured_delay_and_rejects_late_delivery(bool lateDelivery)
    {
        var (_, reminder) = Sample();
        var due = new DateTime(2026, 12, 7, 23, 59, 0);
        reminder.RecurType = "once";
        reminder.OnceDate = ReminderEngine.DateKey(due);
        reminder.ScheduledAt = due;
        reminder.DelaySeconds = 90;
        reminder.RandomDelaySeconds = 30;
        reminder.GraceMinutes = 1;
        var state = new ReminderState();
        string Decide(DateTime now) => ReminderEngine.Decide(reminder, now, due.AddHours(-1), state).Action;

        Assert.Equal("none", Decide(due.AddSeconds(-1)));
        Assert.Equal("none", Decide(due.AddSeconds(61)));
        Assert.Equal("arm", Decide(due));
        var delivery = due.AddSeconds(110);
        state.PendingFireAt = delivery;
        Assert.Equal("none", Decide(delivery.AddSeconds(-1)));
        Assert.Equal(delivery, state.PendingFireAt);
        Assert.False(ReminderEngine.ShouldDeactivate(reminder, delivery, state));
        Assert.Equal(lateDelivery ? "none" : "fire", Decide(delivery.AddSeconds(lateDelivery ? 61 : 10)));
        Assert.Null(state.PendingFireAt);
        Assert.Equal("none", Decide(delivery.AddMinutes(2)));
    }

    [Fact]
    public void Zero_grace_observes_the_due_minute_without_firing_early_or_replaying_a_missed_appointment()
    {
        var due = new DateTime(2026, 12, 7, 9, 15, 40);
        var reminder = new Reminder { Trigger = "time", RecurType = "once", ScheduledAt = due,
            OnceDate = ReminderEngine.DateKey(due), GraceMinutes = 0 };
        var state = new ReminderState();
        string Decide(int seconds) => ReminderEngine.Decide(reminder, due.AddSeconds(seconds), due, state).Action;
        Assert.Equal("none", Decide(-1));
        Assert.Equal("arm", Decide(5));
        state.PendingFireAt = due;
        Assert.Equal("fire", Decide(35));
        state = new ReminderState();
        Assert.Equal("none", Decide(60));
    }

    [Fact]
    public void External_reminders_are_visible_as_indirect_users_of_public_subprograms()
    {
        var (document, reminder) = Sample(); var sub = new ActionSubprogram { Name = "Shared" };
        document.PublicSubprograms.Add(sub);
        document.Actions[0].Content = new ActionProgram { Steps = [new() { Module = "sys:subprogram", SubprogramId = sub.Id, SubprogramScope = ActionSubprogramScope.Public }] };
        document.Validate();
        var references = new ActionReferenceIndex(document, [reminder]).ForSubprogram(sub.Id, ActionSubprogramScope.Public);
        Assert.Contains(references, r => r.Kind == ActionReferenceKind.Reminder && r.Indirect && r.Location.Contains(reminder.Id));
    }
}
