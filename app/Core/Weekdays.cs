using Clockwork.I18n;

namespace Clockwork.Core;

public static class Weekdays
{
    public static int IsoDayOfWeek(DateTime value)
    {
        int day = (int)value.DayOfWeek;
        return day == 0 ? 7 : day;
    }

    // Only consecutive runs of at least three days become ranges; use each locale's separators.
    public static string Label(IEnumerable<int>? days)
    {
        var d = (days ?? Enumerable.Empty<int>()).ToList();
        if (d.Count == 0 || d.Count == 7) return Strings.Get("Days_EveryDay");
        var on = d.Where(x => x >= 1 && x <= 7).OrderBy(x => x).ToList();
        if (on.Count == 0) return Strings.Get("Days_EveryDay");
        // 首尾都在、且中间无空档 = 一段连续的星期，才配得上区间。
        // 周日与周一在 1..7 里是两端而非相邻，这种环绕的两天照旧逐日列——
        // 「周一–周日」会把「只勾了周日和周一」说成「每天」，那是撒谎。
        bool contiguous = on.Count >= 3 && on.Last() - on.First() + 1 == on.Count;
        if (contiguous)
            return Strings.Get("Day_" + on.First()) + Strings.Get("Days_RangeSep") + Strings.Get("Day_" + on.Last());
        var sep = Strings.Get("Days_Sep");
        return string.Join(sep, on.Select(x => Strings.Get("Day_" + x)));
    }
}
