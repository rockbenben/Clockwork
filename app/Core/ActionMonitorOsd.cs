namespace Clockwork.Core;

public sealed record ActionMonitorOsdItem(ActionMonitorDevice Device, double? Brightness, string Error);
public sealed record ActionMonitorOsdRequest(IReadOnlyList<ActionMonitorOsdItem> Items, ActionMonitorDevice Placement);

public sealed class ActionMonitorOsdIdle(Func<long> clock)
{
    private long _last = clock();
    public void Touch() => _last = clock();
    public bool Elapsed(bool paused)
    {
        long now = clock();
        if (paused || now < _last) { _last = now; return false; }
        return now - _last >= 2000;
    }
}

public static class ActionMonitorOsd
{
    public static double Write(string id, double percentage, Func<IActionMonitorSource> source, Func<bool> cancelled)
    {
        var result = ActionMonitor.Execute(new("set", "specified", id, percentage, 5, false), source, cancelled);
        using var table = (System.Data.DataTable)result.Outputs["results"];
        if (!result.Success) throw new InvalidOperationException(result.Error);
        return (double)result.Outputs["brightness"];
    }
}
