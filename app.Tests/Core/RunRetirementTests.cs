using System.IO;
using Clockwork.Core;
using Clockwork.Engine;
using Clockwork.Services;
using Xunit;

namespace Clockwork.Tests.Core;

public sealed class RunRetirementTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "cw-retirement-" + Guid.NewGuid().ToString("N"));
    public RunRetirementTests() => Directory.CreateDirectory(_directory);
    public void Dispose()
    {
        StopSignal.Clear();
        foreach (var path in Directory.EnumerateFiles(_directory)) File.Delete(path);
        Directory.Delete(_directory);
    }

    private RunOrchestrator Runner() => new(() => new(), () => _directory, new(() => _directory));
    private static ActionDefinition Action() => new() { Name = "old action", Content = new UrlOperation { Url = "https://example.com" } };

    [Theory]
    [InlineData(ActionEntrySource.Panel)]
    [InlineData(ActionEntrySource.Hotkey)]
    [InlineData(ActionEntrySource.CommandLine)]
    [InlineData(ActionEntrySource.Schedule)]
    [InlineData(ActionEntrySource.ReminderConfirmation)]
    [InlineData(ActionEntrySource.Preview)]
    public async Task Retired_entries_do_not_prepare_execute_or_clear_the_permanent_boundary(ActionEntrySource source)
    {
        var runner = Runner();
        runner.Retire();
        runner.Retire();
        StopSignal.Clear();
        var invocation = new ActionInvocation(source, "old-entry", Interactive: true);
        int opened = 0, prepared = 0;
        var result = await runner.RunLibraryAsync(Action(), new() { Invocation = invocation, OpenUrl = _ => opened++ }, _ =>
        {
            prepared++;
            return Task.CompletedTask;
        });
        Assert.True(runner.IsRetired);
        Assert.True(result.Cancelled);
        Assert.False(result.ShouldReportFailure);
        Assert.Equal(invocation, result.Invocation);
        Assert.Equal(0, opened);
        Assert.Equal(0, prepared);
        Assert.Empty(result.Events);
        Assert.False(runner.IsRunning);
    }

    [Fact]
    public async Task Retirement_cancels_preparation_and_the_remaining_body_without_reopening_admission()
    {
        var runner = Runner();
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Func<bool>? cancelled = null;
        var running = runner.RunLibraryAsync(Action(), new() { OpenUrl = _ => Assert.Fail("retired body ran") }, stop =>
        {
            cancelled = stop;
            entered.SetResult();
            return release.Task;
        });
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
            runner.Retire();
            Assert.True(cancelled!());
            StopSignal.Clear();
            Assert.True(cancelled());
            release.SetResult();
            var result = await running.WaitAsync(TimeSpan.FromSeconds(10));
            Assert.True(result.Cancelled);
            Assert.False(runner.IsRunning);
        }
        finally { release.TrySetResult(); }
    }

    [Fact]
    public async Task Retired_startup_entries_do_not_create_hosts_wait_for_ready_or_show_confirmation()
    {
        var action = Action();
        var document = new ActionLibraryDocument { Actions = [action], StartupTriggers = [new() { ActionId = action.Id, Enabled = true }] };
        var runner = Runner();
        runner.CreateLibraryHost = (_, _) => throw new InvalidOperationException("old startup host created");
        runner.ActionCatalog = () => throw new InvalidOperationException("old startup catalog read");
        runner.Retire();
        StopSignal.Clear();
        var result = await runner.RunStartupActionsAsync(new(document), true, 0, new(600, true));
        Assert.True(result.Summary.Stopped);
        Assert.Equal(0, result.Summary.Total);
        Assert.Empty(result.LogLines);
        runner.RunLaunchAsync(false);
        runner.RunLaunchAsync(true);
        Assert.False(runner.IsRunning);
    }

    [Fact]
    public async Task A_queued_reminder_does_not_build_a_host_or_deliver_a_retired_event()
    {
        var action = Action();
        var document = new ActionLibraryDocument { Actions = [action] };
        var reminder = new Reminder { LibraryAction = new() { ActionId = action.Id } };
        var plan = new ActionReminderPlan(reminder, document);
        var runner = Runner();
        runner.CreateLibraryHost = (_, _) => throw new InvalidOperationException("retired reminder host created");
        int saves = 0;
        var scheduler = new ReminderScheduler(() => new() { Reminders = [reminder] }, () => _directory,
            () => saves++, new(() => _directory), runner);
        runner.Retire();
        StopSignal.Clear();
        var result = await scheduler.RunReminderActionAsync(plan, 42, preview: false);
        Assert.True(result.Cancelled);
        Assert.False(result.ShouldReportFailure);
        Assert.Equal(ActionEntrySource.Schedule, result.Invocation!.Source);
        scheduler.FireReminderEvent("usb");
        Assert.Equal(0, saves);
        Assert.Empty(Directory.EnumerateFiles(_directory));
    }

    [Fact]
    public async Task A_fresh_session_can_run_but_cannot_reactivate_the_retired_one()
    {
        var old = Runner();
        old.Retire();
        int opened = 0;
        var host = new ActionFlowHost { OpenUrl = _ => opened++ };
        var next = Runner();
        Assert.True((await next.RunLibraryAsync(Action(), host)).Completed);
        Assert.False(StopSignal.IsRequested);
        old.Retire();
        Assert.False(StopSignal.IsRequested);
        Assert.True((await old.RunLibraryAsync(Action(), host)).Cancelled);
        Assert.Equal(1, opened);
    }

    [Fact]
    public void Retirement_during_the_tick_observer_does_not_advance_or_save_the_old_configuration()
    {
        var runner = Runner();
        var config = new RootConfig { Reminders = [new() { Message = "not delivered", Time = "00:00" }] };
        var scheduler = new ReminderScheduler(() => config, () => _directory,
            () => Assert.Fail("old configuration saved"), new(() => _directory), runner);
        scheduler.LoadState();
        scheduler.Tick += runner.Retire;
        typeof(ReminderScheduler).GetMethod("ReminderTick", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.Invoke(scheduler, []);
        Assert.True(runner.IsRetired);
        Assert.True(config.Reminders[0].Enabled);
        Assert.Empty(Directory.EnumerateFiles(_directory));
    }

    [Fact]
    public async Task Retirement_cancels_a_detached_child_and_releases_the_running_gate()
    {
        var runner = Runner();
        using var entered = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        var child = new ActionDefinition { Name = "child", Content = new ActionProgram { Steps = [ActionModules.Create("sys:getSelectedText")] } };
        var call = ActionModules.Create("sys:runAction");
        call.Inputs["actionId"].Value = child.Id;
        call.Inputs["wait"].Value = "false";
        var parent = new ActionDefinition { Name = "parent", Content = new ActionProgram { Steps = [call] } };
        try
        {
            var result = await runner.RunLibraryAsync(parent, new() { OpenUrl = _ => Assert.Fail("no external opener"),
                ReadSelectedText = (_, cancelled) =>
                {
                    entered.Set();
                    Assert.True(SpinWait.SpinUntil(() => cancelled() || release.IsSet, TimeSpan.FromSeconds(10)));
                    Assert.True(cancelled());
                    return new(true, "ignored after retirement");
                } }, document: new() { Actions = [parent, child] });
            Assert.True(result.Completed);
            Assert.True(entered.Wait(TimeSpan.FromSeconds(10)));
            Assert.True(runner.IsRunning);
            runner.Retire();
            StopSignal.Clear();
            var until = DateTime.UtcNow.AddSeconds(10);
            while (runner.IsRunning && DateTime.UtcNow < until) await Task.Delay(10);
            Assert.False(runner.IsRunning);
        }
        finally { release.Set(); }
    }
}
