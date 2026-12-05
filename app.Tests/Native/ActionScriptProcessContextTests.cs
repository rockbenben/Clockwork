using System.Diagnostics;
using Clockwork.Native;
using Microsoft.Win32.SafeHandles;

namespace Clockwork.Tests.Native;

public class ActionScriptProcessContextTests
{
    [Theory]
    [InlineData(4, "desktop", false, 0x2000u, 1u, true)]
    [InlineData(4, "desktop", false, 0x1000u, 1u, true)]
    [InlineData(5, "desktop", false, 0x2000u, 1u, false)]
    [InlineData(4, "other", false, 0x2000u, 1u, false)]
    [InlineData(4, "desktop", true, 0x2000u, 1u, false)]
    [InlineData(4, "desktop", false, 0x3000u, 1u, false)]
    [InlineData(4, "desktop", false, 0u, 1u, false)]
    [InlineData(4, "desktop", false, 0x2000u, 2u, false)]
    public void Eligibility_requires_the_primary_non_elevated_token_of_the_same_desktop_user_and_session(int session, string user, bool elevated, uint integrity, uint type, bool expected)
        => Assert.Equal(expected, ActionScriptProcessTokens.Eligible(new(session, user, elevated, integrity, type), 4, "desktop"));
    [Fact]
    public void Token_query_reads_the_actual_current_session_and_identity_without_changing_it()
    {
        var value = ActionScriptProcessTokens.Current(); using var process = Process.GetCurrentProcess();
        Assert.Equal(process.SessionId, value.Session); Assert.StartsWith("S-1-", value.User); Assert.Equal(1u, value.Type); Assert.True(value.Integrity > 0);
        Assert.Equal(ActionScriptProcessTokens.Eligible(value, process.SessionId, value.User), ActionScriptProcessTokens.CurrentIsOrdinary());
    }
    [Theory] [InlineData(false)] [InlineData(true)]
    public void Selected_token_is_owned_until_launch_returns_or_fails_and_never_falls_back(bool fail)
    {
        var handle = new SafeAccessTokenHandle(0); var token = new NormalProcessToken(handle, new(4, "desktop", false, 0x2000)); int current = 0, selected = 0;
        Clockwork.Engine.IActionScriptChild? Run() => ActionScriptLaunchNative.StartWithContext(new("owned.exe"), () => token,
            _ => { current++; return null; }, (_, actual) => { selected++; Assert.Same(token, actual); Assert.False(handle.IsClosed); if (fail) throw new InvalidOperationException("owned failure"); return null; });
        if (fail) Assert.Equal("owned failure", Assert.Throws<InvalidOperationException>(() => Run()).Message); else Assert.Null(Run());
        Assert.Equal(0, current); Assert.Equal(1, selected); Assert.True(handle.IsClosed);
    }
    [Fact]
    public void Ordinary_launch_keeps_the_existing_path_and_selection_errors_do_not_launch()
    {
        var info = new ProcessStartInfo("owned.exe"); int calls = 0;
        Assert.Null(ActionScriptLaunchNative.StartWithContext(info, () => null, actual => { Assert.Same(info, actual); calls++; return null; }, (_, _) => throw new Exception("wrong route")));
        Assert.Throws<InvalidOperationException>(() => ActionScriptLaunchNative.StartWithContext(info, () => throw new InvalidOperationException("query failed"), _ => { calls++; return null; }, (_, _) => { calls++; return null; }));
        Assert.Equal(1, calls);
    }
    [Theory] [InlineData(false)] [InlineData(true)]
    public void Open_uses_only_the_chosen_handler_even_if_it_fails(bool ordinary)
    {
        int current = 0, desktop = 0; var info = new ProcessStartInfo("literal target");
        Assert.Throws<InvalidOperationException>(() => ActionScriptLaunchNative.OpenWithContext(info, () => ordinary,
            actual => { Assert.Same(info, actual); current++; throw new InvalidOperationException(); },
            actual => { Assert.Same(info, actual); desktop++; throw new InvalidOperationException(); }));
        Assert.Equal(ordinary ? 1 : 0, current); Assert.Equal(ordinary ? 0 : 1, desktop);
    }
    [Theory]
    [InlineData("", "\"\"")]
    [InlineData("simple", "simple")]
    [InlineData("a b", "\"a b\"")]
    [InlineData("a\"b", "\"a\\\"b\"")]
    [InlineData("tail\\", "tail\\")]
    [InlineData("a b\\", "\"a b\\\\\"")]
    [InlineData("a\\\"b", "\"a\\\\\\\"b\"")]
    public void Native_command_quoting_preserves_crt_argument_boundaries(string value, string expected)
        => Assert.Equal(expected, ActionScriptTokenLaunch.Quote(value));
    [Fact]
    public void Native_command_refuses_shell_strings_nul_unbalanced_streams_and_the_os_length_limit()
    {
        Assert.Throws<ArgumentException>(() => ActionScriptTokenLaunch.Quote("a\0b"));
        Assert.Throws<ArgumentException>(() => ActionScriptTokenLaunch.Command(new("owned.exe") { UseShellExecute = true }));
        Assert.Throws<ArgumentException>(() => ActionScriptTokenLaunch.Command(new("owned.exe", "raw arguments")));
        Assert.Throws<ArgumentException>(() => ActionScriptTokenLaunch.Command(new("owned.exe") { RedirectStandardOutput = true }));
        var info = new ProcessStartInfo("owned.exe"); info.ArgumentList.Add(new string('a', 32767)); Assert.Throws<ArgumentException>(() => ActionScriptTokenLaunch.Command(info));
    }
}
