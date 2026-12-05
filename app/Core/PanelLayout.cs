namespace Clockwork.Core;

// The current panel uses one category comparison and one top/bottom split rule.
public static class PanelLayout
{
    public static bool SameCategory(string? a, string? b)
        => string.Equals(Category(a), Category(b), StringComparison.OrdinalIgnoreCase);

    public static string Category(string? tab) => (tab ?? "").Trim();

    internal static string SingleLineLabel(string label)
        => string.Join(" ", label.Split(['\r', '\n', '\v', '\f', '\u0085', '\u2028', '\u2029'], StringSplitOptions.RemoveEmptyEntries));

    public static (List<T> Top, List<T> Bottom) SplitBands<T>(IReadOnlyList<T>? items, int topRows, int columns)
    {
        var all = items ?? (IReadOnlyList<T>)Array.Empty<T>();
        int cut = PanelMetrics.ClampRows(topRows) * PanelMetrics.ClampColumns(columns);
        return (all.Take(cut).ToList(), all.Skip(cut).ToList());
    }
}
