using System.IO;
using Clockwork.Core;
using Clockwork.Engine;

namespace Clockwork.Tests.Engine;

public class ActionSmartOpenHostTests
{
    [Fact]
    public void Production_factories_do_not_reach_the_desktop_or_registry_in_test_hosts()
    {
        Assert.Throws<InvalidOperationException>(() => ActionSmartOpenHost.Create());
        Assert.Throws<InvalidOperationException>(() => RegJump.Jump(@"HKEY_CURRENT_USER\Software", () => false));
    }
    [Theory] [InlineData(QuickOpenKind.Url, "https://example.com")]
    [InlineData(QuickOpenKind.Path, @"C:\folder\example.txt")]
    [InlineData(QuickOpenKind.Magnet, "magnet:?xt=urn:btih:abc")]
    public void Ordinary_targets_use_the_common_runner_without_commands_or_registry_access(QuickOpenKind kind, string value)
    {
        ActionRunProcessRequest? captured = null;
        var host = new ActionSmartOpenHost((request, _) => { captured = request; return Task.FromResult(new ActionModuleResult(true, new())); }, (_, _) => Assert.Fail("must not use registry"));
        host.Open(new(new(kind, value), false), () => false); Assert.NotNull(captured); Assert.Equal(value, captured.Path); Assert.Equal("", captured.Arguments); Assert.Equal("0", captured.WorkingDirectory); Assert.False(captured.Interactive); Assert.Empty(captured.Outputs); Assert.False(captured.RunAs);
    }
    [Fact]
    public void Registry_targets_require_interaction_at_the_native_boundary_and_do_not_use_the_ordinary_runner()
    {
        int calls = 0; var host = new ActionSmartOpenHost((_, _) => throw new Exception("must not launch"), (value, _) => { Assert.Equal(@"HKEY_CURRENT_USER\Software", value); calls++; });
        var target = new QuickOpenTarget(QuickOpenKind.Registry, @"HKEY_CURRENT_USER\Software");
        Assert.Throws<InvalidOperationException>(() => host.Open(new(target, false), () => false)); Assert.Equal(0, calls);
        host.Open(new(target), () => false); Assert.Equal(1, calls);
    }
    [Theory] [InlineData(QuickOpenKind.Path, "relative.txt")] [InlineData(QuickOpenKind.Registry, @"HKCU\Software")]
    [InlineData(QuickOpenKind.Url, "javascript:alert(1)")] [InlineData(QuickOpenKind.Magnet, "magnet:?")]
    [InlineData((QuickOpenKind)99, "https://example.com")]
    public void Invalid_direct_requests_cannot_reach_either_backend(QuickOpenKind kind, string value)
    {
        var host = new ActionSmartOpenHost((_, _) => throw new Exception("must not launch"), (_, _) => Assert.Fail("must not write"));
        Assert.Throws<InvalidDataException>(() => host.Open(new(new(kind, value)), () => false));
    }
    [Fact]
    public void A_common_runner_failure_is_not_reported_as_a_successful_open()
    {
        var host = new ActionSmartOpenHost((_, _) => Task.FromResult(new ActionModuleResult(false, new(), "access denied")), (_, _) => Assert.Fail("must not write"));
        Assert.Equal("access denied", Assert.Throws<InvalidOperationException>(() => host.Open(new(new(QuickOpenKind.Url, "https://example.com")), () => false)).Message);
    }
    [Fact]
    public void Registry_navigation_orders_close_write_start_and_cancellation_between_phases_is_observed()
    {
        const string key = @"HKEY_CURRENT_USER\Software\Example"; var events = new List<string>();
        RegJump.Navigate(key, _ => { events.Add("close"); return true; }, value => { Assert.Equal(key, value); events.Add("write"); }, _ => events.Add("start"), () => false);
        Assert.Equal(new[] { "close", "write", "start" }, events); events.Clear(); bool cancelled = false;
        Assert.Throws<OperationCanceledException>(() => RegJump.Navigate(key, _ => true, _ => { events.Add("write"); cancelled = true; }, _ => events.Add("start"), () => cancelled)); Assert.Equal(new[] { "write" }, events);
    }
    [Fact]
    public void Busy_registry_editor_is_not_overwritten_and_only_requests_activation_once_without_claiming_foreground_success()
    {
        int starts = 0;
        Assert.Throws<InvalidOperationException>(() => RegJump.Navigate(@"HKEY_CURRENT_USER\Software", _ => false, _ => Assert.Fail("must not overwrite LastKey"), _ => starts++, () => false)); Assert.Equal(1, starts);
    }
    [Fact]
    public void Registry_close_and_write_failures_do_not_fall_back_to_a_new_launch_or_a_fake_cold_start()
    {
        const string key = @"HKEY_CURRENT_USER\Software"; int writes = 0, starts = 0;
        Assert.Throws<IOException>(() => RegJump.Navigate(key, _ => throw new IOException("query failed"), _ => writes++, _ => starts++, () => false)); Assert.Equal(0, writes); Assert.Equal(0, starts);
        Assert.Throws<UnauthorizedAccessException>(() => RegJump.Navigate(key, _ => true, _ => throw new UnauthorizedAccessException("write denied"), _ => starts++, () => false)); Assert.Equal(0, starts);
        Assert.Throws<OperationCanceledException>(() => RegJump.Navigate(key, _ => { writes++; return true; }, _ => writes++, _ => starts++, () => true)); Assert.Equal(0, writes); Assert.Equal(0, starts);
    }
}
