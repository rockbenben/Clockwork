using TinyPinyin;

namespace Clockwork.Core;

internal static class ActionPinyin
{
    internal static bool Match(string text, string query)
    {
        var syllables = text.Select(c => PinyinHelper.IsChinese(c) ? PinyinHelper.GetPinyin(c) : c.ToString()).ToArray();
        return query.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).All(token => MatchToken(token));
        bool MatchToken(string token)
        {
            if (text.Contains(token, StringComparison.OrdinalIgnoreCase)) return true;
            // Each character can consume its literal spelling, its full syllable or its initial.
            // The dynamic program avoids enumerating all mixed-spelling combinations.
            for (int start = 0; start < syllables.Length; start++)
            {
                var positions = new HashSet<int> { 0 };
                for (int index = start; index < syllables.Length && positions.Count > 0; index++)
                {
                    var next = new HashSet<int>();
                    foreach (int position in positions)
                        foreach (string candidate in new[] { text[index].ToString(), syllables[index], syllables[index][..1] }.Distinct())
                        {
                            int count = Math.Min(candidate.Length, token.Length - position);
                            if (!candidate.AsSpan(0, count).Equals(token.AsSpan(position, count), StringComparison.OrdinalIgnoreCase)) continue;
                            if (count == token.Length - position) return true;
                            next.Add(position + count);
                        }
                    positions = next;
                }
            }
            return false;
        }
    }
}
