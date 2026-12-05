using System.IO;
using System.Security.Cryptography;
using Clockwork.I18n;

namespace Clockwork.Core;

public sealed partial class ActionLibrary
{
    internal void MigrateTemplateEntries(IReadOnlyList<Reminder> reminders)
    {
        if (_document.TemplateHotkeysMigrated && _document.TemplateEntriesMigrated) return;
        if (_persistedHash == null)
        {
            _document.TemplateHotkeysMigrated = _document.TemplateEntriesMigrated = true;
            _observerSnapshot = null;
            return;
        }

        var draft = Draft();
        var visited = new HashSet<string>(StringComparer.Ordinal);
        bool converted = false;

        // External commands and running-state admission use the shared ID. Change only
        // the behavior behind it, so every existing entry still addresses the same action.
        void Relink(ActionDefinition? action)
        {
            if (action != null && visited.Add(action.Id) && ActionTemplateCall.Match(action, draft) is { } call)
            {
                action.Content = call;
                converted = true;
            }
        }

        if (!draft.TemplateHotkeysMigrated)
            foreach (var rule in draft.HotkeyTriggers) Relink(rule.Resolve(draft));

        if (!draft.TemplateEntriesMigrated)
        {
            foreach (var entry in draft.StartupTriggers) Relink(entry.Resolve(draft));
            foreach (var rule in draft.GestureRules.Where(rule => !rule.Blocked))
                Relink(rule.Snapshot ?? draft.Resolve(rule.ActionId));

            foreach (var location in draft.PanelLocations.Where(location => location.Template == null))
            {
                var previous = location.Resolve(draft);
                if (location.DirectLaunch == null) { Relink(previous); continue; }
                if (ActionTemplateCall.Match(previous, draft) is not { } call) continue;
                location.TemplateActionId = previous.Id;
                location.DirectLaunch = null;
                location.Template = call;
                if (string.IsNullOrWhiteSpace(location.Label)) location.Label = previous.Name;
                if (string.IsNullOrWhiteSpace(location.Icon)) location.Icon = previous.Icon;
                if (previous.Description.Length > 0) location.TemplateDescription = previous.Description;
                converted = true;
            }

            // A scheduled snapshot may be an explicitly frozen body. Only follow shared targets.
            foreach (var reminder in reminders)
                if (reminder.LibraryAction is { Snapshot: null } reference)
                    Relink(draft.Actions.Find(action => action.Id == reference.ActionId));
        }

        draft.TemplateHotkeysMigrated = draft.TemplateEntriesMigrated = true;
        if (converted)
        {
            var original = ReadPersisted(_path);
            if (original == null || !SHA256.HashData(original).AsSpan().SequenceEqual(_persistedHash))
                throw new InvalidOperationException(Strings.Get("Flow_EntryChanged"));
            var folder = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(_path))!, "backup",
                "template-entries-" + Convert.ToHexStringLower(_persistedHash));
            Directory.CreateDirectory(folder);
            var backup = Path.Combine(folder, FileName);
            if (!File.Exists(backup)) ConfigStore.WriteBytes(backup, original);
            if (!File.ReadAllBytes(backup).AsSpan().SequenceEqual(original))
                throw new IOException(Strings.Get("ActionLibrary_SaveFailed"));
        }
        Save(draft);
    }
}
