using System.Collections.Generic;
using Clockwork.Core;
using Xunit;

public class MouseFeatureSwitchTests
{
    [Fact]
    public void Panel_is_on_by_default()
    {
        // 默认必须是开：热键一直有默认值，把既有用户升级成「关」会让天天在用的功能凭空消失。
        Assert.True(new AppSettings().PanelEnabled);
        Assert.True(RootConfig.Default().Settings.PanelEnabled);
    }

    [Fact]
    public void Gestures_are_on_by_default()
        => Assert.True(new AppSettings().GesturesEnabled);

    [Theory]
    [InlineData(true, true, true)]
    [InlineData(true, false, false)]    // 面板开着但没勾中键长按：热键还能用，钩子不装
    [InlineData(false, true, false)]    // 面板关了：中键长按那一勾说什么都不算
    [InlineData(false, false, false)]
    public void Middle_press_hook_needs_both_the_master_switch_and_the_checkbox(bool panelOn, bool middlePress, bool expected)
    {
        var s = new AppSettings { PanelEnabled = panelOn, PanelMiddleLongPress = middlePress };
        Assert.Equal(expected, LongPressGate.ShouldWatch(s.PanelEnabled, s.PanelMiddleLongPress));
    }
}
