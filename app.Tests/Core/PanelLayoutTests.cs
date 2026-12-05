using Clockwork.Core;
using Xunit;

public class PanelLayoutTests
{
    [Fact]
    public void Bands_split_at_top_rows_times_columns()
    {
        var items = Enumerable.Range(1, 20).Select(i => i.ToString()).ToList();
        var (top, bottom) = PanelLayout.SplitBands(items, topRows: 3, columns: 4);
        Assert.Equal(12, top.Count);
        Assert.Equal(8, bottom.Count);
        Assert.Equal("13", bottom[0]);
    }

    [Fact]
    public void An_underfilled_top_band_leaves_the_bottom_empty()
    {
        var (top, bottom) = PanelLayout.SplitBands(new[] { "a", "b", "c" }, topRows: 3, columns: 4);
        Assert.Equal(3, top.Count);
        Assert.Empty(bottom);
    }

    [Fact]
    public void Split_handles_null_without_crashing()
    {
        var (top, bottom) = PanelLayout.SplitBands<string>(null, 3, 4);
        Assert.Empty(top);
        Assert.Empty(bottom);
    }
}
