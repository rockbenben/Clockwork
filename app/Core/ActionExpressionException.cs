using Clockwork.I18n;

namespace Clockwork.Core;

public enum ActionExpressionStage { Parse, Compile, Runtime, Conversion }

public sealed class ActionExpressionException : Exception
{
    public ActionExpressionStage Stage { get; }
    public string Expression { get; }
    public int Offset { get; }
    public int Length { get; }
    public int Line => Expression[..Offset].Count(c => c == '\n') + 1;
    public int Column => Offset - Expression[..Offset].LastIndexOf('\n');
    public string Fragment => Expression.Substring(Offset, Math.Min(Length, Expression.Length - Offset));
    public string? StepId { get; private set; }
    public string? Field { get; private set; }
    public bool IsOutput { get; private set; }
    public string? ReceiverVariable { get; private set; }
    public string? VariableName { get; private set; }
    public string? SubprogramId { get; private set; }
    public string? ActionId { get; private set; }
    public ActionSubprogramScope SubprogramScope { get; private set; }
    public string Context { get; private set; } = "";
    public string Detail => base.Message;

    public override string Message => Strings.Lf("Flow_ExpressionError", Context,
        Stage switch
        {
            ActionExpressionStage.Parse => Strings.Get("Flow_ExpressionParse"),
            ActionExpressionStage.Compile => Strings.Get("Flow_ExpressionCompile"),
            ActionExpressionStage.Runtime => Strings.Get("Flow_ExpressionRuntime"),
            _ => Strings.Get("Flow_ExpressionConversion"),
        }, Line, Column, base.Message, Fragment);

    public ActionExpressionException(ActionExpressionStage stage, string expression, int offset, int length,
                                     string detail, Exception? inner = null) : base(detail, inner)
    {
        Stage = stage;
        Expression = expression;
        Offset = Math.Clamp(offset, 0, expression.Length);
        Length = Math.Max(0, length);
    }

    public ActionExpressionException AtStep(ActionProgramStep step, string field)
    {
        StepId = step.Id;
        Field = field;
        var module = ActionModules.Get(step.Module);
        var label = module.Inputs.FirstOrDefault(p => p.Key == field)?.DisplayLabel;
        Context = Strings.Get(module.Label) + " [" + step.Id + "] · " + (label ?? field);
        return this;
    }

    public ActionExpressionException AtOutput(ActionProgramStep step, string field, string receiver, string? label = null)
    {
        StepId = step.Id;
        Field = field;
        IsOutput = true;
        ReceiverVariable = receiver;
        var module = ActionModules.Get(step.Module);
        label ??= module.Outputs.FirstOrDefault(p => p.Key == field)?.DisplayLabel ?? field;
        Context = Strings.Get(module.Label) + " [" + step.Id + "] · " + Strings.Get("Trace_Output") + " · " + label + " → " + receiver;
        return this;
    }

    public ActionExpressionException AtVariable(string name)
    {
        VariableName = name;
        Context = Strings.Get("Flow_Variables") + " · " + name;
        return this;
    }

    public ActionExpressionException InSubprogram(string id, string name, ActionSubprogramScope scope = ActionSubprogramScope.Local)
    {
        if (SubprogramId == null)
        {
            SubprogramId = id;
            SubprogramScope = scope;
            Context = name + " · " + Context;
        }
        return this;
    }

    public ActionExpressionException InAction(string id, string name)
    {
        if (ActionId == null) { ActionId = id; Context = name + " · " + Context; }
        return this;
    }
}
