using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Text;

namespace Clockwork.Core;

internal static class ActionSourceFolding
{
    internal readonly record struct Region(int Start, int End);

    internal static Region[] Find(string source)
    {
        var text = SourceText.From(source);
        var root = CSharpSyntaxTree.ParseText(text, new CSharpParseOptions(LanguageVersion.CSharp14)).GetRoot();
        var regions = new List<Region>();
        foreach (var node in root.DescendantNodesAndSelf())
        {
            // Syntax-owned brace pairs exclude braces in comments, strings and interpolation holes.
            if (node.IsKind(SyntaxKind.Interpolation)) continue;
            var tokens = node.ChildTokens().ToArray();
            var open = tokens.FirstOrDefault(token => token.IsKind(SyntaxKind.OpenBraceToken));
            var close = tokens.LastOrDefault(token => token.IsKind(SyntaxKind.CloseBraceToken));
            if (open.IsMissing || close.IsMissing || open.RawKind == 0 || close.RawKind == 0) continue;
            if (text.Lines.GetLineFromPosition(open.SpanStart).LineNumber < text.Lines.GetLineFromPosition(close.SpanStart).LineNumber)
                regions.Add(new(open.SpanStart, close.Span.End));
        }
        return regions.OrderBy(region => region.Start).ThenByDescending(region => region.End).ToArray();
    }
}
