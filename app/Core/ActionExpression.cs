using System.IO;
using System.Runtime.Loader;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Clockwork.Core;

public static partial class ActionExpression
{
    private sealed class Compiled(AssemblyLoadContext context, Func<IReadOnlyDictionary<string, object>, object> run)
    {
        public Func<IReadOnlyDictionary<string, object>, object> Run { get; } = run;
        public void Unload() => context.Unload();
    }

    private sealed record Source(string Original, string Code, int[] Map, int[] Ends)
    {
        public (int Offset, int Length) Span(int start, int length)
        {
            int first = Map[Math.Clamp(start, 0, Map.Length - 1)];
            int last = Ends[Math.Clamp(start + Math.Max(0, length - 1), 0, Map.Length - 1)];
            return (first, Math.Max(0, last - first));
        }
    }

    private static readonly object Gate = new();
    private static readonly Dictionary<string, Compiled> Cache = new(StringComparer.Ordinal);
    private static readonly Queue<string> CacheOrder = new();
    private static readonly Lazy<MetadataReference[]> References = ActionCSharpReferences.Loaded;
    private static readonly CSharpParseOptions ParseOptions = new(LanguageVersion.CSharp14);
    private const string Prefix = """
        using System;
        using System.IO;
        using System.Linq;
        using System.Data;
        using System.Collections.Generic;
        using System.Text;
        using System.Text.RegularExpressions;
        using Newtonsoft.Json;
        using Newtonsoft.Json.Linq;
        using Clockwork.Core;
        public static class ClockworkExpression
        {
            public static object Run(IReadOnlyDictionary<string, object> __cw_values) => (object)(
        """;
    private const string Suffix = ");\n}";

    public static void Validate(string text, IReadOnlyDictionary<string, ActionValueType> types)
    {
        var source = Rewrite(text, types, validating: true);
        GetCompiled(source);
    }

    public static object Evaluate(string text, IReadOnlyDictionary<string, object> values,
                                  IReadOnlyDictionary<string, ActionValueType>? types = null)
    {
        types ??= values.ToDictionary(p => p.Key, p => ValueType(p.Value), StringComparer.Ordinal);
        var source = Rewrite(text, types);
        foreach (var name in ReferencedVariables(text, types.Keys))
            if (!values.ContainsKey(name.Name))
                throw new ActionExpressionException(ActionExpressionStage.Runtime, text, name.Offset, name.Length, name.Name);
        var frame = values.ToDictionary(p => p.Key, p => types.TryGetValue(p.Key, out var type) && type is ActionValueType.Number or ActionValueType.Integer or ActionValueType.DateTime or ActionValueType.Dictionary or ActionValueType.Table
            ? ActionParameters.ConvertValue(p.Value, type) : p.Value, StringComparer.Ordinal);
        try { return GetCompiled(source).Run(frame); }
        catch (ActionExpressionException) { throw; }
        catch (Exception ex)
        {
            throw new ActionExpressionException(ActionExpressionStage.Runtime, text, 2, Math.Max(0, text.Length - 2), ex.Message, ex);
        }
    }

    private static ActionValueType ValueType(object? value) => value switch
    {
        string or char => ActionValueType.Text, bool => ActionValueType.Boolean,
        byte or sbyte or short or ushort or int or uint or long => ActionValueType.Integer,
        ulong or float or double or decimal => ActionValueType.Number, DateTime => ActionValueType.DateTime,
        System.Data.DataTable => ActionValueType.Table,
        Newtonsoft.Json.Linq.JToken => ActionValueType.Any,
        IReadOnlyDictionary<string, object> => ActionValueType.Dictionary,
        IReadOnlyList<object> => ActionValueType.List, _ => ActionValueType.Any,
    };

    private static string TypeName(ActionValueType type) => type switch
    {
        ActionValueType.Text => "string", ActionValueType.Boolean => "bool", ActionValueType.Number => "double",
        ActionValueType.Integer => "long", ActionValueType.DateTime => "global::System.DateTime",
        ActionValueType.Image => "global::System.Windows.Media.Imaging.BitmapSource",
        ActionValueType.Table => "global::System.Data.DataTable",
        ActionValueType.Dictionary => "global::System.Collections.Generic.Dictionary<string, object>",
        ActionValueType.List => "global::System.Collections.Generic.IReadOnlyList<object>", _ => "dynamic",
    };

    internal static bool IsVariableName(string name)
    {
        var token = SyntaxFactory.ParseToken(name);
        return (token.IsKind(SyntaxKind.IdentifierToken) || SyntaxFacts.IsKeywordKind(token.Kind()))
            && !token.ContainsDiagnostics && token.Text == name && token.ValueText == name;
    }

    public static IEnumerable<(string Name, int Offset, int Length)> ReferencedVariables(string text, IEnumerable<string>? declaredNames = null)
    {
        var tokens = SyntaxFactory.ParseTokens(text.Length >= 2 ? text[2..] : "", options: ParseOptions).ToArray();
        for (int i = 0; i + 2 < tokens.Length; i++)
        {
            var first = tokens[i];
            var name = tokens[i + 1];
            var last = tokens[i + 2];
            if (first.IsKind(SyntaxKind.OpenBraceToken) && (name.IsKind(SyntaxKind.IdentifierToken)
                    || SyntaxFacts.IsKeywordKind(name.Kind()) && declaredNames?.Contains(name.ValueText, StringComparer.Ordinal) == true)
                && last.IsKind(SyntaxKind.CloseBraceToken) && first.Span.End == name.SpanStart && name.Span.End == last.SpanStart)
                yield return (name.ValueText, first.SpanStart + 2, last.Span.End - first.SpanStart);
        }
    }

    private static Source Rewrite(string text, IReadOnlyDictionary<string, ActionValueType> types, bool validating = false, bool completing = false)
    {
        if (!text.StartsWith("$=", StringComparison.Ordinal)) throw ActionModules.Invalid("$=");
        var builder = new StringBuilder();
        var map = new List<int>();
        var ends = new List<int>();
        int copied = 2;
        foreach (var (name, offset, length) in ReferencedVariables(text, types.Keys))
        {
            if (!types.TryGetValue(name, out var type))
                throw new ActionExpressionException(ActionExpressionStage.Compile, text, offset, length, name);
            for (; copied < offset; copied++) { builder.Append(text[copied]); map.Add(copied); ends.Add(copied + 1); }
            var key = SymbolDisplay.FormatLiteral(name, true);
            string typeName = types is ActionVariableTypes declared ? declared.ExpressionType(name, validating, TypeName(type), completing) : TypeName(type);
            var replacement = "((" + typeName + ")__cw_values[" + key + "])";
            builder.Append(replacement);
            map.AddRange(Enumerable.Repeat(offset, replacement.Length));
            ends.AddRange(Enumerable.Repeat(offset + length, replacement.Length));
            copied = offset + length;
        }
        for (; copied < text.Length; copied++) { builder.Append(text[copied]); map.Add(copied); ends.Add(copied + 1); }
        map.Add(text.Length);
        ends.Add(text.Length);
        return new(text, builder.ToString(), map.ToArray(), ends.ToArray());
    }

    private static Compiled GetCompiled(Source source)
    {
        // Cache code only. Every invocation reads its current variable frame.
        string key = source.Original + "\0" + source.Code;
        lock (Gate)
        {
            if (Cache.TryGetValue(key, out var existing)) return existing;
            var compiled = Compile(source);
            if (Cache.Count >= 128)
            {
                var oldest = CacheOrder.Dequeue();
                Cache[oldest].Unload();
                Cache.Remove(oldest);
            }
            Cache.Add(key, compiled);
            CacheOrder.Enqueue(key);
            return compiled;
        }
    }

    private static CSharpCompilation Compilation(string code) => CSharpCompilation.Create(
        "ClockworkExpression_" + Guid.NewGuid().ToString("N"),
        [CSharpSyntaxTree.ParseText(Prefix + code + Suffix, ParseOptions)],
        References.Value, new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary,
            optimizationLevel: OptimizationLevel.Release));
    internal static bool TypeAvailable(string type)
        => !Compilation("typeof(" + type + "\n)").GetDiagnostics().Any(item => item.Severity == DiagnosticSeverity.Error);
    internal static string TypeSignature(string type)
    {
        var compilation = Compilation("typeof(" + type + "\n)");
        if (!compilation.GetDiagnostics().Any(item => item.Severity == DiagnosticSeverity.Error))
        {
            var tree = compilation.SyntaxTrees.Single(); var operand = tree.GetRoot().DescendantNodes().OfType<TypeOfExpressionSyntax>().Single().Type;
            if (compilation.GetSemanticModel(tree).GetTypeInfo(operand).Type is { } symbol)
                return symbol.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
        }
        return string.Concat(SyntaxFactory.ParseTypeName(type, options: ParseOptions).DescendantTokens().Select(token => token.Text));
    }

    private static Compiled Compile(Source source)
    {
        var compilation = Compilation(source.Code);
        var syntaxErrors = compilation.SyntaxTrees.Single().GetDiagnostics();
        var error = syntaxErrors.Concat(compilation.GetDiagnostics()).FirstOrDefault(d => d.Severity == DiagnosticSeverity.Error);
        if (error != null)
        {
            var (offset, length) = source.Span(error.Location.SourceSpan.Start - Prefix.Length, error.Location.SourceSpan.Length);
            var stage = syntaxErrors.Any(d => d.Severity == DiagnosticSeverity.Error)
                ? ActionExpressionStage.Parse : ActionExpressionStage.Compile;
            throw new ActionExpressionException(stage, source.Original, offset, length, error.GetMessage());
        }

        var parsed = SyntaxFactory.ParseExpression(source.Code, options: ParseOptions);
        var instrumented = (ExpressionSyntax)new RuntimeLocations(source).Visit(parsed)!;
        var guarded = Compilation(instrumented.ToFullString());
        // A guard must not change valid C# typing or declaration scope.
        if (!guarded.GetDiagnostics().Any(d => d.Severity == DiagnosticSeverity.Error)) compilation = guarded;
        using var bytes = new MemoryStream();
        var emitted = compilation.Emit(bytes);
        if (!emitted.Success)
        {
            var detail = emitted.Diagnostics.First(d => d.Severity == DiagnosticSeverity.Error).GetMessage();
            throw new ActionExpressionException(ActionExpressionStage.Compile, source.Original, 2, source.Original.Length - 2, detail);
        }
        bytes.Position = 0;
        var context = new AssemblyLoadContext(compilation.AssemblyName, isCollectible: true);
        try
        {
            var assembly = context.LoadFromStream(bytes);
            var run = assembly.GetType("ClockworkExpression")!.GetMethod("Run")!
                .CreateDelegate<Func<IReadOnlyDictionary<string, object>, object>>();
            return new(context, run);
        }
        catch { context.Unload(); throw; }
    }

    private sealed class RuntimeLocations(Source source) : CSharpSyntaxRewriter
    {
        private ExpressionSyntax Guard(ExpressionSyntax original, ExpressionSyntax visited)
        {
            var (offset, length) = source.Span(original.SpanStart, original.Span.Length);
            return SyntaxFactory.ParseExpression(
                "global::Clockwork.Core.ActionExpression.Guard(() => (" + visited.ToFullString() + "), "
                + SymbolDisplay.FormatLiteral(source.Original, true) + ", " + offset + ", " + length + ")");
        }

        public override SyntaxNode? VisitBinaryExpression(BinaryExpressionSyntax node)
        {
            var visited = (ExpressionSyntax)base.VisitBinaryExpression(node)!;
            return node.IsKind(SyntaxKind.DivideExpression) || node.IsKind(SyntaxKind.ModuloExpression) ? Guard(node, visited) : visited;
        }

        public override SyntaxNode? VisitElementAccessExpression(ElementAccessExpressionSyntax node)
            => Guard(node, (ExpressionSyntax)base.VisitElementAccessExpression(node)!);

        public override SyntaxNode? VisitInvocationExpression(InvocationExpressionSyntax node)
        {
            var visited = (ExpressionSyntax)base.VisitInvocationExpression(node)!;
            return node.Expression.ToString() == "nameof" ? visited : Guard(node, visited);
        }

        public override SyntaxNode? VisitMemberAccessExpression(MemberAccessExpressionSyntax node)
        {
            var visited = (ExpressionSyntax)base.VisitMemberAccessExpression(node)!;
            return node.Parent is InvocationExpressionSyntax or MemberAccessExpressionSyntax ? visited : Guard(node, visited);
        }
    }

    public static T Guard<T>(Func<T> evaluate, string source, int offset, int length)
    {
        try { return evaluate(); }
        catch (ActionExpressionException) { throw; }
        catch (Exception ex) { throw new ActionExpressionException(ActionExpressionStage.Runtime, source, offset, length, ex.Message, ex); }
    }


}

public static class ActionExpressionText
{
    public static string UrlEncode(this string value) => Uri.EscapeDataString(value);
    public static string UrlDecode(this string value) => Uri.UnescapeDataString(value);
}

