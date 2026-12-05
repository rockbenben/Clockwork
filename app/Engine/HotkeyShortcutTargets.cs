using System.IO;
using Clockwork.Core;
using Clockwork.I18n;

namespace Clockwork.Engine;

internal static class HotkeyShortcutTargets
{
    internal static ActionContent Resolve(ActionContent content)
    {
        if (content is UrlOperation url && !url.Url.Contains('\n') && Uri.TryCreate(url.Url.Trim(), UriKind.Absolute, out var local)
            && local.IsFile && IsLink(local.LocalPath))
            return Resolve(new OpenFileOperation { Target = local.LocalPath });
        if (content is not LaunchOperation launch) return content;
        string path = LaunchTarget.NormalizeTarget(launch.Target);
        if (Uri.TryCreate(path, UriKind.Absolute, out var targetUri) && !targetUri.IsFile)
            return new UrlOperation { Url = path };
        if (targetUri?.IsFile == true && path.StartsWith("file:", StringComparison.OrdinalIgnoreCase))
        {
            path = targetUri.LocalPath;
            if (!IsLink(path)) {
                var localLaunch = ConfigStore.DeepClone(content);
                ((LaunchOperation)localLaunch).Target = path;
                return localLaunch;
            }
        }
        if (!IsLink(path)) return content;
        var program = launch is StartProgramOperation app ? ConfigStore.DeepClone(app) : new StartProgramOperation();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        while (IsLink(path))
        {
            string link = Path.GetFullPath(path, AppContext.BaseDirectory);
            if (seen.Count >= 32 || !seen.Add(link)) throw Invalid(link);
            if (Path.GetExtension(link).Equals(".url", StringComparison.OrdinalIgnoreCase))
            {
                string address = ReadAddress(link);
                if (!Uri.TryCreate(address, UriKind.Absolute, out var uri)) throw Invalid(link);
                if (!uri.IsFile) return new UrlOperation { Url = address };
                path = uri.LocalPath;
            }
            else
            {
                using var file = File.OpenRead(link);
                var fields = StartupShortcutStore.ReadLaunchFields(link, out int show, allowShellTarget: true);
                path = LaunchTarget.NormalizeTarget(fields.Executable);
                if (string.IsNullOrWhiteSpace(path)) throw Invalid(link);
                if (path.StartsWith("::{", StringComparison.Ordinal)) path = "shell:" + path;
                if (Uri.TryCreate(path, UriKind.Absolute, out var destination) && !destination.IsFile)
                    return new UrlOperation { Url = path };
                if (!Path.IsPathFullyQualified(path)) path = Path.GetFullPath(path, Path.GetDirectoryName(link)!);
                program.Arguments = string.Join(" ", new[] { fields.Arguments, program.Arguments }.Where(value => value.Length > 0));
                if (program.WorkingDirectory.Length == 0)
                    program.WorkingDirectory = Environment.ExpandEnvironmentVariables(fields.WorkingDirectory);
                if (program.WindowStyle == "0") program.WindowStyle = show switch { 3 => "3", 2 or 7 => "2", _ => "0" };
                // The RunAsUser bit lives in LinkFlags at offset 0x14 in the shell link header.
                file.Position = 0x15;
                int flags = file.ReadByte();
                program.RunAs |= flags >= 0 && (flags & 0x20) != 0;
            }
        }
        if (Directory.Exists(path)) return new OpenFolderOperation { Target = path };
        if (launch is StartProgramOperation || path.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)
            || program.Arguments.Length > 0 || program.RunAs)
        {
            program.Target = path;
            return program;
        }
        return new OpenFileOperation { Target = path };
    }

    internal static void Normalize(ActionDefinition definition)
    {
        if (definition.Content is ActionProgram program)
        {
            var conversions = new List<(ActionProgramStep Step, ActionProgramStep Converted)>();
            foreach (var step in ActionReferenceIndex.Steps(program.Steps.Concat(program.Subprograms.SelectMany(sub => sub.Steps))))
            {
                if (TaskLaunchStep.Read(step) is not { } launch) continue;
                var resolved = Resolve(launch.Operation);
                if (ReferenceEquals(launch.Operation, resolved)) continue;
                conversions.Add((step, (launch with { Operation = resolved }).Build()));
            }
            foreach (var (step, converted) in conversions)
            {
                step.Module = converted.Module;
                step.Inputs = converted.Inputs;
            }
            return;
        }
        var previous = definition.Content;
        var content = Resolve(previous);
        if (ReferenceEquals(previous, content)) return;
        if (definition.Name == Name(previous)) definition.Name = Name(content);
        definition.Content = content;
    }

    private static bool IsLink(string path) => (!Uri.TryCreate(path, UriKind.Absolute, out var uri) || uri.IsFile)
        && (path.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase) || path.EndsWith(".url", StringComparison.OrdinalIgnoreCase));

    private static InvalidDataException Invalid(string path) => new(Strings.Get("Input_Invalid") + " · " + path);

    private static string ReadAddress(string path)
    {
        bool section = false;
        foreach (var line in File.ReadLines(path))
        {
            string value = line.Trim();
            int split = value.IndexOf('=');
            if (value.StartsWith('[')) section = value.Equals("[InternetShortcut]", StringComparison.OrdinalIgnoreCase);
            else if (section && split > 0
                && value[..split].Trim().Equals("URL", StringComparison.OrdinalIgnoreCase))
                return value[(split + 1)..].Trim();
        }
        throw Invalid(path);
    }

    internal static string Name(ActionContent content) => content switch
    {
        LaunchOperation launch => Path.GetFileName(Path.TrimEndingDirectorySeparator(launch.Target)) is { Length: > 0 } name
            ? name : launch.Target,
        UrlOperation url => url.Url,
        _ => Strings.Get("Builder_New")
    };

    // Work only in the manager draft. The import record and the editable rules are committed together.
    internal static void Import(ActionLibraryDocument draft, string folder, Action<string> warn)
    {
        var rules = draft.HotkeyTriggers;
        foreach (var action in rules.Where(rule => ActionHotkeyChord.HeldPrefix(rule.Hotkey) is >= (uint)System.Windows.Forms.Keys.F1 and <= (uint)System.Windows.Forms.Keys.F24)
            .Select(rule => rule.Resolve(draft)).DistinctBy(action => action.Id))
        {
            try { Normalize(action); }
            catch (Exception error) { warn(action.Name + " · " + error.Message); }
        }
        if (string.IsNullOrWhiteSpace(folder)) return;
        var existing = rules.Where(rule => rule.SceneId.Length == 0).Select(rule => ActionHotkeyChord.Parse(rule.Hotkey)).ToHashSet();
        var mappings = FunctionKeyShortcuts.Read(folder, warn: warn, imported: draft.ImportedFunctionKeys);
        foreach (var entry in mappings.Entries)
        {
            try {
                if (!existing.Contains(ActionHotkeyChord.Parse(entry.Chord))) {
                    var content = Directory.Exists(entry.Path) ? new OpenFolderOperation { Target = entry.Path }
                        : Resolve(new OpenFileOperation { Target = entry.Path });
                    rules.Add(new() { Hotkey = entry.Chord, Snapshot = new() { Name = Name(content), Content = content } });
                }
                draft.ImportedFunctionKeys.Add(entry.Source);
            } catch (Exception error) { warn(entry.Path + " · " + error.Message); }
        }
    }
}
