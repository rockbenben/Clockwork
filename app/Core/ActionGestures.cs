using System.IO;
using System.Text.Json.Serialization;
using Clockwork.I18n;

namespace Clockwork.Core;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed class ActionScene
{
    public string Id { get; set; } = Guid.NewGuid().ToString();
    public string Name { get; set; } = "";
    public string Process { get; set; } = "";
    public override string ToString() => Name;
}

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed class ActionGestureShape
{
    public string Id { get; set; } = Guid.NewGuid().ToString();
    public string Path { get; set; } = "";
    // Physical stroke order must remain left-to-right inside an RTL scene label too.
    public override string ToString() => "\u202A" + GestureGate.Arrows(Path) + "\u202C";
}

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed class ActionGestureRule
{
    public string Id { get; set; } = Guid.NewGuid().ToString();
    public string ShapeId { get; set; } = "";
    public string SceneId { get; set; } = "";
    public bool Blocked { get; set; }
    public string ActionId { get; set; } = "";
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public ActionDefinition? Snapshot { get; set; }
    public string InputParameter { get; set; } = "";
    public int DelayMs { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public int AfterDelayMs { get; set; }

    internal ActionDefinition Resolve(ActionLibraryDocument document) => Snapshot ?? document.Resolve(ActionId);
}

public sealed record ActionGestureSelection(ActionGestureRule Rule, ActionDefinition? Action, ActionLibraryDocument Document);

// Built outside the hook. A stroke captures this immutable routing snapshot, not a live library getter.
public sealed class ActionGestureRouter
{
    private readonly ActionLibraryDocument _document;
    private readonly Dictionary<string, string> _scenes;
    private readonly Dictionary<(string Path, string Scene), ActionGestureSelection> _rules;
    public bool HasRunnable => _document.GestureRules.Any(rule => !rule.Blocked);

    public ActionGestureRouter(ActionLibraryDocument document)
    {
        _document = ConfigStore.DeepClone(document); _document.Validate(validateContent: false);
        _scenes = _document.Scenes.ToDictionary(scene => StepHelpers.ToProcessName(scene.Process), scene => scene.Id, StringComparer.OrdinalIgnoreCase);
        var shapes = _document.GestureShapes.ToDictionary(shape => shape.Id, shape => shape.Path);
        _rules = _document.GestureRules.ToDictionary(rule => (shapes[rule.ShapeId], rule.SceneId),
            rule => new ActionGestureSelection(rule, rule.Blocked ? null : rule.Resolve(_document), _document));
    }

    public ActionGestureSelection? Resolve(string path, string? process)
    {
        ActionGestureSelection? rule = null;
        if (_scenes.TryGetValue(StepHelpers.ToProcessName(process ?? ""), out var scene))
            _rules.TryGetValue((path, scene), out rule);
        if (rule == null) _rules.TryGetValue((path, ""), out rule);
        return rule;
    }

    public IReadOnlyList<string> BoundApps(string path) => _document.GestureRules.Where(rule => !rule.Blocked && rule.SceneId.Length > 0
        && _document.GestureShapes.Single(shape => shape.Id == rule.ShapeId).Path == path)
        .Select(rule => _document.Scenes.Single(scene => scene.Id == rule.SceneId).Process).Distinct(StringComparer.OrdinalIgnoreCase).ToList();

    public static void Validate(ActionLibraryDocument document, IReadOnlySet<string> actionIds)
    {
        if (document.Scenes == null || document.GestureShapes == null || document.GestureRules == null) throw Invalid();
        var scenes = new HashSet<string>(StringComparer.Ordinal) { "" };
        var processes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var scene in document.Scenes)
            if (scene == null || string.IsNullOrWhiteSpace(scene.Id) || !scenes.Add(scene.Id) || string.IsNullOrWhiteSpace(scene.Name)
                || string.IsNullOrWhiteSpace(scene.Process) || StepHelpers.ToProcessName(scene.Process).Length == 0
                || !processes.Add(StepHelpers.ToProcessName(scene.Process))) throw Invalid();
        var shapes = new HashSet<string>(StringComparer.Ordinal);
        var paths = new HashSet<string>(StringComparer.Ordinal);
        foreach (var shape in document.GestureShapes)
            if (shape == null || string.IsNullOrWhiteSpace(shape.Id) || !shapes.Add(shape.Id) || string.IsNullOrEmpty(shape.Path)
                || GestureGate.Normalize(shape.Path) != shape.Path || !paths.Add(shape.Path)) throw Invalid();
        var ids = new HashSet<string>(StringComparer.Ordinal);
        var bindings = new HashSet<(string Shape, string Scene)>();
        foreach (var rule in document.GestureRules)
            if (rule == null || string.IsNullOrWhiteSpace(rule.Id) || !ids.Add(rule.Id) || !shapes.Contains(rule.ShapeId)
                || !scenes.Contains(rule.SceneId) || !bindings.Add((rule.ShapeId, rule.SceneId)) || rule.DelayMs < 0 || rule.AfterDelayMs < 0
                || rule.InputParameter == null || rule.InputParameter.IndexOfAny(['\r', '\n']) >= 0
                || (rule.Blocked ? rule.Snapshot != null || rule.ActionId != "" || rule.InputParameter != "" || rule.DelayMs != 0 || rule.AfterDelayMs != 0
                    : rule.Snapshot == null ? !actionIds.Contains(rule.ActionId) : rule.ActionId != "")) throw Invalid();
    }

    private static InvalidDataException Invalid() => new(Strings.Get("Input_Invalid"));
}
