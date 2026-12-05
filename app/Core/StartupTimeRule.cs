using System.Text.Json.Serialization;

namespace Clockwork.Core;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed class StartupTimeRule
{
    public List<int> Days { get; set; } = [];
    public TimeOnly? Before { get; set; }
    public TimeOnly? After { get; set; }

    internal void Validate()
    {
        if (Days == null || Days.Any(day => day is < 1 or > 7))
            throw ActionModules.Invalid("days");
    }

    internal bool Matches(DateTime now)
    {
        var time = TimeOnly.FromDateTime(now);
        int day = ((int)now.DayOfWeek + 6) % 7 + 1;
        return (Days.Count == 0 || Days.Contains(day))
            && (Before is not { } before || time < before)
            && (After is not { } after || time >= after);
    }
}
