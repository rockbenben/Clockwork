using System.IO;
using System.Runtime.ExceptionServices;
using System.Text.RegularExpressions;
using Clockwork.I18n;

namespace Clockwork.Core;

public sealed record ActionSelectedFilesRequest(string Operation, int WaitMs, string SortType, string PathList, long WindowHandle);
public sealed record ActionSelectedFilesResult(bool Success, IReadOnlyList<string> Files, long Count = 0, string? Error = null, string? ErrorCode = null)
{
    internal Exception? Cause { get; init; }
}
internal sealed record SelectedFileMetadata(bool Directory, long Size, DateTime Created, DateTime Accessed, DateTime Written);

public static class ActionSelectedFiles
{
    public const string Key = "sys:getSelectedFiles";
    public static readonly string[] Operations = ["getSelection", "setSelection"];
    public static readonly string[] SortTypes = ["Default", "Origin", "FileName", "FileNameNature", "FileSizeAsc", "FileSizeDesc", "CreationTimeDesc", "CreationTimeAsc", "LastAccessTimeDesc", "LastAccessTimeAsc", "LastWriteTimeDesc", "LastWriteTimeAsc"];
    public static readonly ActionModule Module = new(Key, "Flow_SelectedFiles", [
        new("operation", ActionValueType.Text, "Flow_WaitMode", "getSelection", Required: true),
        new("waitMs", ActionValueType.Integer, "Flow_WaitMs", "200"),
        new("sortType", ActionValueType.Text, "Flow_FileSort", "Default"),
        new("pathList", ActionValueType.Text, "Flow_FileRules"),
        new("winHandle", ActionValueType.Integer, "Flow_WindowHandle"),
        new("stopIfFail", ActionValueType.Boolean, "Flow_StopIfFail", "true"),
    ], [new("isSuccess", ActionValueType.Boolean, "Flow_Success"), new("files", ActionValueType.List, "Flow_FilePaths"),
        new("firstFile", ActionValueType.Text, "Flow_FirstFile"), new("fileNames", ActionValueType.List, "Flow_FileNames"),
        new("firstFileName", ActionValueType.Text, "Flow_FirstFileName"), new("fileCount", ActionValueType.Integer, "Flow_FileCount")]);
    public static string Operation(string value) => Operations.Contains(value) ? value : throw ActionModules.Invalid("operation");
    public static string SortType(string value) => SortTypes.Contains(value) ? value : throw ActionModules.Invalid("sortType");
    public static (string Key, string Label)[] Choices(string key) => key == "operation" ? Operations.Select(v => (v, "Flow_Files_" + v)).ToArray()
        : key == "sortType" ? SortTypes.Select(v => (v, "Flow_FileSort_" + v)).ToArray() : [];
    public static bool UsesInput(ActionProgramStep step, string key)
    {
        if (step.Module != Key) return true;
        var binding = step.Inputs.GetValueOrDefault("operation"); string operation = binding?.Value ?? "getSelection";
        if (binding?.Variable.Length > 0 || !Operations.Contains(operation)) return true;
        return key is "operation" or "stopIfFail" || (operation == "getSelection" ? key is "waitMs" or "sortType" : key is "pathList" or "winHandle");
    }
    public static bool UsesOutput(ActionProgramStep step, string key)
    {
        if (step.Module != Key || key is "isSuccess" or "fileCount") return true;
        var binding = step.Inputs.GetValueOrDefault("operation");
        return binding?.Variable.Length > 0 || binding?.Value != "setSelection";
    }
    public static ActionModuleResult Result(string operation, ActionSelectedFilesResult result)
    {
        var files = result.Success ? result.Files : [];
        var outputs = new Dictionary<string, object> { ["isSuccess"] = result.Success, ["fileCount"] = result.Success ? operation == "getSelection" ? (long)files.Count : result.Count : 0L };
        if (operation == "getSelection")
        {
            outputs["files"] = files.Cast<object>().ToList(); outputs["fileNames"] = files.Select(Name).Cast<object>().ToList();
            outputs["firstFile"] = files.FirstOrDefault() ?? ""; outputs["firstFileName"] = files.Count == 0 ? "" : Name(files[0]);
        }
        return new(result.Success, outputs, result.Success ? null : result.Error ?? Strings.Get("Flow_FileSelectionFailed"));
    }
    internal static string Name(string path) => Path.GetFileName(path.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
    internal static string[] CheckedPaths(IEnumerable<string> source, Action check, int maximum = ActionClipboardFiles.CountLimit)
    {
        var paths = new List<string>(); long bytes = 0;
        foreach (string path in source)
        {
            check(); bytes += 2L * (path.Length + 1);
            if (paths.Count >= maximum || bytes > ActionClipboardFiles.ByteLimit || !Path.IsPathFullyQualified(path) || path.Contains('\0'))
                throw new InvalidDataException(Strings.Get("Flow_FileSelectionFailed"));
            paths.Add(path);
        }
        return paths.ToArray();
    }
    internal static string[] Sort(IReadOnlyList<string> paths, string sort, Func<string, SelectedFileMetadata> metadata, Comparison<string> natural, Action check)
    {
        SortType(sort); if (sort == "Origin" || paths.Count < 2) return paths.ToArray();
        var files = new List<(string Path, SelectedFileMetadata Metadata)>(); var result = paths.ToArray(); var slots = new List<int>();
        for (int i = 0; i < paths.Count; i++)
        {
            check(); var info = metadata(paths[i]); if (info.Directory) continue;
            slots.Add(i); files.Add((paths[i], info));
        }
        int Compare((string Path, SelectedFileMetadata Metadata) a, (string Path, SelectedFileMetadata Metadata) b) => sort switch {
            "FileName" => StringComparer.OrdinalIgnoreCase.Compare(Name(a.Path), Name(b.Path)),
            "Default" or "FileNameNature" => natural(Name(a.Path), Name(b.Path)),
            "FileSizeAsc" => a.Metadata.Size.CompareTo(b.Metadata.Size), "FileSizeDesc" => b.Metadata.Size.CompareTo(a.Metadata.Size),
            "CreationTimeAsc" => a.Metadata.Created.CompareTo(b.Metadata.Created), "CreationTimeDesc" => b.Metadata.Created.CompareTo(a.Metadata.Created),
            "LastAccessTimeAsc" => a.Metadata.Accessed.CompareTo(b.Metadata.Accessed), "LastAccessTimeDesc" => b.Metadata.Accessed.CompareTo(a.Metadata.Accessed),
            "LastWriteTimeAsc" => a.Metadata.Written.CompareTo(b.Metadata.Written), "LastWriteTimeDesc" => b.Metadata.Written.CompareTo(a.Metadata.Written),
            _ => 0,
        };
        (string Path, SelectedFileMetadata Metadata)[] ordered;
        try { ordered = files.Order(Comparer<(string Path, SelectedFileMetadata Metadata)>.Create((a, b) => { check(); return Compare(a, b); })).ToArray(); }
        // Array sorting wraps comparer exceptions; keep stop distinct from operation failure.
        catch (InvalidOperationException error) when (error.InnerException is OperationCanceledException)
        { ExceptionDispatchInfo.Capture(error.InnerException).Throw(); throw; }
        for (int i = 0; i < ordered.Length; i++) result[slots[i]] = ordered[i].Path;
        check(); return result;
    }
    internal static Func<string, bool> Rules(string source)
    {
        if (source.Length > 1024 * 1024) throw ActionModules.Invalid("pathList");
        var rules = new List<Func<string, bool>>();
        foreach (string line in source.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n').Split('\n').Select(v => v.Trim()).Where(v => v.Length > 0))
        {
            if (rules.Count >= 10_000) throw ActionModules.Invalid("pathList");
            if (line.StartsWith("regex:", StringComparison.OrdinalIgnoreCase))
            {
                var regex = new Regex(line[6..], RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));
                rules.Add(path => regex.IsMatch(Name(path)));
            }
            else if (line.StartsWith("pinyin:", StringComparison.OrdinalIgnoreCase))
            {
                string query = line[7..]; rules.Add(path => ActionPinyin.Match(Name(path), query));
            }
            else if (Path.IsPathFullyQualified(line))
            {
                string path = Path.TrimEndingDirectorySeparator(Path.GetFullPath(line));
                rules.Add(value => string.Equals(Path.TrimEndingDirectorySeparator(Path.GetFullPath(value)), path, StringComparison.OrdinalIgnoreCase));
            }
            else rules.Add(path => string.Equals(Name(path), line, StringComparison.OrdinalIgnoreCase));
        }
        return path => rules.Any(rule => rule(path));
    }
}
