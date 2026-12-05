using Clockwork.I18n;

namespace Clockwork.Core;

public enum ActionReferenceKind { Panel, PanelGroup, Hotkey, Startup, Gesture, Reminder, ActionCall, SubprogramCall, Tray, LibraryAction }
public enum ActionReferenceConfidence { Confirmed, Dynamic, Ambiguous }
public sealed record ActionReference(ActionReferenceKind Kind, ActionReferenceConfidence Confidence, string SourceName,
    string Location, string? SourceActionId = null, string? SourceSubprogramId = null,
    ActionSubprogramScope? SourceScope = null, bool Indirect = false)
{
    // Keep the editable entry separate from the path displayed for indirect calls.
    internal string EntryId { get; init; } = Location;
    internal string? PublicTargetId { get; init; }
    internal string? LocationLabel { get; init; }
    internal bool Enabled { get; init; } = true;
    internal string[] Parameters { get; init; } = [];
    internal string[] Captures { get; init; } = [];
    internal IEnumerable<string> SettingKeys => Parameters.Union(Captures);
    internal string Settings { get; init; } = "";
}

public sealed class ActionReferenceIndex
{
    private sealed record Key(string? Action, string? Subprogram = null, ActionSubprogramScope? Scope = null);
    private sealed record Node(Key Key, string Name, List<ActionProgramStep> Steps);
    private sealed record Edge(Key Source, Key Target, ActionReference? Reference, bool Follow = true);
    private readonly Dictionary<string, List<ActionReference>> _templateUses = new();
    private readonly Dictionary<string, List<ActionReference>> _entries = new(StringComparer.Ordinal);
    private readonly Dictionary<string, List<ActionReference>> _shapeReferences = new(StringComparer.Ordinal);
    private readonly Dictionary<string, List<ActionReference>> _sceneReferences = new(StringComparer.Ordinal);
    private readonly Dictionary<string, List<ActionReference>> _panelGroupReferences = new(StringComparer.Ordinal);
    private readonly Dictionary<Key, Node> _nodes = new();
    private readonly List<Edge> _edges = new();
    private readonly Dictionary<Key, List<Edge>> _outgoing = new();
    private readonly List<(ActionReference Reference, string[]? Candidates)> _uncertain = new();
    private readonly List<(ActionReference Reference, Key[] Candidates)> _toolUncertain = new();

    public ActionReferenceIndex(ActionLibraryDocument document, IEnumerable<Reminder>? reminders = null)
        : this(document, reminders, includeCalls: true) { }

    internal static ActionReferenceIndex EntriesOnly(ActionLibraryDocument document, IEnumerable<Reminder> reminders)
        => new(document, reminders, includeCalls: false);

    private ActionReferenceIndex(ActionLibraryDocument document, IEnumerable<Reminder>? reminders, bool includeCalls)
    {
        void Entry(string id, ActionReference reference)
        {
            if (!_entries.TryGetValue(id, out var entries)) _entries[id] = entries = [];
            entries.Add(reference);
        }
        void TemplateUse(ActionContent? content, ActionReference reference, IEnumerable<string>? captures = null)
        {
            if (content is not ActionTemplateCall call || call is BuiltinActionCall) return;
            if (!_templateUses.TryGetValue(call.Key, out var uses)) _templateUses[call.Key] = uses = [];
            uses.Add(reference with { Parameters = call.Parameters.Keys.Concat(call.WindowSettings?.Select(p => p.Key) ?? []).ToArray(),
                Captures = captures?.ToArray() ?? [] });
        }
        foreach (var action in document.Actions)
            if (action.Content is ActionTemplateCall)
                TemplateUse(action.Content, new(ActionReferenceKind.LibraryAction, ActionReferenceConfidence.Confirmed, action.Name, action.Id, action.Id));
        var names = document.Actions.ToLookup(action => action.Id, action => action.Name);
        foreach (var location in document.PanelLocations)
        {
            var group = document.PanelGroups.FirstOrDefault(g => g.Id == location.GroupId);
            var reference = new ActionReference(ActionReferenceKind.Panel, ActionReferenceConfidence.Confirmed,
                ActionPanelLayout.PanelScopeLabel(document, group) + " · " + (group?.Name ?? Strings.Get("Flow_DefaultPanelGroup")), location.Id) { Enabled = location.Enabled };
            if (!string.IsNullOrWhiteSpace(location.Label)) reference = reference with { SourceName = reference.SourceName + " · " + location.Label };
            TemplateUse(location.Template, reference);
            if (location.DirectLaunch == null) Entry(location.Template == null ? location.ActionId : location.TemplateActionId ?? location.Id, reference);
            if (!_panelGroupReferences.TryGetValue(location.GroupId, out var positions)) _panelGroupReferences[location.GroupId] = positions = [];
            positions.Add(reference);
        }
        foreach (var group in document.PanelGroups.Where(g => g.SceneId.Length > 0))
        {
            if (!_sceneReferences.TryGetValue(group.SceneId, out var groups)) _sceneReferences[group.SceneId] = groups = [];
            groups.Add(new(ActionReferenceKind.PanelGroup, ActionReferenceConfidence.Confirmed, group.Name, group.Id));
        }
        foreach (var trigger in document.HotkeyTriggers)
        {
            var reference = new ActionReference(ActionReferenceKind.Hotkey, ActionReferenceConfidence.Confirmed,
                ActionPanelLayout.SceneLabel(document, trigger.SceneId) + " · " + trigger.Hotkey, trigger.Id) { Enabled = trigger.Enabled };
            Entry(trigger.Snapshot?.Id ?? trigger.ActionId, reference);
            TemplateUse(trigger.Snapshot?.Content, reference);
            if (trigger.SceneId.Length > 0) {
                if (!_sceneReferences.TryGetValue(trigger.SceneId, out var rules)) _sceneReferences[trigger.SceneId] = rules = [];
                rules.Add(reference);
            }
        }
        int startupOrder = 0;
        foreach (var trigger in document.StartupTriggers)
        {
            var reference = new ActionReference(ActionReferenceKind.Startup, ActionReferenceConfidence.Confirmed,
                (++startupOrder).ToString(System.Globalization.CultureInfo.CurrentCulture) + " · " + (trigger.Snapshot?.Name ?? names[trigger.ActionId].FirstOrDefault()),
                trigger.Id) { Enabled = trigger.Enabled };
            Entry(trigger.Snapshot?.Id ?? trigger.ActionId, reference);
            TemplateUse(trigger.Snapshot?.Content, reference);
        }
        foreach (var id in document.TrayActions)
            Entry(id, new(ActionReferenceKind.Tray, ActionReferenceConfidence.Confirmed, names[id].FirstOrDefault() ?? "", id));
        var reminderList = (reminders ?? []).ToList();
        foreach (var reminder in reminderList)
            if (reminder.LibraryAction is { } reference)
            {
                var entry = new ActionReference(ActionReferenceKind.Reminder, ActionReferenceConfidence.Confirmed,
                    string.IsNullOrWhiteSpace(reminder.Message) ? reference.Snapshot?.Name ?? names[reference.ActionId].FirstOrDefault() ?? "" : reminder.Message, reminder.Id) { Enabled = reminder.Enabled };
                Entry(reference.Snapshot?.Id ?? reference.ActionId, entry);
                TemplateUse(reference.Snapshot?.Content, entry, reference.CapturedVariables.Keys);
            }
        foreach (var rule in document.GestureRules)
        {
            var shape = document.GestureShapes.FirstOrDefault(shape => shape.Id == rule.ShapeId);
            var scene = document.Scenes.FirstOrDefault(scene => scene.Id == rule.SceneId);
            var reference = new ActionReference(ActionReferenceKind.Gesture, ActionReferenceConfidence.Confirmed,
                (scene?.Name ?? Strings.Get("Flow_GestureGlobal")) + " · " + shape, rule.Id);
            if (!rule.Blocked)
            {
                Entry(rule.Snapshot?.Id ?? rule.ActionId, reference);
                TemplateUse(rule.Snapshot?.Content, reference);
            }
            if (!_shapeReferences.TryGetValue(rule.ShapeId, out var shapes)) _shapeReferences[rule.ShapeId] = shapes = [];
            shapes.Add(reference);
            if (rule.SceneId.Length > 0)
            {
                if (!_sceneReferences.TryGetValue(rule.SceneId, out var scenes)) _sceneReferences[rule.SceneId] = scenes = [];
                scenes.Add(reference);
            }
        }
        if (!includeCalls) return;
        var roots = document.Actions.Concat(document.Templates.Select(t => t.Definition))
            .Concat(document.PanelLocations.Where(location => location.Template != null).Select(location => location.Resolve(document)))
            .Concat(document.StartupTriggers.Select(entry => entry.Snapshot).OfType<ActionDefinition>())
            .Concat(document.HotkeyTriggers.Select(rule => rule.Snapshot).OfType<ActionDefinition>())
            .Concat(document.GestureRules.Select(rule => rule.Snapshot).OfType<ActionDefinition>())
            .Concat(reminderList.Select(r => r.LibraryAction?.Snapshot).OfType<ActionDefinition>()
                .Where(snapshot => document.Actions.All(action => action.Id != snapshot.Id)
                    && document.StartupTriggers.All(entry => entry.Snapshot?.Id != snapshot.Id)
                    && document.HotkeyTriggers.All(rule => rule.Snapshot?.Id != snapshot.Id)
                    && document.GestureRules.All(rule => rule.Snapshot?.Id != snapshot.Id))).ToArray();
        var templateIds = document.Templates.Select(t => t.Definition.Id).ToHashSet(StringComparer.Ordinal);
        foreach (var action in roots)
        {
            var root = new Key(action.Id);
            var body = ActionTemplateCall.Expand(action, document).Content as ActionProgram;
            string name = templateIds.Contains(action.Id) ? Strings.Get("TplMgr_Title") + " · " + action.Name : action.Name;
            _nodes.Add(root, new(root, name, body?.Steps ?? []));
            if (action.Content is ScriptOperation script)
            {
                // Confirmed declarations do not prove absence of reflection, delegates or later computed calls.
                _uncertain.Add((new(ActionReferenceKind.ActionCall, ActionReferenceConfidence.Dynamic, name, Strings.Get("Script_Title"), action.Id), null));
                foreach (var call in ActionScriptCompiler.AnalyzeReferences(script.Source))
                {
                    bool subprogram = call.Member == "CallSubprogram";
                    string location = Strings.Get("Script_Title") + " · Actions." + call.Member + " " + call.Line.ToString(System.Globalization.CultureInfo.InvariantCulture) + ":" + call.Column.ToString(System.Globalization.CultureInfo.InvariantCulture);
                    ActionReference Reference(ActionReferenceConfidence confidence = ActionReferenceConfidence.Confirmed)
                        => new(subprogram ? ActionReferenceKind.SubprogramCall : ActionReferenceKind.ActionCall, confidence, name, location, action.Id);
                    if (subprogram)
                    {
                        var byId = document.PublicSubprograms.FirstOrDefault(s => s.Id == call.Target);
                        var matches = byId != null ? new[] { byId } : document.PublicSubprograms.Where(s => s.Name == call.Target).ToArray();
                        if (matches.Length == 1) _edges.Add(new(root, new(null, matches[0].Id, ActionSubprogramScope.Public), Reference()));
                        else if (matches.Length > 1) _toolUncertain.Add((Reference(ActionReferenceConfidence.Ambiguous), matches.Select(s => new Key(null, s.Id, ActionSubprogramScope.Public)).ToArray()));
                    }
                    else
                    {
                        var catalog = document.Actions.Where(a => a.Id != action.Id).Append(action).ToArray();
                        var byId = call.Target == null ? action : catalog.FirstOrDefault(a => a.Id == call.Target);
                        var matches = byId != null ? new[] { byId } : catalog.Where(a => a.Name == call.Target).ToArray();
                        if (matches.Length == 1) _edges.Add(new(root, new(matches[0].Id), Reference(), call.Member == "Call"));
                        else if (matches.Length > 1) _uncertain.Add((Reference(ActionReferenceConfidence.Ambiguous), matches.Select(a => a.Id).ToArray()));
                    }
                }
            }
            foreach (var sub in body?.Subprograms ?? [])
            {
                var key = new Key(action.Id, sub.Id, ActionSubprogramScope.Local);
                _nodes.Add(key, new(key, name + " · " + sub.Name, sub.Steps));
                _edges.Add(new(root, key, null));
            }
        }
        foreach (var sub in document.PublicSubprograms)
        {
            var key = new Key(null, sub.Id, ActionSubprogramScope.Public);
            _nodes.Add(key, new(key, sub.Name, sub.Steps));
        }
        foreach (var node in _nodes.Values)
            foreach (var (step, previous, path) in EnumerateSteps(node.Steps, enabledOnly: false, pathPrefix: ""))
            {
                ActionReference Reference(ActionReferenceKind kind, ActionReferenceConfidence confidence = ActionReferenceConfidence.Confirmed)
                    => new(kind, confidence, node.Name, step.Id, node.Key.Action, node.Key.Subprogram, node.Key.Scope)
                    { Enabled = step.Enabled, LocationLabel = $"{path}  {Strings.Get(ActionModules.Get(step.Module).Label)}" };
                if (step.Module == ActionNotification.Key)
                {
                    var click = Literal(step.Inputs.GetValueOrDefault("clickAction"));
                    if (click == null) _uncertain.Add((Reference(ActionReferenceKind.ActionCall, ActionReferenceConfidence.Dynamic), null));
                    else try
                    {
                        foreach (var command in ActionNotification.Click(click, "").Buttons.Select(b => b.Command).Where(c => c.Operation == "action"))
                        {
                            if (command.TargetsSource && node.Key.Action == null) { _uncertain.Add((Reference(ActionReferenceKind.ActionCall, ActionReferenceConfidence.Dynamic), null)); continue; }
                            var matches = command.FindTargets(document, node.Key.Action);
                            if (matches.Length == 1) _edges.Add(new(node.Key, new(matches[0].Id), Reference(ActionReferenceKind.ActionCall)));
                            else if (matches.Length > 1) _uncertain.Add((Reference(ActionReferenceKind.ActionCall, ActionReferenceConfidence.Ambiguous), matches.Select(a => a.Id).ToArray()));
                        }
                    }
                    catch (Exception error) when (error is System.IO.InvalidDataException or ArgumentException or NotSupportedException)
                    { _uncertain.Add((Reference(ActionReferenceKind.ActionCall, ActionReferenceConfidence.Dynamic), null)); }
                    continue;
                }
                if (step.Module == ActionUserInput.Key)
                {
                    var inputType = Literal(step.Inputs.GetValueOrDefault("type"));
                    if (inputType is not (null or "" or "text" or "multiline")) continue;
                    var extra = Literal(step.Inputs.GetValueOrDefault("extraSettings"));
                    var locals = node.Key.Scope == ActionSubprogramScope.Public ? []
                        : (roots.FirstOrDefault(a => a.Id == node.Key.Action)?.Content as ActionProgram)?.Subprograms ?? [];
                    Key Target(ActionSubprogram sub, ActionSubprogramScope scope) => new(scope == ActionSubprogramScope.Public ? null : node.Key.Action, sub.Id, scope);
                    if (extra == null || inputType == null)
                    {
                        var possibleTools = locals.Select(s => Target(s, ActionSubprogramScope.Local))
                            .Concat(document.PublicSubprograms.Select(s => Target(s, ActionSubprogramScope.Public))).ToArray();
                        _toolUncertain.Add((Reference(ActionReferenceKind.SubprogramCall, ActionReferenceConfidence.Dynamic), possibleTools));
                    }
                    else
                    {
                        try
                        {
                            foreach (var tool in ActionTextTools.Parse("", extra).Tools)
                            {
                                var (targets, scope) = ActionTextTools.Candidates(tool.Subprogram, locals, document.PublicSubprograms);
                                if (targets.Length == 1) _edges.Add(new(node.Key, Target(targets[0], scope), Reference(ActionReferenceKind.SubprogramCall)));
                                else if (targets.Length > 1) _toolUncertain.Add((Reference(ActionReferenceKind.SubprogramCall, ActionReferenceConfidence.Ambiguous), targets.Select(s => Target(s, scope)).ToArray()));
                            }
                        }
                        catch (Exception error) when (error is System.IO.InvalidDataException or InvalidOperationException or ArgumentException)
                        {
                            // Drafts may contain malformed settings. Keep their potential dependencies visible.
                            _toolUncertain.Add((Reference(ActionReferenceKind.SubprogramCall, ActionReferenceConfidence.Dynamic),
                                locals.Select(s => Target(s, ActionSubprogramScope.Local)).Concat(document.PublicSubprograms.Select(s => Target(s, ActionSubprogramScope.Public))).ToArray()));
                        }
                    }
                    continue;
                }
                if (step.Module == "sys:subprogram")
                {
                    var target = step.SubprogramScope == ActionSubprogramScope.Public
                        ? new Key(null, step.SubprogramId, ActionSubprogramScope.Public)
                        : new Key(node.Key.Action, step.SubprogramId, ActionSubprogramScope.Local);
                    if (_nodes.ContainsKey(target)) _edges.Add(new(node.Key, target, Reference(ActionReferenceKind.SubprogramCall)));
                    continue;
                }
                if (step.Module == ActionAppointment.Module)
                {
                    var scheduledIdentifier = Literal(step.Inputs.GetValueOrDefault("actionId"));
                    if (scheduledIdentifier == null)
                    {
                        // An adjacent live picker gets the ID from the current library. The
                        // resulting reminder records the dependency once the user picks a target.
                        if (!SchedulesPickedAction(previous, step))
                            _uncertain.Add((Reference(ActionReferenceKind.ActionCall, ActionReferenceConfidence.Dynamic), null));
                    }
                    else if (document.Actions.Any(action => action.Id == scheduledIdentifier))
                        _edges.Add(new(node.Key, new(scheduledIdentifier), Reference(ActionReferenceKind.ActionCall)));
                    continue;
                }
                if (step.Module != "sys:runAction") continue;
                var type = step.Inputs.GetValueOrDefault("type");
                var operation = type == null ? "StartAction" : Literal(type);
                if (operation == null)
                {
                    _uncertain.Add((Reference(ActionReferenceKind.ActionCall, ActionReferenceConfidence.Dynamic), null));
                    continue;
                }
                if (operation is "StartCurrentAction" or "StopOtherInstance")
                {
                    if (node.Key.Action is { } owner)
                        _edges.Add(new(node.Key, new(owner), Reference(ActionReferenceKind.ActionCall), operation == "StartCurrentAction"));
                    else _uncertain.Add((Reference(ActionReferenceKind.ActionCall, ActionReferenceConfidence.Dynamic), null));
                    continue;
                }
                if (!ActionModules.ActionOperations.Any(o => o.Key == operation) || !ActionModules.UsesActionInput(operation, "actionId")) continue;
                var identifier = Literal(step.Inputs.GetValueOrDefault("actionId"));
                if (identifier == null)
                {
                    _uncertain.Add((Reference(ActionReferenceKind.ActionCall, ActionReferenceConfidence.Dynamic), null));
                    continue;
                }
                var byId = document.Actions.FirstOrDefault(a => a.Id == identifier);
                var candidates = byId != null ? new[] { byId } : document.Actions.Where(a => a.Name == identifier).ToArray();
                if (candidates.Length == 1)
                    _edges.Add(new(node.Key, new(candidates[0].Id), Reference(ActionReferenceKind.ActionCall), operation == "StartAction"));
                else if (candidates.Length > 1)
                    _uncertain.Add((Reference(ActionReferenceKind.ActionCall, ActionReferenceConfidence.Ambiguous), candidates.Select(a => a.Id).ToArray()));
            }
        foreach (var group in _edges.GroupBy(e => e.Source)) _outgoing[group.Key] = group.ToList();
    }

    private static bool SchedulesPickedAction(ActionProgramStep? previous, ActionProgramStep schedule)
        => previous is { Enabled: true, Module: ActionTextSelect.Key }
            && Literal(previous.Inputs.GetValueOrDefault("operation")) == "SelectActionId"
            && (!previous.Inputs.TryGetValue("stopIfFail", out var stop) || Literal(stop) == "true")
            && previous.Outputs.TryGetValue("output", out var selected) && !string.IsNullOrEmpty(selected)
            && schedule.Inputs.GetValueOrDefault("actionId")?.Variable == selected;

    public static IEnumerable<ActionProgramStep> Steps(IEnumerable<ActionProgramStep> steps)
        => EnumerateSteps(steps, enabledOnly: false).Select(pair => pair.Step);

    private static IEnumerable<(ActionProgramStep Step, ActionProgramStep? Previous, string? Path)> EnumerateSteps(
        IEnumerable<ActionProgramStep> steps, bool enabledOnly, string? pathPrefix = null)
    {
        ActionProgramStep? previous = null;
        int number = 0;
        foreach (var step in steps)
        {
            number++;
            if (!enabledOnly || step.Enabled)
            {
                string? path = pathPrefix == null ? null : $"{pathPrefix}{number:00}";
                yield return (step, previous, path);
                if (step.Then.Count > 0)
                {
                    string branch = step.Module == "sys:if" ? "Flow_Then" : step.Module is ActionAppointment.StepsModule or ActionStepGroup.Key ? "Flow_Steps" : "Flow_Body";
                    foreach (var child in EnumerateSteps(step.Then, enabledOnly, path == null ? null : path + " › " + Strings.Get(branch) + " › ")) yield return child;
                }
                if (step.Else.Count > 0)
                    foreach (var child in EnumerateSteps(step.Else, enabledOnly, path == null ? null : path + " › " + Strings.Get("Flow_Else") + " › ")) yield return child;
            }
            previous = step;
        }
    }

    internal static HashSet<string> DirectFlowCallTargets(ActionLibraryDocument document)
    {
        var targets = new HashSet<string>(StringComparer.Ordinal);
        foreach (var action in document.Actions)
        {
            if (action.Content is not ActionProgram program) continue;
            foreach (var (step, _, _) in EnumerateSteps(program.Steps, enabledOnly: true))
            {
                if (step.Module != "sys:runAction") continue;
                var operation = step.Inputs.GetValueOrDefault("type");
                if (operation != null && Literal(operation) != "StartAction") continue;
                if (Literal(step.Inputs.GetValueOrDefault("actionId")) is not { Length: > 0 } identifier) continue;
                ActionDefinition? target;
                try { target = ActionRuntime.Find(document, identifier); }
                catch (InvalidOperationException) { continue; }
                if (target != null && target.Id != action.Id) targets.Add(target.Id);
            }
        }
        return targets;
    }

    private static string? Literal(ActionParameter? binding)
        => binding == null ? "" : binding.Variable.Length > 0 || binding.Value.StartsWith("$$", StringComparison.Ordinal)
            || binding.Value.StartsWith("$=", StringComparison.Ordinal) ? null : binding.Value;

    public IReadOnlyList<ActionReference> ForAction(string id)
    {
        var references = Find(new(id));
        references.AddRange(ForEntries(id));
        references.AddRange(_uncertain.Where(u => u.Candidates == null || u.Candidates.Contains(id)).Select(u => u.Reference));
        return references;
    }

    public IReadOnlyList<ActionReference> ForTemplate(string key)
    {
        var rows = new List<ActionReference>();
        foreach (var reference in _templateUses.GetValueOrDefault(key) ?? [])
        {
            rows.Add(reference);
            if (reference.Kind == ActionReferenceKind.LibraryAction)
                rows.AddRange(ForAction(reference.EntryId).Select(r => r with
                    { Indirect = true, Location = r.Location + " → " + reference.SourceName,
                        LocationLabel = r.LocationLabel == null ? reference.SourceName : r.LocationLabel + " → " + reference.SourceName }));
        }
        return rows.Distinct().ToArray();
    }

    internal IReadOnlyList<ActionReference> ForRemovedSettings(string key, IReadOnlySet<string> removed, IReadOnlySet<string> removedCaptures)
    {
        var rows = new List<ActionReference>();
        foreach (var reference in _templateUses.GetValueOrDefault(key) ?? [])
        {
            var parameters = reference.Parameters.Where(removed.Contains).ToArray();
            var captured = reference.Captures.Where(removedCaptures.Contains).ToArray();
            if (parameters.Length > 0 || captured.Length > 0) rows.Add(reference with { Parameters = parameters, Captures = captured });
        }
        return rows;
    }

    internal IReadOnlyList<ActionReference> ForEntries(string id) => _entries.GetValueOrDefault(id) ?? [];

    public IReadOnlyList<ActionReference> ForGestureShape(string id) => _shapeReferences.GetValueOrDefault(id) ?? [];
    public IReadOnlyList<ActionReference> ForScene(string id) => _sceneReferences.GetValueOrDefault(id) ?? [];
    public IReadOnlyList<ActionReference> ForPanelGroup(string id) => _panelGroupReferences.GetValueOrDefault(id) ?? [];

    public IReadOnlyList<ActionReference> ForSubprogram(string id, ActionSubprogramScope scope, string? actionId = null)
    {
        var target = new Key(scope == ActionSubprogramScope.Public ? null : actionId, id, scope);
        var references = Find(target);
        if (scope == ActionSubprogramScope.Public) references.AddRange(_uncertain.Select(u => u.Reference));
        references.AddRange(_toolUncertain.Where(u => u.Candidates.Contains(target)).Select(u => u.Reference));
        return scope == ActionSubprogramScope.Public ? references.Select(r => r with { PublicTargetId = id }).ToArray() : references;
    }

    private List<ActionReference> Find(Key target)
    {
        var found = _edges.Where(e => e.Target == target && e.Reference != null).Select(e => e.Reference!).ToList();
        foreach (var root in _nodes.Values.Where(n => n.Key.Subprogram == null && n.Key != target))
        {
            if (found.Any(r => r.SourceActionId == root.Key.Action && r.Confidence == ActionReferenceConfidence.Confirmed)) continue;
            var visited = new HashSet<Key> { root.Key };
            var pending = new Queue<(Key Key, string Path, string Label)>(); pending.Enqueue((root.Key, "", ""));
            while (pending.TryDequeue(out var current))
            {
                foreach (var edge in (_outgoing.GetValueOrDefault(current.Key) ?? []).Where(e => e.Follow))
                {
                    string path = current.Path + (current.Path.Length > 0 ? " → " : "") + (edge.Reference?.Location ?? edge.Target.Subprogram);
                    var name = edge.Reference?.LocationLabel ?? _nodes.GetValueOrDefault(edge.Target)?.Name ?? edge.Reference?.Location ?? "";
                    var label = current.Label.Length > 0 ? current.Label + " → " + name : name;
                    if (edge.Target == target && edge.Reference != null)
                    {
                        found.Add(new(target.Subprogram == null ? ActionReferenceKind.ActionCall : ActionReferenceKind.SubprogramCall,
                            ActionReferenceConfidence.Confirmed, root.Name, path, root.Key.Action, Indirect: true) { LocationLabel = label });
                        pending.Clear(); break;
                    }
                    if (visited.Add(edge.Target)) pending.Enqueue((edge.Target, path, label));
                }
            }
        }
        // Entry points can depend on a target through their action's confirmed call path.
        // Keep these indirect so deletion is guarded by the declared call, not by a derived edge.
        var callers = found.Where(reference => reference.Confidence == ActionReferenceConfidence.Confirmed
                && reference.SourceActionId != null && (target.Subprogram != null || reference.SourceActionId != target.Action))
            .GroupBy(reference => reference.SourceActionId!, StringComparer.Ordinal).Select(group => group.First()).ToList();
        foreach (var caller in callers)
            foreach (var entry in _entries.GetValueOrDefault(caller.SourceActionId!) ?? [])
                found.Add(entry with { Indirect = true, Location = entry.Location + " → " + caller.Location,
                    LocationLabel = caller.SourceName + " → " + (caller.LocationLabel ?? caller.Location) });
        return found;
    }
}
