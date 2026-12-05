using System.Text.Json;
using System.Text.RegularExpressions;

namespace Clockwork.Core;

internal sealed record TaskLaunchStep(string Id, ActionContent Operation, string ProgramModule = ActionLaunch.ProgramKey) : TaskStepDraft(Id)
{
    internal override string LabelKey => Operation switch {
        UrlOperation => "Kind_url", OpenFileOperation => "Action_OpenFile", OpenFolderOperation => "Action_OpenFolder", _ => "Kind_app"
    };
    internal static ActionContent CreateOperation(string kind) => kind switch {
        "url" => new UrlOperation(), "app" => new StartProgramOperation(), "file" => new OpenFileOperation(),
        "folder" => new OpenFolderOperation(), _ => throw ActionModules.Invalid(kind)
    };
    internal override void Validate() => ActionLibraryDocument.ValidateContent(Operation);
    // Keep line endings and explicit URIs as typed. Only complete website fields the user edits.
    internal static string CompleteWebAddresses(string text) => Regex.Replace(text, @"[^\r\n]+", line =>
        SmartOpen.BareWebAddress(line.Value.Trim()) ?? line.Value);

    internal override string Target
    {
        get => Operation is LaunchOperation launch ? launch.Target : ((UrlOperation)Operation).Url;
        set
        {
            if (Operation is LaunchOperation launch) launch.Target = value;
            else ((UrlOperation)Operation).Url = value;
        }
    }

    internal override ActionProgramStep Build()
    {
        var step = Operation switch {
            StartProgramOperation app => ActionLaunch.ProgramStep(app, Literal, ProgramModule),
            OpenFileOperation => ActionModules.Create(ActionLaunch.FileKey),
            OpenFolderOperation => ActionModules.Create(ActionLaunch.FolderKey),
            _ => ActionModules.Create("sys:openUrl")
        };
        step.Id = Id;
        if (Operation is UrlOperation) step.Inputs["url"].Value = Literal(Target);
        if (Operation is OpenFileOperation or OpenFolderOperation) step.Inputs["path"].Value = Literal(Target);
        return step;
    }

    private static string Literal(string text) => text.StartsWith("$=", StringComparison.Ordinal) || text.StartsWith("$$", StringComparison.Ordinal)
        ? "$= " + JsonSerializer.Serialize(text) : text;

    internal static string? ReadLiteral(string value)
    {
        if (value.StartsWith("$$", StringComparison.Ordinal)) return null;
        if (!value.StartsWith("$=", StringComparison.Ordinal)) return value;
        if (!value.AsSpan(2).TrimStart().StartsWith("\"")) return null;
        try { return JsonSerializer.Deserialize<string>(value[2..]); }
        catch (JsonException) { return null; }
    }

    internal static TaskLaunchStep? Read(ActionProgramStep step)
    {
        if (!IsLiteralStep(step) || step.Module is not ("sys:openUrl" or ActionRun.Key or ActionLaunch.ProgramKey or ActionLaunch.FileKey or ActionLaunch.FolderKey)) return null;
        var ports = ActionModules.Get(step.Module).Inputs;
        string Value(string key) => step.Inputs.GetValueOrDefault(key)?.Value ?? ports.First(p => p.Key == key).DefaultValue;
        TaskLaunchStep row;
        if (step.Module == "sys:openUrl")
        {
            if (ReadLiteral(Value("url")) is not { } url) return null;
            row = new(step.Id, new UrlOperation { Url = url });
        }
        else if (step.Module is ActionLaunch.FileKey or ActionLaunch.FolderKey)
        {
            if (ReadLiteral(Value("path")) is not { } path) return null;
            LaunchOperation open = step.Module == ActionLaunch.FileKey ? new OpenFileOperation() : new OpenFolderOperation();
            open.Target = path;
            row = new(step.Id, open);
        }
        else
        {
            string? path = ReadLiteral(Value("path")), args = ReadLiteral(Value("arg")), alternate = ReadLiteral(Value("alternativePath"));
            if (step.Module == ActionRun.Key && path == null && Value("arg").StartsWith("$= LaunchTarget.PowerShellFileArgs(", StringComparison.Ordinal))
            {
                // The generated binding contains exactly three JSON strings. The comparison
                // below rejects anything other than the original, unmodified launch expression.
                var quoted = Regex.Matches(Value("arg"), @"""(?:\\.|[^""\\])*""").Select(m => ReadLiteral("$= " + m.Value)).ToArray();
                if (quoted.Length == 3) (path, alternate, args) = (quoted[0], quoted[1], quoted[2]);
            }
            if (path == null || args == null || alternate == null || ReadLiteral(Value("setWorkingDir")) is not { } directory) return null;
            row = new(step.Id, new StartProgramOperation { Target = path, Arguments = args, AlternativePath = alternate,
                WorkingDirectory = directory, WindowStyle = Value("windowStyle"), RunAs = Value("runas") == "true",
                ActivateIfRunning = Value("activateWindowIfRunning") == "true" }, step.Module);
        }
        var canonical = row.Build();
        return step.Inputs.Keys.All(canonical.Inputs.ContainsKey) && ports.All(port => Value(port.Key) == canonical.Inputs[port.Key].Value) ? row : null;
    }
}
