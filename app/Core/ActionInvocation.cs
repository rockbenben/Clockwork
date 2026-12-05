using System.Text.Json.Serialization;

namespace Clockwork.Core;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public readonly record struct ActionMousePoint([property: JsonRequired] int X, [property: JsonRequired] int Y);

public enum ActionEntrySource { Direct, Preview, Panel, Hotkey, CommandLine, Startup, Gesture, Schedule, ReminderConfirmation, ContextMenu, Notification, Tray }

// Origin belongs to the invocation, never to a saved action or one of its variable frames.
public sealed record ActionInvocation(ActionEntrySource Source = ActionEntrySource.Direct,
    string? SourceId = null, bool Interactive = true)
{
    internal bool IsUnattendedStartup => Source == ActionEntrySource.Startup && !Interactive;
    public ActionPointerSnapshot? Pointer { get; init; }
    public ActionMousePoint? MouseOrigin { get; init; }
    [JsonIgnore] public ActionScriptOrigin? ScriptOrigin { get; init; }
    public bool RecordParameters { get; init; }
    public string? Text { get; init; }
}
