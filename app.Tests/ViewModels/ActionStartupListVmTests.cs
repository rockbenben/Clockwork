using Clockwork.Core;
using Clockwork.ViewModels;

namespace Clockwork.Tests.ViewModels;

public class ActionStartupListVmTests
{
    private static ActionLibraryDocument Sample()
    {
        var action = new ActionDefinition { Name = "shared", Content = new UrlOperation { Url = "https://example.com" } };
        return new() { Actions = [action], StartupTriggers = [new() { ActionId = action.Id, Enabled = true, DelayMs = 23, InputParameter = "raw" }],
            PanelLocations = [new() { ActionId = action.Id }], HotkeyTriggers = [new() { ActionId = action.Id, Hotkey = "Ctrl+Alt+F10" }] };
    }
    [Fact]
    public void Duplicate_creates_an_independent_reference_and_delete_never_removes_the_action_or_other_entries()
    {
        var document = Sample(); var vm = new ActionStartupListVm(() => document, draft => document = ConfigStore.DeepClone(draft), Assert.Fail); vm.Refresh(); vm.SelectedIndex = 0;
        string original = vm.Selected!.Entry.Id; vm.Duplicate();
        Assert.Equal(2, document.StartupTriggers.Count); Assert.Single(document.Actions); Assert.NotEqual(original, vm.Selected!.Entry.Id);
        Assert.Equal(document.StartupTriggers[0].ActionId, document.StartupTriggers[1].ActionId); Assert.Equal(23, vm.Selected.Entry.DelayMs); Assert.Equal("raw", vm.Selected.Entry.InputParameter);
        vm.Selected.Enabled = false; Assert.True(document.StartupTriggers[0].Enabled); Assert.False(document.StartupTriggers[1].Enabled);
        vm.Delete(); Assert.Single(document.StartupTriggers); Assert.Single(document.Actions); Assert.Single(document.PanelLocations); Assert.Single(document.HotkeyTriggers); Assert.Equal(original, document.StartupTriggers[0].Id);
    }
    [Fact]
    public void Duplicate_and_delete_keep_private_bodies_owned_by_their_entries()
    {
        var document = Sample();
        var entry = document.StartupTriggers[0];
        entry.Snapshot = ActionDefinitions.Fresh(document.Actions[0]);
        entry.ActionId = "";
        var vm = new ActionStartupListVm(() => document, draft => { draft.Validate(); document = draft; }, Assert.Fail);
        vm.Refresh();
        vm.SelectedIndex = 0;
        vm.Duplicate();

        var clone = document.StartupTriggers[1];
        Assert.NotEqual(entry.Id, clone.Id);
        Assert.NotEqual(entry.Snapshot.Id, clone.Snapshot!.Id);
        Assert.Equal(entry.DelayMs, clone.DelayMs);
        Assert.Single(document.Actions);
        vm.Delete();
        Assert.Equal(entry.Snapshot.Id, Assert.Single(document.StartupTriggers).Snapshot!.Id);
    }
    [Fact]
    public void Persistence_failure_reports_the_error_and_does_not_change_the_enabled_state_or_order()
    {
        var document = Sample(); var errors = new List<string>(); var vm = new ActionStartupListVm(() => document, _ => throw new System.IO.IOException("save denied"), errors.Add); vm.Refresh(); vm.SelectedIndex = 0;
        vm.Selected!.Enabled = false; Assert.True(vm.Selected.Enabled); Assert.True(document.StartupTriggers[0].Enabled); vm.Duplicate(); Assert.Single(document.StartupTriggers);
        Assert.Equal(new[] { "save denied", "save denied" }, errors);
    }
    [Fact]
    public void Reordering_uses_identity_and_preserves_independent_references_and_selection()
    {
        var document = Sample(); document.StartupTriggers.Add(new() { ActionId = document.Actions[0].Id }); document.StartupTriggers.Add(new() { ActionId = document.Actions[0].Id });
        var ids = document.StartupTriggers.Select(entry => entry.Id).ToArray(); var vm = new ActionStartupListVm(() => document, draft => document = draft, Assert.Fail); vm.Refresh(); vm.MoveTo(0, 2);
        Assert.Equal(new[] { ids[1], ids[2], ids[0] }, document.StartupTriggers.Select(entry => entry.Id)); Assert.Equal(2, vm.SelectedIndex);
        vm.Move(-1); Assert.Equal(new[] { ids[1], ids[0], ids[2] }, document.StartupTriggers.Select(entry => entry.Id)); Assert.Equal(ids[0], vm.Selected!.Entry.Id);
    }
    [Fact]
    public void Refresh_reads_revised_shared_actions_and_stale_rows_cannot_resurrect_deleted_triggers()
    {
        var document = Sample(); var errors = new List<string>(); var vm = new ActionStartupListVm(() => document, draft => document = draft, errors.Add); vm.Refresh(); vm.SelectedIndex = 0;
        string selected = vm.Selected!.Entry.Id; var stale = vm.Selected; document.Actions[0].Name = "edited once"; vm.Refresh(); Assert.Equal("edited once", vm.Selected!.Summary); Assert.Equal(selected, vm.Selected.Entry.Id);
        document.StartupTriggers.Clear(); stale.Enabled = false; Assert.Empty(document.StartupTriggers); Assert.Single(errors);
    }
}
