using System.IO;
using Clockwork.Core;
using Clockwork.I18n;
using Clockwork.ViewModels;

namespace Clockwork.Tests.ViewModels;

public class ActionListVmTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "cw-action-list-" + Guid.NewGuid().ToString("N"));
    private readonly ActionLibrary _library;
    private readonly List<string> _errors = [];
    private int _saves;
    public ActionListVmTests()
    {
        Directory.CreateDirectory(_directory); _library = new(Path.Combine(_directory, ActionLibrary.FileName));
        var draft = _library.Draft();
        draft.Actions = [new() { Id = "a", Name = "First", Content = new UrlOperation { Url = "https://example.com/a" } },
            new() { Id = "b", Name = "Second", Content = new UrlOperation { Url = "https://example.com/b" } },
            new() { Id = "c", Name = "Third", Content = new ActionProgram() }];
        _library.Save(draft);
    }
    public void Dispose() => Directory.Delete(_directory, true);
    private ActionListVm Vm(Action<ActionLibraryDocument>? save = null, Func<IReadOnlyList<Reminder>>? reminders = null)
    {
        var vm = new ActionListVm(() => _library.ObserverSnapshot, save ?? (draft => { _library.Save(draft); _saves++; }), _errors.Add, reminders ?? (() => []));
        vm.Refresh(); vm.SelectedIndex = 0; return vm;
    }
    [Fact]
    public void Saved_observer_identity_changes_only_after_a_successful_save_and_public_drafts_remain_detached()
    {
        var observed = _library.ObserverSnapshot; Assert.Same(observed, _library.ObserverSnapshot);
        var copy = _library.Document; copy.Actions[0].Name = "not saved";
        Assert.Equal("First", observed.Actions[0].Name); Assert.Equal("First", _library.Document.Actions[0].Name);
        var invalid = _library.Draft(); invalid.Actions[0].Name = "";
        Assert.Throws<InvalidDataException>(() => _library.Save(invalid)); Assert.Same(observed, _library.ObserverSnapshot);
        _library.Save(copy); Assert.NotSame(observed, _library.ObserverSnapshot); Assert.Equal("not saved", _library.ObserverSnapshot.Actions[0].Name);
    }
    [Fact]
    public void Rows_are_detached_snapshots_and_refresh_preserves_identity_after_external_reordering()
    {
        var vm = Vm(); Assert.False(vm.HasChanges); vm.Rows[0].Action.Name = "UI copy";
        Assert.Equal("First", _library.Document.Actions[0].Name);
        var draft = _library.Draft(); draft.Actions.Reverse(); _library.Save(draft);
        Assert.True(vm.HasChanges); vm.Refresh(); Assert.Equal(2, vm.SelectedIndex); Assert.Equal("First", vm.Selected!.Name); Assert.False(vm.HasChanges);
    }
    [Fact]
    public void Tray_toggle_persists_only_an_independent_reference_and_removal_keeps_other_entries_and_the_body()
    {
        var draft = _library.Draft(); draft.HotkeyTriggers.Add(new() { ActionId = "a", Hotkey = "Ctrl+Alt+F9" });
        draft.StartupTriggers.Add(new() { ActionId = "a" }); _library.Save(draft);
        var vm = Vm(); vm.Filter("", vm.EntryFilters.Single(filter => filter.View == ActionListView.All));
        vm.Rows[0].InTray = true; Assert.Equal("a", Assert.Single(_library.Document.TrayActions));
        Assert.Contains(new ActionReferenceIndex(_library.Document).ForAction("a"), r => r.Kind == ActionReferenceKind.Tray);
        vm.Rows[0].InTray = false;
        var stored = new ActionLibrary(Path.Combine(_directory, ActionLibrary.FileName)).Document;
        Assert.Empty(stored.TrayActions); Assert.Equal(3, stored.Actions.Count); Assert.Single(stored.HotkeyTriggers); Assert.Single(stored.StartupTriggers); Assert.Equal(2, _saves);
    }
    [Fact]
    public void Failed_save_rolls_back_the_checkbox_and_reports_the_failure()
    {
        var vm = Vm(_ => throw new IOException("disk unavailable")); vm.Rows[0].InTray = true;
        Assert.Empty(_library.Document.TrayActions); Assert.False(vm.Rows[0].InTray); Assert.Equal("disk unavailable", Assert.Single(_errors));
    }
    [Fact]
    public void Stale_rows_cannot_mutate_or_run_a_different_definition()
    {
        var vm = Vm(); var stale = vm.Rows[0]; var draft = _library.Draft(); draft.Actions.RemoveAt(0); _library.Save(draft);
        stale.InTray = true; Assert.Empty(_library.Document.TrayActions); Assert.Equal(new[] { "b", "c" }, vm.Rows.Select(r => r.Action.Id));
        Assert.Equal(Strings.Get("Flow_EntryChanged"), Assert.Single(_errors)); Assert.Equal(0, _saves);
        draft = _library.Draft(); draft.Actions[0].Name = "a";
        Assert.Throws<InvalidOperationException>(() => ActionDefinitions.ResolveId(draft, "a"));
    }
    [Fact]
    public void Move_and_drag_change_definition_order_and_tray_order_without_rewriting_references()
    {
        var draft = _library.Draft(); draft.TrayActions = ["a", "c"]; _library.Save(draft);
        var vm = Vm(); vm.Filter("", vm.EntryFilters.Single(filter => filter.View == ActionListView.All)); vm.MoveTo(0, 2);
        Assert.Equal(new[] { "b", "c", "a" }, _library.Document.Actions.Select(a => a.Id));
        Assert.Equal(new[] { "c", "a" }, ActionTray.Actions(_library.Document).Select(a => a.Id)); Assert.Equal("a", vm.Selected!.Action.Id);
        vm.Move(-1); Assert.Equal(new[] { "b", "a", "c" }, _library.Document.Actions.Select(a => a.Id)); Assert.Empty(_errors);
    }
    [Fact]
    public void Duplicate_round_trips_a_nested_body_with_new_ids_and_no_copied_trigger_entries()
    {
        var outer = ActionModules.Create("sys:repeat"); outer.Inputs["count"].Value = "2";
        var inner = ActionModules.Create("sys:repeat"); inner.Inputs["count"].Value = "2";
        var url = ActionModules.Create("sys:openUrl"); url.Inputs["url"].Value = "https://example.com/leaf"; inner.Then.Add(url); outer.Then.Add(inner);
        var draft = _library.Draft(); draft.Actions[0].Content = new ActionProgram { Steps = [outer] }; draft.TrayActions.Add("a");
        draft.HotkeyTriggers.Add(new() { ActionId = "a", Hotkey = "Ctrl+Alt+F9" }); _library.Save(draft);
        var vm = Vm(); vm.Duplicate();
        Assert.Empty(_errors);
        var stored = new ActionLibrary(Path.Combine(_directory, ActionLibrary.FileName)).Document; var copy = stored.Actions[1];
        Assert.NotEqual("a", copy.Id); Assert.EndsWith(Strings.Get("Dup_Suffix"), copy.Name); Assert.Equal(copy.Id, vm.Selected!.Action.Id);
        var originalIds = ActionReferenceIndex.Steps(((ActionProgram)stored.Actions[0].Content).Steps).Select(s => s.Id).ToArray();
        var newIds = ActionReferenceIndex.Steps(((ActionProgram)copy.Content).Steps).Select(s => s.Id).ToArray(); Assert.Empty(originalIds.Intersect(newIds));
        Assert.Equal("a", Assert.Single(stored.TrayActions)); Assert.Equal("a", Assert.Single(stored.HotkeyTriggers).ActionId);
        var opened = new List<string>(); Assert.True(new ActionRuntime().Run(copy, new() { OpenUrl = opened.Add, Wait = _ => true }, stored).Completed);
        Assert.Equal(4, opened.Count); Assert.All(opened, value => Assert.Equal("https://example.com/leaf", value));
    }
    [Fact]
    public void Combining_uses_list_order_and_live_references_without_persisting_an_unreviewed_action()
    {
        var vm = Vm(); var combined = vm.Compose(["b", "a"]); Assert.NotNull(combined); Assert.Equal(0, _saves);
        var program = (ActionProgram)combined.Content; Assert.Equal(new[] { "a", "b" }, program.Steps.Select(s => s.Inputs["actionId"].Value));
        var draft = _library.Draft(); ((UrlOperation)draft.Actions[0].Content).Url = "https://example.com/changed"; draft.Actions.Add(combined); _library.Save(draft);
        var opened = new List<string>(); Assert.True(new ActionRuntime().Run(combined, new() { OpenUrl = opened.Add }, _library.Document).Completed);
        Assert.Equal(new[] { "https://example.com/changed", "https://example.com/b" }, opened); Assert.Equal(4, _library.Document.Actions.Count);
        Assert.Null(vm.Compose(["a", "removed"])); Assert.Single(_errors);
    }
    [Fact]
    public void A_new_combination_stops_at_the_first_failed_action_in_the_picked_order()
    {
        var combined = Vm().Compose(["b", "a"], useSelectionOrder: true);
        Assert.NotNull(combined);
        var attempted = new List<string>();
        var result = new ActionRuntime().Run(combined, new() { OpenUrl = url =>
        {
            attempted.Add(url);
            throw new IOException("open failed");
        } }, _library.Document);
        Assert.False(result.Completed);
        Assert.False(result.Cancelled);
        Assert.Equal("open failed", result.Failure?.Error);
        Assert.Equal(["https://example.com/b"], attempted);
    }
    [Fact]
    public void Confirming_a_picked_order_checks_the_latest_library_before_creating_the_draft()
    {
        var vm = Vm();
        var draft = _library.Draft();
        draft.Actions.RemoveAll(action => action.Id == "b");
        _library.Save(draft);
        Assert.Null(vm.Compose(["b", "a"], useSelectionOrder: true));
        Assert.Single(_errors);
        Assert.Equal(0, _saves);
    }
    [Fact]
    public void Cancelled_or_blocked_deletion_never_saves_or_cascades_references()
    {
        var vm = Vm(); int prompts = 0; vm.Delete((_, refs) => { prompts++; Assert.Empty(refs); return false; }); Assert.Equal(0, _saves);
        var draft = _library.Draft(); draft.TrayActions.Add("a"); _library.Save(draft); vm.Refresh();
        vm.Filter("", vm.EntryFilters.Single(filter => filter.Kind == ActionReferenceKind.Tray));
        vm.SelectedIndex = 0;
        vm.Delete((_, refs) => { prompts++; Assert.Contains(refs, r => r.Kind == ActionReferenceKind.Tray); return true; });
        Assert.Equal(2, prompts); Assert.Equal(0, _saves); Assert.Equal(3, _library.Document.Actions.Count); Assert.Single(_library.Document.TrayActions);
    }
    [Fact]
    public void A_save_during_confirmation_cannot_be_overwritten_or_erase_a_new_reference()
    {
        var vm = Vm();
        vm.Delete((_, _) => { var changed = _library.Draft(); changed.StartupTriggers.Add(new() { ActionId = "a" }); _library.Save(changed); return true; });
        Assert.Equal(3, _library.Document.Actions.Count); Assert.Single(_library.Document.StartupTriggers); Assert.Equal(0, _saves);
        Assert.Equal(Strings.Get("Flow_EntryChanged"), Assert.Single(_errors));
    }
    [Fact]
    public void A_task_created_during_confirmation_is_rechecked_even_when_the_library_has_not_changed()
    {
        var reminders = new List<Reminder>(); var vm = Vm(reminders: () => reminders);
        vm.Delete((_, _) => { reminders.Add(new() { LibraryAction = new() { ActionId = "a" } }); return true; });
        Assert.Equal(3, _library.Document.Actions.Count); Assert.Equal(0, _saves);
        Assert.Equal(Strings.Get("Flow_EntryChanged"), Assert.Single(_errors));
    }
    [Fact]
    public void Unreferenced_definition_deletion_requires_confirmation_and_removes_only_that_definition()
    {
        var vm = Vm(); vm.Delete((action, refs) => { Assert.Equal("a", action.Id); Assert.Empty(refs); return true; });
        Assert.Equal(new[] { "b", "c" }, _library.Document.Actions.Select(a => a.Id)); Assert.Equal(1, _saves); Assert.Empty(_errors);
    }
    [Fact]
    public void Reminder_references_block_definition_deletion()
    {
        var vm = Vm(reminders: () => [new() { Message = "Scheduled", LibraryAction = new() { ActionId = "a" } }]);
        vm.Filter("", vm.EntryFilters.Single(filter => filter.Kind == ActionReferenceKind.Reminder));
        vm.SelectedIndex = 0;
        vm.Delete((_, refs) => { Assert.Contains(refs, r => r.Kind == ActionReferenceKind.Reminder); return true; }); Assert.Equal(0, _saves);
    }
    [Fact]
    public void All_actions_is_default_and_only_overview_collapses_bound_basics()
    {
        var draft = _library.Draft();
        draft.Actions[0].Description = "Daily reference";
        draft.StartupTriggers.Add(new() { ActionId = "a", Enabled = false });
        draft.TrayActions.Add("c");
        _library.Save(draft);
        var vm = Vm();
        Assert.Equal(ActionListView.All, vm.EntryFilter!.View);
        Assert.Equal(new[] { "a", "b", "c" }, vm.Rows.Select(row => row.Action.Id));

        var overview = vm.EntryFilters.Single(filter => filter.View == ActionListView.Overview);
        vm.Filter("", overview);
        Assert.Equal(new[] { "b", "c" }, vm.Rows.Select(row => row.Action.Id));

        vm.Filter(" DAILY ", overview);
        Assert.Equal("a", Assert.Single(vm.Rows).Action.Id);
        vm.Filter("", vm.EntryFilters.Single(filter => filter.Kind == ActionReferenceKind.Startup));
        Assert.Equal(Strings.Get("Tab_Launch"), Assert.Single(vm.Rows).Usage);
        vm.Filter("", vm.EntryFilters.Single(filter => filter.View == ActionListView.Unbound));
        Assert.Equal("b", Assert.Single(vm.Rows).Action.Id);

        vm.Filter("", vm.EntryFilters.Single(filter => filter.View == ActionListView.All));
        Assert.Equal(new[] { "a", "b", "c" }, vm.Rows.Select(row => row.Action.Id));
        Assert.Equal(0, _saves);
    }

    [Fact]
    public void Overview_folds_workflows_used_only_by_startup_or_scheduled_tasks()
    {
        var draft = _library.Draft();
        draft.Resolve("a").Content = new ActionProgram();
        draft.StartupTriggers.Add(new() { ActionId = "a", Enabled = false });
        _library.Save(draft);
        var vm = Vm(reminders: () => [new() { LibraryAction = new() { ActionId = "c" } }]);
        var overview = vm.EntryFilters.Single(filter => filter.View == ActionListView.Overview);

        vm.Filter("", overview);
        Assert.Equal("b", Assert.Single(vm.Rows).Action.Id);
        vm.Filter("", vm.EntryFilters.Single(filter => filter.Kind == ActionReferenceKind.Startup));
        Assert.Equal("a", Assert.Single(vm.Rows).Action.Id);
        vm.Filter("", vm.EntryFilters.Single(filter => filter.Kind == ActionReferenceKind.Reminder));
        Assert.Equal("c", Assert.Single(vm.Rows).Action.Id);
        vm.Filter("Third", overview);
        Assert.Equal("c", Assert.Single(vm.Rows).Action.Id);

        draft.TrayActions.Add("a");
        _library.Save(draft);
        vm.Filter("", overview);
        vm.Refresh();
        Assert.Equal(ActionListView.Overview, vm.EntryFilter!.View);
        Assert.Equal(new[] { "a", "b" }, vm.Rows.Select(row => row.Action.Id));
    }

    [Fact]
    public void Visible_row_moves_use_action_ids_and_reminder_changes_refresh_the_view()
    {
        var reminders = new List<Reminder>();
        var vm = Vm(reminders: () => reminders);
        reminders.Add(new() { LibraryAction = new() { Snapshot = _library.Document.Actions[0] } });
        Assert.False(vm.HasChanges);
        reminders.Add(new() { LibraryAction = new() { ActionId = "b" } });
        Assert.True(vm.HasChanges);
        vm.Refresh();
        Assert.False(vm.HasChanges);
        Assert.Equal(new[] { "a", "b", "c" }, vm.Rows.Select(row => row.Action.Id));
        vm.Filter("", vm.EntryFilters.Single(filter => filter.View == ActionListView.Overview));
        Assert.Equal(new[] { "a", "c" }, vm.Rows.Select(row => row.Action.Id));

        vm.MoveTo(0, 1);
        Assert.Equal(new[] { "b", "c", "a" }, _library.Document.Actions.Select(action => action.Id));
        Assert.Equal("a", vm.Selected!.Action.Id);
    }

    [Fact]
    public void Overview_folds_only_confirmed_external_start_targets_without_entries()
    {
        static ActionProgramStep Call(string identifier, string operation = "StartAction")
        {
            var step = ActionModules.Create("sys:runAction");
            step.Inputs["type"].Value = operation;
            step.Inputs["actionId"].Value = identifier;
            return step;
        }

        var draft = _library.Draft();
        foreach (var id in new[] { "muted", "dynamic", "stopped" })
            draft.Actions.Add(new() { Id = id, Name = id, Content = new ActionProgram() });
        var disabled = ActionModules.Create("sys:if");
        disabled.Enabled = false;
        disabled.Inputs["condition"].Value = "true";
        disabled.Then.Add(Call("muted"));
        ((ActionProgram)draft.Resolve("c").Content).Steps =
            [Call("First"), Call("b"), Call("c"), disabled, Call("$= \"dynamic\""), Call("stopped", "StopAction")];
        draft.TrayActions.Add("b");
        _library.Save(draft);

        var vm = Vm();
        var overview = vm.EntryFilters.Single(filter => filter.View == ActionListView.Overview);
        vm.Filter("", overview);
        Assert.Equal(new[] { "c", "muted", "dynamic", "stopped" }, vm.Rows.Select(row => row.Action.Id));
        Assert.Equal(1, vm.FlowCallCount);
        vm.Filter("", vm.FlowCallFilter!);
        Assert.Equal(Strings.Get("ActionList_FlowCalls"), Assert.Single(vm.Rows).Usage);
        Assert.Equal("a", vm.Rows[0].Action.Id);
        vm.Filter("First", overview);
        Assert.Equal("a", Assert.Single(vm.Rows).Action.Id);

        vm.Filter("", vm.FlowCallFilter!);
        draft = _library.Draft();
        draft.Actions.RemoveAll(action => action.Id == "c");
        _library.Save(draft);
        vm.Refresh();
        Assert.Null(vm.FlowCallFilter);
        Assert.Equal(ActionListView.All, vm.EntryFilter!.View);
        Assert.Contains(vm.Rows, row => row.Action.Id == "a");
    }
    [Theory]
    [InlineData("duplicate")][InlineData("missing")][InlineData("null")]
    public void Malformed_tray_references_are_rejected_without_old_format_conversion(string problem)
    {
        var draft = _library.Draft(); draft.TrayActions = problem switch { "duplicate" => ["a", "a"], "missing" => ["removed"], _ => null! };
        Assert.Throws<InvalidDataException>(() => draft.Validate());
    }
}
