using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Clockwork.I18n;

namespace Clockwork.Core;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public class ActionTemplateCall : ActionContent
{
    public string Key { get; set; } = "";
    public Dictionary<string, string> Parameters { get; set; } = [];
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public JsonObject? WindowSettings { get; set; }

    internal ActionDefinition Source(ActionLibraryDocument document)
    {
        if (Parameters == null || Parameters.Values.Any(value => value == null))
            throw new InvalidDataException(Strings.Get("Input_Invalid"));
        if (this is not BuiltinActionCall && document.Templates.FirstOrDefault(template => template.Key == Key) is { } custom)
            return ResolvePreset(custom.Definition, document);
        var builtin = this is BuiltinActionCall direct ? BuiltinActions.Definition(Key, direct.LiteralLaunchFields)
            : ActionTemplates.Keys.Contains(Key) ? ActionTemplates.BuiltIn(Key) : throw new InvalidDataException(Strings.Get("Input_Invalid"));
        if (builtin.Content is ActionProgram program)
        {
            // Built-ins are constructed on demand. Keep trace and per-step state identities stable between runs.
            int index = 0;
            foreach (var step in ActionReferenceIndex.Steps(program.Steps))
                step.Id = Key + "-" + (index++).ToString(System.Globalization.CultureInfo.InvariantCulture);
        }
        return builtin;
    }

    internal static ActionDefinition ResolvePreset(ActionDefinition definition, ActionLibraryDocument document)
    {
        if (definition.Content is not BuiltinActionCall) return definition;
        var preset = Expand(definition, document);
        // An alias takes the operation from its built-in, but owns its menu and execution options.
        preset.RunOptions = definition.RunOptions;
        preset.MenuDefinition = definition.MenuDefinition;
        return preset;
    }

    internal ActionContent Apply(ActionDefinition source)
    {
        if (source.Content is WindowOperation window)
        {
            var fields = WindowFields(window);
            foreach (var (name, value) in WindowSettings ?? new JsonObject())
                if (value == null) fields.Remove(name); else fields[name] = value.DeepClone();
            return fields.Deserialize<WindowOperation>()!;
        }
        var program = ConfigStore.DeepClone((ActionProgram)source.Content);
        foreach (var variable in program.Variables)
            if (!string.IsNullOrWhiteSpace(variable.SettingLabel) && Parameters.TryGetValue(variable.BindingKey, out var value))
                variable.DefaultValue = value;
        if (source.BuiltinKey == "keys") BuiltinActions.ApplyChord(program);
        return program;
    }

    internal void Capture(ActionDefinition source, ActionContent edited)
    {
        if (edited is WindowOperation window)
        {
            var defaults = WindowFields((WindowOperation)source.Content);
            var fields = WindowFields(window);
            var changes = new JsonObject();
            var names = defaults.Select(pair => pair.Key).Union(fields.Select(pair => pair.Key))
                .Union(WindowSettings?.Select(pair => pair.Key) ?? []);
            foreach (var name in names)
                if (!JsonNode.DeepEquals(fields[name], defaults[name])
                    || WindowSettings?.ContainsKey(name) == true && JsonNode.DeepEquals(fields[name], WindowSettings[name]))
                    changes[name] = fields[name]?.DeepClone();
            WindowSettings = changes.Count == 0 ? null : changes;
            return;
        }
        var defaultsByName = ((ActionProgram)source.Content).Variables.ToDictionary(v => v.Name);
        foreach (var variable in ((ActionProgram)edited).Variables.Where(v => !string.IsNullOrWhiteSpace(v.SettingLabel)))
        {
            var key = defaultsByName[variable.Name].BindingKey;
            if (Parameters.TryGetValue(key, out var previous) && previous == variable.DefaultValue) continue;
            if (variable.DefaultValue == defaultsByName[variable.Name].DefaultValue) Parameters.Remove(key);
            else Parameters[key] = variable.DefaultValue;
        }
    }

    private static JsonObject WindowFields(WindowOperation window)
    {
        var fields = JsonSerializer.SerializeToNode(window)!.AsObject();
        fields.Remove(nameof(WindowOperation.ReadyDelaySeconds));
        fields[nameof(WindowOperation.ReadyDelayMs)] = window.EffectiveReadyDelayMs;
        return fields;
    }

    // Old copies have no template key. Offer relinking only when all behavior apart
    // from the public settings and generated step identities matches a current template.
    internal static ActionTemplateCall? Match(ActionDefinition action, ActionLibraryDocument document)
    {
        if (action.Content is not (ActionProgram or WindowOperation)) return null;
        ActionTemplateCall? match = null;
        JsonNode? expectedProgram = null;
        foreach (var key in ActionTemplates.CatalogKeys(document))
        {
            var call = new ActionTemplateCall { Key = key };
            var source = call.Source(document);
            if (action.Content.GetType() != source.Content.GetType() || action.MenuDefinition != source.MenuDefinition
                || action.RunOptions.SingleInstance != source.RunOptions.SingleInstance
                || action.RunOptions.IgnoreGlobalStop != source.RunOptions.IgnoreGlobalStop) continue;
            if (action.Content is ActionProgram program && source.Content is ActionProgram original)
            {
                if (!original.Variables.Select(v => v.Name).SequenceEqual(program.Variables.Select(v => v.Name))) continue;
                call.Capture(source, program);
                // Unrelated workflows can expose the same names with values that this built-in cannot accept.
                ActionProgram configured;
                try { configured = (ActionProgram)call.Apply(source); }
                catch (InvalidDataException) { continue; }
                expectedProgram ??= Comparable(ConfigStore.DeepClone(program));
                if (!JsonNode.DeepEquals(Comparable(configured), expectedProgram)) continue;
            }
            else if (action.Content is WindowOperation { Operation: "sendkey" } window
                && source.Content is WindowOperation { Operation: "sendkey" }) call.Capture(source, window);
            else continue;
            if (match != null) return null;
            match = call;
        }
        return match != null && BuiltinActions.Keys.Contains(match.Key) && document.Templates.All(t => t.Key != match.Key)
            ? new BuiltinActionCall { Key = match.Key, Parameters = match.Parameters, WindowSettings = match.WindowSettings } : match;

        static JsonNode? Comparable(ActionProgram copy)
        {
            foreach (var step in ActionReferenceIndex.Steps(copy.Steps.Concat(copy.Subprograms.SelectMany(s => s.Steps))))
                step.Id = "";
            return JsonSerializer.SerializeToNode(copy);
        }
    }

    internal void Link(ActionHotkeyTrigger rule, ActionDefinition previous)
    {
        rule.Snapshot = new() { Id = rule.Snapshot?.Id ?? Guid.NewGuid().ToString(), Name = previous.Name,
            Icon = previous.Icon, Description = previous.Description, Content = this };
        rule.ActionId = "";
    }

    internal static ActionDefinition Create(ActionTemplates.Template template) => new()
    {
        Name = template.Definition.Name, Icon = template.Definition.Icon, Description = template.Definition.Description,
        Content = new ActionTemplateCall { Key = template.Key }
    };

    internal static ActionDefinition Expand(ActionDefinition action, ActionLibraryDocument document)
    {
        if (action.Content is not ActionTemplateCall call) return action;
        var source = call.Source(document);
        return new() { Id = action.Id, Name = action.Name, BuiltinKey = source.BuiltinKey, Icon = string.IsNullOrEmpty(action.Icon) ? source.Icon : action.Icon, Description = action.Description,
            RunOptions = source.RunOptions, MenuDefinition = source.MenuDefinition, Content = call.Apply(source) };
    }

    internal static ActionDefinition IndependentCopy(ActionDefinition action, ActionLibraryDocument document)
        => Copy(Expand(action, document), freshIds: true);

    internal static ActionDefinition Snapshot(ActionDefinition action, ActionLibraryDocument document)
        => Copy(Expand(action, document), freshIds: false);

    private static ActionDefinition Copy(ActionDefinition expanded, bool freshIds)
    {
        var copy = freshIds ? ActionDefinitions.Fresh(expanded) : ConfigStore.DeepClone(expanded);
        // The independent key-input step owns its recorded chord after detaching.
        if (expanded.BuiltinKey == "keys" && copy.Content is ActionProgram program)
            program.Variables.RemoveAll(v => v.Name == "chord");
        return copy;
    }
}
