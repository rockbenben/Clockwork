using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;

namespace Clockwork.Core;

internal sealed class ActionScriptDebugSymbols(CSharpCompilation compilation)
{
    private const string Annotation = "Clockwork.DebugPoint";
    private readonly SemanticModel _model = compilation.GetSemanticModel(compilation.SyntaxTrees.Single());
    private readonly Dictionary<string, ActionScriptSequencePoint> _points = new(StringComparer.Ordinal);
    internal IReadOnlyList<ActionScriptSequencePoint> Points => Array.AsReadOnly(_points.Values.OrderBy(point => point.Offset).ToArray());
    internal bool HasExcludedRegions { get; private set; } = compilation.SyntaxTrees.Single().GetRoot().DescendantNodes().Any(node => node is AnonymousFunctionExpressionSyntax);
    internal static SyntaxNode Mark(SyntaxNode root, string source, int prefixLength) => new Marker(SourceText.From(source), prefixLength).Visit(root)!;
    private sealed class Marker(SourceText text, int prefixLength) : CSharpSyntaxRewriter
    {
        public override SyntaxNode? Visit(SyntaxNode? node)
        {
            var result = base.Visit(node);
            if (node == null || result == null || node is not (StatementSyntax or MethodDeclarationSyntax)
                && node.Parent is not DoStatementSyntax && node.Parent is not ForStatementSyntax) return result;
            int offset = node.SpanStart - prefixLength;
            if (offset < 0 || offset >= text.Length) return result;
            var position = text.Lines.GetLinePosition(offset);
            return result.WithAdditionalAnnotations(new SyntaxAnnotation(Annotation, offset + "," + (position.Line + 1) + "," + (position.Character + 1)));
        }
    }
    internal static string Name(SyntaxNode node) => node.AncestorsAndSelf().FirstOrDefault(item => item is MethodDeclarationSyntax or LocalFunctionStatementSyntax) switch {
        MethodDeclarationSyntax method => method.Identifier.ValueText, LocalFunctionStatementSyntax local => local.Identifier.ValueText, _ => "",
    };
    internal static string? Position(SyntaxNode node)
    {
        var data = node.GetAnnotations(Annotation).FirstOrDefault()?.Data?.Split(',');
        return data == null ? null : data[1] + ", " + data[2];
    }
    internal StatementSyntax? Check(SyntaxNode node, bool loopBody = false, SyntaxNode? location = null, string? role = null)
    {
        if (node.Ancestors().Any(item => item is AnonymousFunctionExpressionSyntax)) { HasExcludedRegions = true; return null; }
        if (node is LocalFunctionStatementSyntax || node is BlockSyntax && !loopBody) return null;
        var data = (location ?? node).GetAnnotations(Annotation).FirstOrDefault()?.Data?.Split(',');
        if (data == null) return null;
        SyntaxNode scope = node switch { MethodDeclarationSyntax method => (SyntaxNode?)method.Body ?? method.ExpressionBody!.Expression,
            LocalFunctionStatementSyntax local => (SyntaxNode?)local.Body ?? local.ExpressionBody!.Expression, _ => node };
        var flow = _model.AnalyzeDataFlow(scope);
        if (flow?.Succeeded != true) { HasExcludedRegions = true; return null; }
        var symbols = _model.LookupSymbols(scope.SpanStart).Where(symbol => symbol is ILocalSymbol or IParameterSymbol)
            .Where(symbol => symbol.DeclaringSyntaxReferences.All(reference => reference.Span.Start < scope.SpanStart))
            .GroupBy(symbol => symbol.Name, StringComparer.Ordinal).Select(group => group.First()).OrderBy(symbol => symbol.Name, StringComparer.Ordinal).ToArray();
        var locals = new List<ActionScriptDebugLocal>(); var values = new List<string>();
        foreach (var symbol in symbols.Take(128))
        {
            var type = symbol is ILocalSymbol local ? local.Type : ((IParameterSymbol)symbol).Type;
            var unavailable = !flow.DefinitelyAssignedOnEntry.Contains(symbol, SymbolEqualityComparer.Default) ? ActionScriptDebugUnavailable.Unassigned
                : type.IsRefLikeType || type.TypeKind is TypeKind.Pointer or TypeKind.FunctionPointer || type is ITypeParameterSymbol { AllowsRefLikeType: true }
                    ? ActionScriptDebugUnavailable.Unboxable : ActionScriptDebugUnavailable.None;
            locals.Add(new(symbol.Name, type.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat), unavailable) {
                ExpressionType = type.IsAnonymousType ? "dynamic" : type.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat),
            });
            if (unavailable == ActionScriptDebugUnavailable.None)
                values.Add("(object?)" + (SyntaxFacts.GetKeywordKind(symbol.Name) != SyntaxKind.None ? "@" : "") + symbol.Name);
        }
        string id = data[0] + ":" + (role ?? (loopBody ? "loop" : "statement"));
        _points[id] = new(id, int.Parse(data[0], System.Globalization.CultureInfo.InvariantCulture), int.Parse(data[1], System.Globalization.CultureInfo.InvariantCulture),
            int.Parse(data[2], System.Globalization.CultureInfo.InvariantCulture), Name(node), Array.AsReadOnly(locals.ToArray()), Math.Max(0, symbols.Length - locals.Count));
        return SyntaxFactory.ParseStatement("__cw_runtime.DebugCheckpoint(" + SymbolDisplay.FormatLiteral(id, true) + ", new object?[] { " + string.Join(", ", values) + " });");
    }
}
