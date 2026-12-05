using Clockwork.Core;
using Xunit;

public class KeyNamesTests
{
    [Theory]
    [InlineData("Insert", 0x2D)]
    [InlineData("insert", 0x2D)]
    [InlineData("Escape", 0x1B)]
    [InlineData("esc", 0x1B)]
    [InlineData("F1", 0x70)]
    [InlineData("F12", 0x7B)]
    [InlineData("A", 0x41)]
    [InlineData("Enter", 0x0D)]
    public void Key_names_map_to_their_virtual_key_codes(string name, int want)
        => Assert.Equal(want, KeyNames.ToVk(name));

    [Fact]
    public void An_unknown_key_name_maps_to_nothing_rather_than_guessing()
    {
        Assert.Null(KeyNames.ToVk("NotAKey"));
        Assert.Null(KeyNames.ToVk(""));
        Assert.Null(KeyNames.ToVk(null));
    }

    [Fact]
    public void A_comma_separated_key_list_parses_and_reports_the_bad_ones()
    {
        var (ok, bad) = KeyNames.ParseList("Insert, Escape ,F1");
        Assert.Equal(3, ok.Count);
        Assert.Empty(bad);

        var (ok2, bad2) = KeyNames.ParseList("Insert, Nope, AlsoNope");
        Assert.Single(ok2);
        Assert.Equal(new[] { "Nope", "AlsoNope" }, bad2);
    }

    [Fact]
    public void A_pressed_key_comes_back_as_a_name_a_user_can_type_into_a_condition()
        => Assert.Equal("Escape", KeyNames.ToName(0x1B));
}
