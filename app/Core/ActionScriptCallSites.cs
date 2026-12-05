using System.Globalization;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Operations;

namespace Clockwork.Core;

internal sealed class ActionScriptCallSites
{
    private const string Annotation = "Clockwork.ApiCall";
    private readonly Dictionary<(int Start, int Length), string> _calls = [];
    private readonly Dictionary<IMethodSymbol, string> _helpers = new(SymbolEqualityComparer.Default);
    private readonly Dictionary<(int Start, int Length), string> _properties = [];
    private readonly Dictionary<IPropertySymbol, string> _propertyHelpers = new(SymbolEqualityComparer.Default);
    private static readonly SymbolDisplayFormat Types = SymbolDisplayFormat.FullyQualifiedFormat.WithMiscellaneousOptions(
        SymbolDisplayFormat.FullyQualifiedFormat.MiscellaneousOptions | SymbolDisplayMiscellaneousOptions.IncludeNullableReferenceTypeModifier);

    private sealed class Marker : CSharpSyntaxRewriter
    {
        private static SyntaxNode Tag(SyntaxNode visited, SyntaxNode original)
        {
            // Modifier cleanup can change both spans and lines in the later semantic tree.
            var position = original.GetLocation().GetMappedLineSpan().StartLinePosition;
            return visited.WithAdditionalAnnotations(new SyntaxAnnotation(Annotation,
                original.SpanStart.ToString(CultureInfo.InvariantCulture) + "," + original.Span.Length.ToString(CultureInfo.InvariantCulture)
                + "," + (position.Line + 1).ToString(CultureInfo.InvariantCulture) + "," + (position.Character + 1).ToString(CultureInfo.InvariantCulture)));
        }
        public override SyntaxNode? VisitInvocationExpression(InvocationExpressionSyntax node)
            => Tag(base.VisitInvocationExpression(node)!, node);
        public override SyntaxNode? VisitMemberAccessExpression(MemberAccessExpressionSyntax node) => Tag(base.VisitMemberAccessExpression(node)!, node);
        public override SyntaxNode? VisitMemberBindingExpression(MemberBindingExpressionSyntax node) => Tag(base.VisitMemberBindingExpression(node)!, node);
    }
    internal static CompilationUnitSyntax Mark(CompilationUnitSyntax source) => (CompilationUnitSyntax)new Marker().Visit(source)!;
    private static (int Start, int Length) Key(SyntaxNode node)
    {
        var data = node.GetAnnotations(Annotation).Single().Data!.Split(',');
        return (int.Parse(data[0], CultureInfo.InvariantCulture), int.Parse(data[1], CultureInfo.InvariantCulture));
    }
    private static (int Line, int Column) Position(SyntaxNode node)
    {
        var data = node.GetAnnotations(Annotation).Single().Data!.Split(',');
        return (int.Parse(data[2], CultureInfo.InvariantCulture), int.Parse(data[3], CultureInfo.InvariantCulture));
    }

    internal ActionScriptCallSites(CSharpCompilation compilation)
    {
        var tree = compilation.SyntaxTrees.Single(); var model = compilation.GetSemanticModel(tree);
        bool IsData(SyntaxNode node)
        {
            if (node.Ancestors().OfType<AnonymousFunctionExpressionSyntax>().Any(lambda => model.GetTypeInfo(lambda).ConvertedType is INamedTypeSymbol type
                && type.OriginalDefinition.MetadataName == "Expression`1" && type.ContainingNamespace.ToDisplayString() == "System.Linq.Expressions")) return true;
            if (node.Ancestors().OfType<InvocationExpressionSyntax>().Any(call => model.GetOperation(call) is INameOfOperation)) return true;
            foreach (var argument in node.Ancestors().OfType<ArgumentSyntax>())
            {
                if (argument.Parent?.Parent is not { } parent) continue;
                var arguments = model.GetOperation(parent) switch {
                    IInvocationOperation call => call.Arguments,
                    IObjectCreationOperation creation => creation.Arguments,
                    IPropertyReferenceOperation property => property.Arguments,
                    _ => default,
                };
                if (arguments.IsDefault) continue;
                var parameter = arguments.FirstOrDefault(a => a.Syntax == argument)?.Parameter;
                if (parameter != null && arguments.Any(a => a.IsImplicit && a.Parameter?.GetAttributes().Any(attribute =>
                    attribute.AttributeClass?.ToDisplayString() == "System.Runtime.CompilerServices.CallerArgumentExpressionAttribute"
                    && attribute.ConstructorArguments.Length == 1 && Equals(attribute.ConstructorArguments[0].Value, parameter.Name)) == true)) return true;
            }
            return false;
        }
        foreach (var call in tree.GetRoot().DescendantNodes().OfType<InvocationExpressionSyntax>())
        {
            if (call.Expression is not MemberAccessExpressionSyntax and not MemberBindingExpressionSyntax
                || model.GetSymbolInfo(call).Symbol is not IMethodSymbol method || method.IsGenericMethod && method.ContainingType.Name != "ActionScriptState" || method.Parameters.Any(p => p.RefKind != RefKind.None)
                || method.ContainingNamespace.ToDisplayString() != "Clockwork.Core"
                || method.ContainingType.Name is not "ActionScriptApi" and not "ActionScriptClipboard" and not "ActionScriptActions" and not "ActionScriptSelection" and not "ActionScriptFiles" and not "ActionScriptState" and not "ActionScriptProcess" and not "Img") continue;
            if (IsData(call)) continue;
            if (!_helpers.TryGetValue(method, out var helper)) { helper = "__cw_api" + _helpers.Count; _helpers.Add(method, helper); }
            _calls.Add(Key(call), helper);
        }
        foreach (var member in tree.GetRoot().DescendantNodes().Where(node => node is MemberAccessExpressionSyntax or MemberBindingExpressionSyntax))
        {
            if (model.GetSymbolInfo(member).Symbol is not IPropertySymbol property || property.IsStatic || property.IsIndexer
                || property.ContainingNamespace.ToDisplayString() != "Clockwork.Core"
                || (property.ContainingType.Name, property.Name) is not (("Img", "Width" or "Height") or ("Win", "Title" or "Process") or ("Ctx", "Mouse"))
                || IsData(member)) continue;
            if (!_propertyHelpers.TryGetValue(property, out var helper)) { helper = "__cw_property" + _propertyHelpers.Count; _propertyHelpers.Add(property, helper); }
            _properties.Add(Key(member), helper);
        }
    }

    internal ExpressionSyntax RewriteProperty(ExpressionSyntax original, ExpressionSyntax visited)
    {
        if (!_properties.TryGetValue(Key(original), out var helper)) return visited;
        var position = Position(original);
        var name = SyntaxFactory.IdentifierName(helper);
        var call = visited switch {
            MemberAccessExpressionSyntax access => (ExpressionSyntax)access.WithName(name.WithTriviaFrom(access.Name)),
            MemberBindingExpressionSyntax binding => binding.WithName(name.WithTriviaFrom(binding.Name)),
            _ => throw new InvalidOperationException(),
        };
        var arguments = SyntaxFactory.ParseArgumentList("(__cw_runtime, " + position.Line.ToString(CultureInfo.InvariantCulture) + ", " + position.Column.ToString(CultureInfo.InvariantCulture) + ")");
        var property = visited is MemberAccessExpressionSyntax member ? member.Name : ((MemberBindingExpressionSyntax)visited).Name;
        // Keep the final property name so C# anonymous and tuple projections retain their inferred names.
        return SyntaxFactory.MemberAccessExpression(SyntaxKind.SimpleMemberAccessExpression, SyntaxFactory.InvocationExpression(call, arguments), property.WithoutTrivia()).WithTriviaFrom(visited);
    }

    internal InvocationExpressionSyntax Rewrite(InvocationExpressionSyntax original, InvocationExpressionSyntax visited)
    {
        if (!_calls.TryGetValue(Key(original), out var helper)) return visited;
        var position = Position(original);
        var name = SyntaxFactory.IdentifierName(helper);
        var expression = visited.Expression switch {
            MemberAccessExpressionSyntax member => (ExpressionSyntax)member.WithName(name.WithTriviaFrom(member.Name)),
            MemberBindingExpressionSyntax binding => binding.WithName(name.WithTriviaFrom(binding.Name)),
            _ => visited.Expression,
        };
        var prefix = new[] { SyntaxFactory.Argument(SyntaxFactory.IdentifierName("__cw_runtime")),
            SyntaxFactory.Argument(SyntaxFactory.LiteralExpression(SyntaxKind.NumericLiteralExpression, SyntaxFactory.Literal(position.Line))),
            SyntaxFactory.Argument(SyntaxFactory.LiteralExpression(SyntaxKind.NumericLiteralExpression, SyntaxFactory.Literal(position.Column))) };
        return visited.WithExpression(expression).WithArgumentList(visited.ArgumentList.WithArguments(visited.ArgumentList.Arguments.InsertRange(0, prefix)));
    }

    internal string Source()
    {
        var methods = _helpers.Select(pair => {
            var method = pair.Key; string type = method.ContainingType.ToDisplayString(Types);
            string parameters = string.Join("", method.Parameters.Select(p => ", " + p.Type.ToDisplayString(Types) + " @" + p.Name
                + (p.HasExplicitDefaultValue ? " = " + (p.ExplicitDefaultValue == null ? "default" : System.Text.Json.JsonSerializer.Serialize(p.ExplicitDefaultValue)) : "")));
            string arguments = string.Join(", ", method.Parameters.Select(p => "@" + p.Name));
            string owner = method.ContainingType.Name;
            string types = method.IsGenericMethod ? "<" + string.Join(",", method.TypeArguments.Select(type => type.ToDisplayString(Types))) + ">" : "";
            string operation = owner == "ActionScriptApi" ? method.Name : (owner == "Img" ? owner : owner["ActionScript".Length..]) + "." + method.Name;
            return "public static " + method.ReturnType.ToDisplayString(Types) + " " + pair.Value + "(this " + type
                + " __cw_target, global::Clockwork.Core.ActionScriptExecution __cw_execution, int __cw_line, int __cw_column" + parameters + ") { "
                + "try { " + (method.ReturnsVoid ? "" : "return ") + "__cw_target.@" + method.Name + types + "(" + arguments + "); } "
                + "catch (global::Clockwork.Core.ActionApiException __cw_error) { __cw_execution.LocateApiError(__cw_error, "
                + System.Text.Json.JsonSerializer.Serialize(operation) + ", __cw_line, __cw_column); throw; } }";
        });
        // Forward already evaluated arguments instead of capturing them in lambdas, which forbids ref-struct locals.
        var properties = _propertyHelpers.Select(pair => {
            var property = pair.Key; string type = property.ContainingType.ToDisplayString(Types), result = property.Type.ToDisplayString(Types);
            string wrapper = pair.Value + "_Value", operation = property.ContainingType.Name + "." + property.Name;
            return "public readonly struct " + wrapper + " { private readonly " + type + " __cw_target; private readonly global::Clockwork.Core.ActionScriptExecution __cw_execution; private readonly int __cw_line, __cw_column; "
                + "public " + wrapper + "(" + type + " target, global::Clockwork.Core.ActionScriptExecution execution, int line, int column) { __cw_target=target; __cw_execution=execution; __cw_line=line; __cw_column=column; } "
                + "public " + result + " @" + property.Name + " { get { try { return __cw_target.@" + property.Name + "; } catch (global::Clockwork.Core.ActionApiException error) { __cw_execution.LocateApiError(error, "
                + System.Text.Json.JsonSerializer.Serialize(operation) + ", __cw_line, __cw_column); throw; } } } } "
                + "public static " + wrapper + " " + pair.Value + "(this " + type + " target, global::Clockwork.Core.ActionScriptExecution execution, int line, int column) => new(target, execution, line, column);";
        });
        return "\npublic static class ClockworkScriptApiCalls { " + string.Join("\n", methods.Concat(properties)) + " }";
    }
}
