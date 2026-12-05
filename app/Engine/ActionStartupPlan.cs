using Clockwork.Core;
using Clockwork.I18n;

namespace Clockwork.Engine;

public sealed record ActionStartupBootOptions(int DelaySeconds, bool WaitForReady);

// Freeze before the manual confirmation so its names, order and bodies belong to the same invocation.
public sealed class ActionStartupPlan
{
    private readonly ActionLibraryDocument _document;
    private readonly List<ActionStartupTrigger> _entries;
    public IReadOnlyList<string> Names => _entries.Select(entry => entry.Resolve(_document).Name).ToList();

    public ActionStartupPlan(ActionLibraryDocument document)
    {
        _document = ConfigStore.DeepClone(document);
        _document.Validate(validateContent: false);
        _entries = _document.StartupTriggers.Where(entry => entry.Enabled).ToList();
    }

    public async Task<ActionStartupResult> RunAsync(
        Func<ActionStartupTrigger, ActionDefinition, ActionLibraryDocument, RunBudget, Task<ActionFlowResult>> run,
        Func<int, Task<bool>> wait, Func<bool> cancelled, Func<DateTime>? now = null,
        ActionStartupBootOptions? boot = null, Func<Task<ReadyResult>>? ready = null)
    {
        now ??= () => DateTime.Now;
        var budget = new RunBudget();
        var lines = new List<string>();
        int total = 0, failed = 0;
        bool stopped = false;
        string? note = null;
        if (boot != null && !cancelled()) {
            if (boot.WaitForReady) {
                var state = await (ready?.Invoke() ?? throw new InvalidOperationException(Strings.Get("Flow_OpUnavailable"))).ConfigureAwait(false);
                note = Strings.Lf("Log_ReadyGate", (state.WaitedMs / 1000.0).ToString("F1"), state.Shell, state.Net) + (state.Ready ? "" : Strings.Get("Log_ReadyTimeout"));
            }
            int delay = StepHelpers.ClampStartupDelay(boot.DelaySeconds);
            if (delay > 0 && !cancelled()) {
                string text = Strings.Lf("Log_BootDelay", delay); note = note == null ? text : note + "；" + text;
                if (!await wait(delay * 1000).ConfigureAwait(false)) stopped = true;
            }
        }
        foreach (var entry in _entries)
        {
            if (stopped || cancelled()) { stopped = true; break; }
            if (entry.TimeRule is { } timing && !timing.Matches(now())) continue;
            if (!budget.TryConsume()) break;
            if (entry.DelayMs > 0 && !await wait(entry.DelayMs).ConfigureAwait(false)) { stopped = true; break; }
            if (cancelled()) { stopped = true; break; }
            var action = entry.Resolve(_document);
            ActionFlowResult result;
            try { result = await run(entry, action, _document, budget).ConfigureAwait(false); }
            catch (Exception ex)
            {
                result = new(false, false, new Dictionary<string, object>(),
                    [new(action.Id, "action", false, ex.Message, ActionId: action.Id)]);
            }
            total++;
            if (!result.Completed && !result.Cancelled) failed++;
            var mark = result.Cancelled ? "⏹" : result.Completed ? "✓" : "⚠ " + (result.Failure?.Error ?? Strings.Get("Input_Invalid"));
            lines.Add($"[{now():HH:mm:ss}] {action.Name}  {mark}");
            if (!result.Cancelled && !cancelled() && entry.AfterDelayMs > 0 && !await wait(entry.AfterDelayMs).ConfigureAwait(false)) { stopped = true; break; }
            if (budget.Exhausted) break;
        }
        stopped |= cancelled();
        if (budget.Exhausted) lines.Add($"[{now():HH:mm:ss}] ⚠ " + Strings.Lf("Log_BudgetHit", RunBudget.MaxRunSteps));
        else if (stopped) lines.Add($"[{now():HH:mm:ss}] ⏹ " + Strings.Get("Log_Stopped"));
        return new(new(total, failed, stopped || budget.Exhausted, budget.Exhausted), lines, note);
    }

}
