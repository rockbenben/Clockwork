using System.Windows;
using Clockwork.Core;
using Clockwork.I18n;

namespace Clockwork.Views;

// Edits opened from a draft return to that draft. Scheduled tasks belong to the main configuration.
internal sealed class ActionReferenceEditors(Func<ActionLibraryDocument> catalog, Action<ActionLibraryDocument> save,
    Func<IReadOnlyList<Reminder>> reminders, Func<string, string?> hotkeyError, bool staged)
{
    private static MainWindow? Main(Window owner)
    {
        for (Window? window = owner; window != null; window = window.Owner)
            if (window is MainWindow main) return main;
        return System.Windows.Application.Current.Windows.OfType<MainWindow>().FirstOrDefault();
    }

    private static ActionReference? Locate(Window owner, ActionReference reference, ActionLibraryDocument doc, IReadOnlyList<Reminder> tasks)
    {
        var id = reference.EntryId;
        bool exists = reference.Kind switch
        {
            ActionReferenceKind.Panel => doc.PanelLocations.Any(r => r.Id == id),
            ActionReferenceKind.Startup => doc.StartupTriggers.Any(r => r.Id == id),
            ActionReferenceKind.Hotkey => doc.HotkeyTriggers.Any(r => r.Id == id),
            ActionReferenceKind.Gesture => doc.GestureRules.Any(r => r.Id == id),
            ActionReferenceKind.Reminder => Main(owner) != null && tasks.Any(r => r.Id == id),
            ActionReferenceKind.Tray or ActionReferenceKind.LibraryAction => doc.Actions.Any(a => a.Id == id),
            _ => false,
        };
        if (exists) return reference;
        if (reference.Kind is not (ActionReferenceKind.ActionCall or ActionReferenceKind.SubprogramCall)) return null;
        if (reference.SourceActionId is { } caller)
        {
            if (doc.Actions.Any(a => a.Id == caller))
                return reference with { Kind = ActionReferenceKind.LibraryAction, EntryId = caller };
            if (doc.Templates.Any(t => t.Definition.Id == caller)) return reference;
            // Calls in a private entry belong to the editor for that entry.
            return ActionReferenceIndex.EntriesOnly(doc, tasks).ForEntries(caller)
                .FirstOrDefault(r => r.Kind != ActionReferenceKind.Reminder || Main(owner) != null);
        }
        return reference.SourceScope == ActionSubprogramScope.Public && doc.PublicSubprograms.Any(s => s.Id == reference.SourceSubprogramId)
            ? reference : null;
    }

    internal ActionReferenceKind? EditKind(Window owner, ActionReference reference) => Locate(owner, reference, catalog(), reminders())?.Kind;
    internal bool IsStaged => staged;
    internal void Open(Window owner, ActionReference reference, bool repairSettings)
    {
        var doc = catalog();
        var target = Locate(owner, reference, doc, reminders()) ?? throw new InvalidOperationException(Strings.Get("Flow_EntryChanged"));
        var id = target.EntryId;
        if (target.Kind == ActionReferenceKind.Reminder)
        {
            Main(owner)!.EditReferencedReminder(owner, id, repairSettings ? reference : null);
            return;
        }

        void Apply(ActionLibraryDocument edited)
        {
            if (!ReferenceEquals(doc, catalog())) throw new InvalidOperationException(Strings.Get("Flow_EntryChanged"));
            save(edited);
        }

        var app = System.Windows.Application.Current as App;
        Window editor;
        switch (target.Kind)
        {
            case ActionReferenceKind.Panel:
                editor = new ActionPanelWindow(doc, locationId: id, look: app?.PanelAppearance, save: Apply);
                break;
            case ActionReferenceKind.Startup:
                editor = new ActionStartupWindow(doc, selectedId: id, save: Apply);
                break;
            case ActionReferenceKind.Hotkey:
                editor = new ActionHotkeysWindow(doc, hotkeyError, selectedId: id, save: Apply);
                break;
            case ActionReferenceKind.Gesture:
                editor = new ActionGesturesWindow(doc, app?.GestureEditorEnvironment, selectedId: id, commit: Apply);
                break;
            case ActionReferenceKind.Tray:
            case ActionReferenceKind.LibraryAction:
                var action = app?.CreateActionEditor(doc, (d, _) => Apply(d), id, null, staged)
                    ?? new ActionLibraryWindow(doc, (d, _) => Apply(d), _ => { }, hotkeyError, id, reminders: reminders, staged: staged);
                if (target.Kind == ActionReferenceKind.Tray) action.ActionEditorTabs.SelectedItem = action.EntryPointsTab;
                editor = action;
                break;
            default:
                if (target.SourceActionId != null)
                {
                    var template = doc.Templates.Single(t => t.Definition.Id == target.SourceActionId);
                    editor = app?.CreateTemplateManager(doc, Apply, template.Key)
                        ?? new TemplateManagerWindow(doc, template.Key, save: Apply, reminders: reminders, hotkeyError: hotkeyError);
                }
                else
                {
                    var programs = new PublicSubprogramsWindow(doc, reminders, save: Apply);
                    programs.PublicList.SelectedItem = programs.Document.PublicSubprograms.Single(s => s.Id == target.SourceSubprogramId);
                    editor = programs;
                }
                break;
        }
        editor.Owner = owner;
        editor.ShowActivated = owner.ShowActivated;
        if (repairSettings && reference.Parameters.Length > 0 && editor.FindName("TemplateSettings") is TemplateSettingsEditor settings)
            editor.Loaded += (_, _) => settings.OfferParameterReset(reference.Parameters, doc);
        editor.ShowDialog();
    }
}
