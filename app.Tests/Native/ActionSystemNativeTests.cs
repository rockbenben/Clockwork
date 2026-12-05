using System.ComponentModel;
using Clockwork.Core;
using Clockwork.Native;

namespace Clockwork.Tests.Native;

public class ActionSystemNativeTests
{
    private sealed class Platform : IActionSystemPlatform
    {
        public readonly List<string> Calls = [];
        public void ToggleDesktop() => Calls.Add("desktop"); public void Lock() => Calls.Add("lock"); public void MonitorOff() => Calls.Add("monitor");
        public void Suspend(bool hibernate) => Calls.Add(hibernate ? "hibernate" : "sleep");
        public long RecycleItems() { Calls.Add("query"); return 3; } public void EmptyRecycle() => Calls.Add("recycle");
        public void SetNotifications(bool enabled) => Calls.Add(enabled ? "notificationsOn" : "notificationsOff");
    }
    private static Task<ActionModuleResult> Success(ActionRunProcessRequest request, Func<bool> cancelled) => Task.FromResult(new ActionModuleResult(true, new() { ["exitCode"] = 0L }));
    [Fact]
    public void Production_factory_is_guarded_in_tests() => Assert.Throws<InvalidOperationException>(() => ActionSystemNative.Create(() => false));
    [Theory] [InlineData("showDesktop", "desktop")] [InlineData("lockScreen", "lock")] [InlineData("monitorOff", "monitor")]
    [InlineData("sleep", "sleep")] [InlineData("hibernate", "hibernate")] [InlineData("emptyRecycleBin", "recycle")]
    [InlineData("notificationsOn", "notificationsOn")] [InlineData("notificationsOff", "notificationsOff")]
    public void Platform_operations_do_not_launch_a_command_shell_or_an_unsafe_fallback(string operation, string expected)
    {
        var platform = new Platform(); using var source = new ActionSystemNative(platform, (_, _) => throw new Exception("must not launch"), () => false);
        source.Execute(operation); Assert.Equal(new[] { expected }, platform.Calls);
    }
    [Theory] [InlineData("signOut", "/l")] [InlineData("restart", "/r /t 0")] [InlineData("shutdown", "/s /t 0")]
    public void Power_operations_use_the_resolved_system_executable_without_forcing_apps_closed_and_check_utility_exit(string operation, string arguments)
    {
        ActionRunProcessRequest? captured = null; var platform = new Platform();
        using var source = new ActionSystemNative(platform, (request, cancelled) => { captured = request; return Success(request, cancelled); }, () => false);
        source.Execute(operation); Assert.NotNull(captured); Assert.Equal(System.IO.Path.Combine(Environment.SystemDirectory, "shutdown.exe"), captured.Path);
        Assert.Equal(arguments, captured.Arguments); Assert.Equal("0", captured.WorkingDirectory); Assert.Equal("1", captured.WindowStyle);
        Assert.False(captured.RunAs); Assert.False(captured.Interactive); Assert.Equal(new[] { "exitCode" }, captured.Outputs); Assert.True(captured.AwaitExit); Assert.Empty(platform.Calls);
    }
    [Theory] [InlineData(false)] [InlineData(true)]
    public void Launch_failure_and_nonzero_utility_exit_are_system_failures(bool launchFailed)
    {
        using var source = new ActionSystemNative(new Platform(), (_, _) => Task.FromResult(new ActionModuleResult(!launchFailed, new() { ["exitCode"] = 7L }, launchFailed ? "denied" : null)), () => false);
        var error = Assert.Throws<InvalidOperationException>(() => source.Execute("restart")); Assert.Contains(launchFailed ? "denied" : "7", error.Message);
    }
    [Fact]
    public void No_exit_receipt_is_not_reported_as_success()
    {
        using var source = new ActionSystemNative(new Platform(), (_, _) => Task.FromResult(new ActionModuleResult(true, new())), () => false);
        Assert.Throws<InvalidOperationException>(() => source.Execute("shutdown"));
    }
    [Fact]
    public void Cancel_dispose_and_invalid_operations_cannot_reach_the_platform()
    {
        bool cancelled = true; var platform = new Platform(); var source = new ActionSystemNative(platform, Success, () => cancelled);
        Assert.Throws<OperationCanceledException>(() => source.Execute("lockScreen")); cancelled = false;
        Assert.Throws<System.IO.InvalidDataException>(() => source.Execute("unexpected")); Assert.Equal(3, source.RecycleItems()); source.Dispose();
        Assert.Throws<ObjectDisposedException>(() => source.Execute("lockScreen")); Assert.Throws<ObjectDisposedException>(() => source.RecycleItems()); Assert.Equal(new[] { "query" }, platform.Calls);
    }
    [Fact]
    public void Native_hresult_and_boolean_failures_are_checked_including_missing_win32_error()
    {
        ActionSystemNative.HResult(0); ActionSystemNative.Win32Result(true, 5);
        Assert.Throws<UnauthorizedAccessException>(() => ActionSystemNative.HResult(unchecked((int)0x80070005)));
        Assert.ThrowsAny<Exception>(() => ActionSystemNative.HResult(1)); Assert.Throws<Win32Exception>(() => ActionSystemNative.Win32Result(false, 5)); Assert.Throws<InvalidOperationException>(() => ActionSystemNative.Win32Result(false, 0));
    }
}
