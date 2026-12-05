using System;
using Clockwork.Core;
using Clockwork.Engine;
using Clockwork.I18n;
using Xunit;

public class QuickOpenCommandTests
{
    // The shortcut shares the action module's privacy boundary and rejects unknown text before
    // creating a native launcher; selected content must not be copied into persistent errors.
    [Fact]
    public void Unrecognized_selection_fails_before_native_admission_without_echoing_selected_content()
    {
        var ex = Assert.Throws<InvalidOperationException>(() => SystemCommands.QuickOpenText("这只是一句普通的话 nopenopenope"));
        Assert.Equal(Strings.Get("Flow_SmartUnrecognized"), ex.Message);
        Assert.DoesNotContain("nopenopenope", ex.Message);
    }

    [Fact]
    public void Empty_selection_throws_too()
        => Assert.Throws<InvalidOperationException>(() => SystemCommands.QuickOpenText("   "));

    [Fact]
    public void A_recognized_target_reaches_the_shared_guarded_host_instead_of_a_direct_shell_start()
    {
        var error = Assert.Throws<InvalidOperationException>(() => SystemCommands.QuickOpenText("https://example.com"));
        Assert.Contains("explicit test replacement", error.Message);
    }
}
