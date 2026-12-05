using System.IO;
using System.Text.Json.Serialization;
using Clockwork.I18n;

namespace Clockwork.Core;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed class ActionTemplateOverride
{
    public string Key { get; set; } = "";
    public ActionDefinition Definition { get; set; } = new();
}

// Keys stay stable across translations and template edits.
public static class ActionTemplates
{
    public sealed record Template(string Key, ActionDefinition Definition, bool Customized = false);
    public static readonly string[] Keys = ["focus", "meeting", "restore", "endOfDay", "bedtime", "away", "sedentary", "search", "powerSchedule", "typeLines", "siteSource", "windowKeys", "launchOrSwitch", "qqGroup"];

    internal static bool IsPersonal(string? key) => key != null && key.StartsWith("custom.", StringComparison.Ordinal)
        && Guid.TryParseExact(key.AsSpan(7), "N", out _);

    internal static IEnumerable<Template> Presets(ActionLibraryDocument document) =>
        Resolve(document).Where(t => t.Customized || !BuiltinActions.Keys.Contains(t.Key))
            .OrderByDescending(t => IsPersonal(t.Key));

    internal static ActionDefinition PresetSeed(ActionDefinition definition)
    {
        var seed = ActionDefinitions.Fresh(definition);
        seed.Content = seed.Content switch
        {
            KeysOperation keys => new BuiltinActionCall { Key = "keys", Parameters = new() { ["chord"] = keys.Combo } },
            SystemOperation system => new BuiltinActionCall { Key = "system", Parameters = new() {
                ["operation"] = system.Operation, ["unattended"] = system.AllowUnattended ? "true" : "false" } },
            StartProgramOperation launch => new BuiltinActionCall { Key = "launch", LiteralLaunchFields = true, Parameters = new() {
                ["target"] = launch.Target, ["arguments"] = launch.Arguments, ["directory"] = launch.WorkingDirectory,
                ["style"] = launch.WindowStyle, ["elevated"] = launch.RunAs ? "true" : "false",
                ["activate"] = launch.ActivateIfRunning ? "true" : "false", ["alternative"] = launch.AlternativePath } },
            VolumeOperation { Operation: "mute" or "micMute" } volume => new BuiltinActionCall { Key = "mute",
                Parameters = new() { ["inputDevice"] = volume.Operation == "micMute" ? "true" : "false" } },
            BasicOperation basic when basic is not WindowOperation => basic.Build(),
            _ => seed.Content
        };
        if (definition.Content is not BuiltinActionCall && seed.Content is BuiltinActionCall generated
            && BuiltinActions.Definition(generated.Key).Content is ActionProgram defaults)
            foreach (var variable in defaults.Variables)
                if (generated.Parameters.TryGetValue(variable.Name, out var value) && value == variable.DefaultValue)
                    generated.Parameters.Remove(variable.Name);
        return seed;
    }

    internal static IEnumerable<string> CatalogKeys(ActionLibraryDocument document) =>
        Keys.Concat(document.Templates.Where(t => IsPersonal(t.Key)).Select(t => t.Key));

    public static IReadOnlyList<Template> Resolve(ActionLibraryDocument document) => CatalogKeys(document).Select(key => {
        var custom = document.Templates.FirstOrDefault(t => t.Key == key);
        return new Template(key, ActionDefinitions.Fresh(custom?.Definition ?? BuiltIn(key)), custom != null);
    }).ToArray();

    internal static void Validate(IReadOnlyList<ActionTemplateOverride>? templates, IReadOnlyList<ActionSubprogram> shared, bool content)
    {
        if (templates == null) throw new InvalidDataException(Strings.Get("Input_Invalid"));
        var keys = new HashSet<string>(StringComparer.Ordinal); var ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (var template in templates) {
            if (template == null || !(Keys.Contains(template.Key) || IsPersonal(template.Key)) || !keys.Add(template.Key) || template.Definition is not { } action || !ids.Add(action.Id))
                throw new InvalidDataException(Strings.Get("Input_Invalid"));
            ValidateDefinition(action, shared, content);
        }
    }
    internal static void ValidateDefinition(ActionDefinition action, IReadOnlyList<ActionSubprogram> shared, bool content = true)
    {
        ActionDefinitions.ValidateMetadata(action);
        if (action.Content is not (ActionProgram or WindowOperation or BuiltinActionCall))
            throw new InvalidDataException(Strings.Get("Input_Invalid"));
        if (content)
        {
            ActionMenu.Parse(action.MenuDefinition);
            ActionLibraryDocument.ValidateContent(action.Content, shared);
            var keys = new HashSet<string>(StringComparer.Ordinal);
            foreach (var setting in PublicSettings(action))
                if (!ActionExpression.IsVariableName(setting.BindingKey) || !keys.Add(setting.BindingKey))
                    throw ActionModules.Invalid(setting.BindingKey);
        }
    }

    private static IEnumerable<ActionVariable> PublicSettings(ActionDefinition definition)
        => definition.Content is ActionProgram program
            ? program.Variables.Where(v => !string.IsNullOrWhiteSpace(v.SettingLabel)) : [];

    internal static IReadOnlyList<ActionReference> DescribeSettings(IReadOnlyList<ActionReference> rows, ActionDefinition definition)
    {
        var variables = (definition.Content as ActionProgram)?.Variables ?? [];
        string Describe(string key)
        {
            var variable = variables.FirstOrDefault(v => v.BindingKey == key) ?? variables.FirstOrDefault(v => v.Name == key);
            if (variable == null) return key;
            var name = variable.Name == key ? key : variable.Name + " ← " + key;
            return string.IsNullOrWhiteSpace(variable.SettingLabel) || variable.SettingLabel == name ? name : variable.SettingLabel + " (" + name + ")";
        }
        return rows.Select(row => row with { Settings = string.Join(", ", row.SettingKeys.Select(Describe)) }).ToArray();
    }

    internal static IReadOnlyList<ActionReference> RemovedSettingReferences(string key, ActionDefinition before, ActionDefinition after,
        ActionLibraryDocument catalog, IEnumerable<Reminder> reminders)
    {
        var previous = ActionTemplateCall.Expand(before, catalog);
        var current = ActionTemplateCall.Expand(after, catalog);
        var removed = PublicSettings(previous).Select(v => v.BindingKey)
            .Except(PublicSettings(current).Select(v => v.BindingKey)).ToHashSet(StringComparer.Ordinal);
        // A task can also capture a private variable or a variable that has since been renamed.
        static IEnumerable<string> CaptureNames(ActionDefinition action) => action.Content is ActionProgram program
            ? program.Variables.SelectMany(v => new[] { v.Name, v.BindingKey }) : [];
        var removedCaptures = CaptureNames(previous).Except(CaptureNames(current)).ToHashSet(StringComparer.Ordinal);
        return removed.Count == 0 && removedCaptures.Count == 0 ? []
            : DescribeSettings(ActionReferenceIndex.EntriesOnly(catalog, reminders).ForRemovedSettings(key, removed, removedCaptures), previous);
    }

    private static ActionProgramStep Step(string module, params (string Key, string Value)[] values)
    {
        var step = ActionModules.Create(module);
        foreach (var (key, value) in values) step.Inputs[key].Value = value;
        return step;
    }
    private static ActionProgramStep SystemStep(string operation) => Step(ActionSystem.Key, ("operation", operation));
    private static ActionProgramStep Mute(bool mute) => Step(ActionAudio.Key, ("operation", "SetDeviceMute"), ("mute", mute ? "true" : "false"));
    private static ActionProgram Body(params ActionProgramStep[] steps) => new() { Steps = steps.ToList() };
    private static ActionVariable Variable(string name, ActionValueType type, string value = "") => new() { Name = name, Type = type, DefaultValue = value };

    public static ActionDefinition BuiltIn(string key)
    {
        if (key == "windowKeys")
            return new() { Name = Strings.Get("Tpl_WindowKeys"), Icon = "E765", Content = WindowOperation.SendKeysPreset() };
        var (name, icon, program) = key switch {
            "focus" => ("Tpl_Focus", "E7ED", Focus()),
            "meeting" => ("Tpl_Meeting", "E716", ScenarioTemplates.MeetingProgram()),
            "restore" => ("Tpl_Restore", "E895", Restore()),
            "endOfDay" => ("Tpl_EndOfDay", "E7C1", EndOfDay()),
            "bedtime" => ("Tpl_Bedtime", "E708", Bedtime()),
            "away" => ("Tpl_Away", "E72E", Body(SystemStep("lockScreen"), Step("sys:delay", ("delayMs", "1500")), SystemStep("monitorOff"))),
            "sedentary" => ("Tpl_Sedentary", "E916", Sedentary()),
            "search" => ("Tpl_Search", "E721", Search()),
            "qqGroup" => ("Tpl_QQGroup", "E8BD", QqGroup()),
            "launchOrSwitch" => ("Tpl_LaunchOrSwitch", "E8A7", LaunchOrSwitch()),
            "powerSchedule" => ("Tab_Reminder", "E7E8", PowerSchedule()),
            "typeLines" => ("Tpl_TypeLines", "E700", TypeLines()),
            "siteSource" => ("Tpl_SiteSource", "E8F1", SiteSource()),
            _ => throw new ArgumentOutOfRangeException(nameof(key)),
        };
        return new() { Name = Strings.Get(name), Icon = icon, Content = program };
    }

    private static void Windows(ActionProgram program, bool close, params string[] processes)
    {
        program.Variables.AddRange([
            new() { Name = "processes", Type = ActionValueType.List, DefaultValue = string.Join("\n", processes),
                SettingLabel = Strings.Get("Tpl_ProcessList") },
            new() { Name = "windowAction", Type = ActionValueType.Text, DefaultValue = close ? "close" : "show",
                SettingLabel = Strings.Get("Flow_WindowOperations"),
                SettingChoices = new() { ["show"] = Strings.Get("Win_minimize"), ["close"] = Strings.Get("Win_close") } },
            Variable("process", ActionValueType.Text), Variable("windows", ActionValueType.Dictionary, "{}"), Variable("window", ActionValueType.Any)]);
        var processesLoop = Step(ActionEach.Key);
        processesLoop.Inputs["input"].Variable = "processes"; processesLoop.Outputs["item"] = "process";
        // A blank filter would select every visible window.
        var guard = Step("sys:if", ("condition", "$= !string.IsNullOrWhiteSpace({process})"));
        var query = Step(ActionWindowInformation.Key, ("which", "top_windows"), ("onlyVisible", "1"), ("requireTitle", "false"),
            ("procIdOrName", "$= {process}.Trim()"));
        query.Outputs["topLevelWindows"] = "windows";
        var windowsLoop = Step(ActionEach.Key, ("input", "$= {windows}.Keys.ToList()"));
        windowsLoop.Outputs["item"] = "window";
        var operation = Step(ActionWindowOperations.Key, ("showCmd", "6"));
        operation.Inputs["type"].Variable = "windowAction"; operation.Inputs["hWnd"].Variable = "window";
        windowsLoop.Then.Add(operation);
        guard.Then.AddRange([query, windowsLoop]); processesLoop.Then.Add(guard); program.Steps.Add(processesLoop);
    }
    private static ActionProgram Focus()
    {
        var program = Body(SystemStep("notificationsOff"), Mute(true));
        Windows(program, false, "Slack", "Discord"); program.Steps.Add(SystemStep("showDesktop")); return program;
    }
    private static ActionProgram Restore()
    {
        var device = Step(ActionAudio.Key, ("operation", "GetInputDefaultDevice")); device.Outputs["deviceId"] = "microphone";
        var microphone = Mute(false); microphone.Inputs["id"].Variable = "microphone";
        var program = Body(SystemStep("notificationsOn"), device, microphone, Mute(false),
            Step(ActionMonitor.Key, ("operation", "set"), ("target", "all"), ("targetBrightness", "80")));
        program.Variables.Add(Variable("microphone", ActionValueType.Text)); return program;
    }
    private static ActionProgram EndOfDay()
    {
        var question = Step(ActionMessageBox.Key, ("message", Strings.Get("Tpl_EndOfDayMsg")), ("title", "Clockwork"), ("buttons", "YesNo")); question.Outputs["okOrYes"] = "confirmed";
        var guard = Step("sys:if", ("condition", "$= !{confirmed}")); guard.Then.Add(Step("sys:stop"));
        var program = Body(question, guard); program.Variables.Add(Variable("confirmed", ActionValueType.Boolean, "false"));
        Windows(program, true, "Slack", "Discord");
        program.Steps.AddRange([Step(ActionClipboardWrite.Key, ("type", "clear")), SystemStep("lockScreen")]); return program;
    }
    private static ActionProgram Bedtime()
    {
        var program = Body(Step(ActionNotification.Key, ("msg", Strings.Get("Tpl_BedtimeMsg")), ("title", "Clockwork")),
            Step(ActionSound.Key, ("type", "TTS"), ("text", Strings.Get("Tpl_BedtimeMsg")), ("wait", "false")), Mute(true));
        Windows(program, true, "Slack");
        program.Steps.AddRange([SystemStep("lockScreen"), Step("sys:delay", ("delayMs", "1500")), SystemStep("monitorOff")]); return program;
    }
    private static ActionProgram Sedentary()
    {
        var repeat = Step("sys:repeat", ("repeatDelayMs", "$= checked({intervalMinutes} * 60000)"));
        repeat.Inputs["count"].Variable = "rounds";
        repeat.Then.Add(Step(ActionNotification.Key, ("msg", Strings.Get("Tpl_SedentaryMsg")), ("title", "Clockwork")));
        var program = Body(repeat);
        program.Variables.AddRange([
            new() { Name = "rounds", Type = ActionValueType.Integer, DefaultValue = "8", SettingLabel = Strings.Get("Flow_KeyInputRepeat") },
            new() { Name = "intervalMinutes", Type = ActionValueType.Integer, DefaultValue = "45", SettingLabel = Strings.Get("Tpl_IntervalMinutes") }]);
        return program;
    }
    internal static ActionProgram Search(bool includeLegacyModes = false)
    {
        var read = Step(ActionSelectedText.Key, ("tryNoClipboard", "$= {source} == \"preferSelection\""), ("stopIfFail", "$= {source} != \"preferSelection\""));
        read.Outputs["output"] = "query";
        var readSelection = Step("sys:if", ("condition", "$= {source} != \"input\""));
        readSelection.Then.Add(read);

        var prompt = Step(ActionUserInput.Key, ("prompt", Strings.Get("Tpl_SearchAsk")));
        prompt.Outputs["textValue"] = "query";
        var ask = Step("sys:if", ("condition", "$= {source} == \"input\" || ({source} == \"preferSelection\" && string.IsNullOrWhiteSpace({query}))"));
        ask.Then.Add(prompt);

        var search = Step("sys:if", ("condition", "$= !string.IsNullOrWhiteSpace({query})"));
        var open = Step("sys:openUrl", ("url", "$= ActionTemplates.SearchUrl({engine}, {customUrl}, {query})"));
        search.Then.Add(open);
        var program = Body(readSelection, ask, search);
        program.Variables.AddRange([
            new() { Name = "source", Type = ActionValueType.Text, DefaultValue = "input", SettingLabel = Strings.Get("Col_Source"),
                SettingChoices = new() { ["input"] = Strings.Get("Flow_UserInput"), ["selection"] = Strings.Get("Kind_copySelection"),
                    ["preferSelection"] = Strings.Get("Tpl_PreferSelection") } },
            new() { Name = "engine", Type = ActionValueType.Text, DefaultValue = "bing", SettingLabel = Strings.Get("Tpl_SearchEngine"),
                SettingChoices = new() { ["bing"] = "Bing", ["google"] = "Google", ["custom"] = Strings.Get("Flow_MsgCustom") } },
            new() { Name = "customUrl", Type = ActionValueType.Text, SettingLabel = Strings.Get("Tpl_SearchUrlPrefix") },
            Variable("query", ActionValueType.Text)]);
        if (includeLegacyModes)
        {
            program.Variables.Add(new() { Name = "searchBehavior", DefaultValue = "current", SettingLabel = Strings.Get("Flow_Type"),
                SettingChoices = new() { ["current"] = Strings.Get("Tpl_Search"), ["inputCopy"] = Strings.Get("Flow_UserInput"),
                    ["selectionCopy"] = Strings.Get("Kind_copySelection") } });
            read.Inputs["stopIfFail"].Value = "$= {searchBehavior} != \"selectionCopy\" && {source} != \"preferSelection\"";
            search.Inputs["condition"].Value = "$= {searchBehavior} != \"current\" || !string.IsNullOrWhiteSpace({query})";
            open.Inputs["stopIfFail"].Value = "$= {searchBehavior} == \"current\"";
            open.Inputs["url"].Value = """$= ActionTemplates.SearchUrl({engine}, {customUrl}, {searchBehavior} == "inputCopy" && {source} == "input" ? {query}.Replace("\r", " ").Replace("\n", " ") : {query})""";
        }
        return program;
    }

    // Used by saved search template expressions. Keep the query separate from the URL supplied by the user.
    private static ActionProgram QqGroup()
    {
        var program = Body(Step("sys:openUrl", ("url", "$= ActionTemplates.QqGroupUrl({groupId}, {account})")));
        program.Variables.AddRange([
            new() { Name = "groupId", Type = ActionValueType.Text, SettingLabel = Strings.Get("Assist_QQGroupId") },
            new() { Name = "account", Type = ActionValueType.Text, SettingLabel = Strings.Get("Assist_QQAccount") }
        ]);
        return program;
    }

    public static string QqGroupUrl(string groupId, string account)
    {
        static bool IsId(string value) => value.Length is > 0 and <= 20 && value[0] != '0' && value.All(char.IsAsciiDigit);
        if (!IsId(groupId) || account.Length > 0 && !IsId(account)) throw ActionModules.Invalid(Strings.Get("Assist_QQGroupId"));
        string json = "{\"ExtParam\":{\"appId\":\"21\"},\"groupUin\":" + groupId + ",\"visitor\":1}";
        return "tencent://groupwpa/?subcmd=all&param=" + Convert.ToHexString(System.Text.Encoding.UTF8.GetBytes(json))
            + (account.Length > 0 ? "&fuin=" + account : "");
    }

    public static string SearchUrl(string engine, string customUrl, string query)
    {
        string prefix = engine switch {
            "bing" => "https://www.bing.com/search?q=",
            "google" => "https://www.google.com/search?q=",
            "custom" => customUrl.Trim(),
            _ => throw ActionModules.Invalid(Strings.Get("Tpl_SearchEngine")),
        };
        if (prefix.Any(char.IsControl) || !Uri.TryCreate(prefix, UriKind.Absolute, out var uri)
            || uri.Scheme is not ("http" or "https") || uri.Host.Length == 0)
            throw ActionModules.Invalid(Strings.Get("Tpl_SearchUrlPrefix"));
        return uri.AbsoluteUri + Uri.EscapeDataString(query);
    }

    private static ActionProgram LaunchOrSwitch()
    {
        var find = Step(ActionAppWindow.Key);
        find.Inputs["processName"].Variable = "process";
        find.Inputs["titleContains"].Variable = "title";
        find.Outputs["hWnd"] = "window";
        find.Outputs["isForeground"] = "foreground";
        var existing = Step("sys:if", ("condition", "$= {window} != 0"));
        var toggle = Step(ActionWindowOperations.Key, ("type", "$= {foreground} ? \"show\" : \"SET_FOREGROUND\""), ("showCmd", "6"));
        toggle.Inputs["hWnd"].Variable = "window";
        existing.Then.Add(toggle);
        var launch = Step(ActionRun.Key, ("setWorkingDir", "0"));
        launch.Inputs["path"].Variable = "target";
        existing.Else.Add(launch);

        var program = Body(find, existing);
        program.Variables.AddRange([
            new() { Name = "target", Type = ActionValueType.Text, SettingLabel = Strings.Get("Ed_Target") },
            new() { Name = "process", Type = ActionValueType.Text, SettingLabel = Strings.Get("Col_Process") },
            new() { Name = "title", Type = ActionValueType.Text, SettingLabel = Strings.Get("Flow_WindowTitleContains") },
            Variable("window", ActionValueType.Integer), Variable("foreground", ActionValueType.Boolean)]);
        return program;
    }
    private static ActionProgram PowerSchedule()
    {
        var choice = Step(ActionSelect.Key, ("prompt", Strings.Get("Tab_Reminder")),
            ("items", string.Join("\n", ScenarioTemplates.PowerOptions.Select(option => Strings.Get(option.Name) + "|" + option.Key)
                .Append(Strings.Get("Startup_Add") + "|library"))),
            ("note", Strings.Get("Tpl_PowerNote")));
        choice.Outputs["textValue"] = "operation";
        choice.Outputs["selectedItemTitle"] = "taskName";
        var schedule = Step(ActionAppointment.StepsModule, ("mode", "ask"), ("capture", "[\"operation\"]"));
        schedule.Inputs["taskName"].Variable = "taskName";
        var power = Step(ActionSystem.Key, ("allowUnattended", "true")); power.Inputs["operation"].Variable = "operation"; schedule.Then.Add(power);
        var branch = Step("sys:if", ("condition", "$= {operation} == \"library\""));
        var pickAction = Step(ActionTextSelect.Key, ("operation", "SelectActionId")); pickAction.Outputs["output"] = "actionId";
        var scheduleAction = Step(ActionAppointment.Module, ("mode", "ask"));
        scheduleAction.Inputs["actionId"].Variable = "actionId";
        branch.Then.AddRange([pickAction, scheduleAction]); branch.Else.Add(schedule);
        var program = Body(choice, branch);
        program.Variables.AddRange([Variable("operation", ActionValueType.Text), Variable("taskName", ActionValueType.Text),
            Variable("actionId", ActionValueType.Text)]);
        return program;
    }
    private static ActionProgram TypeLines()
    {
        var input = Step(ActionUserInput.Key, ("type", "multiline"), ("prompt", Strings.Get("Tpl_TypeLinesAsk"))); input.Outputs["textValue"] = "lines";
        var each = Step(ActionEach.Key, ("input", "$= {lines}.Replace(\"\\r\\n\", \"\\n\").Replace('\\r', '\\n').Split('\\n').ToList()")); each.Outputs["item"] = "line";
        var wait = Step(ActionKeyboardWait.Key, ("waitingKeys", "Insert,Escape"), ("help", Strings.Get("Tpl_TypeLines"))); wait.Outputs["keyCode"] = "key";
        var stop = Step("sys:if", ("condition", "$= {key} == \"Escape\"")); stop.Then.Add(Step("sys:break"));
        var output = Step(ActionOutputText.Key, ("method", "input")); output.Inputs["content"].Variable = "line";
        each.Then.AddRange([wait, stop, output, Step("sys:delay", ("delayMs", "60"))]);
        var program = Body(input, each); program.Variables.AddRange([Variable("lines", ActionValueType.Text), Variable("line", ActionValueType.Text), Variable("key", ActionValueType.Text)]); return program;
    }
    private static ActionProgram SiteSource()
    {
        var read = Step(ActionBrowserUrl.Key); read.Outputs["output"] = "url";
        var map = Step(ActionSiteMap.Key); map.Inputs["url"].Variable = "url";
        var program = Body(read, map); program.Variables.Add(Variable("url", ActionValueType.Text)); return program;
    }
}
