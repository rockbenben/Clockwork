using Clockwork.Core;

namespace Clockwork.Tests.Core;

public class ActionSourceSearchTests
{
    [Theory]
    [InlineData("aaaaa", "aa", true, "0,2")]
    [InlineData("aAa", "a", true, "0,2")]
    [InlineData("aAa", "a", false, "0,1,2")]
    [InlineData("😀foo😀FOO", "foo", false, "2,7")]
    [InlineData("x.*y.*", ".*", true, "1,4")]
    [InlineData("a\r\na\r\n", "a\r\n", true, "0,3")]
    [InlineData("text", "", true, "")]
    [InlineData("", "text", true, "")]
    public void Matches_are_literal_nonoverlapping_and_use_utf16_positions(string text, string query, bool matchCase, string positions)
        => Assert.Equal(positions, string.Join(',', ActionSourceSearch.Matches(text, query, matchCase)));

    [Theory]
    [InlineData(0, 0, false, 2)] [InlineData(2, 3, false, 9)] [InlineData(9, 3, false, 2)]
    [InlineData(0, 0, true, 9)] [InlineData(9, 3, true, 2)] [InlineData(2, 3, true, 9)]
    [InlineData(4, 0, false, 9)] [InlineData(4, 0, true, 2)]
    public void Navigation_uses_the_selection_and_wraps_in_both_directions(int start, int length, bool previous, int expected)
        => Assert.Equal(expected, ActionSourceSearch.Next([2, 9], start, length, 3, previous));

    [Fact]
    public void Empty_results_do_not_produce_a_selection() => Assert.Equal(-1, ActionSourceSearch.Next([], 0, 0, 1, false));

    [Theory]
    [InlineData("aaa", "a", "aa", true, "aaaaaa", 3)]
    [InlineData("Banana", "AN", "", false, "Ba", 2)]
    [InlineData("$= value", "$=", "{raw}", true, "{raw} value", 1)]
    [InlineData("unchanged", "missing", "new", true, "unchanged", 0)]
    [InlineData("unchanged", "", "new", true, "unchanged", 0)]
    public void Replace_all_uses_one_original_match_set_and_does_not_evaluate_replacement_text(string text, string query, string replacement, bool matchCase, string expected, int count)
    {
        var result = ActionSourceSearch.ReplaceAll(text, query, replacement, matchCase); Assert.Equal(expected, result.Text); Assert.Equal(count, result.Count);
    }
}
