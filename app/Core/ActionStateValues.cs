using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Clockwork.Core;

internal sealed class ActionStateRetiredException : InvalidOperationException;

internal sealed class ActionStateValues
{
    internal const string FileName = "clockwork.values.json";
    private readonly object _gate = new();
    private Dictionary<string, Dictionary<string, string>> _actions = new(StringComparer.Ordinal);
    private Dictionary<string, string> _global = new(StringComparer.Ordinal);
    private string? _path;
    private byte[]? _hash;
    private System.Threading.Timer? _timer;
    private bool _dirty, _retired;
    private long _flushAt;
    internal bool Available { get; private set; } = true;
    internal Exception? LastFailure { get; private set; }
    internal string? SourcePath { get { lock (_gate) return _path; } }
    internal event Action<Exception>? PersistenceFailed;
    private static readonly JsonSerializerOptions Options = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow, AllowDuplicateProperties = false };
    private sealed class Document
    {
        public required int FormatVersion { get; init; }
        public required Dictionary<string, Dictionary<string, string>> Actions { get; init; }
        public required Dictionary<string, string> Global { get; init; }
    }
    internal static void Key(string key)
    {
        if (string.IsNullOrEmpty(key) || key.Contains('\0')) throw new ArgumentException(nameof(key));
        if (key.Length > 4096) throw new ArgumentOutOfRangeException(nameof(key));
    }
    private static byte[]? Read(string path)
    {
        try { return File.ReadAllBytes(path); }
        catch (FileNotFoundException) { return null; }
        catch (DirectoryNotFoundException) { return null; }
    }
    internal void Load(string path)
    {
        lock (_gate)
        {
            if (_path != null || _retired) throw new InvalidOperationException();
            try
            {
                path = Path.GetFullPath(path); var bytes = Read(path);
                var actions = new Dictionary<string, Dictionary<string, string>>(StringComparer.Ordinal);
                var global = new Dictionary<string, string>(StringComparer.Ordinal);
                if (bytes != null)
                {
                    using var text = new StreamReader(new MemoryStream(bytes), Encoding.UTF8, true);
                    var document = JsonSerializer.Deserialize<Document>(text.ReadToEnd(), Options);
                    if (document is not { FormatVersion: 1, Actions: not null, Global: not null }) throw new InvalidDataException();
                    static Dictionary<string, string> Values(Dictionary<string, string> source)
                    {
                        var result = new Dictionary<string, string>(StringComparer.Ordinal);
                        foreach (var (key, value) in source) { Key(key); ActionStateData.Text(value); if (value == "*NULL*") throw new InvalidDataException(); result.Add(key, value); }
                        return result;
                    }
                    global = Values(document.Global);
                    foreach (var (id, values) in document.Actions)
                    {
                        if (string.IsNullOrWhiteSpace(id) || values == null) throw new InvalidDataException();
                        actions.Add(id, Values(values));
                    }
                }
                _actions = actions; _global = global; _path = path; _hash = bytes == null ? null : SHA256.HashData(bytes);
                _dirty = false; Available = true; LastFailure = null; _timer = new(_ => BackgroundFlush(), null, Timeout.Infinite, Timeout.Infinite);
            }
            catch (Exception error) { Available = false; LastFailure = error; throw; }
        }
    }
    internal string? Get(string? actionId, string key)
    {
        if (actionId != null && string.IsNullOrWhiteSpace(actionId)) throw new ArgumentException(nameof(actionId));
        Key(key); lock (_gate)
        {
            var values = actionId == null ? _global : _actions.GetValueOrDefault(actionId);
            return values?.GetValueOrDefault(key);
        }
    }
    internal void Set(string? actionId, string key, string? value)
        => SetMany(actionId, new Dictionary<string, string?> { [key] = value });
    internal void SetMany(string? actionId, IReadOnlyDictionary<string, string?> pending)
    {
        if (actionId != null && string.IsNullOrWhiteSpace(actionId)) throw new ArgumentException(nameof(actionId));
        foreach (var (key, value) in pending)
        { Key(key); if (value != null) { ActionStateData.Text(value); if (value == "*NULL*") throw new ArgumentException(nameof(value)); } }
        lock (_gate)
        {
            if (_retired) throw new ActionStateRetiredException();
            if (!Available) throw new InvalidOperationException();
            if (pending.Count == 0) return;
            Dictionary<string, string> values;
            if (actionId == null) values = _global;
            else if (!_actions.TryGetValue(actionId, out values!))
            { if (pending.Values.All(value => value == null)) return; _actions.Add(actionId, values = new(StringComparer.Ordinal)); }
            bool changed = false;
            foreach (var (key, value) in pending)
            {
                if (value == null) changed |= values.Remove(key);
                else if (!values.TryGetValue(key, out string? previous) || previous != value) { values[key] = value; changed = true; }
            }
            if (actionId != null && values.Count == 0) _actions.Remove(actionId);
            if (_path != null && (changed || _dirty && pending.Values.Any(value => value != null))) ScheduleFlush();
        }
    }
    private void ScheduleFlush()
    {
        _dirty = true; _flushAt = Environment.TickCount64 + 2000; _timer!.Change(2000, Timeout.Infinite);
    }
    internal void Flush()
    {
        lock (_gate)
        {
            if (_retired) throw new ActionStateRetiredException();
            FlushCore();
        }
    }
    internal IReadOnlyDictionary<string, string> Snapshot(string actionId)
    {
        if (string.IsNullOrWhiteSpace(actionId)) throw new ArgumentException(nameof(actionId));
        lock (_gate)
        {
            CheckAccess();
            return _actions.TryGetValue(actionId, out var values) ? new Dictionary<string, string>(values, StringComparer.Ordinal) : new(StringComparer.Ordinal);
        }
    }
    private void CheckAccess()
    {
        if (_retired) throw new ActionStateRetiredException();
        if (!Available) throw new InvalidOperationException(LastFailure?.Message ?? Clockwork.I18n.Strings.Get("Flow_OpUnavailable"), LastFailure);
    }
    internal void VerifyAccess() { lock (_gate) CheckAccess(); }
    internal bool DeleteAction(string actionId)
    {
        if (string.IsNullOrWhiteSpace(actionId)) throw new ArgumentException(nameof(actionId));
        lock (_gate)
        {
            CheckAccess();
            if (!_actions.ContainsKey(actionId)) return false;
            var remaining = new Dictionary<string, Dictionary<string, string>>(_actions, StringComparer.Ordinal);
            remaining.Remove(actionId);
            try { if (_path != null) Persist(remaining); }
            catch (Exception error) { LastFailure = error; throw; }
            _actions = remaining;
            return true;
        }
    }
    internal string FileForEditing()
    {
        lock (_gate)
        {
            CheckAccess();
            if (_path == null) throw new InvalidOperationException(Clockwork.I18n.Strings.Get("Flow_OpUnavailable"));
            FlushCore();
            if (!File.Exists(_path)) throw new FileNotFoundException(null, _path);
            return _path;
        }
    }
    private void FlushCore()
    {
        if (!_dirty || _path == null) return;
        Persist(_actions);
    }
    private void Persist(Dictionary<string, Dictionary<string, string>> actions)
    {
        var current = Read(_path!);
        if (_hash == null ? current != null : current == null || !_hash.AsSpan().SequenceEqual(SHA256.HashData(current)))
            throw new InvalidOperationException(Clockwork.I18n.Strings.Get("Flow_EntryChanged"));
        string json = JsonSerializer.Serialize(new Document { FormatVersion = 1, Actions = actions, Global = _global }, Options);
        ConfigStore.WriteText(_path!, json); _hash = SHA256.HashData(Encoding.UTF8.GetBytes(json)); _dirty = false; LastFailure = null;
    }
    private void BackgroundFlush()
    {
        Exception failure;
        lock (_gate)
        {
            if (_retired) return;
            // Change does not revoke a callback already queued by the thread pool.
            long remaining = _flushAt - Environment.TickCount64;
            if (_dirty && remaining > 0) { _timer!.Change((int)Math.Min(2000, remaining), Timeout.Infinite); return; }
            try { FlushCore(); return; }
            catch (Exception error) { LastFailure = failure = error; }
        }
        foreach (var observer in PersistenceFailed?.GetInvocationList().Cast<Action<Exception>>() ?? [])
            try { observer(failure); } catch { /* Reporting cannot terminate the timer thread or discard pending state. */ }
    }
    internal Exception? Retire()
    {
        lock (_gate)
        {
            if (_retired) return LastFailure;
            _retired = true; _timer?.Dispose();
            try { FlushCore(); return null; } catch (Exception error) { LastFailure = error; return error; }
        }
    }
}

internal sealed class ActionStateOverlay
{
    private readonly object _gate = new();
    private readonly Dictionary<(string? ActionId, string Key), string?> _values = new();
    internal bool Read(string? actionId, string key, out string? value) { lock (_gate) return _values.TryGetValue((actionId, key), out value); }
    internal void Set(string? actionId, string key, string? value) { lock (_gate) _values[(actionId, key)] = value; }
    internal void SetMany(string? actionId, IReadOnlyDictionary<string, string?> values)
    { lock (_gate) foreach (var (key, value) in values) _values[(actionId, key)] = value; }
}

internal static class ActionStateAccess
{
    internal static string? Read(ActionRunContext context, string key, bool global)
    {
        ActionStateValues.Key(key); string? id = global ? null : context.Action.Id;
        return context.Host.StateOverlay!.Read(id, key, out var value) ? value : context.Runtime.StateValues.Get(id, key);
    }
    internal static bool Write(ActionRunContext context, string key, string? value, bool global)
    {
        ActionStateValues.Key(key); string? id = global ? null : context.Action.Id;
        if (value != null) { ActionStateData.Text(value); if (value == "*NULL*") throw new ArgumentException(nameof(value)); }
        if (context.Host.SavedActionIds?.Contains(context.Action.Id) == true) context.Runtime.StateValues.Set(id, key, value);
        else context.Host.StateOverlay!.Set(id, key, value);
        return true;
    }
    internal static void WriteMany(ActionRunContext context, IReadOnlyDictionary<string, string?> values, bool global)
    {
        string? id = global ? null : context.Action.Id;
        foreach (var (key, value) in values)
        { ActionStateValues.Key(key); if (value != null) { ActionStateData.Text(value); if (value == "*NULL*") throw new ArgumentException(nameof(values)); } }
        if (context.Host.SavedActionIds?.Contains(context.Action.Id) == true) context.Runtime.StateValues.SetMany(id, values);
        else context.Host.StateOverlay!.SetMany(id, values);
    }
}
