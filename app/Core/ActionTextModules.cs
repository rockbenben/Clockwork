using System.Globalization;
using System.Text.RegularExpressions;
using Clockwork.I18n;

namespace Clockwork.Core;

public static class ActionTextModules
{
    public static readonly ActionModule[] All =
    [
        ActionStringProcess.Module,
        ActionJsonExtract.Module,
        new("sys:formatString", "Flow_FormatText",
            new ActionPort[] { new("formatString", ActionValueType.Text, "Flow_FormatTemplate", "{0}") }
                .Concat(Enumerable.Range(0, 5).Select(i => new ActionPort("p" + i, ActionValueType.Any, "Flow_FormatParameter", Position: i))).ToArray(),
            [new("output", ActionValueType.Text, "Flow_TextResult")]),
        new("sys:textCounter", "Flow_TextCounter", [new("content", ActionValueType.Text, "Col_Text", RequireVariable: true)],
            [new("line", ActionValueType.Integer, "Flow_LineCount"), new("char", ActionValueType.Integer, "Flow_CharCount"),
             new("visableChar", ActionValueType.Integer, "Flow_VisibleCount"), new("cnChar", ActionValueType.Integer, "Flow_HanCount")]),
        new("sys:splitString", "Flow_SplitText",
            [new("data", ActionValueType.Text, "Flow_SubprogramInput"), new("separator", ActionValueType.Text, "Ed_Separator", ","),
             new("escapeSeparator", ActionValueType.Boolean, "Flow_EscapeSeparator", "false"), new("multiSeparator", ActionValueType.Boolean, "Flow_MultiSeparator", "false"),
             new("removeEmpty", ActionValueType.Boolean, "Flow_RemoveEmpty", "true")], [new("output", ActionValueType.List, "Flow_TextResult")]),
        new("sys:joinList", "Flow_JoinText",
            [new("list", ActionValueType.List, "Flow_SubprogramInput"), new("separator", ActionValueType.Text, "Ed_Separator", ","),
             new("escapeSeparator", ActionValueType.Boolean, "Flow_EscapeSeparator", "false")], [new("output", ActionValueType.Text, "Flow_TextResult")]),
        new("sys:strReplace", "Kind_replace",
            [new("type", ActionValueType.Text, "Flow_Type", "single"), new("input", ActionValueType.Text, "Flow_SubprogramInput"),
             new("old", ActionValueType.Text, "Flow_FindText"), new("new", ActionValueType.Text, "Ed_ReplaceWith"), new("batchReplaceData", ActionValueType.Text, "Flow_BatchReplacements"),
             new("escapeOld", ActionValueType.Boolean, "Flow_EscapeFind", "false"), new("replaceEscapes", ActionValueType.Boolean, "Flow_EscapeReplacement", "true"),
             new("useRegex", ActionValueType.Boolean, "Flow_UseRegex", "false"), new("ignoreCase", ActionValueType.Boolean, "Flow_IgnoreCase", "false"),
             new("singleLine", ActionValueType.Boolean, "Flow_SingleLine", "true"), new("multiLine", ActionValueType.Boolean, "Flow_MultiLine", "false")],
            [new("output", ActionValueType.Text, "Flow_TextResult")]),
        new("sys:regexExtract", "Kind_regex",
            [new("getGroup", ActionValueType.Text, "Flow_RegexMode", "0"), new("data", ActionValueType.Text, "Flow_SubprogramInput"), new("pattern", ActionValueType.Text, "Ed_RegexPattern"),
             new("ignoreCase", ActionValueType.Boolean, "Flow_IgnoreCase", "false"), new("singleLine", ActionValueType.Boolean, "Flow_SingleLine", "false"),
             new("multiLine", ActionValueType.Boolean, "Flow_MultiLine", "false"), new("rightToLeft", ActionValueType.Boolean, "Flow_RightToLeft", "false"),
             new("stopIfFail", ActionValueType.Boolean, "Flow_StopIfFail", "true")],
            new ActionPort[] { new("isSuccess", ActionValueType.Boolean, "Flow_Success"), new("matches", ActionValueType.List, "Flow_RegexMatches") }
                .Concat(Enumerable.Range(1, 5).Select(i => new ActionPort("match" + i, ActionValueType.Any, "Flow_RegexMatch", Position: i)))
                .Concat([new("matchObj", ActionValueType.Any, "Flow_RegexMatchObject"), new("matchesCollection", ActionValueType.Any, "Flow_RegexCollection")]).ToArray()),
    ];

    public static bool IsModule(string key) => All.Any(m => m.Key == key);
    public static (string Key, string Label)[] Choices(string module, string key) => (module, key) switch
    {
        (ActionStringProcess.Key, "method") => ActionStringProcess.Methods.Select(m => (m, "Flow_Str_" + m)).ToArray(),
        ("sys:strReplace", "type") => [("single", "Flow_ReplaceSingle"), ("batch", "Flow_ReplaceBatch")],
        ("sys:regexExtract", "getGroup") => [("0", "Flow_RegexValues"), ("1", "Flow_RegexFirstGroups"), ("2", "Flow_RegexAllGroups")],
        _ => [],
    };
    public static bool IsControl(string module, string key) => Choices(module, key).Length > 0 || module == "sys:strReplace" && key == "useRegex";
    private static string? Literal(ActionProgramStep step, string key, string fallback)
        => !step.Inputs.TryGetValue(key, out var binding) ? fallback : binding.Variable.Length == 0 && !binding.Value.StartsWith('$') ? binding.Value : null;
    public static string? FixedRegexMode(ActionProgramStep step)
    {
        if (step.Module != "sys:regexExtract") return null;
        var mode = Literal(step, "getGroup", "0");
        return mode is "0" or "1" or "2" ? mode : null;
    }
    public static bool UsesInput(ActionProgramStep step, string key)
    {
        if (step.Module == ActionStringProcess.Key)
        {
            var method = Literal(step, "method", "");
            return method == null || !ActionStringProcess.Methods.Contains(method) || ActionStringProcess.UsesInput(method, key);
        }
        if (step.Module != "sys:strReplace") return true;
        var type = Literal(step, "type", "single");
        if (type == "single" && key == "batchReplaceData" || type == "batch" && key is "old" or "new") return false;
        return !(key is "ignoreCase" or "singleLine" or "multiLine" && bool.TryParse(Literal(step, "useRegex", "false"), out var regex) && !regex);
    }
    public static bool UsesOutput(ActionProgramStep step, string key)
        => FixedRegexMode(step) is not { } mode || key switch { "matchObj" => mode == "1", "matchesCollection" => mode != "1", _ => true };
    public static ActionModule Describe(ActionProgramStep step, ActionModule module)
        => FixedRegexMode(step) is { } mode ? module with
        { Outputs = module.Outputs.Select(p => p.Position != null ? p with { Type = mode == "2" ? ActionValueType.List : ActionValueType.Text } : p).ToArray() } : module;

    // Only these three escapes are part of the text-module contract; regex escapes such as \d remain intact.
    public static string Escapes(string text) => text.Replace("\\r", "\r", StringComparison.Ordinal).Replace("\\n", "\n", StringComparison.Ordinal).Replace("\\t", "\t", StringComparison.Ordinal);
    private static string[] Lines(string text) => text.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n').Split('\n');

    public static ActionModuleResult Execute(string module, Func<string, object> input, Func<bool> cancelled)
    {
        void Check() { if (cancelled()) throw new OperationCanceledException(); }
        string Text(string key) => (string)input(key);
        bool Flag(string key) => (bool)input(key);
        RegexOptions Options(bool reverse = false) => RegexOptions.CultureInvariant
            | (Flag("ignoreCase") ? RegexOptions.IgnoreCase : RegexOptions.None)
            | (Flag("singleLine") ? RegexOptions.Singleline : RegexOptions.None)
            | (Flag("multiLine") ? RegexOptions.Multiline : RegexOptions.None)
            | (reverse && Flag("rightToLeft") ? RegexOptions.RightToLeft : RegexOptions.None);
        ActionModuleResult Output(object value) => new(true, new() { ["output"] = value });
        Check();
        if (module == ActionStringProcess.Key) return ActionStringProcess.Execute(input, cancelled);
        if (module == ActionJsonExtract.Key) return ActionJsonExtract.Execute(input, cancelled);
        if (module == "sys:formatString")
        {
            string template = Text("formatString"); var args = Enumerable.Range(0, 5).Select(i => input("p" + i)).ToArray();
            string formatted = string.Format(CultureInfo.CurrentCulture, template, args); Check(); return Output(formatted);
        }
        if (module == "sys:textCounter")
        {
            string content = Text("content"); long lines = content.Length == 0 ? 0 : 1, visible = 0, han = 0; bool cr = false;
            foreach (var rune in content.EnumerateRunes())
            {
                Check();
                if (rune.Value == '\r' || rune.Value == '\n' && !cr) lines++;
                cr = rune.Value == '\r';
                if (!System.Text.Rune.IsWhiteSpace(rune)) visible += rune.Utf16SequenceLength;
                if (System.Text.Rune.GetUnicodeCategory(rune) == UnicodeCategory.OtherLetter && rune.Value is >= '\u3400' and <= '\u4DBF'
                    or >= '\u4E00' and <= '\u9FFF' or >= '\uF900' and <= '\uFAFF' or >= 0x20000 and <= 0x3FFFF) han++;
            }
            Check(); return new(true, new() { ["line"] = lines, ["char"] = (long)content.Length, ["visableChar"] = visible, ["cnChar"] = han });
        }
        if (module == "sys:splitString")
        {
            string data = Text("data"), separator = Text("separator"); bool escape = Flag("escapeSeparator"), multi = Flag("multiSeparator"), remove = Flag("removeEmpty");
            var separators = (multi ? Lines(separator).Where(s => s.Length > 0) : [separator]).Select(s => escape ? Escapes(s) : s).ToArray();
            if (separators.Length == 0 || separators.Any(s => s.Length == 0)) throw ActionModules.Invalid(Strings.Get("Ed_Separator"));
            var result = data.Split(separators, remove ? StringSplitOptions.RemoveEmptyEntries : StringSplitOptions.None).Cast<object>().ToList();
            Check(); return Output(result);
        }
        if (module == "sys:joinList")
        {
            var list = (IReadOnlyList<object>)input("list"); string separator = Text("separator"); if (Flag("escapeSeparator")) separator = Escapes(separator);
            var values = new List<string?>(); foreach (var value in list) { Check(); values.Add(Convert.ToString(value, CultureInfo.InvariantCulture)); }
            return Output(string.Join(separator, values));
        }
        if (module == "sys:strReplace")
        {
            string type = Text("type"), text = Text("input");
            var pairs = type switch
            {
                "single" => new List<(string Old, string New, int Line)> { (Text("old"), Text("new"), 1) },
                "batch" => Pairs(Text("batchReplaceData")),
                _ => throw ActionModules.Invalid("type"),
            };
            bool escapeOld = Flag("escapeOld"), escapeNew = Flag("replaceEscapes"), regex = Flag("useRegex");
            var options = regex ? Options() : RegexOptions.None;
            foreach (var pair in pairs)
            {
                Check(); string old = escapeOld ? Escapes(pair.Old) : pair.Old, replacement = escapeNew ? Escapes(pair.New) : pair.New;
                if (old.Length == 0) throw ActionModules.Invalid(Strings.Get("Flow_FindText"));
                try { text = regex ? new Regex(old, options, TimeSpan.FromSeconds(1)).Replace(text, replacement) : text.Replace(old, replacement, StringComparison.Ordinal); }
                catch (Exception ex) when (ex is ArgumentException or RegexMatchTimeoutException)
                { throw ActionModules.Invalid((type == "batch" ? "batchReplaceData:" + pair.Line.ToString(CultureInfo.InvariantCulture) : "old") + ": " + ex.Message); }
            }
            Check(); return Output(text);
        }
        if (module != "sys:regexExtract") throw ActionModules.Invalid(module);
        string mode = Text("getGroup"), dataText = Text("data"), pattern = Text("pattern"); var regexOptions = Options(reverse: true);
        if (mode is not ("0" or "1" or "2")) throw ActionModules.Invalid("getGroup");
        ActionModuleResult Failure(string error) => new(false, new() { ["isSuccess"] = false }, error);
        if (pattern.Length == 0) return Failure(Strings.Get("Warn_RegexNoPattern"));
        try
        {
            var regex = new Regex(pattern, regexOptions, TimeSpan.FromSeconds(1));
            var outputs = new Dictionary<string, object> { ["isSuccess"] = true };
            var groups = regex.GetGroupNumbers().Skip(1).ToArray();
            if (mode == "1")
            {
                var match = regex.Match(dataText); Check(); if (!match.Success) return Failure(Strings.Get("Warn_RegexNoMatch"));
                var values = groups.Select(number => (object)match.Groups[number].Value).ToList();
                outputs["matches"] = values; outputs["matchObj"] = match;
                for (int i = 1; i <= 5; i++) outputs["match" + i] = values.ElementAtOrDefault(i - 1) ?? "";
            }
            else
            {
                var collection = regex.Matches(dataText); var matches = new List<Match>();
                foreach (Match match in collection) { Check(); matches.Add(match); }
                if (matches.Count == 0) return Failure(Strings.Get("Warn_RegexNoMatch"));
                outputs["matches"] = matches.Select(match => (object)match.Value).ToList(); outputs["matchesCollection"] = collection;
                for (int i = 1; i <= 5; i++) outputs["match" + i] = mode == "0" ? matches.ElementAtOrDefault(i - 1)?.Value ?? ""
                    : i <= groups.Length ? matches.Select(match => (object)match.Groups[groups[i - 1]].Value).ToList() : new List<object>();
            }
            Check(); return new(true, outputs);
        }
        catch (Exception ex) when (ex is ArgumentException or RegexMatchTimeoutException)
        { return Failure(Strings.Get("Ed_RegexPattern") + ": " + ex.Message); }
    }

    private static List<(string Old, string New, int Line)> Pairs(string text)
    {
        var lines = Lines(text); string? custom = null; int start = 0;
        if (lines[0].StartsWith("|=", StringComparison.Ordinal)) { custom = lines[0][2..]; start = 1; if (custom.Length == 0) throw ActionModules.Invalid("batchReplaceData"); }
        var pairs = new List<(string, string, int)>();
        for (int i = start; i < lines.Length; i++)
        {
            var line = lines[i]; if (line.Length == 0) continue;
            var separator = custom ?? (line.Contains("|||", StringComparison.Ordinal) ? "|||" : "|"); int split = line.IndexOf(separator, StringComparison.Ordinal);
            if (split <= 0) throw ActionModules.Invalid("batchReplaceData: " + (i + 1).ToString(CultureInfo.InvariantCulture));
            pairs.Add((line[..split], line[(split + separator.Length)..], i + 1));
        }
        if (pairs.Count == 0) throw ActionModules.Invalid("batchReplaceData");
        return pairs;
    }
}
