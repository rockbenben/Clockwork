using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Clockwork.I18n;

namespace Clockwork.Core;

internal sealed partial class ActionButtonStates
{
    public const string FileName = "clockwork.action-state.json";
    private readonly object _persistenceGate = new();
    private string? _path;
    private byte[]? _persistedHash;
    private Dictionary<string, ActionOverlay> _overlays = new(StringComparer.Ordinal);
    private Dictionary<string, ActionScriptMenu> _menus = new(StringComparer.Ordinal);
    private static readonly JsonSerializerOptions StateOptions = new() {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase, WriteIndented = true,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow, AllowDuplicateProperties = false,
    };
    private sealed class StateDocument
    {
        public StateDocument() { }
        public required int FormatVersion { get; init; }
        public required Dictionary<string, OverlayEntry> Overlays { get; init; }
        public required Dictionary<string, string> Menus { get; init; }
    }
    private sealed class OverlayEntry
    {
        public OverlayEntry() { }
        public required string Icon { get; init; }
        public string? Tooltip { get; init; }
    }
    public bool PersistentStorageAvailable => Volatile.Read(ref _path) != null;
    private static byte[]? ReadStateBytes(string path)
    {
        try { return File.ReadAllBytes(path); }
        catch (FileNotFoundException) { return null; }
        catch (DirectoryNotFoundException) { return null; }
    }
    public void LoadPersistentState(string path)
    {
        var notifications = new List<Action>();
        lock (_persistenceGate)
        {
            if (_path != null) throw new InvalidOperationException(Strings.Get("Input_Invalid"));
            path = Path.GetFullPath(path); var bytes = ReadStateBytes(path);
            var overlays = new Dictionary<string, ActionOverlay>(StringComparer.Ordinal);
            var menus = new Dictionary<string, ActionScriptMenu>(StringComparer.Ordinal);
            if (bytes != null)
            {
                using var reader = new StreamReader(new MemoryStream(bytes), Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
                var document = JsonSerializer.Deserialize<StateDocument>(reader.ReadToEnd(), StateOptions);
                if (document?.FormatVersion != 2 || document.Overlays == null || document.Menus == null) throw new InvalidDataException(Strings.Get("Input_Invalid"));
                foreach (var (id, entry) in document.Overlays)
                {
                    if (string.IsNullOrWhiteSpace(id) || entry?.Icon == null) throw new InvalidDataException(Strings.Get("Input_Invalid"));
                    overlays.Add(id, ActionOverlay.Parse(entry.Icon, entry.Tooltip) ?? throw new InvalidDataException(Strings.Get("Input_Invalid")));
                }
                foreach (var (id, menu) in document.Menus)
                {
                    if (string.IsNullOrWhiteSpace(id) || menu == null) throw new InvalidDataException(Strings.Get("Input_Invalid"));
                    menus.Add(id, ActionScriptMenu.Parse(menu)!);
                }
            }
            _overlays = overlays; _menus = menus; _persistedHash = bytes == null ? null : SHA256.HashData(bytes);
            foreach (var (id, overlay) in overlays)
                if (For(id).PublishOverlay(overlay) is { } changed) notifications.Add(changed);
            foreach (var (id, menu) in menus)
                if (For(id).PublishContextMenu(menu) is { } changed) notifications.Add(changed);
            Volatile.Write(ref _path, path);
        }
        foreach (var changed in notifications) changed();
    }
    private void CheckPersistentState()
    {
        var path = _path ?? throw new InvalidOperationException(Strings.Get("Flow_OpUnavailable"));
        var current = ReadStateBytes(path);
        if (_persistedHash == null ? current != null : current == null || !_persistedHash.AsSpan().SequenceEqual(SHA256.HashData(current)))
            throw new InvalidOperationException(Strings.Get("Flow_EntryChanged"));
    }
    private void Commit(Dictionary<string, ActionOverlay> overlays, Dictionary<string, ActionScriptMenu> menus)
    {
        string json = JsonSerializer.Serialize(new StateDocument { FormatVersion = 2,
            Overlays = overlays.ToDictionary(p => p.Key, p => new OverlayEntry { Icon = p.Value.Icon, Tooltip = p.Value.Tooltip }, StringComparer.Ordinal),
            Menus = menus.ToDictionary(p => p.Key, p => p.Value.Definition, StringComparer.Ordinal) }, StateOptions);
        ConfigStore.WriteText(_path!, json);
        _overlays = overlays; _menus = menus; _persistedHash = SHA256.HashData(Encoding.UTF8.GetBytes(json));
    }
    public void SetOverlay(string actionId, ActionOverlay? overlay)
    {
        Action? notify;
        lock (_persistenceGate)
        {
            CheckPersistentState();
            if (string.IsNullOrWhiteSpace(actionId)) throw new ArgumentException(nameof(actionId));
            _overlays.TryGetValue(actionId, out var previous); if (previous == overlay) return;
            var next = new Dictionary<string, ActionOverlay>(_overlays, StringComparer.Ordinal);
            if (overlay == null) next.Remove(actionId); else next[actionId] = overlay;
            Commit(next, _menus);
            // Publish before releasing the write lock; an older writer must not repaint over a newer commit.
            notify = For(actionId).PublishOverlay(overlay);
        }
        notify?.Invoke();
    }
    public void SetContextMenu(string actionId, ActionScriptMenu? menu)
    {
        Action? notify;
        lock (_persistenceGate)
        {
            CheckPersistentState();
            if (string.IsNullOrWhiteSpace(actionId)) throw new ArgumentException(nameof(actionId));
            _menus.TryGetValue(actionId, out var previous); if (previous?.Definition == menu?.Definition) return;
            var next = new Dictionary<string, ActionScriptMenu>(_menus, StringComparer.Ordinal);
            if (menu == null) next.Remove(actionId); else next[actionId] = menu;
            Commit(_overlays, next); notify = For(actionId).PublishContextMenu(menu);
        }
        notify?.Invoke();
    }
}
