using System.Globalization;
using System.Text.Json;
using Clockwork.I18n;

namespace Clockwork.Core;

public sealed record ActionAppointmentRequest(ActionDefinition Target, string InputParameter, DateTime DueAt, bool FreezeDefinition,
    IReadOnlyDictionary<string, JsonElement>? CapturedVariables = null, ActionAppointmentTiming? Timing = null, int AfterDelayMs = 0);

// Durable appointments are Clockwork policy. They create a new invocation at due time, not a sleeping runtime instance.
public static class ActionAppointment
{
    public const string Module = "clockwork:scheduleAction";
    public const string StepsModule = "clockwork:scheduleSteps";
    public static bool IsModule(string module) => module is Module or StepsModule;

    public static ActionAppointmentRequest Steps(ActionProgram program, IReadOnlyList<ActionSubprogram> locals, ActionProgramStep step,
        IReadOnlyDictionary<string, object> variables, IReadOnlyList<object> capture, string inputParameter, DateTime due, string taskName = "")
    {
        if (step.Then.Count == 0) throw ActionModules.Invalid(Strings.Get("Flow_Steps"));
        var captured = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
        foreach (var name in capture.Select(item => item as string ?? throw ActionModules.Invalid(Strings.Get("Flow_CaptureVariables"))).Distinct(StringComparer.Ordinal))
        {
            var declaration = program.Variables.FirstOrDefault(v => v.Name == name);
            if (declaration == null || !variables.TryGetValue(name, out var value))
                throw ActionModules.Invalid(Strings.Get("Flow_CaptureVariables") + ": " + name);
            try { captured.Add(name, ActionCapturedValues.FreezeVariable(declaration, value)); }
            catch (Exception ex) { throw new InvalidOperationException(Strings.Get("Flow_CaptureVariables") + ": " + name + " · " + ex.Message, ex); }
        }
        var body = ConfigStore.DeepClone(new ActionProgram { Variables = program.Variables, Steps = step.Then, Subprograms = locals.ToList() });
        return new(new() { Name = string.IsNullOrWhiteSpace(taskName) ? Strings.Get("Flow_ScheduleSteps") : taskName.Trim(), Content = body }, inputParameter, due, true, captured);
    }

    public static DateTime DueAt(string mode, double minutes, string at, DateTime now)
    {
        if (mode == "after")
        {
            if (!double.IsFinite(minutes) || minutes < 1 || minutes > 10080 || Math.Truncate(minutes) != minutes)
                throw ActionModules.Invalid(Strings.Get("Flow_ScheduleAfter"));
            return now.AddMinutes(minutes);
        }
        if (mode != "at" || !DateTime.TryParseExact(at, ["yyyy-MM-dd HH:mm", "yyyy-MM-dd HH:mm:ss"],
            CultureInfo.InvariantCulture, DateTimeStyles.None, out var due) || due <= now)
            throw ActionModules.Invalid(Strings.Get("Flow_ScheduleAt"));
        return due;
    }

    public static Reminder Prepare(ActionAppointmentRequest request, ActionLibraryDocument saved, DateTime now)
    {
        if (request.Timing == null && request.DueAt <= now) throw ActionModules.Invalid(Strings.Get("Flow_ScheduleAt"));
        request.Timing?.Validate(now);
        var reference = new ActionReminderReference { ActionId = request.Target.Id, InputParameter = request.InputParameter,
            AfterDelayMs = request.AfterDelayMs,
            CapturedVariables = request.CapturedVariables?.ToDictionary(p => p.Key, p => p.Value.Clone(), StringComparer.Ordinal) ?? new() };
        if (request.FreezeDefinition)
        {
            reference.Snapshot = ActionTemplateCall.Snapshot(request.Target, saved);
            reference.Snapshot.Id = Guid.NewGuid().ToString();
            // A private root must not introduce a second copy of the source name into live name lookup.
            reference.Snapshot.Name += " · " + Strings.Get("Flow_Snapshot");
            reference.ActionId = "";
        }
        reference.Validate();
        var reminder = request.Timing?.ToReminder() ?? new Reminder { ScheduledAt = request.DueAt, RecurType = "once",
            OnceDate = ReminderEngine.DateKey(request.DueAt), Time = request.DueAt.ToString("HH:mm", CultureInfo.InvariantCulture) };
        reminder.LibraryAction = reference;
        reminder.Message = reference.Snapshot?.Name ?? saved.Actions.FirstOrDefault(action => action.Id == reference.ActionId)?.Name ?? request.Target.Name;
        var plan = new ActionReminderPlan(reminder, saved);
        ActionLibraryDocument.ValidateContent(plan.Action.Content, plan.Document.PublicSubprograms, plan.Document);
        return reminder;
    }
}
