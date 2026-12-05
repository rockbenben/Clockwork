using Clockwork.I18n;
using System.Collections.ObjectModel;
using System.Net;
using System.Text;

namespace Clockwork.Core;

public sealed record ActionTextTool(string Key, string Label, string Icon, string Subprogram = "",
    IReadOnlyDictionary<string,string>? Arguments = null, string Tooltip = "")
{
    public bool IsCustom => Subprogram.Length > 0;
    public string Title => IsCustom ? Label : Strings.Get(Label);
}
public sealed record ActionTextToolCall(ActionTextTool Tool, string Text, string Selected, object Parent);
public sealed record ActionTextToolResult(string? Output, ActionFlowEvent? Failure = null);
public sealed record ActionTextToolSelection(string Tool, string Text, int SelectionStart, int SelectionLength);
public sealed record ActionTextToolOptions(IReadOnlyList<ActionTextTool> Tools, string Replace = "all", string Separator = "");

public static class ActionTextTools
{
    public static readonly ActionTextTool[] Supported = [
        new("EditInCodeWindow", "Flow_Tool_EditInCodeWindow", "fa:Solid_PenToSquare"),
        new("SelectSingleFile", "Flow_Tool_SelectSingleFile", "fa:Solid_File"),
        new("SelectMultiFile", "Flow_Tool_SelectMultiFile", "fa:Solid_Copy"),
        new("SelectSingleFolder", "Flow_Tool_SelectSingleFolder", "fa:Solid_FolderOpen"),
        new("SelectSavePath", "Flow_Tool_SelectSavePath", "fa:Solid_FloppyDisk"),
        new("SelectActionId", "Flow_Tool_SelectActionId", "fa:Solid_Link"),
        new("SelectActionName", "Flow_Tool_SelectActionName", "fa:Solid_Tag"),
        new("ExtraSelectMenu", "Flow_Tool_ExtraSelectMenu", "fa:Solid_Ellipsis")
    ];
    private static readonly HashSet<string> Known = new(StringComparer.Ordinal) {
        "Na", "EditInCodeWindow", "SelectSingleFile", "SelectMultiFile", "SelectSingleFolder", "SelectProcessPath", "SelectProcessName", "SelectWindowTitle", "SelectWindowClass",
        "SelectLocationPoint", "SelectLocationArea", "SelectColor", "ColorPicker", "ColorPickerArgb", "CaptureToFile", "SelectIcon", "SelectKeyName", "SelectSendKeysData", "SelectKeyCode",
        "SelectActionId", "SelectActionName", "SelectControlXPath", "BoolExpressionHelper", "SelectSavePath", "SelectWindowHandle", "SelectProfileExe", "OperationItemEditor",
        "SelectBluetoothDevice", "SelectBluetoothLEDevice", "SelectNetworkProfile", "SelectRelativePoint", "SelectWebElementSelector", "Custom", "ExtraSelectMenu"
    };
    public static IReadOnlyList<ActionSelectItem> ActionItems(ActionLibraryDocument document)
    {
        if(document.Actions.Count>10000)throw ActionModules.Invalid("actions");
        var items=new List<ActionSelectItem>();var ids=new HashSet<string>(StringComparer.Ordinal);long length=0;
        var byName = document.Actions.ToLookup(action => action.Name, StringComparer.Ordinal);
        foreach(var action in document.Actions)
        {
            if(string.IsNullOrWhiteSpace(action.Id)||action.Name==null||!ids.Add(action.Id))throw ActionModules.Invalid("actions");
            string id=ActionSelect.Text(action.Id,"actions"),name=ActionSelect.Text(action.Name,"actions");
            string search=ActionSelect.Text(name+" · "+id,"actions");length+=(long)search.Length+id.Length+name.Length;
            if(length>262144)throw ActionModules.Invalid("actions");
            items.Add(new(items.Count,ActionDefinitions.CandidateLabel(action, byName),id,name,Tooltip:id) { SearchText = search });
        }
        return items.AsReadOnly();
    }
    public static string Names(string source)
    {
        if (source.Length > 65536) throw ActionModules.Invalid("texttools");
        foreach (string name in source.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
        {
            if (!Known.Contains(name)) throw ActionModules.Invalid("texttools: " + name);
            if (name is not ("Na" or "Custom") && !Supported.Any(t => t.Key == name)) throw new NotSupportedException(Strings.Lf("Flow_ToolUnavailable", name));
        }
        return source;
    }
    public static string Extra(string source)
    {
        if (source.Length > 65536) throw ActionModules.Invalid("extraSettings");
        int count = 0;
        foreach (string line in Lines(source))
        {
            if (line.StartsWith("ttmode:", StringComparison.Ordinal)) continue;
            if (line.StartsWith("texttool:", StringComparison.Ordinal)) { if (++count > 64) throw ActionModules.Invalid("extraSettings"); ParseCustom(line[9..], count); continue; }
            throw ActionModules.Invalid("extraSettings");
        }
        return source;
    }
    public static ActionTextToolOptions Parse(string names, string extra)
    {
        Names(names); Extra(extra);
        var tools = names.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).Where(v => v is not ("Na" or "Custom")).Distinct(StringComparer.Ordinal)
            .Select(v => Supported.Single(t => t.Key == v)).ToList();
        string mode = "all", separator = "";
        int custom = 0;
        foreach (string line in Lines(extra))
        {
            if (line.StartsWith("texttool:", StringComparison.Ordinal)) { tools.Add(ParseCustom(line[9..], ++custom)); continue; }
            string value = line[7..];
            mode = value is "selected" ? "selected" : value is @"\n" or "," or ";" ? "append" : "all";
            separator = value == @"\n" ? "\r\n" : mode == "append" ? value : "";
        }
        return new(tools.AsReadOnly(), mode, separator);
    }
    private static IEnumerable<string> Lines(string value) => value.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
    private static ActionTextTool ParseCustom(string value, int index)
    {
        if (value.IndexOf('|') < 1) throw ActionModules.Invalid("extraSettings");
        var appearance = ActionMessageBox.ParseButtons(value).Single();
        string name = appearance.Value.Trim(); var arguments = new Dictionary<string,string>(StringComparer.Ordinal);
        if (name.StartsWith("operation=", StringComparison.Ordinal) || name.StartsWith("spname=", StringComparison.Ordinal))
        {
            var parameters = new Dictionary<string,string>(StringComparer.Ordinal);
            foreach (string item in name.Split('&'))
            {
                int at = item.IndexOf('='); if (at <= 0 || parameters.Count >= 66) throw ActionModules.Invalid("extraSettings");
                if (!parameters.TryAdd(Decode(item[..at]), Decode(item[(at+1)..]))) throw ActionModules.Invalid("extraSettings");
            }
            if (parameters.GetValueOrDefault("operation") != "sp" || !parameters.TryGetValue("spname", out name!)) throw ActionModules.Invalid("extraSettings");
            foreach (var (key, item) in parameters.Where(p => p.Key is not ("operation" or "spname")))
            {
                if (key.Length is 0 or >128 || key is "text" or "selected" or "parent" or "output") throw ActionModules.Invalid("extraSettings: " + key);
                arguments.Add(key,item);
            }
        }
        if (string.IsNullOrWhiteSpace(name)) throw ActionModules.Invalid("extraSettings");
        return new("custom:" + index, appearance.Title, appearance.Icon.Length > 0 ? appearance.Icon : "fa:Solid_Gear", name,
            new ReadOnlyDictionary<string,string>(arguments), appearance.Tooltip);
    }
    private static string Decode(string value)
    {
        for (int i=0;i<value.Length;i++) if (value[i]=='%') { if (i+2>=value.Length || !Uri.IsHexDigit(value[i+1]) || !Uri.IsHexDigit(value[i+2])) throw ActionModules.Invalid("extraSettings"); i+=2; }
        var utf8 = new UTF8Encoding(false,true); byte[] bytes=utf8.GetBytes(value.Replace('+',' '));
        return utf8.GetString(WebUtility.UrlDecodeToBytes(bytes,0,bytes.Length));
    }
    internal static (ActionSubprogram[] Targets, ActionSubprogramScope Scope) Candidates(string name, IReadOnlyList<ActionSubprogram> local, IReadOnlyList<ActionSubprogram> shared)
    {
        var candidates=local.Where(s=>s.Name==name).ToArray();
        return candidates.Length>0 ? (candidates,ActionSubprogramScope.Local) : (shared.Where(s=>s.Name==name).ToArray(),ActionSubprogramScope.Public);
    }
    public static string Apply(ActionTextToolSelection selection, string result, ActionTextToolOptions options)
    {
        int start = selection.SelectionStart, length = selection.SelectionLength;
        if (start < 0 || length < 0 || start > selection.Text.Length || length > selection.Text.Length - start) throw ActionModules.Invalid("selection");
        long size = options.Replace == "selected" ? (long)selection.Text.Length - length + result.Length
            : options.Replace == "append" ? (long)selection.Text.Length + result.Length + (selection.Text.Length > 0 && result.Length > 0 ? options.Separator.Length : 0) : result.Length;
        if (size > 262144) throw ActionModules.Invalid("textValue");
        return options.Replace switch {
            "selected" => selection.Text.Remove(start, length).Insert(start, result),
            "append" => selection.Text + (selection.Text.Length > 0 && result.Length > 0 ? options.Separator : "") + result,
            _ => result
        };
    }
}
