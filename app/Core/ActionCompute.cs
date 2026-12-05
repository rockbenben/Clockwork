using System.Globalization;
using Clockwork.I18n;
using NCalc;

namespace Clockwork.Core;

public static class ActionCompute
{
    public const string Key = "sys:compute";
    public static readonly ActionModule Module = new(Key, "Flow_Compute",
        [new("expression", ActionValueType.Text, "Flow_ComputeExpression", "1+1", Required: true),
         new("evalVar", ActionValueType.Boolean, "Flow_ComputeEnhanced", "false"),
         new("stopIfFail", ActionValueType.Boolean, "Flow_StopIfFail", "true")],
        [new("isSuccess", ActionValueType.Boolean, "Flow_Success"), new("output", ActionValueType.Any, "Flow_TextResult")]);

    public static ActionModuleResult Execute(Func<string, object> input, Func<string, object> evaluate,
        Func<bool> cancelled)
    {
        void Check() { if (cancelled()) throw new OperationCanceledException(); }
        Check();
        string formula = (string)input("expression");
        Check();
        bool enhanced = (bool)input("evalVar");
        Check();
        try
        {
            object value;
            if (enhanced)
            {
                int prefix = formula.StartsWith("$=", StringComparison.Ordinal) ? 0 : 2;
                try { value = evaluate(prefix == 0 ? formula : "$=" + formula); }
                catch (ActionExpressionException error)
                {
                    throw new ActionExpressionException(error.Stage, formula, Math.Max(0, error.Offset - prefix),
                        error.Length, error.Detail, error);
                }
            }
            else
            {
                var expression = new Expression(formula, CultureInfo.InvariantCulture) { Options = ExpressionOptions.NoCache };
                // The target's function table specifies Decimal for Abs, unlike NCalc's current default.
                expression.Functions["Abs"] = args =>
                {
                    if (args.Count != 1) throw ActionModules.Invalid("Abs");
                    return Math.Abs(Convert.ToDecimal(args.Evaluate(0), CultureInfo.InvariantCulture));
                };
                expression.Functions["UnixTimestampToDateTime"] = args =>
                {
                    if (args.Count != 1) throw ActionModules.Invalid("UnixTimestampToDateTime");
                    var seconds = (long)ActionParameters.ConvertValue(args.Evaluate(0)!, ActionValueType.Integer);
                    // The target names no zone; Clockwork represents Unix instants as UTC.
                    return DateTimeOffset.FromUnixTimeSeconds(seconds).UtcDateTime;
                };
                if (expression.HasErrors())
                    throw new ActionExpressionException(ActionExpressionStage.Parse, formula, 0, formula.Length,
                        expression.Error?.GetBaseException().Message ?? Strings.Get("Input_Invalid"), expression.Error);
                value = expression.Evaluate()!;
            }
            Check();
            return new(true, new() { ["isSuccess"] = true, ["output"] = value });
        }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            Check();
            var diagnostic = error as ActionExpressionException
                ?? new(ActionExpressionStage.Runtime, formula, 0, formula.Length, error.Message, error);
            return new(false, new() { ["isSuccess"] = false }, diagnostic.Message, diagnostic);
        }
    }
}
