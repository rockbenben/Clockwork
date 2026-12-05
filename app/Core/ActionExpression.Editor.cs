using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace Clockwork.Core;

public static partial class ActionExpression
{
    internal static ActionScriptLanguage.Completion Complete(string text, int offset, IEnumerable<ActionVariable> variables)
    {
        if (offset < 2 || offset > text.Length || !(text.StartsWith("$=", StringComparison.Ordinal) || text.StartsWith("$$", StringComparison.Ordinal))) return new(offset, 0, []);
        var declarations = variables.Where(variable => IsVariableName(variable.Name)).GroupBy(variable => variable.Name, StringComparer.Ordinal).Select(group => group.First()).ToList();
        if (declarations.All(variable => variable.Name != ActionModules.InputParameterName)) declarations.Add(new() { Name = ActionModules.InputParameterName });
        int start = offset, end = offset;
        while (start > 2 && SyntaxFacts.IsIdentifierPartCharacter(text[start - 1])) start--;
        while (end < text.Length && SyntaxFacts.IsIdentifierPartCharacter(text[end])) end++;
        if (start > 2 && text[start - 1] == '{'
            && (text.StartsWith("$$", StringComparison.Ordinal) || SyntaxFactory.ParseTokens(text[2..], options: ParseOptions).Any(token => token.IsKind(SyntaxKind.OpenBraceToken) && token.SpanStart == start - 3)))
        {
            string filter = text[start..offset];
            if (end < text.Length && text[end] == '}') end++;
            var items = declarations.Where(variable => ActionPinyin.Match(variable.Name, filter)).OrderBy(variable => variable.Name, StringComparer.Ordinal)
                .Select(variable => new ActionScriptLanguage.Item(variable.Name, "{" + variable.Name + "}", [variable.Name + " · " + (variable.Type is ActionValueType.Any or ActionValueType.Specified && variable.CSharpType.Length > 0 ? variable.CSharpType : TypeName(variable.Type))])).ToArray();
            return new(start - 1, end - start + 1, items);
        }
        if (!text.StartsWith("$=", StringComparison.Ordinal)) return new(offset, 0, []);
        try
        {
            // An unfinished reference elsewhere must not hide members of a known receiver.
            foreach (var name in ReferencedVariables(text, declarations.Select(variable => variable.Name)).Select(reference => reference.Name).Distinct(StringComparer.Ordinal))
                if (declarations.All(variable => variable.Name != name)) declarations.Add(new() { Name = name, Type = ActionValueType.Any });
            var source = Rewrite(text, new ActionVariableTypes(declarations), completing: true);
            int translated = Array.FindIndex(source.Map, position => position >= offset);
            if (translated < 0) return new(offset, 0, []);
            var language = new ActionScriptLanguage(source.Code, () => {
                var compilation = Compilation(source.Code); var tree = compilation.SyntaxTrees.Single();
                return (compilation.GetSemanticModel(tree), Prefix.Length);
            });
            var result = language.Complete(translated);
            if (language.CodePosition(translated)
                && !SyntaxFactory.ParseTokens(text[2..start], options: ParseOptions).LastOrDefault(token => !token.IsKind(SyntaxKind.EndOfFileToken)).IsKind(SyntaxKind.DotToken))
            {
                string filter = text[start..offset];
                string[] keywords = ["new", "null", "true", "false", "default", "typeof", "nameof", "checked", "unchecked", "is", "as", "switch"];
                result = result with { Items = result.Items.Concat(keywords.Where(word => word.StartsWith(filter, StringComparison.OrdinalIgnoreCase))
                    .Select(word => new ActionScriptLanguage.Item(word, word, [word]))).DistinctBy(item => item.Name).OrderBy(item => item.Name, StringComparer.Ordinal).ToArray() };
            }
            var span = result.Length == 0 ? (Offset: source.Map[result.Start], Length: 0) : source.Span(result.Start, result.Length);
            // Only spans copied from the expression may be replaced; generated variable casts stay private.
            if (span.Offset > offset || span.Offset + span.Length < offset) return new(offset, 0, []);
            return result with { Start = span.Offset, Length = span.Length };
        }
        catch (ActionExpressionException) { return new(offset, 0, []); }
    }
}
