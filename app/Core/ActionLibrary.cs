using System.Collections;
using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;
using System.Text;
using System.Security.Cryptography;
using Clockwork.I18n;

namespace Clockwork.Core;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed class UrlOperation : ActionContent
{
    public string Url { get; set; } = "";
}

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed class ActionRunOptions
{
    public bool SingleInstance { get; set; }
    public bool IgnoreGlobalStop { get; set; }
}

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed class ActionDefinition
{
    internal string? BuiltinKey { get; set; }
    public string Id { get; set; } = Guid.NewGuid().ToString();
    public string Name { get; set; } = "";
    public string Icon { get; set; } = "";
    public string Description { get; set; } = "";
    public ActionRunOptions RunOptions { get; set; } = new();
    public string MenuDefinition { get; set; } = "";
    public ActionContent Content { get; set; } = new UrlOperation();
    public override string ToString() => Name;
}

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed class ActionPanelLocation
{
    public string Id { get; set; } = Guid.NewGuid().ToString();
    public string ActionId { get; set; } = "";
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public ActionPanelLaunch? DirectLaunch { get; set; }
    [JsonIgnore]
    public ActionTemplateCall? Template { get; set; }
    [JsonPropertyName("template"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public ActionTemplateCall? TemplateReference
    {
        get => Template is BuiltinActionCall ? null : Template;
        set { if (value != null) SetReference(value); }
    }
    [JsonPropertyName("builtin"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public BuiltinActionCall? Builtin
    {
        get => Template as BuiltinActionCall;
        set { if (value != null) SetReference(value); }
    }
    private void SetReference(ActionTemplateCall call)
    {
        if (Template != null) throw new JsonException(Strings.Get("Input_Invalid"));
        Template = call;
    }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? TemplateActionId { get; set; }
    public string GroupId { get; set; } = "";
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? Slot { get; set; }
    public string Label { get; set; } = "";
    public string Icon { get; set; } = "";
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? TemplateDescription { get; set; }
    public int AfterDelayMs { get; set; }
    public bool Enabled { get; set; } = true;
    public string InputParameter { get; set; } = "";

    internal ActionDefinition Resolve(ActionLibraryDocument document)
    {
        if (Template == null) return DirectLaunch?.BuildAction() ?? document.Resolve(ActionId);
        var source = Template.Source(document);
        return new() { Id = TemplateActionId ?? Id, Name = string.IsNullOrWhiteSpace(Label) ? source.Name : Label,
            Icon = string.IsNullOrEmpty(Icon) ? source.Icon : Icon, Description = TemplateDescription ?? "", Content = Template };
    }
}

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed class ActionHotkeyTrigger
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public ActionDefinition? Snapshot { get; set; }

    internal ActionDefinition Resolve(ActionLibraryDocument document) => Snapshot ?? document.Resolve(ActionId);

    public string Id { get; set; } = Guid.NewGuid().ToString();
    public string ActionId { get; set; } = "";
    public string Hotkey { get; set; } = "";
    public string SceneId { get; set; } = "";
    public bool Enabled { get; set; } = true;
    public string InputParameter { get; set; } = "";
}

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed class ActionStartupTrigger
{
    public string Id { get; set; } = Guid.NewGuid().ToString();
    public string ActionId { get; set; } = "";
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public ActionDefinition? Snapshot { get; set; }
    public bool Enabled { get; set; }
    public string InputParameter { get; set; } = "";
    public int DelayMs { get; set; }
    public int AfterDelayMs { get; set; }
    public StartupTimeRule? TimeRule { get; set; }

    internal ActionDefinition Resolve(ActionLibraryDocument document) => Snapshot ?? document.Resolve(ActionId);
}

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed class ActionLibraryDocument
{
    public int FormatVersion { get; set; } = 2;
    public List<ActionDefinition> Actions { get; set; } = new();
    public List<ActionPanelLocation> PanelLocations { get; set; } = new();
    public List<ActionPanelGroup> PanelGroups { get; set; } = new();
    // Retain imported source keys even when their editable bindings are moved or deleted.
    public List<string> ImportedFunctionKeys { get; set; } = [];
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool TemplateHotkeysMigrated { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool TemplateEntriesMigrated { get; set; }
    public List<ActionHotkeyTrigger> HotkeyTriggers { get; set; } = new();
    public List<ActionStartupTrigger> StartupTriggers { get; set; } = new();
    public List<ActionScene> Scenes { get; set; } = new();
    public List<ActionGestureShape> GestureShapes { get; set; } = new();
    public List<ActionGestureRule> GestureRules { get; set; } = new();
    public List<ActionSubprogram> PublicSubprograms { get; set; } = new();
    public List<ActionTemplateOverride> Templates { get; set; } = new();
    public List<string> TrayActions { get; set; } = new();

    public ActionDefinition Resolve(string id) => Actions.Single(a => a.Id == id);

    public void Validate(bool validateContent = true)
    {
        if (FormatVersion != 2 || Actions == null || PanelLocations == null || HotkeyTriggers == null || StartupTriggers == null || PublicSubprograms == null)
            throw new InvalidDataException(Strings.Get("Input_Invalid"));
        ActionProgramValidator.ValidatePublicSubprograms(PublicSubprograms, validateContent);
        ActionTemplates.Validate(Templates, PublicSubprograms, validateContent);
        var identities = new HashSet<string>(StringComparer.Ordinal);
        foreach (var action in Actions)
        {
            ActionDefinitions.ValidateMetadata(action);
            if (!identities.Add(action.Id))
                throw new InvalidDataException(Strings.Get("Input_Invalid"));
            if (!validateContent) continue;
            ActionMenu.Parse(action.MenuDefinition);
            ValidateContent(action.Content, PublicSubprograms, this);
        }
        if (Templates.Any(t => identities.Contains(t.Definition.Id))) throw new InvalidDataException(Strings.Get("Input_Invalid"));
        if (TrayActions == null || TrayActions.Count != TrayActions.Distinct(StringComparer.Ordinal).Count()
            || TrayActions.Any(id => !identities.Contains(id))) throw new InvalidDataException(Strings.Get("Input_Invalid"));
        ActionGestureRouter.Validate(this, identities);
        var positions = new HashSet<string>(StringComparer.Ordinal);
        var privateActionIds = new HashSet<string>(StringComparer.Ordinal);
        foreach (var rule in GestureRules)
            if (rule.Snapshot is { } body) ValidatePrivateDefinition(body);
        foreach (var location in PanelLocations)
        {
            if (location == null || string.IsNullOrWhiteSpace(location.Id) || !positions.Add(location.Id)
                || (location.Template == null && location.DirectLaunch == null ? !identities.Contains(location.ActionId) : location.ActionId != ""))
                throw new InvalidDataException(Strings.Get("Input_Invalid"));
            if (location.Template != null)
            {
                if (location.DirectLaunch != null || string.IsNullOrWhiteSpace(location.TemplateActionId ?? location.Id)
                    || !AddPrivateIdentity(location.TemplateActionId ?? location.Id)) throw new InvalidDataException(Strings.Get("Input_Invalid"));
                if (validateContent) ValidateContent(location.Template, PublicSubprograms, this);
            }
            if (location.DirectLaunch is not { } launch) continue;
            launch.Validate(validateContent);
            if (!AddPrivateIdentity(launch.Id)) throw new InvalidDataException(Strings.Get("Input_Invalid"));
        }
        ActionPanelLayout.Validate(this);
        ActionHotkeyRouter.Validate(this, identities);
        foreach (var rule in HotkeyTriggers)
            if (rule.Snapshot is { } body) ValidatePrivateDefinition(body);
        if (ImportedFunctionKeys == null || ImportedFunctionKeys.Any(string.IsNullOrWhiteSpace))
            throw new InvalidDataException(Strings.Get("Input_Invalid"));
        var startupIds = new HashSet<string>(StringComparer.Ordinal);
        foreach (var trigger in StartupTriggers)
        {
            if (trigger == null || string.IsNullOrWhiteSpace(trigger.Id) || !startupIds.Add(trigger.Id)
                || trigger.InputParameter == null || trigger.DelayMs < 0 || trigger.AfterDelayMs < 0
                || trigger.InputParameter.IndexOfAny(['\r', '\n']) >= 0)
                throw new InvalidDataException(Strings.Get("Input_Invalid"));
            trigger.TimeRule?.Validate();
            if (trigger.Snapshot is not { } snapshot)
            {
                if (!identities.Contains(trigger.ActionId)) throw new InvalidDataException(Strings.Get("Input_Invalid"));
                continue;
            }
            if (trigger.ActionId != "")
                throw new InvalidDataException(Strings.Get("Input_Invalid"));
            ValidatePrivateDefinition(snapshot);
        }

        void ValidatePrivateDefinition(ActionDefinition snapshot)
        {
            ActionDefinitions.ValidateMetadata(snapshot);
            if (!AddPrivateIdentity(snapshot.Id)) throw new InvalidDataException(Strings.Get("Input_Invalid"));
            if (!validateContent) return;
            ActionMenu.Parse(snapshot.MenuDefinition);
            ValidateContent(snapshot.Content, PublicSubprograms, this);
        }

        bool AddPrivateIdentity(string id) => !identities.Contains(id) && Templates.All(t => t.Definition.Id != id) && privateActionIds.Add(id);
    }

    public static IReadOnlyList<string> UrlTargets(UrlOperation operation)
    {
        var targets = operation.Url.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (targets.Length == 0) throw new InvalidDataException(Strings.Get("Val_TargetRequired"));
        foreach (var target in targets)
            if (!Uri.TryCreate(target, UriKind.Absolute, out _)) throw new InvalidDataException(Strings.Get("Input_Invalid") + " " + Strings.Get("Ed_Url"));
        return targets;
    }
    public static void ValidateContent(ActionContent content, IReadOnlyList<ActionSubprogram>? shared = null, ActionLibraryDocument? catalog = null)
    {
        if (content is ActionTemplateCall call) content = call.Apply(call.Source(catalog ?? new()));
        if (content is UrlOperation url) UrlTargets(url);
        else if (content is LaunchOperation launch) ActionLaunch.Request(launch);
        else if (content is BasicOperation basic) ActionProgramValidator.Validate(basic.Build());
        else if (content is ActionProgram program) ActionProgramValidator.Validate(program, shared: shared);
        else if (content is ScriptOperation script)
        {
            if (script.TimeoutSeconds < 0) throw ActionModules.Invalid(nameof(script.TimeoutSeconds));
            ActionScriptCompiler.Analyze(script.Source);
        }
        else throw new InvalidDataException(Strings.Get("Input_Invalid"));
    }
}

public sealed partial class ActionLibrary
{
    public const string FileName = "clockwork.actions.json";
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true,
    };
    private static readonly JsonSerializerOptions StorageJsonOptions = new(JsonOptions)
    {
        TypeInfoResolver = new DefaultJsonTypeInfoResolver { Modifiers = { OmitStoredDefaults } },
    };

    private static void OmitStoredDefaults(JsonTypeInfo type)
    {
        // Omission is safe only for fields that get their meaning back from the reader's initializer.
        string[] optional = type.Type switch
        {
            var t when t == typeof(ActionLibraryDocument) => ["importedFunctionKeys"],
            var t when t == typeof(ActionDefinition) => ["icon", "description", "menuDefinition", "runOptions"],
            var t when t == typeof(ActionPanelLocation) => ["icon", "afterDelayMs"],
            var t when t == typeof(ActionProgram) => ["variables", "steps", "subprograms"],
            var t when t == typeof(ActionSubprogram) => ["variables", "steps"],
            var t when t == typeof(ActionProgramStep) => ["subprogramId", "subprogramScope", "enabled", "inputs", "outputs", "then", "else", "timing"],
            _ => [],
        };
        if (optional.Length == 0 || type.CreateObject is not { } create) return;
        object defaults = create();
        foreach (var property in type.Properties)
        {
            if (!optional.Contains(property.Name) || property.Get is not { } get) continue;
            object? defaultValue = get(defaults);
            property.ShouldSerialize = (_, value) => defaultValue switch
            {
                ICollection { Count: 0 } => value is not ICollection { Count: 0 },
                ActionRunOptions => value is not ActionRunOptions { SingleInstance: false, IgnoreGlobalStop: false },
                _ => !Equals(value, defaultValue),
            };
        }
    }

    internal static byte[] SerializeForStorage(ActionLibraryDocument document)
        => JsonSerializer.SerializeToUtf8Bytes(document, StorageJsonOptions);

    internal static bool DraftMatches(ActionLibraryDocument draft, ActionLibraryDocument original)
        => JsonElement.DeepEquals(JsonSerializer.SerializeToElement(draft, JsonOptions),
            JsonSerializer.SerializeToElement(original, JsonOptions));

    // Each collection owns its ordering and identities. Only combine changes to independent
    // sections. Save still validates references across the resulting document.
    internal static ActionLibraryDocument MergeDraft(ActionLibraryDocument original, ActionLibraryDocument draft, ActionLibraryDocument current)
    {
        var baseline = JsonSerializer.SerializeToNode(original, JsonOptions)!.AsObject();
        var edits = JsonSerializer.SerializeToNode(draft, JsonOptions)!.AsObject();
        var merged = JsonSerializer.SerializeToNode(current, JsonOptions)!.AsObject();
        foreach (var key in baseline.Select(pair => pair.Key).Union(edits.Select(pair => pair.Key)))
        {
            if (JsonNode.DeepEquals(edits[key], baseline[key])) continue;
            if (JsonNode.DeepEquals(merged[key], edits[key])) continue;
            if (!JsonNode.DeepEquals(merged[key], baseline[key]))
                throw new InvalidOperationException(Strings.Get("Flow_EntryChanged"));
            if (edits.TryGetPropertyValue(key, out var value)) merged[key] = value?.DeepClone();
            else merged.Remove(key);
        }
        return merged.Deserialize<ActionLibraryDocument>(JsonOptions)!;
    }

    private readonly string _path;
    private ActionLibraryDocument _document;
    private byte[]? _persistedHash;
    private bool _superseded;
    private ActionLibraryDocument? _observerSnapshot;
    public ActionLibraryDocument Document => Draft();
    // Saved-state observers share a detached read-only snapshot; editors still obtain their own draft.
    internal ActionLibraryDocument ObserverSnapshot => _observerSnapshot ??= Draft();
    public event Action? Changed;

    public ActionLibrary(string path)
    {
        _path = path;
        var persisted = ReadPersisted(path);
        _persistedHash = persisted == null ? null : SHA256.HashData(persisted);
        if (persisted == null) _document = new() { TemplateHotkeysMigrated = true };
        else
        {
            using var reader = new StreamReader(new MemoryStream(persisted), Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
            _document = JsonSerializer.Deserialize<ActionLibraryDocument>(reader.ReadToEnd(), JsonOptions)
                ?? throw new InvalidDataException(Strings.Get("Input_Invalid"));
        }
        _document.Validate();
    }

    private static byte[]? ReadPersisted(string path)
    {
        try { return File.ReadAllBytes(path); }
        catch (FileNotFoundException) { return null; }
        catch (DirectoryNotFoundException) { return null; }
    }

    private void CheckPersisted()
    {
        for (int attempt = 0; ; attempt++)
        {
            try
            {
                var current = ReadPersisted(_path);
                if (_persistedHash == null ? current != null : current == null || !_persistedHash.AsSpan().SequenceEqual(SHA256.HashData(current)))
                    throw new InvalidOperationException(Strings.Get("Flow_EntryChanged"));
                return;
            }
            // Match the atomic writer's short recovery window for temporarily held files.
            catch (IOException) when (attempt < 4) { Thread.Sleep(100); }
        }
    }

    public ActionLibraryDocument Draft() => JsonSerializer.Deserialize<ActionLibraryDocument>(
        JsonSerializer.Serialize(_document, JsonOptions), JsonOptions)!;

    internal void MarkSuperseded() => _superseded = true;

    internal void Save(ActionLibraryDocument draft, ActionLibraryDocument expected)
    {
        if (_superseded) throw new InvalidOperationException(Strings.Get("ActionLibrary_SaveFailed"));
        if (!ReferenceEquals(expected, ObserverSnapshot)) throw new InvalidOperationException(Strings.Get("Flow_EntryChanged"));
        Save(draft);
    }

    internal bool MovePanelLocation(ActionPanelMove move)
    {
        var expected = ObserverSnapshot;
        var draft = Draft();
        if (!ActionPanelLayout.MoveLocation(draft, move))
            return false;
        Save(draft, expected);
        return true;
    }

    public void Save(ActionLibraryDocument draft)
    {
        if (_superseded) throw new InvalidOperationException(Strings.Get("ActionLibrary_SaveFailed"));
        var snapshot = JsonSerializer.Deserialize<ActionLibraryDocument>(
            JsonSerializer.Serialize(draft, JsonOptions), JsonOptions)!;
        snapshot.Validate();
        byte[] bytes = SerializeForStorage(snapshot);
        try { CheckPersisted(); ConfigStore.WriteBytes(_path, bytes); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        { throw new IOException(Strings.Get("ActionLibrary_SaveFailed"), error); }
        _document = snapshot;
        _persistedHash = SHA256.HashData(bytes);
        _observerSnapshot = null;
        Changed?.Invoke();
    }

    public void Run(string actionId, Action<string> open)
        => Run(_document.Resolve(actionId), new ActionFlowHost { OpenUrl = open }, _document);

    public ActionDefinition Snapshot(string id) => Draft().Resolve(id);

    public static ActionFlowResult Run(ActionDefinition action, ActionFlowHost host, ActionLibraryDocument? document = null)
        => new ActionRuntime().Run(action, host, document);

    public static void RunOperation(UrlOperation operation, Action<string> open)
    {
        foreach (var target in ActionLibraryDocument.UrlTargets(operation)) open(target);
    }
}
