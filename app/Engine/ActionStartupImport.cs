using Clockwork.Core;
using Clockwork.I18n;

namespace Clockwork.Engine;

internal static class ActionStartupImport
{
    internal static ActionDefinition Definition(SystemStartupItem item)
    {
        if (!item.CanToggle || item.Type is not ("StartupFolder" or "Registry")) throw new InvalidOperationException(Strings.Get("Warn_TakeoverUnsupported"));
        var parsed = item.Type == "StartupFolder" ? new LaunchTarget.CommandLine(item.Command, "") : LaunchTarget.ParseCommandLineProbing(item.Command);
        var content = new StartProgramOperation { Target = parsed.Target, Arguments = parsed.Arguments };
        ActionLaunch.Request(content); return new() { Name = item.Name, Content = content };
    }
    internal static (string? TriggerId, string Error) TakeOver(ActionLibraryDocument current, ActionDefinition action, Action<ActionLibraryDocument> save, Func<string> disable)
    {
        var before = ConfigStore.DeepClone(current); var draft = ConfigStore.DeepClone(current);
        var content = (StartProgramOperation)action.Content;
        var existing = draft.StartupTriggers.FirstOrDefault(entry => entry.Resolve(draft).Content is StartProgramOperation program
            && program.Target.Equals(content.Target, StringComparison.OrdinalIgnoreCase) && program.Arguments == content.Arguments && program.WorkingDirectory.Equals(content.WorkingDirectory, StringComparison.OrdinalIgnoreCase));
        if (existing == null) { existing = new() { Snapshot = action, Enabled = true, DelayMs = 2000 }; draft.StartupTriggers.Add(existing); }
        else existing.Enabled = true;
        try { save(draft); } catch (Exception error) { return (null, Strings.Get("Warn_TakeoverSaveFailed") + " " + error.Message); }
        string failure;
        try { failure = disable(); } catch (Exception error) { failure = error.Message; }
        if (failure == "Ok") return (existing.Id, "");
        try { save(before); } catch (Exception rollback) { failure = Strings.Get("Warn_TakeoverRollback") + " " + failure + "\n" + rollback.Message; }
        return (null, failure);
    }
}
