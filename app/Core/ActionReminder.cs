using System.IO;
using System.Text.Json.Serialization;
using System.Text.Json;
using Clockwork.I18n;

namespace Clockwork.Core;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed class ActionReminderReference
{
    public string ActionId { get; set; } = "";
    public string InputParameter { get; set; } = "";
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public int AfterDelayMs { get; set; }
    public bool RequireConfirmation { get; set; }
    public ActionDefinition? Snapshot { get; set; }
    public Dictionary<string, JsonElement> CapturedVariables { get; set; } = new();

    public void Validate()
    {
        if (Snapshot != null) ActionDefinitions.ValidateMetadata(Snapshot);
        if (Snapshot == null ? string.IsNullOrWhiteSpace(ActionId) : ActionId != "" || string.IsNullOrWhiteSpace(Snapshot.Id)
            || string.IsNullOrWhiteSpace(Snapshot.Name) || Snapshot.Content == null)
            throw new InvalidDataException(Strings.Get("Input_Invalid") + " " + Strings.Get("Flow_StartupTarget"));
        if (InputParameter == null || InputParameter.IndexOfAny(['\r', '\n']) >= 0)
            throw new InvalidDataException(Strings.Get("Input_Invalid") + " " + Strings.Get("Flow_ActionParameter"));
        if (AfterDelayMs < 0) throw ActionModules.Invalid(Strings.Get("Flow_StartupAfterDelay"));
        if (CapturedVariables == null || CapturedVariables.Count > 0 && Snapshot?.Content is not (ActionProgram or ActionTemplateCall))
            throw ActionModules.Invalid(Strings.Get("Flow_CaptureVariables"));
        if (Snapshot?.Content is ActionProgram program)
            ValidateCaptures(program);
    }

    internal void ValidateCaptures(ActionProgram program)
    {
        foreach (var (name, value) in CapturedVariables)
        {
            var variable = program.Variables.FirstOrDefault(v => v.Name == name) ?? throw ActionModules.Invalid(name);
            if (variable.Type == ActionValueType.Specified)
            {
                // A portable body can be edited without its dependency; restore its actual CLR value at invocation.
                ActionSpecifiedType.ValidateSyntax(variable);
                _ = ActionStateData.Decode<JsonElement>(value.GetRawText());
            }
            else ActionParameters.ConvertValue(ActionCapturedValues.ReadVariable(variable, value), variable.Type);
        }
    }
}

// Timing and durable delivery state stay in ReminderEngine. Both target modes freeze the invocation
// catalog before confirmation; a stored snapshot owns its private root, while explicit dependencies stay live.
public sealed class ActionReminderPlan
{
    public string ReminderId { get; }
    public ActionReminderReference Reference { get; }
    public ActionDefinition Action { get; }
    public ActionLibraryDocument Document { get; }
    public IReadOnlyDictionary<string, object> InitialVariables => Reference.CapturedVariables.ToDictionary(p => p.Key,
        p => ActionCapturedValues.ReadVariable(((ActionProgram)Action.Content).Variables.Single(v => v.Name == p.Key), p.Value));

    public ActionReminderPlan(Reminder reminder, ActionLibraryDocument document)
    {
        ReminderId = reminder.Id;
        Reference = ConfigStore.DeepClone(reminder.LibraryAction ?? throw new InvalidDataException(Strings.Get("Input_Invalid")));
        Reference.Validate();
        Document = ConfigStore.DeepClone(document);
        Document.Validate(validateContent: false);
        if (Reference.Snapshot is { } snapshot)
        {
            if (Document.Actions.Any(action => action.Id == snapshot.Id)) throw new InvalidDataException(Strings.Get("Input_Invalid"));
            Action = snapshot;
            Document.Actions.Add(snapshot);
        }
        else Action = Document.Actions.FirstOrDefault(action => action.Id == Reference.ActionId)
                ?? throw new InvalidOperationException(Strings.Lf("Flow_ActionMissing", Reference.ActionId));
        if (Reference.CapturedVariables.Count > 0 && Action.Content is ActionTemplateCall)
        {
            Action = ActionTemplateCall.Expand(Action, Document);
            if (Action.Content is not ActionProgram program) throw ActionModules.Invalid(Strings.Get("Flow_CaptureVariables"));
            // Legacy template-backed tasks stored captured inputs under the former variable name.
            Reference.CapturedVariables = Reference.CapturedVariables.ToDictionary(pair =>
                program.Variables.FirstOrDefault(v => v.SettingKey == pair.Key)?.Name ?? pair.Key, pair => pair.Value);
            Reference.ValidateCaptures(program);
        }
    }
}
