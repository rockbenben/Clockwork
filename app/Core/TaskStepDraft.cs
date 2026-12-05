using System.Globalization;

namespace Clockwork.Core;

// The task form handles literal, sequential steps. Bindings and control flow belong to the full editor.
internal abstract record TaskStepDraft(string Id)
{
    internal abstract string LabelKey { get; }
    internal abstract string Target { get; set; }
    internal abstract ActionProgramStep Build();
    internal abstract void Validate();

    internal static TaskStepDraft Create(string kind)
    {
        var id = Guid.NewGuid().ToString();
        return kind == "delay" ? new TaskWaitStep(id, 1000) : new TaskLaunchStep(id, TaskLaunchStep.CreateOperation(kind));
    }

    internal static TaskStepDraft? FromStep(ActionProgramStep step)
        => step.Module == "sys:delay" ? TaskWaitStep.Read(step) : TaskLaunchStep.Read(step);

    protected static bool IsLiteralStep(ActionProgramStep step) => step.Enabled && step.Then.Count == 0 && step.Else.Count == 0
        && step.Outputs.Count == 0 && step.Timing == null && step.SubprogramId.Length == 0 && step.SubprogramScope == ActionSubprogramScope.Local
        && step.Inputs.Values.All(input => input.Variable.Length == 0);
}

internal sealed record TaskWaitStep(string Id, long Milliseconds) : TaskStepDraft(Id)
{
    internal override string LabelKey => "Flow_Delay";
    internal override string Target { get; set; } = (Milliseconds / 1000m).ToString("0.###", CultureInfo.CurrentCulture);

    private long ReadMilliseconds()
    {
        if (!decimal.TryParse(Target.Trim(), NumberStyles.AllowDecimalPoint, CultureInfo.CurrentCulture, out var seconds)
            || seconds > long.MaxValue / 1000m || seconds * 1000m != decimal.Truncate(seconds * 1000m))
            throw ActionModules.Invalid(I18n.Strings.Get("Ed_Sec"));
        return (long)(seconds * 1000m);
    }
    internal override void Validate() => ReadMilliseconds();
    internal override ActionProgramStep Build()
    {
        var step = ActionModules.Create("sys:delay");
        step.Id = Id;
        step.Inputs["delayMs"].Value = ReadMilliseconds().ToString(CultureInfo.InvariantCulture);
        return step;
    }
    internal static TaskWaitStep? Read(ActionProgramStep step)
    {
        if (!IsLiteralStep(step) || step.Inputs.Keys.Any(key => key is not ("delayMs" or "monitorWaitWin"))
            || step.Inputs.GetValueOrDefault("monitorWaitWin") is { Value: not "false" }) return null;
        var value = step.Inputs.GetValueOrDefault("delayMs")?.Value ?? ActionModules.Get(step.Module).Inputs.First(p => p.Key == "delayMs").DefaultValue;
        return long.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var ms)
            && value == ms.ToString(CultureInfo.InvariantCulture) ? new(step.Id, ms) : null;
    }
}
