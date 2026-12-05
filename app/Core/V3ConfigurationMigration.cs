using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Clockwork.Core;

// Convert before strict current-schema deserialization. Never run legacy actions during conversion.
internal sealed class V3ConfigurationMigration
{
    private readonly ActionLibraryDocument _library = new();
    private readonly Dictionary<string, string> _groups = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _startup = new(StringComparer.Ordinal);
    private readonly Dictionary<string, bool> _groupEnabled = new(StringComparer.Ordinal);
    private readonly Dictionary<string, ActionPanelLaunch> _panelLaunches = new(StringComparer.Ordinal);
    private readonly Dictionary<string, (int Delay, StartProgramOperation? Launch)> _gestureAfter = new(StringComparer.Ordinal);
    private int _sequence;
    private readonly bool _nativeBodies;
    private readonly bool _basicBodies;
    private readonly bool _clearStartupElevation;
    private V3ConfigurationMigration(bool nativeBodies = true, bool basicBodies = true, bool clearStartupElevation = false)
    {
        _nativeBodies = nativeBodies;
        _basicBodies = nativeBodies && basicBodies;
        _clearStartupElevation = clearStartupElevation && _basicBodies;
    }

    // Recover entry-owned definitions already converted by an earlier build.
    internal static void RepairGeneratedLibrary(string settingsPath)
    {
        string backup = settingsPath + ".v3.bak";
        string path = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(settingsPath))!, ActionLibrary.FileName);
        if (!File.Exists(backup) || !File.Exists(path)) return;
        var current = new V3ConfigurationMigration();
        JsonObject source;
        RootConfig config;
        try {
            var active = JsonNode.Parse(File.ReadAllText(settingsPath)) as JsonObject;
            if (active == null || IsV3(active)) return;
            if (JsonNode.Parse(File.ReadAllText(backup)) is not JsonObject legacy || !IsV3(legacy)) return;
            source = legacy;
            config = active.Deserialize<RootConfig>(ConfigStore.JsonOptions) ?? throw new InvalidDataException(settingsPath);
            _ = current.Convert((JsonObject)source.DeepClone());
        }
        catch (Exception error) when (error is JsonException or InvalidDataException or InvalidOperationException or KeyNotFoundException or ArgumentException) { return; }
        var library = new ActionLibrary(path); var document = library.Draft();
        bool updated = Repair(document, current._library, EarlierLibraries(source));
        bool privatized = PrivatizeStartup(document, current._library, config.Reminders);
        bool panelLaunches = current.PrivatizePanelLaunches(document, config.Reminders);
        bool gestures = current.PrivatizeGestures(document, config.Reminders);
        if (updated || privatized || panelLaunches || gestures) library.Save(document);
    }

    private bool PrivatizePanelLaunches(ActionLibraryDocument document, IReadOnlyList<Reminder> reminders,
        ActionLibraryDocument? mergeTarget = null)
    {
        var matches = new List<(ActionPanelLocation Location, ActionDefinition Body, ActionPanelLaunch Launch)>();
        foreach (var location in _library.PanelLocations)
        {
            if (_panelLaunches.TryGetValue(location.ActionId, out var launch)
                && Match(document, location, _library.Resolve(location.ActionId)) is { } match)
                matches.Add((match.Location, match.Body, launch));
        }
        if (matches.Count == 0) return false;
        var references = new ActionReferenceIndex(document, reminders);
        var mergedReferences = mergeTarget == null ? null : new ActionReferenceIndex(mergeTarget, reminders);
        bool changed = false;
        foreach (var (location, body, launch) in matches)
        {
            if (HasOtherUse(references, location, body.Id) || mergedReferences != null && HasOtherUse(mergedReferences, location, body.Id))
                continue;
            if (mergeTarget != null && Match(mergeTarget, location, body) is { } prior)
                Move(mergeTarget, prior.Location, prior.Body, ConfigStore.DeepClone(launch));
            Move(document, location, body, launch);
            changed = true;
        }
        return changed;

        static (ActionPanelLocation Location, ActionDefinition Body)? Match(ActionLibraryDocument catalog,
            ActionPanelLocation generatedLocation, ActionDefinition generatedBody)
        {
            var location = catalog.PanelLocations.FirstOrDefault(row => row.Id == generatedLocation.Id);
            var body = catalog.Actions.FirstOrDefault(action => action.Id == generatedBody.Id);
            return location != null && body != null && Equal(location, generatedLocation) && Equal(body, generatedBody) ? (location, body) : null;
        }

        static bool HasOtherUse(ActionReferenceIndex index, ActionPanelLocation location, string actionId)
            => index.ForAction(actionId).Any(reference => reference.Kind != ActionReferenceKind.Panel
                || reference.Indirect || reference.Location != location.Id);

        static void Move(ActionLibraryDocument catalog, ActionPanelLocation location, ActionDefinition body, ActionPanelLaunch launch)
        {
            location.DirectLaunch = launch;
            location.ActionId = "";
            catalog.Actions.Remove(body);
        }
    }

    private static ActionPanelLaunch? ReadPanelLaunch(ActionDefinition definition, JsonObject legacy)
    {
        if (definition.Content is not ActionProgram { Variables.Count: 0, Subprograms.Count: 0, Steps: [var run, var wait] }
            || run.Module != ActionRun.Key || wait.Module != "sys:delay"
            || !run.Enabled || run.Outputs.Count != 0 || run.Then.Count != 0 || run.Else.Count != 0
            || !wait.Enabled || wait.Outputs.Count != 0 || wait.Then.Count != 0 || wait.Else.Count != 0
            || wait.Inputs.Count != 1 || !wait.Inputs.TryGetValue("delayMs", out var delay) || delay.Variable != ""
            || !int.TryParse(delay.Value, NumberStyles.None, CultureInfo.InvariantCulture, out int after) || after == 0)
            return null;

        // Read the literal ports generated by v3 and rebuild its PowerShell bindings from the legacy script settings.
        string[] supported = ["path", "arg", "setWorkingDir", "windowStyle", "runas", "activateWindowIfRunning",
            "alternativePath", "outputEncoding", "stopIfFail"];
        if (run.Inputs.Any(port => !supported.Contains(port.Key) || port.Value.Variable != "")
            || run.Inputs.GetValueOrDefault("stopIfFail")?.Value != "false"
            || run.Inputs.GetValueOrDefault("outputEncoding")?.Value != "oem")
            return null;
        try
        {
            string target = Text(legacy, "target");
            bool powershell = Text(legacy, "kind") == "app" && LaunchTarget.IsPowerShellScript(LaunchTarget.NormalizeTarget(target));
            var operation = new StartProgramOperation {
                Target = powershell ? target : Read("path"), Arguments = powershell ? Text(legacy, "args") : Read("arg"),
                WorkingDirectory = Read("setWorkingDir", "1"),
                WindowStyle = Read("windowStyle", "0"), RunAs = bool.Parse(Read("runas", "false")),
                ActivateIfRunning = bool.Parse(Read("activateWindowIfRunning", "false")),
                AlternativePath = powershell ? Text(legacy, "altTargets") : Read("alternativePath"),
            };
            if (!powershell && LaunchTarget.IsPowerShellScript(LaunchTarget.NormalizeTarget(operation.Target))) return null;
            ActionLaunch.Request(operation);
            return new() { Id = definition.Id, Name = definition.Name, Icon = definition.Icon, Description = definition.Description,
                Operation = operation, AfterDelayMs = after };
        }
        catch (Exception error) when (error is JsonException or FormatException or InvalidDataException)
        {
            return null;
        }

        string Read(string key, string fallback = "")
        {
            string value = run.Inputs.GetValueOrDefault(key)?.Value ?? fallback;
            if (value.StartsWith("$$", StringComparison.Ordinal)) throw new FormatException(key);
            return value.StartsWith("$=", StringComparison.Ordinal)
                ? JsonSerializer.Deserialize<string>(value[2..]) ?? throw new FormatException(key)
                : value;
        }
    }

    private static ActionLibraryDocument[] EarlierLibraries(JsonObject source)
    {
        V3ConfigurationMigration[] adapters = [new(false), new(basicBodies: false), new(clearStartupElevation: true)];
        var libraries = new List<ActionLibraryDocument>();
        foreach (var adapter in adapters)
        {
            try
            {
                _ = adapter.Convert((JsonObject)source.DeepClone());
                libraries.Add(adapter._library);
            }
            catch (Exception error) when (error is JsonException or InvalidDataException or InvalidOperationException or KeyNotFoundException or ArgumentException)
            {
                // Some v3 settings are only supported by the current adapter.
            }
        }
        return libraries.ToArray();
    }

    private static bool Equal<T>(T left, T right) => JsonSerializer.Serialize(left) == JsonSerializer.Serialize(right);

    private static bool Repair(ActionLibraryDocument document, ActionLibraryDocument current, params ActionLibraryDocument[] baselines)
    {
        var candidates = new HashSet<string>(StringComparer.Ordinal);
        foreach (var baseline in baselines)
        {
            foreach (var action in baseline.Actions)
            {
                if (!document.Actions.Any(saved => saved.Id == action.Id && Equal(saved, action))) continue;
                var entry = baseline.StartupTriggers.FirstOrDefault(row => row.ActionId == action.Id);
                if (entry == null || document.StartupTriggers.Any(saved => saved.Id == entry.Id && Equal(saved, entry)))
                    candidates.Add(action.Id);
            }
        }
        bool changed = false;
        foreach (var action in current.Actions.Where(action => candidates.Contains(action.Id))) {
            int index = document.Actions.FindIndex(saved => saved.Id == action.Id);
            if (!Equal(document.Actions[index], action)) { document.Actions[index] = action; changed = true; }
        }
        foreach (var entry in current.StartupTriggers.Where(entry => candidates.Contains(entry.ActionId))) {
            int index = document.StartupTriggers.FindIndex(saved => saved.Id == entry.Id);
            if (!Equal(document.StartupTriggers[index], entry)) { document.StartupTriggers[index] = entry; changed = true; }
        }
        return changed;
    }

    private static bool PrivatizeStartup(ActionLibraryDocument document, ActionLibraryDocument generated, IReadOnlyList<Reminder> reminders,
        ActionLibraryDocument? mergeTarget = null)
    {
        var matches = new List<(ActionStartupTrigger Entry, ActionDefinition Body)>();
        foreach (var entry in generated.StartupTriggers)
            if (Match(document, entry, generated.Resolve(entry.ActionId)) is { } match) matches.Add(match);
        if (matches.Count == 0) return false;
        var references = new ActionReferenceIndex(document, reminders);
        var mergedReferences = mergeTarget == null ? null : new ActionReferenceIndex(mergeTarget, reminders);
        bool changed = false;
        foreach (var (entry, body) in matches)
        {
            if (HasOtherUse(references, entry, body.Id) || mergedReferences != null && HasOtherUse(mergedReferences, entry, body.Id))
                continue;
            if (mergeTarget != null && Match(mergeTarget, entry, body) is { } prior)
                MoveIntoEntry(mergeTarget, prior.Entry, prior.Body);
            MoveIntoEntry(document, entry, body);
            changed = true;
        }
        return changed;

        static (ActionStartupTrigger Entry, ActionDefinition Body)? Match(ActionLibraryDocument catalog,
            ActionStartupTrigger generatedEntry, ActionDefinition generatedBody)
        {
            var entry = catalog.StartupTriggers.FirstOrDefault(row => row.Id == generatedEntry.Id);
            var body = catalog.Actions.FirstOrDefault(action => action.Id == generatedBody.Id);
            return entry != null && body != null && Equal(entry, generatedEntry) && Equal(body, generatedBody) ? (entry, body) : null;
        }

        static bool HasOtherUse(ActionReferenceIndex index, ActionStartupTrigger entry, string actionId)
            => index.ForAction(actionId).Any(reference => reference.Kind != ActionReferenceKind.Startup
                || reference.Indirect || reference.Location != entry.Id);

        static void MoveIntoEntry(ActionLibraryDocument catalog, ActionStartupTrigger entry, ActionDefinition body)
        {
            entry.Snapshot = body;
            entry.ActionId = "";
            catalog.Actions.Remove(body);
        }
    }

    private bool PrivatizeGestures(ActionLibraryDocument document, IReadOnlyList<Reminder> reminders,
        ActionLibraryDocument? mergeTarget = null)
    {
        var matches = new List<(ActionGestureRule Rule, ActionDefinition Body)>();
        foreach (var rule in _library.GestureRules.Where(rule => !rule.Blocked))
        {
            var saved = document.GestureRules.FirstOrDefault(row => row.Id == rule.Id);
            if (saved != null && !saved.Blocked && saved.Snapshot == null && saved.ActionId == rule.ActionId
                && document.Actions.FirstOrDefault(body => body.Id == rule.ActionId) is { } body
                && Equal(body, _library.Resolve(rule.ActionId)))
                matches.Add((saved, body));
        }
        if (matches.Count == 0) return false;
        var references = new ActionReferenceIndex(document, reminders);
        var mergedReferences = mergeTarget == null ? null : new ActionReferenceIndex(mergeTarget, reminders);
        bool changed = false;
        foreach (var (rule, body) in matches)
        {
            if (references.ForAction(body.Id) is not [var owner] || !Owns(owner, rule.Id)
                || mergedReferences?.ForAction(body.Id).Any(reference => !Owns(reference, rule.Id)) == true)
                continue;
            if (mergeTarget != null)
            {
                var priorRule = mergeTarget.GestureRules.FirstOrDefault(row => row.Id == rule.Id);
                var priorBody = mergeTarget.Actions.FirstOrDefault(action => action.Id == body.Id);
                if (priorBody != null)
                {
                    if (priorRule == null || !Equal(priorRule, rule) || !Equal(priorBody, body)) continue;
                    Move(mergeTarget, priorRule, priorBody);
                }
            }
            Move(document, rule, body);
            changed = true;
        }
        return changed;

        static bool Owns(ActionReference reference, string id) => reference.Kind == ActionReferenceKind.Gesture
            && reference.Confidence == ActionReferenceConfidence.Confirmed && !reference.Indirect && reference.Location == id;

        void Move(ActionLibraryDocument catalog, ActionGestureRule rule, ActionDefinition body)
        {
            if (rule.AfterDelayMs == 0 && _gestureAfter.TryGetValue(body.Id, out var after))
            {
                rule.AfterDelayMs = after.Delay;
                if (after.Launch != null) body.Content = after.Launch;
            }
            rule.Snapshot = body;
            rule.ActionId = "";
            catalog.Actions.Remove(body);
        }
    }

    internal static bool IsV3(JsonObject root) => new[] { "launchSteps", "actionGroups", "panelPages", "gestures" }.Any(root.ContainsKey);

    internal static RootConfig Migrate(string path, byte[] original, JsonObject root)
    {
        string backup = path + ".v3.bak";
        JsonObject? retrySource = File.Exists(backup) && File.ReadAllBytes(backup).AsSpan().SequenceEqual(original)
            ? (JsonObject)root.DeepClone() : null;
        var migration = new V3ConfigurationMigration();
        var config = migration.Convert(root);
        ConfigStore.Normalize(config);
        migration._library.Validate();
        var libraryPath = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(path))!, ActionLibrary.FileName);
        var library = new ActionLibrary(libraryPath);
        var merged = library.Draft();
        if (retrySource != null)
        {
            // A previous build may have committed the library before it could write the new settings.
            Repair(merged, migration._library, EarlierLibraries(retrySource));
        }
        PrivatizeStartup(migration._library, migration._library, config.Reminders, merged);
        migration.PrivatizePanelLaunches(migration._library, config.Reminders, merged);
        migration.PrivatizeGestures(migration._library, config.Reminders, merged);
        Merge(merged.Actions, migration._library.Actions, a => a.Id);
        Merge(merged.StartupTriggers, migration._library.StartupTriggers, a => a.Id);
        Merge(merged.PanelGroups, migration._library.PanelGroups, a => a.Id);
        Merge(merged.PanelLocations, migration._library.PanelLocations, a => a.Id);
        Merge(merged.HotkeyTriggers, migration._library.HotkeyTriggers, a => a.Id);
        Merge(merged.Scenes, migration._library.Scenes, a => a.Id);
        Merge(merged.GestureShapes, migration._library.GestureShapes, a => a.Id);
        Merge(merged.GestureRules, migration._library.GestureRules, a => a.Id);
        foreach (string id in migration._library.TrayActions) if (!merged.TrayActions.Contains(id)) merged.TrayActions.Add(id);
        merged.Validate();

        // Save the exact source bytes, including a BOM. An interrupted two-file commit can be
        // retried: deterministic migration identities merge only byte-equivalent definitions.
        if (!File.ReadAllBytes(path).AsSpan().SequenceEqual(original)) throw new IOException(path);
        if (!File.Exists(backup))
        {
            using var stream = new FileStream(backup, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            stream.Write(original); stream.Flush(true);
        }
        else if (!File.ReadAllBytes(backup).AsSpan().SequenceEqual(original)) throw new IOException(backup);
        library.Save(merged);
        if (!File.ReadAllBytes(path).AsSpan().SequenceEqual(original)) throw new IOException(path);
        ConfigStore.Write(config, path);
        return config;
    }

    private static void Merge<T>(List<T> target, List<T> source, Func<T, string> identity)
    {
        foreach (var item in source)
        {
            var existing = target.FirstOrDefault(x => identity(x) == identity(item));
            if (existing is null) target.Add(item);
            else if (JsonSerializer.Serialize(existing) != JsonSerializer.Serialize(item)) throw new InvalidDataException(identity(item));
        }
    }

    private static string Id(string source) => "v3-" + ConvertId(source);
    private static string ConvertId(string source) => global::System.Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(source))).ToLowerInvariant()[..32];
    private static string Text(JsonObject o, string key, string fallback = "") => o[key] is null ? fallback : o[key]!.GetValue<string>();
    private static bool Flag(JsonObject o, string key, bool fallback = false) => o[key] is null ? fallback : o[key]!.GetValue<bool>();
    private static int Number(JsonObject o, string key, int fallback = 0) => o[key] is null ? fallback : o[key]!.GetValue<int>();
    private static IEnumerable<JsonObject> Rows(JsonObject o, string key)
        => o[key] is null ? [] : o[key]!.AsArray().Select(n => n?.AsObject() ?? throw new InvalidDataException(key));
    private static void Only(JsonObject o, params string[] keys)
    {
        foreach (var pair in o) if (!keys.Contains(pair.Key)) throw new InvalidDataException("v3: " + pair.Key);
    }
    private static string Name(JsonObject o, string fallback) => Text(o, "label") is { Length: > 0 } label ? label : fallback;

    private RootConfig Convert(JsonObject root)
    {
        var groups = Rows(root, "actionGroups").ToArray();
        var startup = Rows(root, "launchSteps").ToArray();
        for (int i = 0; i < groups.Length; i++)
        {
            string oldId = Text(groups[i], "id");
            _groups.Add(oldId, Id("group:" + oldId)); _groupEnabled.Add(oldId, Flag(groups[i], "enabled", true));
        }
        for (int i = 0; i < startup.Length; i++) _startup.Add(Text(startup[i], "id", i.ToString(CultureInfo.InvariantCulture)), Id("startup:" + i));
        for (int i = 0; i < groups.Length; i++)
        {
            var group = groups[i];
            Only(group, "id", "name", "enabled", "hotkey", "gesture", "repeat", "repeatDelayMs", "showInTray", "showInPanel", "panelExpand", "panelForProcess", "panelTab", "icon", "steps");
            // Older panel layouts need their own layout adapter rather than losing a page.
            if (Flag(group, "showInPanel") || Text(group, "gesture").Length > 0) throw new InvalidDataException("v3: panelSchema");
            var steps = Rows(group, "steps").ToArray();
            var program = Program(steps);
            program.Steps = Repeat(program.Steps, Number(group, "repeat", 1), Number(group, "repeatDelayMs"));
            if (!Flag(group, "enabled", true)) foreach (var step in program.Steps) step.Enabled = false;
            string id = _groups[Text(group, "id")];
            _library.Actions.Add(new() { Id = id, Name = Text(group, "name", "Action"), Icon = Text(group, "icon"), Content = _basicBodies && steps.Length == 1 && Flag(group, "enabled", true)
                    && Number(group, "repeat", 1) == 1 && Flag(steps[0], "enabled", true) && Number(steps[0], "repeat", 1) == 1
                    && !HasTimeCondition(steps[0]) ? ToBasic(steps[0]) ?? ToLaunch(steps[0]) ?? (ActionContent)program : program });
            if (Flag(group, "showInTray", true) && Flag(group, "enabled", true)) _library.TrayActions.Add(id);
            if (Text(group, "hotkey") is { Length: > 0 } hotkey)
                _library.HotkeyTriggers.Add(new() { Id = Id("hotkey:" + id), ActionId = id, Hotkey = hotkey, Enabled = Flag(group, "enabled", true) });
        }
        for (int i = 0; i < startup.Length; i++)
        {
            string id = Id("startup:" + i);
            AddAction(startup[i], id, startup: true);
            _library.StartupTriggers.Add(new() { Id = Id("trigger:" + id), ActionId = id, Enabled = Flag(startup[i], "enabled", true),
                AfterDelayMs = !_nativeBodies || !_basicBodies && HasTimeCondition(startup[i]) ? 0 : Number(startup[i], "delayMs", 100),
                TimeRule = _basicBodies ? Timing(startup[i]) : null });
        }
        int pageIndex = 0;
        foreach (var page in Rows(root, "panelPages"))
        {
            Only(page, "id", "name", "tab", "forProcess", "steps");
            string groupId = Id("page:" + pageIndex++);
            string title = Text(page, "name", "Panel");
            if (Text(page, "tab").Length > 0) title = Text(page, "tab") + " / " + title;
            _library.PanelGroups.Add(new() { Id = groupId, Name = title, SceneId = Scene(Text(page, "forProcess")) });
            int tile = 0;
            foreach (var step in Rows(page, "steps"))
            {
                string id = Id(groupId + ":" + tile++); AddAction(step, id);
                if (_basicBodies && ReadPanelLaunch(_library.Actions[^1], step) is { } direct) _panelLaunches.Add(id, direct);
                _library.PanelLocations.Add(new() { Id = Id("location:" + id), ActionId = id, GroupId = groupId, Label = Text(step, "label"), Enabled = Flag(step, "enabled", true) });
            }
        }
        int gestureIndex = 0;
        foreach (var step in Rows(root, "gestures"))
        {
            string id = Id("gesture:" + gestureIndex++); AddAction(step, id);
            string path = Text(step, "gesture");
            if (path.Length == 0) continue;
            if (_basicBodies)
            {
                // A v3 gesture runs its step before waiting. Keep a single operation directly editable.
                int delay = Number(step, "delayMs", 100);
                var body = _library.Actions[^1];
                if (delay > 0 && body.Content is BasicOperation) _gestureAfter.Add(id, (delay, null));
                else if (ReadPanelLaunch(body, step) is { } launch) _gestureAfter.Add(id, (launch.AfterDelayMs, launch.Operation));
            }
            string shapeId = Id("shape:" + path);
            if (!_library.GestureShapes.Any(s => s.Id == shapeId)) _library.GestureShapes.Add(new() { Id = shapeId, Path = path });
            _library.GestureRules.Add(new() { Id = Id("rule:" + id), ShapeId = shapeId, SceneId = Scene(Text(step, "forProcess")),
                ActionId = Flag(step, "enabled", true) ? id : "", Blocked = !Flag(step, "enabled", true) });
        }
        foreach (var key in new[] { "launchSteps", "actionGroups", "panelPages", "gestures" }) root.Remove(key);
        if (root["templates"] is JsonArray { Count: 0 } || root["templates"] is null) root.Remove("templates");
        if (root["settings"] is JsonObject settings)
        {
            if (Number(settings, "panelSchema", 5) != 5) throw new InvalidDataException("v3: panelSchema");
            settings.Remove("panelSchema");
        }
        if (root["reminders"] is JsonArray reminders)
            foreach (var node in reminders)
            {
                var reminder = node!.AsObject();
                string silent = Text(reminder, "silentGroupId");
                var onYes = reminder["onYes"]?.AsObject();
                if (onYes != null) Only(onYes, "type", "target");
                if (_basicBodies && reminder["scheduledAction"] is JsonObject scheduled && !reminder.ContainsKey("scheduledSteps")
                    && Number(reminder, "scheduledRepeat", 1) == 1 && !reminder.ContainsKey("scheduledTexts") && !reminder.ContainsKey("scheduledLists"))
                {
                    var program = Program([scheduled]);
                    ActionContent content = Flag(scheduled, "enabled", true) && Number(scheduled, "repeat", 1) == 1
                        && !HasTimeCondition(scheduled) ? ToBasic(scheduled) ?? ToLaunch(scheduled) ?? (ActionContent)program : program;
                    var definition = Definition(scheduled, Id("appointment:" + Text(reminder, "id")), content);
                    ActionLibraryDocument.ValidateContent(content);
                    reminder["libraryAction"] = JsonSerializer.SerializeToNode(new ActionReminderReference { Snapshot = definition }, ConfigStore.JsonOptions);
                    reminder.Remove("scheduledAction"); reminder.Remove("scheduledRepeat"); reminder.Remove("scheduledRepeatDelayMs");
                }
                else if (silent.Length > 0) reminder["libraryAction"] = JsonSerializer.SerializeToNode(Reference(silent, false), ConfigStore.JsonOptions);
                else if (onYes != null && Text(onYes, "type", "none") != "none")
                {
                    if (Text(onYes, "type") != "group") throw new InvalidDataException("v3: onYes");
                    reminder["libraryAction"] = JsonSerializer.SerializeToNode(Reference(Text(onYes, "target"), true), ConfigStore.JsonOptions);
                }
                reminder.Remove("onYes"); reminder.Remove("silentGroupId");
            }
        return root.Deserialize<RootConfig>(ConfigStore.JsonOptions) ?? throw new InvalidDataException("v3");
    }

    private ActionReminderReference Reference(string oldId, bool confirm)
        => new() { ActionId = _groups[oldId], RequireConfirmation = confirm };

    private string Scene(string process)
    {
        if (process.Length == 0) return "";
        string normalized = StepHelpers.ToProcessName(process);
        var existing = _library.Scenes.FirstOrDefault(s => string.Equals(s.Process, normalized, StringComparison.OrdinalIgnoreCase));
        if (existing != null) return existing.Id;
        string id = Id("scene:" + normalized.ToLowerInvariant());
        _library.Scenes.Add(new() { Id = id, Name = process, Process = normalized }); return id;
    }

    private void AddAction(JsonObject step, string id, bool startup = false)
    {
        if (!_nativeBodies) {
            _library.Actions.Add(new() { Id = id, Name = Name(step, Text(step, "kind", "Action")), Icon = Text(step, "icon"), Description = Text(step, "note"), Content = Program([step]) });
            return;
        }
        var body = (JsonObject)step.DeepClone();
        body["enabled"] = true;
        // Reproduce the earlier adapter only for exact-match repair and interrupted migrations.
        if (startup && _clearStartupElevation && Text(body, "kind") == "app" && Flag(body, "elevated"))
            body["elevated"] = false;
        // Validate the full legacy record even when its body can use a native action type.
        bool separateDelay = startup && (_basicBodies || !HasTimeCondition(body));
        if (startup && _basicBodies)
        {
            body.Remove("days"); body.Remove("onlyBefore8"); body.Remove("onlyAfter");
        }
        var program = Program([body], includeFinalDelay: !separateDelay);
        ActionContent content = program;
        bool single = Number(body, "repeat", 1) == 1 && (separateDelay || Number(body, "delayMs", 100) == 0) && !HasTimeCondition(body);
        if (_basicBodies && Number(body, "repeat", 1) == 1 && !HasTimeCondition(body))
            content = (ActionContent?)ToBasic(body) ?? program;
        if (content == program && single) content = ToLaunch(body) ?? program;
        _library.Actions.Add(Definition(step, id, content));
    }

    private static ActionDefinition Definition(JsonObject step, string id, ActionContent content)
        => new() { Id = id, Name = Name(step, Text(step, "kind", "Action")), Icon = Text(step, "icon"), Description = Text(step, "note"), Content = content };

    private static ActionContent? ToLaunch(JsonObject body)
    {
        string target = Text(body, "target");
        if (target.Length == 0) return null;
        if (Text(body, "kind") == "url" && !Regex.IsMatch(target, @"\{\s*clipboard\s*\}", RegexOptions.IgnoreCase)) return new UrlOperation { Url = target };
        else if (Text(body, "kind") == "path") {
            if (Path.EndsInDirectorySeparator(target) || Directory.Exists(LaunchTarget.NormalizeTarget(target))) return new OpenFolderOperation { Target = target };
            else if (File.Exists(LaunchTarget.NormalizeTarget(target)) || Path.HasExtension(target)) return new OpenFileOperation { Target = target };
        }
        else if (Text(body, "kind") == "app" && (!Uri.TryCreate(target, UriKind.Absolute, out var uri) || uri.IsFile))
            return new StartProgramOperation { Target = target, Arguments = Text(body, "args"), WorkingDirectory = Text(body, "workDir"),
                RunAs = Flag(body, "elevated"), ActivateIfRunning = Flag(body, "activateIfRunning", true) && Text(body, "args").Length == 0
                    && Path.IsPathFullyQualified(LaunchTarget.NormalizeTarget(target)) && target.EndsWith(".exe", StringComparison.OrdinalIgnoreCase),
                WindowStyle = Text(body, "windowStyle") switch { "hidden" => "1", "minimized" => "2", "maximized" => "3", _ => "0" }, AlternativePath = Text(body, "altTargets") };
        return null;
    }

    private static BasicOperation? ToBasic(JsonObject step) => Text(step, "kind") switch
    {
        "keys" => new KeysOperation { Combo = Text(step, "combo") },
        "volume" => new VolumeOperation { Operation = Text(step, "volumeAction"), Level = Number(step, "volumeLevel", 50) / 100.0 },
        "window" => new WindowOperation { Operation = Text(step, "windowAction"), Process = Text(step, "process"),
            WaitSeconds = Number(step, "waitForWindowSeconds"), ReadyDelaySeconds = Number(step, "postWindowDelaySeconds"),
            SendKeys = Text(step, "sendKey", "{ENTER}") },
        "system" when ActionSystem.Operations.Contains(Text(step, "command")) => new SystemOperation {
            Operation = Text(step, "command"), AllowUnattended = Flag(step, "allowUnattended") },
        _ => null
    };

    private static StartupTimeRule? Timing(JsonObject step)
    {
        if (!HasTimeCondition(step)) return null;
        return new() {
            Days = step["days"] is JsonArray days ? days.Select(day => day!.GetValue<int>()).ToList() : [],
            Before = Flag(step, "onlyBefore8") ? new TimeOnly(Number(step, "beforeHour", 8), Number(step, "beforeMinute")) : null,
            After = Flag(step, "onlyAfter") ? new TimeOnly(Number(step, "afterHour", 18), Number(step, "afterMinute")) : null
        };
    }

    private static bool HasTimeCondition(JsonObject step) => Flag(step, "onlyBefore8") || Flag(step, "onlyAfter") || step["days"] is JsonArray { Count: > 0 };

    private ActionProgram Program(IEnumerable<JsonObject> steps, bool includeFinalDelay = true)
    {
        var program = new ActionProgram();
        var rows = steps.ToArray();
        foreach (var row in rows)
            if (Text(row, "outputVar").Length > 0) Variable(program, ActionValueType.Text, Text(row, "outputVar"));
        foreach (var step in rows) program.Steps.AddRange(Step(step, program, includeFinalDelay));
        return program;
    }

    private static string Literal(string value) => "$= " + JsonSerializer.Serialize(value);

    private string Fill(string text, bool encode, ActionProgram program, List<ActionProgramStep> body)
    {
        List<string> parts = []; int offset = 0;
        string? clipboard = null;
        foreach (Match match in Regex.Matches(text, @"\{([^{}]*)\}"))
        {
            string name = match.Groups[1].Value.Trim();
            if (name.Equals("clipboard", StringComparison.OrdinalIgnoreCase))
            {
                if (clipboard == null)
                {
                    clipboard = Variable(program, ActionValueType.Text);
                    var read = Module(ActionClipboardText.Key); read.Outputs["output"] = clipboard; body.Add(read);
                }
                name = clipboard;
            }
            if (!program.Variables.Any(v => v.Name == name)) continue;
            parts.Add(JsonSerializer.Serialize(text[offset..match.Index]));
            string value = "{" + name + """}.Replace("\r", " ").Replace("\n", " ")""";
            parts.Add(encode ? "Uri.EscapeDataString(" + value + ")" : value);
            offset = match.Index + match.Length;
        }
        parts.Add(JsonSerializer.Serialize(text[offset..]));
        return "$= " + string.Join(" + ", parts);
    }

    private ActionProgramStep Module(string key, params (string Key, string Value)[] inputs)
    {
        var step = new ActionProgramStep { Id = Id("module:" + _sequence++), Module = key, Inputs = inputs.ToDictionary(p => p.Key, p => new ActionParameter { Value = p.Value }) };
        var module = ActionModules.All.Single(m => m.Key == key);
        foreach (var port in module.Inputs.Where(p => p.Required))
            step.Inputs.TryAdd(port.Key, new() { Value = port.DefaultValue });
        // Legacy operational failures were reported while later steps continued.
        if (module.Inputs.Any(p => p.Key == "stopIfFail") && key != ActionUserInput.Key)
            step.Inputs.TryAdd("stopIfFail", new() { Value = "false" });
        return step;
    }
    private ActionProgramStep Keys(string combo)
    {
        var parsed = Clockwork.Native.KeyInput.ToHotkeyParams(combo) ?? throw new InvalidDataException("v3: " + combo);
        List<ushort> modifiers = [];
        if ((parsed.Modifiers & 8) != 0) modifiers.Add(0x5b);
        if ((parsed.Modifiers & 2) != 0) modifiers.Add(0x11);
        if ((parsed.Modifiers & 4) != 0) modifiers.Add(0x10);
        if ((parsed.Modifiers & 1) != 0) modifiers.Add(0x12);
        return Module(ActionKeyInput.Key, ("keys", new ActionKeyboardChord(modifiers.ToArray(), [checked((ushort)parsed.Vk)]).Serialize()));
    }
    private static string N(int n) => n.ToString(CultureInfo.InvariantCulture);
    private string Variable(ActionProgram program, ActionValueType type, string name = "")
    {
        if (name.Length == 0) name = "v3_" + _sequence++;
        var existing = program.Variables.FirstOrDefault(v => v.Name == name);
        if (existing == null) program.Variables.Add(new() { Name = name, Type = type });
        else if (existing.Type != type) throw new InvalidDataException(name);
        return name;
    }
    private List<ActionProgramStep> Repeat(List<ActionProgramStep> body, int count, int delay)
    {
        if (count < 1 || delay < 0) throw new InvalidDataException("v3: repeat");
        if (count == 1) return body;
        var repeat = Module("sys:repeat", ("count", N(count)), ("repeatDelayMs", N(delay))); repeat.Then = body; return [repeat];
    }

    private List<ActionProgramStep> Step(JsonObject s, ActionProgram program, bool includeFinalDelay = true)
    {
        Only(s, "id", "kind", "label", "note", "icon", "enabled", "delayMs", "activateIfRunning", "days", "onYes", "gesture", "forProcess",
            "target", "args", "workDir", "elevated", "activateProcess", "windowStyle", "altTargets", "combo", "groupId", "refId", "volumeAction", "volumeLevel",
            "windowAction", "process", "sendKey", "waitForWindowSeconds", "postWindowDelaySeconds", "command", "allowUnattended", "message", "speak", "confirm", "present", "popupSeconds",
            "text", "outputVar", "repeat", "onlyBefore8", "beforeHour", "beforeMinute", "onlyAfter", "afterHour", "afterMinute");
        if (Text(s, "activateProcess").Length > 0 || Flag(s, "speak")) throw new InvalidDataException("v3: " + Text(s, "kind"));
        List<ActionProgramStep> body = [];
        switch (Text(s, "kind"))
        {
            case "app":
                string target = Text(s, "target");
                string normalizedTarget = LaunchTarget.NormalizeTarget(target);
                bool powershell = LaunchTarget.IsPowerShellScript(normalizedTarget);
                var bindings = powershell ? ActionRun.PowerShellBindings(target, Text(s, "args"), Text(s, "altTargets"))
                    : (Path: Literal(target), Arguments: Literal(Text(s, "args")));
                bool activate = Flag(s, "activateIfRunning", true) && Text(s, "args").Length == 0 && Path.IsPathFullyQualified(normalizedTarget) && normalizedTarget.EndsWith(".exe", StringComparison.OrdinalIgnoreCase);
                body.Add(Module(ActionRun.Key, ("path", bindings.Path), ("arg", bindings.Arguments), ("setWorkingDir", Literal(Text(s, "workDir"))),
                    ("windowStyle", Text(s, "windowStyle") switch { "" => "0", "hidden" => "1", "minimized" => "2", "maximized" => "3", _ => throw new InvalidDataException("windowStyle") }),
                    ("runas", Flag(s, "elevated") ? "true" : "false"), ("activateWindowIfRunning", activate ? "true" : "false"), ("alternativePath", powershell ? "" : Literal(Text(s, "altTargets"))))); break;
            case "url": body.Add(Module("sys:openUrl", ("url", Fill(Text(s, "target"), true, program, body)))); break;
            case "path": body.Add(Module(ActionRun.Key, ("path", Literal(Text(s, "target"))))); break;
            case "keys": body.Add(Keys(Text(s, "combo"))); break;
            case "text":
                if (Text(s, "process").Length > 0) throw new InvalidDataException("v3: text.process");
                body.Add(Module(ActionOutputText.Key, ("content", Fill(Text(s, "text"), false, program, body)), ("method", "input"))); break;
            case "group":
                string group = Text(s, "groupId");
                if (_groupEnabled[group]) body.Add(Module("sys:runAction", ("actionId", _groups[group]))); break;
            case "step": body.Add(Module("sys:runAction", ("actionId", _startup[Text(s, "refId")]))); break;
            case "volume":
                string operation = Text(s, "volumeAction");
                if (operation is "micMute" or "micUnmute")
                {
                    string device = Variable(program, ActionValueType.Text);
                    var query = Module(ActionAudio.Key, ("operation", "GetInputDefaultDevice")); query.Outputs["deviceId"] = device; body.Add(query);
                    var mute = Module(ActionAudio.Key, ("operation", "SetDeviceMute"), ("mute", operation == "micMute" ? "true" : "false")); mute.Inputs["id"] = new() { Variable = device }; body.Add(mute); break;
                }
                if (operation == "set") body.Add(Module(ActionAudio.Key, ("operation", "SetDeviceMute"), ("mute", "false")));
                body.Add(operation == "set"
                    ? Module(ActionAudio.Key, ("operation", "SetDeviceVolume"), ("volume", (Number(s, "volumeLevel", 50) / 100.0).ToString(CultureInfo.InvariantCulture)))
                    : Module(ActionAudio.Key, ("operation", "SetDeviceMute"), ("mute", operation switch { "mute" => "true", "unmute" => "false", "toggle" => "toggle", _ => throw new InvalidDataException("volumeAction") }))); break;
            case "window": Window(s, program, body); break;
            case "prompt":
                var prompt = Module(ActionUserInput.Key, ("prompt", Text(s, "message")), ("defaultValue", Text(s, "text")));
                if (Text(s, "outputVar").Length > 0) prompt.Outputs["textValue"] = Variable(program, ActionValueType.Text, Text(s, "outputVar"));
                body.Add(prompt); break;
            case "message":
                if (Text(s, "present").Length > 0) throw new InvalidDataException("v3: present");
                var box = Module(ActionMessageBox.Key, ("message", Text(s, "message")), ("title", "Clockwork"), ("buttons", Flag(s, "confirm") ? "YesNo" : "OK"));
                body.Add(box);
                var yes = s["onYes"] as JsonObject;
                if (Flag(s, "confirm") || yes != null && Text(yes, "type", "none") != "none")
                {
                    box.Inputs["buttons"].Value = "YesNo";
                    string accepted = Variable(program, ActionValueType.Boolean); box.Outputs["okOrYes"] = accepted;
                    var condition = Module("sys:if"); condition.Inputs["condition"] = new() { Variable = accepted };
                    if (yes != null && Text(yes, "type", "none") != "none")
                    {
                        Only(yes, "type", "target");
                        if (Text(yes, "type") != "group") throw new InvalidDataException("v3: onYes");
                        condition.Then.Add(Module("sys:runAction", ("actionId", _groups[Text(yes, "target")])));
                    }
                    condition.Else.Add(Module("sys:stop", ("method", "forcestop"))); body.Add(condition);
                }
                break;
            case "system": System(s, program, body); break;
            default: throw new InvalidDataException("v3: " + Text(s, "kind"));
        }
        body = Repeat(body, Number(s, "repeat", 1), Number(s, "delayMs", 100));
        if (includeFinalDelay && Number(s, "delayMs", 100) > 0) body.Add(Module("sys:delay", ("delayMs", N(Number(s, "delayMs", 100)))));
        List<string> conditions = [];
        if (Flag(s, "onlyBefore8")) conditions.Add($"DateTime.Now.TimeOfDay.TotalMinutes < {Number(s, "beforeHour", 8) * 60 + Number(s, "beforeMinute")}");
        if (Flag(s, "onlyAfter")) conditions.Add($"DateTime.Now.TimeOfDay.TotalMinutes >= {Number(s, "afterHour", 18) * 60 + Number(s, "afterMinute")}");
        if (s["days"] is JsonArray { Count: > 0 } days) conditions.Add("new int[] {" + string.Join(",", days.Select(d => N(d!.GetValue<int>()))) + "}.Contains(((int)DateTime.Now.DayOfWeek + 6) % 7 + 1)");
        if (conditions.Count > 0) { var condition = Module("sys:if", ("condition", "$= " + string.Join(" && ", conditions.Select(c => "(" + c + ")")))); condition.Then = body; body = [condition]; }
        if (!Flag(s, "enabled", true)) foreach (var step in body) step.Enabled = false;
        return body;
    }

    private void Window(JsonObject s, ActionProgram program, List<ActionProgramStep> body)
    {
        string handle = Variable(program, ActionValueType.Integer);
        string found = Variable(program, ActionValueType.Boolean);
        if (Text(s, "process") == "*")
        {
            var info = Module(ActionWindowInformation.Key); info.Outputs["handle"] = handle; info.Outputs["isSuccess"] = found; body.Add(info);
        }
        else if (Number(s, "waitForWindowSeconds") == 0 && Text(s, "windowAction") != "sendkey")
        {
            var info = Module(ActionWindowInformation.Key, ("which", "findWindow"), ("procIdOrName", Literal(Text(s, "process"))), ("requireTitle", "false"));
            info.Outputs["handle"] = handle; info.Outputs["isSuccess"] = found; body.Add(info);
        }
        else
        {
            int seconds = Number(s, "waitForWindowSeconds");
            var wait = Module(ActionWindowWait.Key, ("processName", Literal(Text(s, "process"))), ("timeoutSeconds", N(seconds > 0 ? seconds : 8)));
            wait.Outputs["hWnd"] = handle; wait.Outputs["isSuccess"] = found; body.Add(wait);
        }
        var condition = Module("sys:if"); condition.Inputs["condition"] = new() { Variable = found }; body.Add(condition);
        body = condition.Then;
        string action = Text(s, "windowAction");
        var operation = Module(ActionWindowOperations.Key, ("type", action switch {
            "activate" or "sendkey" => "SET_FOREGROUND", "close" => "close", "kill" => "kill", "topmost" => "toggleTopMost",
            "minimize" or "maximize" => "show", _ => throw new InvalidDataException("v3: windowAction " + action) }));
        operation.Inputs["hWnd"] = new() { Variable = handle };
        if (action is "minimize" or "maximize") operation.Inputs["showCmd"] = new() { Value = action == "minimize" ? "6" : "3" };
        if (Number(s, "postWindowDelaySeconds") > 0) body.Add(Module("sys:delay", ("delayMs", N(checked(Number(s, "postWindowDelaySeconds") * 1000)))));
        body.Add(operation);
        if (action == "sendkey") body.Add(Module(ActionSendKeys.Key, ("keys", Text(s, "sendKey", "{ENTER}"))));
    }

    private void System(JsonObject s, ActionProgram program, List<ActionProgramStep> body)
    {
        string command = Text(s, "command");
        if (ActionSystem.Operations.Contains(command)) body.Add(Module(ActionSystem.Key, ("operation", command), ("allowUnattended", Flag(s, "allowUnattended") ? "true" : "false")));
        else switch (command)
        {
            case "screenshot": body.Add(Keys("Win+Shift+S")); break;
            case "taskManager": body.Add(Keys("Ctrl+Shift+Escape")); break;
            case "clearClipboard": body.Add(Module(ActionClipboardWrite.Key, ("type", "clear"))); break;
            case "displayExtend" or "displayInternal": body.Add(Module(ActionRun.Key, ("path", "DisplaySwitch.exe"), ("arg", command == "displayExtend" ? "/extend" : "/internal"))); break;
            case "searchSelection":
                string text = Variable(program, ActionValueType.Text);
                var read = Module(ActionSelectedText.Key); read.Outputs["output"] = text; body.Add(read);
                string template = Text(s, "text", "https://www.google.com/search?q={0}");
                string expression = "$= " + JsonSerializer.Serialize(template) + ".Replace(\"{0}\", Uri.EscapeDataString({" + text + "}))";
                body.Add(Module("sys:openUrl", ("url", expression))); break;
            default: throw new InvalidDataException("v3: command " + command);
        }
    }
}
