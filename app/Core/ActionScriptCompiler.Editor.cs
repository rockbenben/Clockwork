using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Clockwork.Core;

public static partial class ActionScriptCompiler
{
    internal static (SemanticModel Model, int PrefixLength) EditorModel(string source)
    {
        var code = Prefix + source + "\n#line default\n}";
        var root = CSharpSyntaxTree.ParseText(code, Options).GetRoot(); var chars = code.ToCharArray();
        foreach (var node in root.DescendantNodes().Where(node => node.SpanStart >= Prefix.Length))
        {
            var modifiers = node switch { MethodDeclarationSyntax method => method.Modifiers, LocalFunctionStatementSyntax local => local.Modifiers, _ => default };
            foreach (var token in modifiers.Where(token => token.Kind() is SyntaxKind.PublicKeyword or SyntaxKind.PrivateKeyword or SyntaxKind.ProtectedKeyword or SyntaxKind.InternalKeyword or SyntaxKind.StaticKeyword))
                // Mirror execution modifier removal while preserving every original source offset.
                Array.Fill(chars, ' ', token.SpanStart, token.Span.Length);
        }
        var tree = CSharpSyntaxTree.ParseText(new string(chars), Options);
        return (Compilation(tree).GetSemanticModel(tree), Prefix.Length);
    }
}
