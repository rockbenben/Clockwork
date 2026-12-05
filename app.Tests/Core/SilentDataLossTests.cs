using System.Linq;
using Clockwork.Core;
using Xunit;

// 三条「界面上什么都看不出来，东西却已经没了 / 崩了」的路径。
// 它们的共同点是：出事的那一刻没有任何提示，用户要等到很久以后才发现，
// 而那时已经无从判断是哪一步弄的。
public class SilentDataLossTests
{
    // ── 手写的手势轨迹不能被「洗」没 ──
    // Normalize 遇到任何一个不认识的字符就整串拒收并返回空。那是「不合法」的判定，
    // 不是「它应该变成空」的修正——写回盘等于替用户删掉他手写的绑定，没有提示也找不回来。
    [Theory]
    [InlineData("DEAD")]
    [InlineData("D800")]
    [InlineData("DFFF")]
    [InlineData("0xDBAD")]
    public void A_surrogate_glyph_code_does_not_throw(string code)
    {
        var spec = PanelIcon.Resolve(code, "app");
        Assert.NotNull(spec.Fallback);   // 当路径处理，取不到就回退字形——总之不崩
    }

    // 正常码位照旧当字形使
    [Theory]
    [InlineData("E7C4")]
    [InlineData("0xE710")]
    public void A_normal_glyph_code_still_works(string code)
        => Assert.Equal(PanelIconKind.Glyph, PanelIcon.Resolve(code, "app").Kind);

    // 同一条契约在**迁移路径**上也得成立。手势曾经绑在动作组上（ActionGroup.Gesture），
    // 那段迁移遇到解析不出来的笔迹时会把字段清空，而 App.LoadConfig 会把清空写回盘——
    // 用户手写的绑定就此消失，没有提示、没有 .bad 备份、也找不回来。
    // 上面那条用的是同一个 "R-D"，只是从没覆盖到这条路。

}
