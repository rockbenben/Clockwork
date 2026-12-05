using System.IO;
using Clockwork.Core;
using Clockwork.Engine;

namespace Clockwork.Tests.Engine;

public class ActionStartupImportTests
{
    private static ActionDefinition Action() => new() { Name = "native item", Content = new StartProgramOperation { Target = @"C:\Apps\sample.exe", Arguments = "--raw \"a b\"" } };
    [Theory] [InlineData("StartupFolder")] [InlineData("Registry")]
    public void Native_windows_entries_project_directly_to_new_program_definitions(string type)
    {
        string command = type == "StartupFolder" ? @"C:\Startup\sample.lnk" : "\"C:\\Apps\\sample.exe\" --raw \"a b\"";
        var result = ActionStartupImport.Definition(new() { Name = "native item", Type = type, Command = command });
        var program = Assert.IsType<StartProgramOperation>(result.Content); Assert.Equal(type == "StartupFolder" ? command : @"C:\Apps\sample.exe", program.Target);
        Assert.Equal(type == "StartupFolder" ? "" : "--raw \"a b\"", program.Arguments);
    }
    [Fact]
    public void Readonly_and_task_entries_are_rejected_before_a_definition_can_be_saved()
    {
        Assert.Throws<InvalidOperationException>(() => ActionStartupImport.Definition(new() { Type = "ScheduledTask", Command = "ignored" }));
        Assert.Throws<InvalidOperationException>(() => ActionStartupImport.Definition(new() { Type = "Registry", CanToggle = false, Command = "ignored" }));
    }
    [Fact]
    public void A_private_startup_body_is_persisted_before_the_original_is_disabled()
    {
        var original = new ActionLibraryDocument(); var stored = original; var snapshots = new List<ActionLibraryDocument>();
        var result = ActionStartupImport.TakeOver(original, Action(), draft => { draft.Validate(); stored = ConfigStore.DeepClone(draft); snapshots.Add(stored); }, () => {
            Assert.Empty(stored.Actions);
            var entry = Assert.Single(stored.StartupTriggers);
            Assert.True(entry.Enabled);
            Assert.IsType<StartProgramOperation>(entry.Snapshot!.Content);
            return "Ok";
        });
        Assert.NotNull(result.TriggerId); Assert.Empty(result.Error); Assert.Single(snapshots); Assert.Empty(original.Actions); Assert.Equal(2000, stored.StartupTriggers[0].DelayMs);
    }
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Equivalent_disabled_entry_is_reenabled_with_its_original_body_and_parameters(bool shared)
    {
        var action = Action();
        var original = new ActionLibraryDocument { Actions = shared ? [action] : [], StartupTriggers = [new() {
            ActionId = shared ? action.Id : "", Snapshot = shared ? null : action, DelayMs = 31, InputParameter = "keep" }] };
        var stored = original; var result = ActionStartupImport.TakeOver(original, Action(), draft => stored = draft, () => "Ok");
        Assert.Equal(original.StartupTriggers[0].Id, result.TriggerId);
        Assert.Equal(original.Actions.Count, stored.Actions.Count);
        var entry = Assert.Single(stored.StartupTriggers);
        Assert.Equal(action.Id, entry.Resolve(stored).Id);
        Assert.True(entry.Enabled);
        Assert.Equal(31, entry.DelayMs);
        Assert.Equal("keep", entry.InputParameter);
        Assert.False(original.StartupTriggers[0].Enabled);
    }
    [Fact]
    public void Save_failure_prevents_native_disable_and_disable_failure_restores_the_original_document()
    {
        int disables = 0; var original = new ActionLibraryDocument();
        var failed = ActionStartupImport.TakeOver(original, Action(), _ => throw new IOException("cannot save"), () => { disables++; return "Ok"; }); Assert.Null(failed.TriggerId); Assert.Equal(0, disables); Assert.Empty(original.Actions);
        var stored = original; int saves = 0;
        failed = ActionStartupImport.TakeOver(original, Action(), draft => { stored = draft; saves++; }, () => "NeedsAdmin");
        Assert.Null(failed.TriggerId); Assert.Equal("NeedsAdmin", failed.Error); Assert.Equal(2, saves); Assert.Empty(stored.StartupTriggers); Assert.Empty(stored.Actions);
    }
    [Fact]
    public void Rollback_failure_reports_both_errors_and_does_not_claim_the_persisted_reference_was_removed()
    {
        int saves = 0; var stored = new ActionLibraryDocument();
        var result = ActionStartupImport.TakeOver(stored, Action(), draft => { if (++saves == 2) throw new IOException("rollback denied"); stored = draft; }, () => throw new IOException("disable denied"));
        Assert.Null(result.TriggerId); Assert.Contains("disable denied", result.Error); Assert.Contains("rollback denied", result.Error);
        Assert.NotNull(Assert.Single(stored.StartupTriggers).Snapshot); Assert.Empty(stored.Actions);
    }
}
