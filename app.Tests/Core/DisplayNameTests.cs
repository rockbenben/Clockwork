using Clockwork.Core;
using Xunit;

public class DisplayNameTests
{
    [Theory]
    // 用户给的原例：开始菜单里的快捷方式
    [InlineData(@"C:\Users\Administrator\AppData\Roaming\Microsoft\Windows\Start Menu\Programs\repo-radar.lnk", "repo-radar")]
    [InlineData(@"C:\Windows\System32\notepad.exe", "notepad")]
    [InlineData(@"D:\Work\report.docx", "report")]
    [InlineData("notepad.exe", "notepad")]              // 裸程序名
    [InlineData("notepad", "notepad")]                  // 连扩展名都没有
    [InlineData(@"D:\Work", "Work")]                    // 打开文件夹
    [InlineData(@"D:\Work\", "Work")]                   // 尾部分隔符不该让叶子变成空串
    [InlineData(@"D:\Work\deploy.ps1", "deploy")]
    [InlineData(@"C:\x\report.2024.docx", "report.2024")]   // 只脱最后一节扩展名
    public void A_path_shows_its_leaf(string target, string want)
        => Assert.Equal(want, LaunchTarget.DisplayName(target));

    [Theory]
    [InlineData("https://github.com/rockbenben")]
    [InlineData("mailto:someone@example.com")]
    [InlineData("ms-settings:display")]
    [InlineData("steam://run/440")]
    public void A_url_stays_whole(string url)
        => Assert.Equal(url, LaunchTarget.DisplayName(url));

    [Theory]
    [InlineData(@"D:\", @"D:\")]            // 盘根：没有叶子可取（也验证盘符没被当成协议）
    [InlineData(".gitignore", ".gitignore")] // 整个名字都是「扩展名」
    public void Degenerate_paths_still_say_something(string target, string want)
        => Assert.Equal(want, LaunchTarget.DisplayName(target));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void Nothing_in_nothing_out(string? target)
        => Assert.Equal("", LaunchTarget.DisplayName(target));

    [Theory]
    [InlineData("\"C:\\Program Files\\App\\app.exe\"", "app")]
    [InlineData("%WINDIR%\\notepad.exe", "notepad")]
    public void It_normalizes_first(string target, string want)
        => Assert.Equal(want, LaunchTarget.DisplayName(target));
}
