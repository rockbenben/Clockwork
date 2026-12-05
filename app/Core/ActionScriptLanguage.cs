using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Clockwork.Core;

internal sealed class ActionScriptLanguage(string source, Func<(SemanticModel Model, int PrefixLength)>? modelFactory = null)
{
    internal sealed record Item(string Name, string Text, string[] Signatures)
    {
        public string Description => string.Join("\n", Signatures);
    }
    internal sealed record Completion(int Start, int Length, Item[] Items);
    private (SemanticModel Model, int PrefixLength)? _context;
    private (SemanticModel Model, int PrefixLength) Context => _context ??= modelFactory?.Invoke() ?? ActionScriptCompiler.EditorModel(source);
    private static readonly SymbolDisplayFormat Display = new(
        typeQualificationStyle: SymbolDisplayTypeQualificationStyle.NameAndContainingTypes,
        genericsOptions: SymbolDisplayGenericsOptions.IncludeTypeParameters,
        memberOptions: SymbolDisplayMemberOptions.IncludeContainingType | SymbolDisplayMemberOptions.IncludeType | SymbolDisplayMemberOptions.IncludeParameters,
        parameterOptions: SymbolDisplayParameterOptions.IncludeType | SymbolDisplayParameterOptions.IncludeName | SymbolDisplayParameterOptions.IncludeDefaultValue | SymbolDisplayParameterOptions.IncludeParamsRefOut,
        miscellaneousOptions: SymbolDisplayMiscellaneousOptions.UseSpecialTypes | SymbolDisplayMiscellaneousOptions.IncludeNullableReferenceTypeModifier | SymbolDisplayMiscellaneousOptions.EscapeKeywordIdentifiers);

    private static bool Offered(ISymbol symbol) => !symbol.IsImplicitlyDeclared && !symbol.Name.StartsWith("__cw_", StringComparison.Ordinal)
        && symbol.Name is not ("ClockworkScript" or "ClockworkExpression") && symbol.CanBeReferencedByName
        && symbol is IMethodSymbol { MethodKind: MethodKind.Ordinary or MethodKind.ReducedExtension } or IPropertySymbol or IFieldSymbol or ILocalSymbol or IParameterSymbol or INamedTypeSymbol or INamespaceSymbol;
    private static string Signature(ISymbol symbol) => symbol.ToDisplayString(Display).Replace("ClockworkScript.", "", StringComparison.Ordinal);
    internal bool CodePosition(int offset, bool strings = false)
    {
        if (offset < 0 || offset > source.Length) return false;
        var (model, prefix) = Context; var root = model.SyntaxTree.GetRoot(); int position = prefix + Math.Max(0, offset - 1);
        var trivia = root.FindTrivia(position, findInsideTrivia: true);
        if (trivia.Kind() is SyntaxKind.SingleLineCommentTrivia or SyntaxKind.MultiLineCommentTrivia or SyntaxKind.DocumentationCommentExteriorTrivia or SyntaxKind.DisabledTextTrivia) return false;
        if (strings) return true;
        return root.FindToken(position).Kind() is not (SyntaxKind.StringLiteralToken or SyntaxKind.CharacterLiteralToken or SyntaxKind.InterpolatedStringTextToken
            or SyntaxKind.SingleLineRawStringLiteralToken or SyntaxKind.MultiLineRawStringLiteralToken or SyntaxKind.Utf8StringLiteralToken or SyntaxKind.Utf8SingleLineRawStringLiteralToken or SyntaxKind.Utf8MultiLineRawStringLiteralToken);
    }

    internal Completion Complete(int offset)
    {
        if (!CodePosition(offset)) return new(offset, 0, []);
        int start = offset, end = offset;
        while (start > 0 && SyntaxFacts.IsIdentifierPartCharacter(source[start - 1])) start--;
        if (start > 0 && source[start - 1] == '@') start--;
        while (end < source.Length && SyntaxFacts.IsIdentifierPartCharacter(source[end])) end++;
        string filter = source[start..offset].TrimStart('@');
        var (model, prefix) = Context; int position = prefix + offset;
        var root = model.SyntaxTree.GetRoot(); ExpressionSyntax? receiver = null;
        bool AtName(SimpleNameSyntax name, SyntaxToken dot) => dot.Span.End <= position && (name.IsMissing
            ? position <= name.SpanStart
            : name.SpanStart <= position && position <= name.Span.End);
        var access = root.DescendantNodes().OfType<MemberAccessExpressionSyntax>().LastOrDefault(node => AtName(node.Name, node.OperatorToken));
        if (access != null) receiver = access.Expression;
        else
        {
            var binding = root.DescendantNodes().OfType<MemberBindingExpressionSyntax>().LastOrDefault(node => AtName(node.Name, node.OperatorToken));
            if (binding != null) receiver = binding.Ancestors().OfType<ConditionalAccessExpressionSyntax>().FirstOrDefault()?.Expression;
        }
        IEnumerable<ISymbol> symbols;
        if (receiver != null)
        {
            var symbol = model.GetSymbolInfo(receiver).Symbol;
            var container = symbol as INamespaceOrTypeSymbol ?? model.GetTypeInfo(receiver).Type;
            if (container == null) return new(start, end - start, []);
            bool isType = symbol is INamespaceOrTypeSymbol;
            symbols = model.LookupSymbols(position, container, includeReducedExtensionMethods: true).Where(member => isType ? member.IsStatic || member is INamespaceOrTypeSymbol : !member.IsStatic);
        }
        else if (start > 0 && source[start - 1] == '.') return new(start, end - start, []);
        else symbols = model.LookupSymbols(prefix + (start < offset ? start : Math.Max(0, offset - 1)));
        var items = symbols.Where(Offered).Where(symbol => symbol.Name.StartsWith(filter, StringComparison.OrdinalIgnoreCase))
            .GroupBy(symbol => symbol.Name, StringComparer.Ordinal).OrderBy(group => group.Key, StringComparer.Ordinal)
            .Select(group => new Item(group.Key, SyntaxFacts.GetKeywordKind(group.Key) != SyntaxKind.None ? "@" + group.Key : group.Key,
                group.Select(Signature).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray())).ToArray();
        return new(start, end - start, items);
    }

    internal string[] Describe(int offset)
    {
        if (offset < 0 || offset >= source.Length || !CodePosition(offset + 1)) return [];
        var (model, prefix) = Context; var token = model.SyntaxTree.GetRoot().FindToken(prefix + offset);
        if (!token.IsKind(SyntaxKind.IdentifierToken)) return [];
        var node = token.Parent; if (node == null) return [];
        var info = model.GetSymbolInfo(node); var symbol = info.Symbol ?? model.GetDeclaredSymbol(node);
        IEnumerable<ISymbol> symbols = symbol != null ? new[] { symbol } : info.CandidateSymbols;
        return symbols.Where(Offered).Select(Signature).Distinct().ToArray();
    }

    internal string[] Signatures(int offset)
    {
        if (!CodePosition(offset, strings: true)) return [];
        var (model, prefix) = Context; int position = prefix + offset;
        var arguments = model.SyntaxTree.GetRoot().DescendantNodes().OfType<ArgumentListSyntax>()
            .Where(list => list.OpenParenToken.Span.End <= position && (list.CloseParenToken.IsMissing ? position <= list.Span.End : position <= list.CloseParenToken.SpanStart))
            .OrderByDescending(list => list.SpanStart).FirstOrDefault();
        IEnumerable<IMethodSymbol> methods;
        if (arguments?.Parent is InvocationExpressionSyntax call) methods = model.GetMemberGroup(call.Expression).OfType<IMethodSymbol>().Where(Offered);
        else if (arguments?.Parent is ObjectCreationExpressionSyntax or ImplicitObjectCreationExpressionSyntax
            && model.GetTypeInfo(arguments.Parent).Type is INamedTypeSymbol type)
            methods = type.InstanceConstructors.Where(method => model.IsAccessible(position, method));
        else return [];
        return methods.Select(Signature).Distinct().Order(StringComparer.Ordinal).ToArray();
    }
}
