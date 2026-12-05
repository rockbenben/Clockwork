using System.Collections.ObjectModel;
using Clockwork.Core;
using Clockwork.I18n;

namespace Clockwork.ViewModels;

public sealed class ActionStartupRow : ObservableObject
{
    private readonly Action<bool> _enable;
    internal ActionStartupRow(ActionStartupTrigger entry, ActionDefinition action, Action<bool> enable) { Entry = entry; Action = action; _enable = enable; }
    public ActionStartupTrigger Entry { get; }
    public ActionDefinition Action { get; }
    public bool Enabled { get => Entry.Enabled; set { if (value != Entry.Enabled) _enable(value); OnPropertyChanged(); } }
    public bool CanEdit => true;
    public string Summary => Action.Name;
    public override string ToString() => string.Join(" · ", new[] { Summary, Entry.InputParameter, BeforeDelayText, AfterDelayText }
        .Where(value => !string.IsNullOrWhiteSpace(value)));
    public string KindLabel => Strings.Get(Action.Content switch {
        BasicOperation basic => basic.LabelKey, UrlOperation => "Kind_url", StartProgramOperation => "Kind_app",
        OpenFileOperation => "Action_OpenFile", OpenFolderOperation => "Action_OpenFolder",
        BuiltinActionCall => "Builtin_Title", ActionTemplateCall => "TplMgr_Title", ScriptOperation => "Script_Title", _ => "Flow_Title"
    });
    public string BeforeDelayText => Entry.DelayMs == 0 ? "" : Strings.Lf("Startup_BeforeDelayValue", Entry.DelayMs, Strings.Get("Unit_Ms"));
    public string AfterDelayText => Entry.AfterDelayMs == 0 ? "" : Strings.Lf("Startup_AfterDelayValue", Entry.AfterDelayMs, Strings.Get("Unit_Ms"));
}

public sealed class ActionStartupListVm(Func<ActionLibraryDocument> catalog, Action<ActionLibraryDocument> save, Action<string> report)
{
    private ActionLibraryDocument? _observed;
    public bool HasChanges => !ReferenceEquals(_observed, catalog());
    public ObservableCollection<ActionStartupRow> Rows { get; } = [];
    public int SelectedIndex { get; set; } = -1;
    public ActionStartupRow? Selected => SelectedIndex >= 0 && SelectedIndex < Rows.Count ? Rows[SelectedIndex] : null;
    public bool RefersToFile(string path) => ActionFileReferences.Contains(catalog(), path);
    public void Refresh(string? selected = null)
    {
        selected ??= Selected?.Entry.Id; var document = catalog(); _observed = document; Rows.Clear();
        foreach (var entry in document.StartupTriggers) {
            var snapshot = ConfigStore.DeepClone(entry); var action = snapshot.Snapshot ?? ConfigStore.DeepClone(entry.Resolve(document));
            Rows.Add(new(snapshot, action, value => {
                try {
                    var draft = ConfigStore.DeepClone(catalog()); draft.StartupTriggers.Single(item => item.Id == snapshot.Id).Enabled = value;
                    save(draft); snapshot.Enabled = value;
                } catch (Exception error) { report(error.Message); }
            }));
        }
        SelectedIndex = Rows.ToList().FindIndex(row => row.Entry.Id == selected);
    }
    private void Edit(Action<ActionLibraryDocument, string> edit, string? selection = null)
    {
        var row = Selected; if (row == null) return;
        try { var draft = ConfigStore.DeepClone(catalog()); edit(draft, row.Entry.Id); save(draft); Refresh(selection ?? row.Entry.Id); }
        catch (Exception error) { report(error.Message); }
    }
    public void Delete() => Edit((document, id) => document.StartupTriggers.RemoveAll(entry => entry.Id == id));
    public void Duplicate()
    {
        string id = Guid.NewGuid().ToString();
        Edit((document, source) =>
        {
            int index = document.StartupTriggers.FindIndex(entry => entry.Id == source);
            var clone = ConfigStore.DeepClone(document.StartupTriggers[index]);
            clone.Id = id;
            if (clone.Snapshot is { } snapshot) clone.Snapshot = ActionDefinitions.Fresh(snapshot);
            document.StartupTriggers.Insert(index + 1, clone);
        }, id);
    }
    public void Move(int offset)
    {
        if (SelectedIndex + offset < 0 || SelectedIndex + offset >= Rows.Count) return;
        Edit((document, id) => { int index = document.StartupTriggers.FindIndex(entry => entry.Id == id), next = index + offset; (document.StartupTriggers[index], document.StartupTriggers[next]) = (document.StartupTriggers[next], document.StartupTriggers[index]); });
    }
    public void MoveTo(int from, int to)
    {
        if (from < 0 || to < 0 || from >= Rows.Count || to >= Rows.Count || from == to) return;
        SelectedIndex = from; Edit((document, id) => { var entry = document.StartupTriggers.Single(item => item.Id == id); document.StartupTriggers.Remove(entry); document.StartupTriggers.Insert(to, entry); });
    }
}
