using System.Text.Json.Serialization;

namespace Clockwork.Core;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed class ScriptOperation : ActionContent
{
    public string Source { get; set; } = "";
    public int TimeoutSeconds { get; set; } = 30;
}

public enum ActionScriptStage { Parse, Compile, Parameters, Runtime, Output }

public sealed class ActionScriptException(ActionScriptStage stage, int line, int column, string code, string message, Exception? inner = null)
    : Exception(message, inner)
{
    public ActionScriptStage Stage { get; } = stage;
    public int Line { get; } = line;
    public int Column { get; } = column;
    public string Code { get; } = code;
    public string? Detail { get; init; }
    public string? OperationId { get; init; }
}

[AttributeUsage(AttributeTargets.Parameter)]
public sealed class ActionParameterAttribute(string title) : Attribute
{
    private bool? _required;
    public string Title { get; } = title;
    public string Description { get; set; } = "";
    public string Options { get; set; } = "";
    public bool MultiLine { get; set; }
    public bool Ask { get; set; }
    public bool Required { get => _required ?? false; set => _required = value; }
    internal bool? RequiredOverride => _required;
}

public sealed record ActionScriptParameter(string Name, Type Type, string Title, string Description,
    string Options, bool MultiLine, bool Ask, bool Required, bool HasDefault, object? DefaultValue, int Line, int Column);
public sealed record ActionScriptLog(string Message, string Level);
public sealed record ActionScriptRunOptions(Func<bool> IsCancelled, bool PromptParameters = false, Action<ActionScriptLog>? Log = null, string? EntryMethod = null,
    ActionScriptDebugSession? Debug = null, Action<Func<bool>>? BeforeForeground = null);
public delegate Task<ActionFlowResult> ActionScriptRunner(ActionDefinition action, ActionLibraryDocument document, ActionScriptRunOptions options);

// Public script names live separately from action-definition DTOs and expression variables.
public sealed record Pt(int X, int Y);

[AttributeUsage(AttributeTargets.Method, AllowMultiple = true)]
public sealed class ActionMenuAttribute(string title) : Attribute
{
    public string Title { get; } = title;
    public string Description { get; set; } = "";
    public string Icon { get; set; } = "";
}

public sealed record ActionScriptMenuEntry(string Method, string Title, string Description, string Icon, int Line, int Column);
