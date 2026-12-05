using Clockwork.I18n;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace Clockwork.Core;

internal static class ActionSpecifiedType
{
    private static readonly CSharpParseOptions ParseOptions = new(LanguageVersion.CSharp14);
    internal static void ValidateSyntax(ActionVariable variable)
    {
        if (variable.CSharpType == null) throw ActionModules.Invalid(variable.Name);
        if (variable.Type != ActionValueType.Specified) return;
        string source = variable.CSharpType;
        if (string.IsNullOrWhiteSpace(source)) throw Error(variable, source, Strings.Lf("Flow_SpecifiedRequired", variable.Name), ActionExpressionStage.Parse);
        var syntax = SyntaxFactory.ParseTypeName(source, options: ParseOptions);
        var diagnostic = syntax.GetDiagnostics().FirstOrDefault(item => item.Severity == DiagnosticSeverity.Error);
        if (diagnostic != null)
            throw new ActionExpressionException(ActionExpressionStage.Parse, source, Math.Clamp(diagnostic.Location.SourceSpan.Start, 0, source.Length),
                Math.Min(diagnostic.Location.SourceSpan.Length, source.Length - Math.Clamp(diagnostic.Location.SourceSpan.Start, 0, source.Length)), diagnostic.GetMessage()).AtVariable(variable.Name);
        if (syntax.ContainsDirectives) throw Error(variable, source, Strings.Get("Input_Invalid"), ActionExpressionStage.Parse);
    }
    private static ActionExpressionException Error(ActionVariable variable, string source, string detail,
        ActionExpressionStage stage = ActionExpressionStage.Conversion, Exception? inner = null)
        => new ActionExpressionException(stage, source, 0, source.Length, detail, inner).AtVariable(variable.Name);
    internal static Type Resolve(ActionVariable variable)
    {
        ValidateSyntax(variable);
        try
        {
            var type = (Type)ActionExpression.Evaluate("$= typeof(" + variable.CSharpType + "\n)", new Dictionary<string, object>());
            if (type == typeof(void) || type.IsByRef || type.IsPointer || type.IsFunctionPointer || type.IsByRefLike
                || type.ContainsGenericParameters || type.IsAbstract && type.IsSealed)
                throw Error(variable, variable.CSharpType, Strings.Lf("Flow_SpecifiedUnsupported", variable.CSharpType));
            return type;
        }
        catch (ActionExpressionException error) when (error.VariableName != variable.Name)
        { throw Error(variable, variable.CSharpType, error.Detail, error.Stage, error); }
    }
    internal static object Assign(ActionVariable variable, object? value, string? source = null)
        => Check(variable, Resolve(variable), value, source ?? variable.CSharpType);
    private static object Check(ActionVariable variable, Type type, object? value, string source)
    {
        if (value == null ? !type.IsValueType || Nullable.GetUnderlyingType(type) != null : type.IsInstanceOfType(value)) return value!;
        throw Error(variable, source, Strings.Lf("Flow_SpecifiedMismatch", variable.Name, variable.CSharpType, value?.GetType().ToString() ?? "null"));
    }
    internal static object Initial(ActionVariable variable, IReadOnlyDictionary<string, object>? values,
        IReadOnlyDictionary<string, ActionValueType>? types)
    {
        var type = Resolve(variable);
        try
        {
            object? value = variable.DefaultValue.Length == 0
                // Activator can invoke a user-defined struct constructor; default(T) must not.
                ? ActionExpression.Evaluate("$= default(" + variable.CSharpType + "\n)", new Dictionary<string, object>())
                : variable.DefaultValue.StartsWith("$=", StringComparison.Ordinal)
                    ? ActionExpression.Evaluate(variable.DefaultValue, values ?? new Dictionary<string, object>(), types) : variable.DefaultValue;
            return Check(variable, type, value, variable.DefaultValue);
        }
        catch (ActionExpressionException error) { throw error.AtVariable(variable.Name); }
    }
}

internal sealed class ActionVariableTypes : Dictionary<string, ActionValueType>
{
    private readonly Dictionary<string, ActionVariable> _definitions;
    private readonly Dictionary<string, bool> _available = new(StringComparer.Ordinal);
    internal ActionVariableTypes(IEnumerable<ActionVariable> variables)
    {
        _definitions = variables.ToDictionary(variable => variable.Name, StringComparer.Ordinal);
        foreach (var (name, variable) in _definitions) Add(name, variable.Type);
    }
    internal object ConvertValue(string name, object? value) => _definitions.TryGetValue(name, out var variable) && variable.Type == ActionValueType.Specified
        ? ActionSpecifiedType.Assign(variable, value) : ActionParameters.ConvertValue(value, this[name]);
    internal string ExpressionType(string name, bool validating, string fallback, bool completing = false)
    {
        if (!_definitions.TryGetValue(name, out var variable)
            || variable.Type != ActionValueType.Specified && !(completing && variable.Type == ActionValueType.Any && variable.CSharpType.Length > 0)) return fallback;
        string type = variable.CSharpType;
        if (validating || completing)
        {
            if (!_available.TryGetValue(type, out bool available)) _available[type] = available = ActionExpression.TypeAvailable(type);
            // Validation permits absent dependencies. Runtime initialization still resolves every declared type.
            if (!available) return "dynamic";
        }
        return type + "\n";
    }
}
