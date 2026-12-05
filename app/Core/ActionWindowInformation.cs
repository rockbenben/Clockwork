using System.Dynamic;
using System.Globalization;
using System.Text.RegularExpressions;
using Clockwork.I18n;

namespace Clockwork.Core;

public sealed record ActionPointerSnapshot(long Window, long Root);
public sealed record ActionWindowNode(long Handle, string Title, string ClassName, uint Pid, string ProcessName, string Path, long Parent, bool Visible);
public sealed record ActionWindowRect(int Left, int Top, int Right, int Bottom)
{
    public long Width => (long)Right - Left; public long Height => (long)Bottom - Top;
    public Dictionary<string, object> Dictionary() => new() { ["Left"] = (long)Left, ["Top"] = (long)Top, ["Right"] = (long)Right, ["Bottom"] = (long)Bottom, ["Width"] = Width, ["Height"] = Height };
    public string Text(bool size) => string.Join(",", (size ? new long[] { Left, Top, Right, Bottom, Width, Height } : new long[] { Left, Top, Right, Bottom }).Select(n => n.ToString(CultureInfo.InvariantCulture)));
}
public sealed record ActionWindowAppearance(ActionWindowRect Rect, bool Topmost, int ShowState, byte Alpha, string BorderColor);
public interface IActionWindowInformationSource
{
    long Foreground(); long Pointed(); long Ancestor(long handle, bool owner = false);
    long FindTopCandidate(string className); long FindChildCandidate(long parent, long after, string className);
    IReadOnlyList<long> TopWindows(Func<bool> cancelled); IReadOnlyList<long> Children(long parent, Func<bool> cancelled);
    ActionWindowNode? Read(long handle); ActionWindowAppearance Appearance(long handle, bool includeInvisibleBorder);
}
public sealed record ActionWindowInformationRequest(string Which, long Handle, string ClassName, string WindowName, string Process, string OnlyVisible, bool RequireTitle, bool Regex, bool IncludeInvisibleBorder);

public static class ActionWindowInformation
{
    public const string Key = "sys:getWindowTitle";
    public static readonly string[] Modes = ["foreground", "selectWindow", "pointing", "pointing_root", "pointing_now", "pointing_now_root", "fromHwnd", "findWindow", "top_windows", "findChildWindow", "child_windows"];
    public static readonly string[] Visibility = ["default", "1", "0"];
    public static readonly ActionModule Module = new(Key, "Flow_WindowInfo",
        [new("which", ActionValueType.Text, "Flow_InfoWhich", "foreground"),
         new("hWnd", ActionValueType.Integer, "Flow_WindowHandle"),
         new("className", ActionValueType.Text, "Flow_WindowClass"),
         new("windowName", ActionValueType.Text, "Flow_WaitTitle"),
         new("procIdOrName", ActionValueType.Text, "Flow_InfoProcessFilter"),
         new("onlyVisible", ActionValueType.Text, "Flow_InfoVisibility", "default"),
         new("requireTitle", ActionValueType.Boolean, "Flow_InfoRequireTitle", "true"),
         new("useRegex", ActionValueType.Boolean, "Flow_InfoRegex", "false"),
         new("winRectIncludeInvisibleBorder", ActionValueType.Boolean, "Flow_InfoInvisibleBorder", "false"),
         new("stopIfFail", ActionValueType.Boolean, "Flow_StopIfFail", "true")],
        [new("isSuccess", ActionValueType.Boolean, "Flow_Success"),
         new("output", ActionValueType.Text, "Flow_WaitTitle"),
         new("className", ActionValueType.Text, "Flow_WindowClass"),
         new("handle", ActionValueType.Integer, "Flow_WindowHandle"),
         new("pid", ActionValueType.Integer, "Flow_InfoPid"),
         new("procName", ActionValueType.Text, "Col_Process"),
         new("path", ActionValueType.Text, "Flow_InfoPath"),
         new("parent", ActionValueType.Integer, "Flow_InfoParent"),
         new("root", ActionValueType.Integer, "Flow_InfoRoot"),
         new("rootOwner", ActionValueType.Integer, "Flow_InfoRootOwner"),
         new("rect", ActionValueType.Text, "Flow_InfoRect"),
         new("rectNoSize", ActionValueType.Text, "Flow_InfoRectNoSize"),
         new("rectDict", ActionValueType.Dictionary, "Flow_InfoRectDict"),
         new("isTopmost", ActionValueType.Boolean, "Flow_InfoTopmost"),
         new("isVisible", ActionValueType.Boolean, "Flow_WindowVisible"),
         new("showState", ActionValueType.Integer, "Flow_InfoShowState"),
         new("alpha", ActionValueType.Integer, "Flow_InfoAlpha"),
         new("borderColor", ActionValueType.Text, "Flow_InfoBorderColor"),
         new("allChildWindows", ActionValueType.Dictionary, "Flow_InfoAllChildren"),
         new("childWindowDetails", ActionValueType.Dictionary, "Flow_InfoChildDetails"),
         new("topLevelWindows", ActionValueType.Dictionary, "Flow_InfoTopWindows")]);
    private static readonly Dictionary<string, string[]> InputsModes = new() {
        ["hWnd"] = ["fromHwnd", "findChildWindow", "child_windows"],
        ["className"] = ["findWindow", "top_windows", "findChildWindow", "child_windows"],
        ["windowName"] = ["findWindow", "top_windows", "findChildWindow", "child_windows"],
        ["procIdOrName"] = ["findWindow", "top_windows"],
        ["onlyVisible"] = ["findWindow", "top_windows"],
        ["requireTitle"] = ["findWindow", "top_windows"],
        ["useRegex"] = ["findWindow", "top_windows", "child_windows"],
        ["winRectIncludeInvisibleBorder"] = ["foreground", "selectWindow", "pointing", "pointing_root", "pointing_now", "pointing_now_root", "fromHwnd", "findWindow"],
    };
    private static readonly Dictionary<string, string[]> OutputsModes = new() {
        ["output"] = ["foreground", "selectWindow", "pointing", "pointing_root", "pointing_now", "pointing_now_root", "fromHwnd", "findWindow"],
        ["className"] = ["foreground", "selectWindow", "pointing", "pointing_root", "pointing_now", "pointing_now_root", "fromHwnd", "findWindow"],
        ["handle"] = ["foreground", "selectWindow", "pointing", "pointing_root", "pointing_now", "pointing_now_root", "fromHwnd", "findWindow", "findChildWindow"],
        ["pid"] = ["foreground", "selectWindow", "pointing", "pointing_root", "pointing_now", "pointing_now_root", "fromHwnd", "findWindow"],
        ["procName"] = ["foreground", "selectWindow", "pointing", "pointing_root", "pointing_now", "pointing_now_root", "fromHwnd", "findWindow"],
        ["path"] = ["foreground", "selectWindow", "pointing", "pointing_root", "pointing_now", "pointing_now_root", "fromHwnd", "findWindow"],
        ["parent"] = ["foreground", "selectWindow", "pointing", "pointing_root", "pointing_now", "pointing_now_root", "fromHwnd", "findWindow"],
        ["root"] = ["foreground", "selectWindow", "pointing", "pointing_root", "pointing_now", "pointing_now_root", "fromHwnd", "findWindow"],
        ["rootOwner"] = ["foreground", "selectWindow", "pointing", "pointing_root", "pointing_now", "pointing_now_root", "fromHwnd", "findWindow"],
        ["rect"] = ["foreground", "selectWindow", "pointing", "pointing_root", "pointing_now", "pointing_now_root", "fromHwnd", "findWindow"],
        ["rectNoSize"] = ["foreground", "selectWindow", "pointing", "pointing_root", "pointing_now", "pointing_now_root", "fromHwnd", "findWindow", "findChildWindow"],
        ["rectDict"] = ["foreground", "selectWindow", "pointing", "pointing_root", "pointing_now", "pointing_now_root", "fromHwnd", "findWindow", "findChildWindow"],
        ["isTopmost"] = ["foreground", "selectWindow", "pointing", "pointing_root", "pointing_now", "pointing_now_root", "fromHwnd", "findWindow"],
        ["isVisible"] = ["foreground", "selectWindow", "pointing", "pointing_root", "pointing_now", "pointing_now_root", "fromHwnd", "findWindow"],
        ["showState"] = ["foreground", "selectWindow", "pointing", "pointing_root", "pointing_now", "pointing_now_root", "fromHwnd", "findWindow"],
        ["alpha"] = ["foreground", "selectWindow", "pointing", "pointing_root", "pointing_now", "pointing_now_root", "fromHwnd", "findWindow"],
        ["borderColor"] = ["foreground", "selectWindow", "pointing", "pointing_root", "pointing_now", "pointing_now_root", "fromHwnd", "findWindow"],
        ["allChildWindows"] = ["foreground", "selectWindow", "pointing", "pointing_root", "pointing_now", "pointing_now_root", "fromHwnd", "findWindow", "child_windows"],
        ["childWindowDetails"] = ["child_windows"],
        ["topLevelWindows"] = ["top_windows"],
    };
    public static bool Uses(string mode, string key, bool output = false) => !(output ? OutputsModes : InputsModes).TryGetValue(key, out var modes) || modes.Contains(mode);
    private static string? FixedMode(ActionProgramStep step) => !step.Inputs.TryGetValue("which", out var p) ? "foreground" : p.Variable.Length == 0 && Modes.Contains(p.Value) ? p.Value : null;
    public static bool UsesInput(ActionProgramStep step, string key) => step.Module != Key || FixedMode(step) is not { } mode || Uses(mode, key);
    public static bool UsesOutput(ActionProgramStep step, string key) => step.Module != Key || FixedMode(step) is not { } mode || Uses(mode, key, output: true);
    public static (string Key, string Label)[] Choices(string key) => (key == "which" ? Modes : key == "onlyVisible" ? Visibility : []).Select(v => (v, "Flow_Info_" + key + "_" + v)).ToArray();

    public static ActionModuleResult Execute(ActionWindowInformationRequest request, Func<IActionWindowInformationSource>? create,
        Func<Func<bool>, long>? pick, ActionPointerSnapshot? pointer, bool interactive, Func<bool> cancelled, IReadOnlySet<string>? bound = null)
    {
        void Check() { if (cancelled()) throw new OperationCanceledException(); }
        Check();
        try
        {
            if (!Modes.Contains(request.Which) || !Visibility.Contains(request.OnlyVisible)) throw ActionModules.Invalid("which/onlyVisible");
            if (request.Which == "selectWindow" && !interactive) throw new InvalidOperationException(Strings.Get("Flow_InfoNoInteraction"));
            if (request.Which is "pointing" or "pointing_root" && pointer == null) throw new InvalidOperationException(Strings.Get("Flow_InfoNoPointer"));
            string process = request.Process.Trim(); uint? pid = null;
            if (process.Length > 0)
            {
                if (uint.TryParse(process, NumberStyles.None, CultureInfo.InvariantCulture, out var id)) pid = id;
                else process = ActionWindowWait.ProcessFilter(process);
            }
            Regex? Pattern(string text) => request.Regex && text.Length > 0 ? new Regex(text, RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1)) : null;
            var classPattern = Pattern(request.ClassName); var titlePattern = Pattern(request.WindowName);
            var source = (create ?? throw new InvalidOperationException(Strings.Get("Flow_WindowUnavailable")))(); Check();
            bool Matches(ActionWindowNode node) => (request.ClassName.Length == 0 || (classPattern != null ? classPattern.IsMatch(node.ClassName) : node.ClassName.Equals(request.ClassName, StringComparison.OrdinalIgnoreCase)))
                && (request.WindowName.Length == 0 || (titlePattern != null ? titlePattern.IsMatch(node.Title) : node.Title.Equals(request.WindowName, StringComparison.OrdinalIgnoreCase)));
            bool TopMatch(ActionWindowNode node) => Matches(node) && (!request.RequireTitle || node.Title.Length > 0)
                && (!(request.OnlyVisible == "1" || request.OnlyVisible == "default" && process.Length > 0) || node.Visible)
                && (process.Length == 0 || (pid is { } p ? node.Pid == p : node.ProcessName.Length > 0 && node.ProcessName.Equals(process, StringComparison.OrdinalIgnoreCase)));
            ActionWindowNode Read(long handle) { Check(); var node = source.Read(handle); Check(); return node ?? throw new InvalidOperationException(Strings.Get("Flow_InfoNotFound")); }
            Dictionary<string, object> WindowMap(IEnumerable<ActionWindowNode> nodes) => nodes.ToDictionary(n => n.Handle.ToString(CultureInfo.InvariantCulture), n => (object)n.Title);
            IReadOnlyList<ActionWindowNode> Children(long parent)
            {
                Read(parent); var children = new List<ActionWindowNode>();
                foreach (long handle in source.Children(parent, cancelled)) { Check(); if (source.Read(handle) is { } node) children.Add(node); }
                Check(); return children;
            }
            ActionModuleResult Result(Dictionary<string, object> outputs)
            {
                Check(); outputs["isSuccess"] = true;
                return new(true, outputs.Where(p => Uses(request.Which, p.Key, output: true)).ToDictionary(p => p.Key, p => p.Value));
            }
            ActionWindowNode? chosen = null;
            if (request.Which is "findWindow" or "top_windows")
            {
                if (request.Which == "findWindow" && !request.Regex && process.Length == 0)
                {
                    long first = source.FindTopCandidate(request.ClassName); Check();
                    if (first != 0 && source.Read(first) is { } node && TopMatch(node)) chosen = node;
                }
                if (chosen == null)
                {
                    var matches = new List<ActionWindowNode>();
                    foreach (long handle in source.TopWindows(cancelled))
                    {
                        Check(); if (source.Read(handle) is not { } node || !TopMatch(node)) continue;
                        matches.Add(node); if (request.Which == "findWindow") break;
                    }
                    if (request.Which == "top_windows") return Result(new() { ["topLevelWindows"] = WindowMap(matches) });
                    chosen = matches.FirstOrDefault();
                }
            }
            else if (request.Which is "findChildWindow" or "child_windows")
            {
                long parent = request.Handle != 0 ? request.Handle : source.Foreground(); Read(parent);
                if (request.Which == "findChildWindow")
                {
                    long after = 0; var visited = new HashSet<long>();
                    while (true)
                    {
                        Check(); long handle = source.FindChildCandidate(parent, after, request.ClassName);
                        if (handle == 0 || !visited.Add(handle)) break;
                        if (source.Read(handle) is { } node && node.Parent == parent && Matches(node)) { chosen = node; break; }
                        after = handle;
                    }
                }
                else
                {
                    var all = Children(parent); var lookup = all.ToDictionary(n => n.Handle);
                    int Depth(ActionWindowNode node)
                    {
                        int depth = 1; long ancestor = node.Parent; var visited = new HashSet<long> { node.Handle };
                        while (ancestor != parent && ancestor != 0 && visited.Add(ancestor))
                        {
                            if (!lookup.TryGetValue(ancestor, out var item)) break; ancestor = item.Parent; depth++;
                        }
                        return ancestor == parent ? depth : 0;
                    }
                    var matches = all.Where(Matches).Select(node => (Node: node, Depth: Depth(node))).Where(item => item.Depth > 0).ToArray();
                    var outputs = new Dictionary<string, object> { ["allChildWindows"] = WindowMap(matches.Select(item => item.Node)) };
                    if (bound == null || bound.Contains("childWindowDetails"))
                    {
                        var details = new Dictionary<string, object>();
                        foreach (var (node, depth) in matches)
                        {
                            Check();
                            var rect = source.Appearance(node.Handle, false).Rect;
                            IDictionary<string, object?> detail = new ExpandoObject();
                            detail["Handle"] = node.Handle; detail["ClassName"] = node.ClassName; detail["Title"] = node.Title; detail["ParentHandle"] = node.Parent;
                            foreach (var (key, value) in rect.Dictionary()) detail[key] = value;
                            detail["IsVisible"] = node.Visible; detail["Depth"] = (long)depth; detail["Index"] = (long)details.Count;
                            details.Add(node.Handle.ToString(CultureInfo.InvariantCulture), detail);
                        }
                        outputs["childWindowDetails"] = details;
                    }
                    return Result(outputs);
                }
            }
            else
            {
                long handle = request.Which switch {
                    "foreground" => source.Foreground(), "fromHwnd" => request.Handle != 0 ? request.Handle : source.Foreground(),
                    "pointing" => pointer!.Window, "pointing_root" => pointer!.Root,
                    "pointing_now" => source.Pointed(), "pointing_now_root" => source.Ancestor(source.Pointed()),
                    "selectWindow" => (pick ?? throw new InvalidOperationException(Strings.Get("Flow_WindowUnavailable")))(cancelled), _ => 0 };
                chosen = Read(handle);
            }
            if (chosen == null) throw new InvalidOperationException(Strings.Get("Flow_InfoNotFound"));
            Check(); var appearance = source.Appearance(chosen.Handle, request.IncludeInvisibleBorder); Check();
            var values = new Dictionary<string, object> { ["output"] = chosen.Title, ["className"] = chosen.ClassName, ["handle"] = chosen.Handle,
                ["pid"] = (long)chosen.Pid, ["procName"] = chosen.ProcessName, ["path"] = chosen.Path, ["parent"] = chosen.Parent,
                ["root"] = source.Ancestor(chosen.Handle), ["rootOwner"] = source.Ancestor(chosen.Handle, owner: true),
                ["rect"] = appearance.Rect.Text(true), ["rectNoSize"] = appearance.Rect.Text(false), ["rectDict"] = appearance.Rect.Dictionary(),
                ["isTopmost"] = appearance.Topmost, ["isVisible"] = chosen.Visible, ["showState"] = (long)appearance.ShowState,
                ["alpha"] = (long)appearance.Alpha, ["borderColor"] = appearance.BorderColor };
            if (Uses(request.Which, "allChildWindows", output: true) && (bound == null || bound.Contains("allChildWindows"))) values["allChildWindows"] = WindowMap(Children(chosen.Handle));
            return Result(values);
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex) { return new(false, new() { ["isSuccess"] = false }, ex.Message); }
    }
}
