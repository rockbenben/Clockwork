using System.Text;

namespace Clockwork.Core;

internal static class ActionSourceSearch
{
    internal static int[] Matches(string source, string query, bool matchCase)
    {
        if (query.Length == 0) return [];
        var found = new List<int>(); int start = 0;
        var comparison = matchCase ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
        while (start <= source.Length - query.Length)
        {
            int index = source.IndexOf(query, start, comparison); if (index < 0) break;
            found.Add(index); start = index + query.Length;
        }
        return found.ToArray();
    }
    internal static int Next(int[] matches, int start, int selectionLength, int queryLength, bool previous)
    {
        if (matches.Length == 0) return -1;
        int selected = selectionLength == queryLength ? Array.BinarySearch(matches, start) : -1;
        if (selected >= 0) return matches[(selected + (previous ? matches.Length - 1 : 1)) % matches.Length];
        int index = previous ? Array.FindLastIndex(matches, position => position < start)
            : Array.FindIndex(matches, position => position >= start + selectionLength);
        return matches[index >= 0 ? index : previous ? matches.Length - 1 : 0];
    }
    internal static (string Text, int Count) ReplaceAll(string source, string query, string replacement, bool matchCase)
    {
        var matches = Matches(source, query, matchCase); if (matches.Length == 0) return (source, 0);
        var result = new StringBuilder(); int start = 0;
        foreach (int index in matches) { result.Append(source, start, index - start).Append(replacement); start = index + query.Length; }
        result.Append(source, start, source.Length - start); return (result.ToString(), matches.Length);
    }
}
