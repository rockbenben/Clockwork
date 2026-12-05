using System.IO;
using System.Reflection;
using System.Runtime.Loader;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Operations;

namespace Clockwork.Core;

public static partial class ActionScriptCompiler
{
    internal sealed record Compiled(AssemblyLoadContext LoadContext, Func<ActionScriptExecution, object?[], object?> Run,
        IReadOnlyList<ActionScriptParameter> Parameters, bool ReturnsVoid, IReadOnlyList<ActionScriptMenuEntry> Menus,
        Func<ActionScriptExecution, string, object?> RunMenu, IReadOnlyList<ActionScriptSequencePoint> DebugPoints, bool DebugExcluded);
    private static readonly object Gate = new();
    private static readonly Dictionary<(string Source, bool Debug), Compiled> Cache = new();
    private static readonly Queue<(string Source, bool Debug)> Order = new();
    private const string Prefix = """
        #nullable enable
        using System;
        using System.IO;
        using System.Linq;
        using System.Text;
        using System.Text.RegularExpressions;
        using System.Collections.Generic;
        using System.Globalization;
        using System.Threading;
        using System.Diagnostics;
        using System.Net;
        using System.Net.Http;
        using System.Text.Json;
        using System.Text.Json.Nodes;
        using Clockwork.Core;
        public sealed class ClockworkScript
        {
            private readonly ActionScriptExecution __cw_runtime;
            public ActionScriptApi qk => __cw_runtime.Api;
            public ClockworkScript(ActionScriptExecution runtime) { __cw_runtime = runtime; }
        #line 1 "action-script"

        """;
    private static readonly CSharpParseOptions Options = new(LanguageVersion.CSharp14);

    public static IReadOnlyList<ActionScriptParameter> Analyze(string source) => Get(source).Parameters;
    public static IReadOnlyList<ActionScriptMenuEntry> AnalyzeMenus(string source) => Get(source).Menus;
    internal sealed record Reference(string Member, string? Target, int Line, int Column);
    private sealed class ReferenceMarker : CSharpSyntaxRewriter
    {
        public override SyntaxNode? VisitInvocationExpression(InvocationExpressionSyntax node)
        {
            var position = node.GetLocation().GetMappedLineSpan().StartLinePosition;
            return base.VisitInvocationExpression(node)!.WithAdditionalAnnotations(new SyntaxAnnotation("Clockwork.Reference",
                (position.Line + 1).ToString(System.Globalization.CultureInfo.InvariantCulture) + "," + (position.Character + 1).ToString(System.Globalization.CultureInfo.InvariantCulture)));
        }
    }
    internal static IReadOnlyList<Reference> AnalyzeReferences(string? source)
    {
        if (string.IsNullOrWhiteSpace(source)) return [];
        var root = CSharpSyntaxTree.ParseText(Prefix + source + "\n#line default\n}", Options).GetCompilationUnitRoot();
        if (root.Members.Count != 1 || root.Members[0] is not ClassDeclarationSyntax wrapper) return [];
        var members = wrapper.Members.Where(m => m.SpanStart >= Prefix.Length).ToArray();
        if (members.Any(m => m is not MethodDeclarationSyntax)) return [];
        static bool Candidate(InvocationExpressionSyntax call) => (call.Expression switch {
            MemberAccessExpressionSyntax member => member.Name.Identifier.ValueText,
            MemberBindingExpressionSyntax binding => binding.Name.Identifier.ValueText,
            _ => "",
        }) is "Call" or "CallSubprogram" or "Info" or "GetRunningCount" or "Stop" or "ShowContextMenu";
        if (!members.SelectMany(m => m.DescendantNodes().OfType<InvocationExpressionSyntax>()).Any(Candidate)) return [];
        // Binding uses the same container/modifier rules, but never emits an assembly or invokes user code.
        var cleaned = (CompilationUnitSyntax)new Modifiers().Visit(new ReferenceMarker().Visit(root))!;
        var tree = CSharpSyntaxTree.Create(cleaned, Options); var compilation = Compilation(tree); var model = compilation.GetSemanticModel(tree);
        var actions = compilation.GetTypeByMetadataName("Clockwork.Core.ActionScriptActions"); var found = new List<Reference>();
        foreach (var call in tree.GetRoot().DescendantNodes().OfType<InvocationExpressionSyntax>().Where(Candidate))
        {
            if (call.Ancestors().Any(node => node is AttributeSyntax or ParameterSyntax)
                || call.Ancestors().OfType<InvocationExpressionSyntax>().Any(parent => model.GetOperation(parent) is INameOfOperation)
                || call.Ancestors().OfType<AnonymousFunctionExpressionSyntax>().Any(lambda => model.GetTypeInfo(lambda).ConvertedType is INamedTypeSymbol type
                    && type.OriginalDefinition.MetadataName == "Expression`1" && type.ContainingNamespace.ToDisplayString() == "System.Linq.Expressions")
                || model.GetOperation(call) is not IInvocationOperation operation || !SymbolEqualityComparer.Default.Equals(operation.TargetMethod.ContainingType, actions)) continue;
            string parameter = operation.TargetMethod.Name == "CallSubprogram" ? "name" : "action";
            var value = operation.Arguments.FirstOrDefault(a => a.Parameter?.Name == parameter)?.Value.ConstantValue;
            if (value is not { HasValue: true } constant || constant.Value is not null and not string) continue;
            if (constant.Value == null && operation.TargetMethod.Name is not "GetRunningCount" and not "ShowContextMenu") continue;
            var point = call.GetAnnotations("Clockwork.Reference").Single().Data!.Split(',');
            found.Add(new(operation.TargetMethod.Name, (string?)constant.Value, int.Parse(point[0], System.Globalization.CultureInfo.InvariantCulture), int.Parse(point[1], System.Globalization.CultureInfo.InvariantCulture)));
        }
        return found;
    }
    internal static Compiled Get(string source, bool debug = false)
    {
        if (source == null) throw Failure(ActionScriptStage.Parse, 1, 1, "INVALID_ARGUMENT", "Source is null.");
        lock (Gate)
        {
            var key = (source, debug);
            if (Cache.TryGetValue(key, out var existing)) return existing;
            var compiled = Compile(source, debug);
            Cache.Add(key, compiled); Order.Enqueue(key);
            while (Order.Count > 32) { var old = Order.Dequeue(); Cache.Remove(old, out var item); item!.LoadContext.Unload(); }
            return compiled;
        }
    }

    private static Compiled Compile(string source, bool debug)
    {
        var tree = CSharpSyntaxTree.ParseText(Prefix + source + "\n#line default\n}", Options);
        var root = tree.GetCompilationUnitRoot();
        var syntaxError = tree.GetDiagnostics().FirstOrDefault(d => d.Severity == DiagnosticSeverity.Error);
        if (syntaxError != null) throw Diagnostic(syntaxError, ActionScriptStage.Parse);
        if (root.Members.Count != 1 || root.Members[0] is not ClassDeclarationSyntax wrapper)
            throw Failure(ActionScriptStage.Compile, 1, 1, "UNSUPPORTED_SYNTAX", "Script source must remain inside the method container.");
        var members = wrapper.Members.Where(m => m.SpanStart >= Prefix.Length).ToArray();
        foreach (var member in members)
            if (member is not MethodDeclarationSyntax { Body: not null } and not MethodDeclarationSyntax { ExpressionBody: not null })
                throw At(member, "UNSUPPORTED_SYNTAX", "Script source consists of Main and helper methods.");
        var methods = members.Cast<MethodDeclarationSyntax>().ToArray();
        var mains = methods.Where(m => m.Identifier.ValueText == "Main").ToArray();
        if (mains.Length != 1) throw Failure(ActionScriptStage.Compile, 1, 1, "INVALID_ENTRY", "Exactly one Main method is required.");
        var main = mains[0];
        static bool MenuAttribute(AttributeSyntax attribute) => attribute.Name.ToString() is "ActionMenu" or "ActionMenuAttribute"
            || attribute.Name.ToString().EndsWith(".ActionMenuAttribute", StringComparison.Ordinal);
        foreach (var attribute in members.SelectMany(m => m.DescendantNodes().OfType<AttributeSyntax>()).Where(MenuAttribute))
            if (attribute.Parent?.Parent is not MethodDeclarationSyntax owner || !methods.Contains(owner))
                throw At(attribute, "INVALID_MENU", "ActionMenu belongs on a top-level script helper method.");
        var menuMethods = methods.Where(m => m.AttributeLists.SelectMany(list => list.Attributes).Any(MenuAttribute)).ToArray();
        foreach (var method in menuMethods)
        {
            if (method == main || method.Modifiers.Count != 0 || method.TypeParameterList != null || method.ParameterList.Parameters.Count != 0
                || method.ReturnType is not PredefinedTypeSyntax type || !type.Keyword.IsKind(SyntaxKind.VoidKeyword)
                || methods.Count(other => other.Identifier.ValueText == method.Identifier.ValueText) != 1
                || method.AttributeLists.SelectMany(list => list.Attributes).Count(MenuAttribute) != 1)
                throw At(method, "INVALID_MENU", "ActionMenu requires a unique nongeneric, parameterless void helper without modifiers.");
        }
        if (main.TypeParameterList != null || main.ParameterList.Parameters.Count > 64) throw At(main, "INVALID_ENTRY", "Main is nongeneric and accepts at most 64 parameters.");
        foreach (var member in members)
            foreach (var node in member.DescendantNodesAndSelf())
            {
                if (node is AwaitExpressionSyntax or YieldStatementSyntax or LockStatementSyntax or GotoStatementSyntax or BaseTypeDeclarationSyntax or DelegateDeclarationSyntax
                    || node is LocalFunctionStatementSyntax { TypeParameterList: not null }
                    || node is ThrowStatementSyntax { Expression: null }
                    || node is MethodDeclarationSyntax method && method.Modifiers.Any(SyntaxKind.AsyncKeyword)
                    || node is LocalFunctionStatementSyntax local && local.Modifiers.Any(SyntaxKind.AsyncKeyword)
                    || node is AnonymousFunctionExpressionSyntax lambda && lambda.AsyncKeyword != default)
                    throw At(node, "UNSUPPORTED_SYNTAX", "This syntax is not supported in script actions.");
            }
        if (members.SelectMany(m => m.DescendantTokens()).Any(t => t.IsKind(SyntaxKind.IdentifierToken) && t.ValueText.StartsWith("__cw_", StringComparison.Ordinal)))
            throw At(main, "INVALID_ENTRY", "Identifiers beginning with __cw_ are reserved by the local execution host.");

        var marked = (CompilationUnitSyntax)ActionScriptDebugSymbols.Mark(root, source, Prefix.Length);
        var cleaned = (CompilationUnitSyntax)new Modifiers().Visit(ActionScriptCallSites.Mark(marked))!;
        var original = Compilation(CSharpSyntaxTree.Create(cleaned, Options));
        var compileError = original.GetDiagnostics().FirstOrDefault(d => d.Severity == DiagnosticSeverity.Error);
        if (compileError != null) throw Diagnostic(compileError, ActionScriptStage.Compile);

        var callSites = new ActionScriptCallSites(original);
        var symbols = debug ? new ActionScriptDebugSymbols(original) : null;
        var rewriter = new Checkpoints(callSites, original.GetSemanticModel(original.SyntaxTrees.Single()), symbols);
        var executionMethods = original.SyntaxTrees.Single().GetRoot().DescendantNodes().OfType<ClassDeclarationSyntax>().Single().Members
            .OfType<MethodDeclarationSyntax>().Where(method => method.SpanStart >= Prefix.Length).ToArray();
        var body = string.Join("\n", executionMethods.Select(m => rewriter.Visit(m)!.NormalizeWhitespace().ToFullString()));
        var args = string.Join(", ", main.ParameterList.Parameters.Select((p, i) => "(" + p.Type + ")args[" + i + "]!"));
        var invoke = "var instance = new ClockworkScript(runtime); " + (main.ReturnType.ToString() == "void"
            ? "instance.Main(" + args + "); return null;" : "return (object?)instance.Main(" + args + ");");
        var cases = string.Join(" ", menuMethods.Select(method => "case " + System.Text.Json.JsonSerializer.Serialize(method.Identifier.ValueText)
            + ": instance." + method.Identifier.Text + "(); return null;"));
        var code = Prefix + body + "\n#line default\npublic static object? __cw_Run(ActionScriptExecution runtime, object?[] args) { " + invoke
            + " }\npublic static object? __cw_RunMenu(ActionScriptExecution runtime, string method) { var instance = new ClockworkScript(runtime); switch(method) { "
            + cases + " default: throw new InvalidOperationException(); } }\n}" + callSites.Source();
        var instrumented = Compilation(code);
        using var bytes = new MemoryStream();
        var emitted = instrumented.Emit(bytes);
        if (!emitted.Success) throw Diagnostic(emitted.Diagnostics.First(d => d.Severity == DiagnosticSeverity.Error), ActionScriptStage.Compile);
        bytes.Position = 0;
        var context = new AssemblyLoadContext(instrumented.AssemblyName, isCollectible: true);
        try
        {
            var assembly = context.LoadFromStream(bytes); var type = assembly.GetType("ClockworkScript")!;
            var entry = type.GetMethod("Main", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance)!;
            var parameters = entry.GetParameters().Select((p, i) => Parameter(p, main.ParameterList.Parameters[i])).ToArray();
            var run = type.GetMethod("__cw_Run")!.CreateDelegate<Func<ActionScriptExecution, object?[], object?>>();
            var menuEntries = menuMethods.Select(method => {
                var attribute = type.GetMethod(method.Identifier.ValueText, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)!.GetCustomAttribute<ActionMenuAttribute>()!;
                if (string.IsNullOrWhiteSpace(attribute.Title) || attribute.Description == null || attribute.Icon == null)
                    throw At(method, "INVALID_MENU", "ActionMenu fields require nonnull string constants.");
                var position = method.GetLocation().GetMappedLineSpan().StartLinePosition;
                return new ActionScriptMenuEntry(method.Identifier.ValueText, attribute.Title, attribute.Description, attribute.Icon, position.Line + 1, position.Character + 1);
            }).ToArray();
            ActionScriptMenus.Validate(menuEntries);
            var runMenu = type.GetMethod("__cw_RunMenu")!.CreateDelegate<Func<ActionScriptExecution, string, object?>>();
            return new(context, run, parameters, entry.ReturnType == typeof(void), menuEntries, runMenu, symbols?.Points ?? [], symbols?.HasExcludedRegions ?? false);
        }
        catch { context.Unload(); throw; }
    }

    private static CSharpCompilation Compilation(string code) => Compilation(CSharpSyntaxTree.ParseText(code, Options));
    private static CSharpCompilation Compilation(SyntaxTree tree) => CSharpCompilation.Create("ClockworkScript_" + Guid.NewGuid().ToString("N"),
        [tree], ActionCSharpReferences.Loaded.Value,
        new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, optimizationLevel: OptimizationLevel.Release, nullableContextOptions: NullableContextOptions.Enable));

    private static ActionScriptParameter Parameter(ParameterInfo parameter, ParameterSyntax syntax)
    {
        Type[] allowed = [typeof(string), typeof(bool), typeof(int), typeof(long), typeof(double), typeof(decimal), typeof(int?), typeof(bool?), typeof(string[]), typeof(int[]), typeof(object), typeof(DateTimeOffset), typeof(TimeSpan)];
        if (!allowed.Contains(parameter.ParameterType)) throw At(syntax, "INVALID_PARAMETER", "Unsupported Main parameter type.");
        if (syntax.AttributeLists.SelectMany(a => a.Attributes).Any(a => a.Name.ToString() is not "ActionParameter" and not "ActionParameterAttribute"))
            throw At(syntax, "INVALID_PARAMETER", "Only ActionParameter annotations are supported on Main parameters.");
        var annotation = parameter.GetCustomAttribute<ActionParameterAttribute>();
        if (annotation != null && (annotation.Title == null || annotation.Description == null || annotation.Options == null))
            throw At(syntax, "INVALID_PARAMETER", "ActionParameter fields require string or Boolean constants.");
        bool raw = parameter.Name == ActionModules.InputParameterName;
        if (raw && (parameter.ParameterType != typeof(string) || annotation?.Ask == true)) throw At(syntax, "INVALID_PARAMETER", "quicker_in_param is a string and cannot request a form.");
        string options = annotation?.Options ?? "";
        if (options.Length > 0)
        {
            if (parameter.ParameterType != typeof(string)) throw At(syntax, "INVALID_PARAMETER", "Options apply only to string parameters.");
            var unique = new HashSet<string>(StringComparer.Ordinal);
            foreach (var line in options.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
            {
                int bar = line.IndexOf('|');
                if (bar < 0 || !unique.Add(line[(bar + 1)..])) throw At(syntax, "INVALID_PARAMETER", "Option values must be distinct and use title|value lines.");
            }
        }
        bool nullable = Nullable.GetUnderlyingType(parameter.ParameterType) != null || new NullabilityInfoContext().Create(parameter).ReadState == NullabilityState.Nullable;
        bool required = !raw && (annotation?.RequiredOverride ?? (!nullable && !parameter.HasDefaultValue));
        var location = syntax.GetLocation().GetMappedLineSpan().StartLinePosition;
        object? value = parameter.HasDefaultValue ? parameter.DefaultValue : null;
        if (value == null && parameter.ParameterType.IsValueType && Nullable.GetUnderlyingType(parameter.ParameterType) == null)
            value = Activator.CreateInstance(parameter.ParameterType);
        return new(parameter.Name!, parameter.ParameterType, annotation?.Title ?? parameter.Name!, annotation?.Description ?? "", options,
            annotation?.MultiLine ?? false, annotation?.Ask ?? false, required, parameter.HasDefaultValue || raw, value, location.Line + 1, location.Character + 1);
    }

    private static ActionScriptException At(SyntaxNode node, string code, string detail)
    {
        var position = node.GetLocation().GetMappedLineSpan().StartLinePosition;
        return Failure(ActionScriptStage.Compile, position.Line + 1, position.Character + 1, code, detail);
    }
    private static ActionScriptException Diagnostic(Diagnostic diagnostic, ActionScriptStage stage)
    {
        var position = diagnostic.Location.GetMappedLineSpan().StartLinePosition;
        return Failure(stage, position.Line + 1, position.Character + 1, diagnostic.Id, diagnostic.GetMessage());
    }
    internal static ActionScriptException Failure(ActionScriptStage stage, int line, int column, string code, string detail)
        => new(stage, line, column, code, Description(code, detail)) { OperationId = stage is ActionScriptStage.Parse or ActionScriptStage.Compile ? "run" : null };
    internal static string Description(string code, string detail) => code switch {
        "INVALID_ENTRY" => Clockwork.I18n.Strings.Get("Script_InvalidEntry"),
        "INVALID_MENU" => Clockwork.I18n.Strings.Get("Script_InvalidMenu"),
        "UNSUPPORTED_SYNTAX" => Clockwork.I18n.Strings.Get("Script_UnsupportedSyntax"),
        "INVALID_PARAMETER" or "INVALID_ARGUMENT" => Clockwork.I18n.Strings.Get("Script_InvalidParameter"),
        "CODEC_UNSUPPORTED" => Clockwork.I18n.Strings.Get("Script_UnsupportedOutput"),
        "LIMIT_EXCEEDED" => Clockwork.I18n.Strings.Get("Script_LimitExceeded"),
        "CAPABILITY_DENIED" => Clockwork.I18n.Strings.Get("Script_CleanupDenied"), _ => detail,
    };

    private class Modifiers : CSharpSyntaxRewriter
    {
        protected static SyntaxTokenList Clean(SyntaxTokenList tokens) => SyntaxFactory.TokenList(tokens.Where(t =>
            !t.IsKind(SyntaxKind.PublicKeyword) && !t.IsKind(SyntaxKind.PrivateKeyword) && !t.IsKind(SyntaxKind.ProtectedKeyword)
            && !t.IsKind(SyntaxKind.InternalKeyword) && !t.IsKind(SyntaxKind.StaticKeyword)));
        public override SyntaxNode? VisitMethodDeclaration(MethodDeclarationSyntax node)
            => ((MethodDeclarationSyntax)base.VisitMethodDeclaration(node)!).WithModifiers(Clean(node.Modifiers)).WithLeadingTrivia(node.GetLeadingTrivia());
        public override SyntaxNode? VisitLocalFunctionStatement(LocalFunctionStatementSyntax node)
            => ((LocalFunctionStatementSyntax)base.VisitLocalFunctionStatement(node)!).WithModifiers(Clean(node.Modifiers)).WithLeadingTrivia(node.GetLeadingTrivia());
    }

    private sealed class Checkpoints(ActionScriptCallSites callSites, SemanticModel model, ActionScriptDebugSymbols? debug = null) : Modifiers
    {
        public override SyntaxNode? VisitInvocationExpression(InvocationExpressionSyntax node)
            => callSites.Rewrite(node, (InvocationExpressionSyntax)base.VisitInvocationExpression(node)!);
        public override SyntaxNode? VisitMemberAccessExpression(MemberAccessExpressionSyntax node)
            => callSites.RewriteProperty(node, (ExpressionSyntax)base.VisitMemberAccessExpression(node)!);
        public override SyntaxNode? VisitMemberBindingExpression(MemberBindingExpressionSyntax node)
            => callSites.RewriteProperty(node, (ExpressionSyntax)base.VisitMemberBindingExpression(node)!);
        private static string Position(SyntaxNode node)
        {
            if (ActionScriptDebugSymbols.Position(node) is { } debugPosition) return debugPosition;
            var p = node.GetLocation().GetMappedLineSpan().StartLinePosition;
            return (p.Line + 1) + ", " + (p.Character + 1);
        }
        private static StatementSyntax Cancel(SyntaxNode node) => SyntaxFactory.ParseStatement("__cw_runtime.Checkpoint(" + Position(node) + ");");
        private StatementSyntax Check(SyntaxNode node, bool loopBody = false)
        {
            var check = Cancel(node);
            return debug?.Check(node, loopBody) is { } pause ? SyntaxFactory.Block(check, pause) : check;
        }
        private StatementSyntax Embedded(StatementSyntax body, StatementSyntax original)
        {
            // Both modes need the body location for cancellation and raw .NET errors; blocks already check their statements.
            return body is BlockSyntax ? body : SyntaxFactory.Block(Check(original), body);
        }
        private StatementSyntax Before(SyntaxNode node) => node is WhileStatementSyntax
            || node is ForStatementSyntax { Declaration: null, Initializers.Count: 0 } ? Cancel(node) : Check(node);
        private BlockSyntax Guard(StatementSyntax body, SyntaxNode original, bool condition = false) => body is BlockSyntax block
            ? block.WithStatements(block.Statements.Insert(0, condition ? Cancel(original) : Check(original, true))) : SyntaxFactory.Block(Check(original, true), body);
        private InvocationExpressionSyntax PointGate(SyntaxNode scope, SyntaxNode location, string role = "condition")
        {
            string arguments = Position(location);
            if (debug?.Check(scope, true, location, role) is ExpressionStatementSyntax { Expression: InvocationExpressionSyntax point })
                arguments += ", " + string.Join(", ", point.ArgumentList.Arguments.Select(argument => argument.ToFullString()));
            return (InvocationExpressionSyntax)SyntaxFactory.ParseExpression("__cw_runtime.ExpressionCheckpoint(" + arguments + ")");
        }
        private static ExpressionSyntax Condition(ExpressionSyntax expression, ExpressionSyntax gate)
            => SyntaxFactory.ParenthesizedExpression(SyntaxFactory.ConditionalExpression(gate, SyntaxFactory.ParenthesizedExpression(expression),
                SyntaxFactory.ThrowExpression(SyntaxFactory.ObjectCreationExpression(SyntaxFactory.ParseTypeName("global::System.InvalidOperationException")).WithArgumentList(SyntaxFactory.ArgumentList()))));
        private bool ConstantTrue(ExpressionSyntax expression) => model.GetConstantValue(expression) is { HasValue: true, Value: true };
        private BlockSyntax EnterLoop(StatementSyntax body, SyntaxNode original, ExpressionSyntax gate)
        {
            var guarded = Guard(body, original, true);
            return guarded.WithStatements(guarded.Statements.Insert(0, SyntaxFactory.ExpressionStatement(gate)));
        }
        private BlockSyntax Method(BlockSyntax body, SyntaxNode node) => SyntaxFactory.Block(SyntaxFactory.ParseStatement(
            "using (__cw_runtime.EnterMethod(" + Position(node) + (debug == null ? "" : ", " + SymbolDisplay.FormatLiteral(ActionScriptDebugSymbols.Name(node), true)) + ")) " + body.NormalizeWhitespace().ToFullString()));
        private static StatementSyntax Arrow(ExpressionSyntax expression, bool returnsVoid) => expression is ThrowExpressionSyntax thrown
            ? SyntaxFactory.ThrowStatement(thrown.Expression)
            : returnsVoid ? SyntaxFactory.ExpressionStatement(expression) : SyntaxFactory.ReturnStatement(expression);
        public override SyntaxNode? VisitBlock(BlockSyntax node)
        {
            var result = (BlockSyntax)base.VisitBlock(node)!;
            return result.WithStatements(SyntaxFactory.List(result.Statements.SelectMany((s, i) => new[] { Before(node.Statements[i]), s })));
        }
        public override SyntaxNode? VisitMethodDeclaration(MethodDeclarationSyntax node)
        {
            var result = (MethodDeclarationSyntax)base.VisitMethodDeclaration(node)!;
            var body = result.Body ?? SyntaxFactory.Block(Check(node), Arrow(result.ExpressionBody!.Expression, result.ReturnType.ToString() == "void"));
            return result.WithBody(Method(body, node)).WithExpressionBody(null).WithSemicolonToken(default);
        }
        public override SyntaxNode? VisitLocalFunctionStatement(LocalFunctionStatementSyntax node)
        {
            var result = (LocalFunctionStatementSyntax)base.VisitLocalFunctionStatement(node)!;
            var body = result.Body ?? SyntaxFactory.Block(Check(node), Arrow(result.ExpressionBody!.Expression, result.ReturnType.ToString() == "void"));
            return result.WithBody(Method(body, node)).WithExpressionBody(null).WithSemicolonToken(default);
        }
        public override SyntaxNode? VisitWhileStatement(WhileStatementSyntax node)
        {
            var n = (WhileStatementSyntax)base.VisitWhileStatement(node)!; var gate = PointGate(node.Condition, node);
            return ConstantTrue(node.Condition) ? n.WithStatement(EnterLoop(n.Statement, node.Statement, gate))
                : n.WithCondition(Condition(n.Condition, gate)).WithStatement(Guard(n.Statement, node.Statement, true));
        }
        public override SyntaxNode? VisitDoStatement(DoStatementSyntax node)
        {
            var n = (DoStatementSyntax)base.VisitDoStatement(node)!; var gate = PointGate(node.Condition, node.Condition);
            // A for iterator runs after the body and its cleanup on continue, and is skipped by break/return.
            return ConstantTrue(node.Condition) ? SyntaxFactory.ForStatement(Guard(n.Statement, node.Statement, true)).WithIncrementors(SyntaxFactory.SingletonSeparatedList<ExpressionSyntax>(gate))
                : n.WithCondition(Condition(n.Condition, gate)).WithStatement(Guard(n.Statement, node.Statement, true));
        }
        public override SyntaxNode? VisitForStatement(ForStatementSyntax node)
        {
            var n = (ForStatementSyntax)base.VisitForStatement(node)!; var gate = PointGate((SyntaxNode?)node.Condition ?? node.Statement, node);
            // Separate statement expressions retain C# iterator order and avoid wrapping ref/out or dynamic values.
            n = n.WithIncrementors(SyntaxFactory.SeparatedList(n.Incrementors.SelectMany((expression, index) => new ExpressionSyntax[] {
                PointGate(node.Incrementors[index], node.Incrementors[index], "iterator"), expression,
            })));
            return node.Condition == null || ConstantTrue(node.Condition) ? n.WithStatement(EnterLoop(n.Statement, node.Statement, gate))
                : n.WithCondition(Condition(n.Condition!, gate)).WithStatement(Guard(n.Statement, node.Statement, true));
        }
        public override SyntaxNode? VisitForEachStatement(ForEachStatementSyntax node) { var n = (ForEachStatementSyntax)base.VisitForEachStatement(node)!; return n.WithStatement(Guard(n.Statement, node.Statement)); }
        public override SyntaxNode? VisitForEachVariableStatement(ForEachVariableStatementSyntax node) { var n = (ForEachVariableStatementSyntax)base.VisitForEachVariableStatement(node)!; return n.WithStatement(Guard(n.Statement, node.Statement)); }
        public override SyntaxNode? VisitIfStatement(IfStatementSyntax node)
        {
            var n = (IfStatementSyntax)base.VisitIfStatement(node)!;
            return n.WithStatement(Embedded(n.Statement, node.Statement)).WithElse(n.Else == null ? null
                : n.Else.WithStatement(Embedded(n.Else.Statement, node.Else!.Statement)));
        }
        public override SyntaxNode? VisitUsingStatement(UsingStatementSyntax node)
        {
            var n = (UsingStatementSyntax)base.VisitUsingStatement(node)!;
            return n.WithStatement(Embedded(n.Statement, node.Statement));
        }
        public override SyntaxNode? VisitSwitchSection(SwitchSectionSyntax node)
        {
            var n = (SwitchSectionSyntax)base.VisitSwitchSection(node)!;
            return n.WithStatements(SyntaxFactory.List(n.Statements.SelectMany((s, i) => new[] { Before(node.Statements[i]), s })));
        }
        public override SyntaxNode? VisitCatchClause(CatchClauseSyntax node)
        {
            var n = (CatchClauseSyntax)base.VisitCatchClause(node)!;
            var filter = SyntaxFactory.ParseExpression("!__cw_runtime.IsStopping" + (n.Filter == null ? "" : " && (" + n.Filter.FilterExpression.ToFullString() + ")"));
            return n.WithFilter(SyntaxFactory.CatchFilterClause(filter));
        }
        public override SyntaxNode? VisitFinallyClause(FinallyClauseSyntax node)
        {
            var n = (FinallyClauseSyntax)base.VisitFinallyClause(node)!;
            return n.WithBlock(SyntaxFactory.Block(SyntaxFactory.ParseStatement("using (__cw_runtime.EnterCleanup()) { try " + n.Block.ToFullString()
                + " catch (global::System.Exception __cw_error) { __cw_runtime.CleanupFault(__cw_error); throw; } }")));
        }
    }
}
