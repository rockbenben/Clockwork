using Clockwork.Core;
using Clockwork.Native;
using Xunit;

public class BrowserSourceStepsTests
{
    [Fact]
    public void A_bare_host_gets_https()
    {
        Assert.True(BrowserUrlReader.Normalize("newzone.top/blog.html", out var u));
        Assert.Equal("https://newzone.top/blog.html", u);
    }

    [Fact]
    public void Localhost_gets_http()
    {
        Assert.True(BrowserUrlReader.Normalize("localhost:8080/posts/a.html", out var u));
        Assert.Equal("http://localhost:8080/posts/a.html", u);
    }

    [Theory]
    [InlineData("chrome://settings")]
    [InlineData("edge://extensions")]
    [InlineData("about:blank")]
    [InlineData("chrome-error://chromewebdata/")]
    public void Browsers_own_pages_are_not_addresses(string raw)
    {
        Assert.False(BrowserUrlReader.Normalize(raw, out var u));
        Assert.Equal("", u);
    }

    [Fact]
    public void A_full_address_passes_through_untouched()
    {
        Assert.True(BrowserUrlReader.Normalize("http://newzone.top/", out var u));
        Assert.Equal("http://newzone.top/", u);
    }
}
