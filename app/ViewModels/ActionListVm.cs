using Clockwork.Core;
using Clockwork.I18n;

namespace Clockwork.ViewModels;

internal enum ActionListView { Overview, All, Entry, FlowCalls, Unbound }

internal sealed record ActionEntryFilter(string Name, ActionListView View, ActionReferenceKind? Kind = null, string? GroupId = null)
{
    public string Label => GroupId == null ? Name : Strings.Get("Settings_Panel") + " · " + Name;
}

internal sealed record ActionPanelGroupLink(ActionEntryFilter Filter, int Count)
{
    public string Label => Strings.Lf("ActionList_PanelCount", Filter.Name, Count);
}

public sealed class ActionRow : ObservableObject
{
    private readonly Action<bool> _tray;
    private bool _inTray;
    internal ActionRow(ActionDefinition action, bool inTray, Action<bool> tray) { Action = action; _inTray = inTray; _tray = tray; }
    public ActionDefinition Action { get; }
    public string Name => Action.Name;
    public string Description => Action.Description.Trim();
    public bool HasDescription => Description.Length > 0;
    public PanelIconSpec Icon => PanelIcon.Resolve(Action);
    public bool IsWorkflow => Action.Content is ActionProgram;
    public IReadOnlyList<string> StepPreviewLines => Action.Content is ActionProgram program
        ? ActionModules.PreviewLines(program)
        : [];
    public string KindLabel => KindName(Action.Content);
    internal static string KindName(ActionContent content) => Strings.Get(content switch {
        BuiltinActionCall => "Builtin_Title", ActionTemplateCall => "TplMgr_Title",
        UrlOperation => "Kind_url", OpenFileOperation => "Action_OpenFile", OpenFolderOperation => "Action_OpenFolder",
        BasicOperation basic => basic.LabelKey, StartProgramOperation => "Kind_app", ScriptOperation => "Script_Title", _ => "Flow_Title" });
    public string Summary => Action.Content switch {
        UrlOperation url => url.Url, StartProgramOperation launch => (launch.Target + " " + launch.Arguments).Trim(), LaunchOperation launch => launch.Target,
        ActionProgram program => Strings.Lf("TplMgr_Detail", ActionReferenceIndex.Steps(program.Steps).Count()), _ => KindLabel };
    internal IReadOnlyList<ActionEntryFilter> Entries { get; init; } = [];
    internal bool BoundBasic => Entries.Count > 0 && Action.Content is UrlOperation or LaunchOperation or BasicOperation;
    internal bool ListedElsewhere => Entries.Count > 0 && Entries.All(entry =>
        entry.Kind is ActionReferenceKind.Panel or ActionReferenceKind.Startup or ActionReferenceKind.Reminder);
    internal bool CalledWithoutEntry { get; init; }
    public string Usage => CalledWithoutEntry ? Strings.Get("ActionList_FlowCalls") : string.Join(" · ", Entries.Select(entry => entry.Label));
    public bool InTray { get => _inTray; set { if (value != _inTray) _tray(value); OnPropertyChanged(); } }
    internal void SetTray(bool value) { _inTray = value; OnPropertyChanged(nameof(InTray)); }
}

public sealed class ActionListVm(Func<ActionLibraryDocument> catalog, Action<ActionLibraryDocument> save, Action<string> report,
    Func<IReadOnlyList<Reminder>> reminders)
{
    private ActionLibraryDocument? _observed;
    private HashSet<string> _reminderIds = [];
    private readonly List<ActionRow> _allRows = [];
    private string _query = "";
    internal IReadOnlyList<ActionEntryFilter> EntryFilters { get; private set; } = [];
    internal ActionEntryFilter? EntryFilter { get; private set; }
    internal bool ShowingOverview => _query.Length == 0 && EntryFilter?.View == ActionListView.Overview;
    internal int PanelActionCount { get; private set; }
    internal IReadOnlyList<ActionPanelGroupLink> PanelGroupLinks { get; private set; } = [];
    internal int FlowCallCount { get; private set; }
    internal ActionEntryFilter? FlowCallFilter { get; private set; }
    internal int TotalCount => _allRows.Count;
    internal IReadOnlyList<ActionRow> AllRows => _allRows;
    internal Action? Changed { get; set; }
    public bool HasChanges => !ReferenceEquals(_observed, catalog())
        || !_reminderIds.SetEquals(SharedReminders().Select(r => r.LibraryAction!.ActionId));
    public IReadOnlyList<ActionRow> Rows { get; private set; } = [];
    public int SelectedIndex { get; set; } = -1;
    public ActionRow? Selected => SelectedIndex >= 0 && SelectedIndex < Rows.Count ? Rows[SelectedIndex] : null;
    public void Refresh(string? selected = null)
    {
        var document = catalog();
        _observed = document;
        var sharedReminders = SharedReminders().ToArray();
        _reminderIds = sharedReminders.Select(r => r.LibraryAction!.ActionId).ToHashSet(StringComparer.Ordinal);
        var references = ActionReferenceIndex.EntriesOnly(document, sharedReminders);
        var panel = new ActionEntryFilter(Strings.Get("Settings_Panel"), ActionListView.Entry, ActionReferenceKind.Panel);
        var groups = document.PanelGroups.ToDictionary(g => g.Id, g => new ActionEntryFilter(
            ActionPanelLayout.PanelScopeLabel(document, g) + " · " + g.Name,
            ActionListView.Entry, ActionReferenceKind.Panel, g.Id), StringComparer.Ordinal);
        var defaultGroup = new ActionEntryFilter(Strings.Get("Flow_DefaultPanelGroup"), ActionListView.Entry, ActionReferenceKind.Panel, "");
        var entries = new Dictionary<ActionReferenceKind, ActionEntryFilter>
        {
            [ActionReferenceKind.Startup] = new(Strings.Get("Tab_Launch"), ActionListView.Entry, ActionReferenceKind.Startup),
            [ActionReferenceKind.Reminder] = new(Strings.Get("Tab_Reminder"), ActionListView.Entry, ActionReferenceKind.Reminder),
            [ActionReferenceKind.Gesture] = new(Strings.Get("Flow_GestureRules"), ActionListView.Entry, ActionReferenceKind.Gesture),
            [ActionReferenceKind.Hotkey] = new(Strings.Get("Flow_ActionHotkeys"), ActionListView.Entry, ActionReferenceKind.Hotkey),
            [ActionReferenceKind.Tray] = new(Strings.Get("ActionList_Tray"), ActionListView.Entry, ActionReferenceKind.Tray),
        };
        var locations = document.PanelLocations.ToDictionary(location => location.Id,
            location => groups.GetValueOrDefault(location.GroupId, defaultGroup), StringComparer.Ordinal);
        var callTargets = ActionReferenceIndex.DirectFlowCallTargets(document);
        callTargets.RemoveWhere(id => references.ForEntries(id).Count > 0);
        FlowCallCount = callTargets.Count;
        FlowCallFilter = FlowCallCount > 0 ? new(Strings.Get("ActionList_FlowCalls"), ActionListView.FlowCalls) : null;
        var all = new ActionEntryFilter(Strings.Get("ActionList_AllActions"), ActionListView.All);
        EntryFilters = [all, new(Strings.Get("ActionList_Overview"), ActionListView.Overview), panel, .. groups.Values,
            .. (locations.ContainsValue(defaultGroup) ? new[] { defaultGroup } : []), .. entries.Values,
            .. (FlowCallFilter is { } callFilter ? new[] { callFilter } : []),
            new(Strings.Get("ActionList_Unbound"), ActionListView.Unbound)];
        EntryFilter = EntryFilters.FirstOrDefault(filter => filter.Kind == EntryFilter?.Kind && filter.GroupId == EntryFilter?.GroupId
            && filter.View == EntryFilter?.View) ?? all;

        _allRows.Clear();
        foreach (var action in document.Actions) {
            var snapshot = ConfigStore.DeepClone(action);
            var usage = references.ForEntries(action.Id)
                .Select(reference => reference.Kind == ActionReferenceKind.Panel ? locations[reference.Location] : entries[reference.Kind])
                .Distinct().ToArray();
            ActionRow? row = null;
            row = new(snapshot, usage.Any(entry => entry.Kind == ActionReferenceKind.Tray), value => {
                if (Edit(snapshot.Id, draft => {
                    draft.TrayActions.RemoveAll(id => id == snapshot.Id);
                    if (value) draft.TrayActions.Add(snapshot.Id);
                    return true;
                })) row!.SetTray(value);
            }) { Entries = usage, CalledWithoutEntry = callTargets.Contains(action.Id) };
            _allRows.Add(row);
        }
        var panelRows = _allRows.Where(row => row.Entries.Any(entry => entry.Kind == ActionReferenceKind.Panel)).ToArray();
        PanelActionCount = panelRows.Length;
        var panelGroups = panelRows.SelectMany(row => row.Entries.Where(entry => entry.Kind == ActionReferenceKind.Panel)).ToLookup(entry => entry);
        PanelGroupLinks = EntryFilters.Where(panelGroups.Contains).Select(filter => new ActionPanelGroupLink(filter, panelGroups[filter].Count())).ToArray();
        ApplyFilter(selected);
    }

    private IEnumerable<Reminder> SharedReminders() => reminders().Where(r => r.LibraryAction is { Snapshot: null });

    internal void Filter(string query, ActionEntryFilter filter)
    {
        _query = query.Trim();
        EntryFilter = filter;
        ApplyFilter();
    }

    private void ApplyFilter(string? selected = null)
    {
        selected ??= Selected?.Action.Id;
        var filter = EntryFilter!;
        var visible = _allRows.Where(row =>
            (!ShowingOverview || (!row.BoundBasic && !row.ListedElsewhere && !row.CalledWithoutEntry))
            && (filter.View != ActionListView.FlowCalls || row.CalledWithoutEntry)
            && (filter.View != ActionListView.Unbound || row.Entries.Count == 0)
            && (filter.Kind == null || row.Entries.Any(entry => entry.Kind == filter.Kind
                && (filter.GroupId == null || entry.GroupId == filter.GroupId)))
            && (row.Name.Contains(_query, StringComparison.CurrentCultureIgnoreCase)
                || row.Action.Description.Contains(_query, StringComparison.CurrentCultureIgnoreCase))).ToList();
        if (!Rows.SequenceEqual(visible)) Rows = visible;
        SelectedIndex = visible.FindIndex(row => row.Action.Id == selected);
        Changed?.Invoke();
    }

    private bool Edit(string id, Func<ActionLibraryDocument, bool> edit, string? selection = null)
    {
        try {
            var current = catalog(); var draft = ConfigStore.DeepClone(current);
            if (draft.Actions.All(a => a.Id != id)) throw new InvalidOperationException(Strings.Get("Flow_EntryChanged"));
            if (!edit(draft)) { Refresh(id); return false; }
            if (!ReferenceEquals(current, catalog())) throw new InvalidOperationException(Strings.Get("Flow_EntryChanged"));
            save(draft); Refresh(selection ?? id); return true;
        } catch (Exception error) { report(error.Message); Refresh(id); return false; }
    }
    public void Duplicate()
    {
        if (Selected is not { } row) return;
        string id = Guid.NewGuid().ToString();
        Edit(row.Action.Id, draft => { int index = draft.Actions.FindIndex(a => a.Id == row.Action.Id); var action = ActionDefinitions.Fresh(draft.Actions[index]);
            action.Id = id; action.Name += Strings.Get("Dup_Suffix"); draft.Actions.Insert(index + 1, action); return true; }, id);
    }
    public void Delete(Func<ActionDefinition, IReadOnlyList<ActionReference>, bool> confirm)
    {
        if (Selected is not { } row) return;
        Edit(row.Action.Id, draft => {
            var action = draft.Resolve(row.Action.Id); var references = new ActionReferenceIndex(draft, reminders()).ForAction(action.Id);
            if (references.Any(r => r.Confidence == ActionReferenceConfidence.Confirmed && !r.Indirect && r.SourceActionId != action.Id)) {
                confirm(action, references); return false;
            }
            if (!confirm(action, references)) return false;
            if (new ActionReferenceIndex(draft, reminders()).ForAction(action.Id)
                .Any(r => r.Confidence == ActionReferenceConfidence.Confirmed && !r.Indirect && r.SourceActionId != action.Id))
                throw new InvalidOperationException(Strings.Get("Flow_EntryChanged"));
            draft.Actions.Remove(action); return true;
        });
    }
    public void Move(int offset)
    {
        if (SelectedIndex + offset >= 0 && SelectedIndex + offset < Rows.Count) MoveTo(SelectedIndex, SelectedIndex + offset);
    }
    public void MoveTo(int from, int to)
    {
        if (from < 0 || to < 0 || from >= Rows.Count || to >= Rows.Count || from == to) return;
        string id = Rows[from].Action.Id, destination = Rows[to].Action.Id;
        Edit(id, draft => { int index = draft.Actions.FindIndex(a => a.Id == destination); if (index < 0) throw new InvalidOperationException(Strings.Get("Flow_EntryChanged"));
            var action = draft.Resolve(id); draft.Actions.Remove(action); draft.Actions.Insert(index, action); return true; });
    }
    public ActionDefinition? Compose(IEnumerable<string> selected, bool useSelectionOrder = false)
    {
        try { return ActionDefinitions.Combine(catalog(), selected, useSelectionOrder); } catch (Exception error) { report(error.Message); return null; }
    }
}
