using Clockwork.Core;
using Xunit;

public class DeepCloneTests
{
    [Fact]
    public void A_site_survives_the_round_trip_with_every_field()
    {
        var site = new SiteEntry
        {
            Name = "LearnData",
            Hosts = new() { "newzone.top", "www.newzone.top", "localhost:8080" },
            SourceRoot = @"D:\Projects\LearnData\src",
            IndexFile = "index.md",
            PathRules = new() { new SitePathRule { Match = "^posts/", Replace = "_posts/" } },
        };

        var copy = Assert.Single(ConfigStore.DeepClone(new List<SiteEntry> { site }));

        Assert.Equal("LearnData", copy.Name);
        Assert.Equal(new[] { "newzone.top", "www.newzone.top", "localhost:8080" }, copy.Hosts);
        Assert.Equal(@"D:\Projects\LearnData\src", copy.SourceRoot);
        Assert.Equal("index.md", copy.IndexFile);
        var rule = Assert.Single(copy.PathRules);
        Assert.Equal("^posts/", rule.Match);
        Assert.Equal("_posts/", rule.Replace);
    }

    [Fact]
    public void An_empty_list_is_not_the_same_as_a_missing_one()
    {
        var copy = Assert.Single(ConfigStore.DeepClone(new List<SiteEntry> { new SiteEntry { Name = "x" } }));
        Assert.Empty(copy.Hosts);
        Assert.Empty(copy.PathRules);
    }
}
