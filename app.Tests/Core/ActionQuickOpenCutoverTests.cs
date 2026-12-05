using System.Reflection;
using Clockwork.Core;
using Clockwork.Services;

namespace Clockwork.Tests.Core;

public class ActionQuickOpenCutoverTests
{
    [Theory]
    [InlineData("  example.com/a  ", QuickOpenKind.Url, "https://example.com/a")]
    [InlineData(@"C:\example\file.txt:42:3", QuickOpenKind.Path, @"C:\example\file.txt")]
    [InlineData(@"HKCU\Software\Example", QuickOpenKind.Registry, @"HKEY_CURRENT_USER\Software\Example")]
    public void The_function_hotkey_freezes_its_target_and_runs_only_canonical_modules(string text, QuickOpenKind kind, string target)
    {
        nint foreground = 42; int samples = 0, reads = 0, opens = 0;
        var manager = new HotkeyManager(() => new(), () => 0, null!, null!, new((_, _) => true, _ => true)) {
            ActionContext = () => { samples++; return (foreground, "notepad"); }
        };
        manager.OnQuickOpen = origin => {
            foreground = 99;
            var action = new ActionDefinition { Name = "open selection", Content = ActionModules.SmartOpenSelection() };
            var result = new ActionRuntime().Run(action, new() {
                Invocation = new(ActionEntrySource.Hotkey),
                OpenUrl = _ => Assert.Fail("wrong backend"),
                ReadSelectedText = (_, _) => { Assert.Equal(42, origin); reads++; return new(true, text); },
                SmartOpen = (request, _) => { Assert.True(request.Interactive); opens++; Assert.Equal(kind, request.Target.Kind); Assert.Equal(target, request.Target.Target); }
            }, new() { Actions = [action] });
            Assert.True(result.Completed); Assert.Equal(2, result.Events.Count);
            Assert.Equal(new[] { ActionSelectedText.Key, ActionSmartOpen.Key }, result.Events.Select(e => e.Module));
        };
        var method = typeof(HotkeyManager).GetMethod("HotkeyHook", BindingFlags.NonPublic | BindingFlags.Instance)!;
        int id = (int)typeof(HotkeyManager).GetField("QuickOpenHotkeyId", BindingFlags.NonPublic | BindingFlags.Static)!.GetRawConstantValue()!;
        object[] parameters = [nint.Zero, Clockwork.Native.HotKey.WM_HOTKEY, (nint)id, nint.Zero, false];
        method.Invoke(manager, parameters);
        Assert.True((bool)parameters[4]); Assert.Equal(1, samples); Assert.Equal(1, reads); Assert.Equal(1, opens);
    }

    [Theory]
    [InlineData(false)] [InlineData(true)]
    public void Missing_or_unrecognized_selection_stops_at_the_responsible_module(bool recognizedRead)
    {
        var program = ActionModules.SmartOpenSelection();
        var action = new ActionDefinition { Name = "open", Content = program };
        var result = new ActionRuntime().Run(action, new() {
            OpenUrl = _ => Assert.Fail("unexpected URL"),
            ReadSelectedText = (_, _) => new(recognizedRead, "plain text which is not an address", "selection unavailable"),
            SmartOpen = (_, _) => Assert.Fail("must not reach a native backend")
        });
        Assert.False(result.Completed); Assert.True(result.ShouldReportFailure);
        Assert.Equal(program.Steps[recognizedRead ? 1 : 0].Id, result.Failure!.StepId);
        Assert.Equal(recognizedRead ? ActionSmartOpen.Key : ActionSelectedText.Key, result.Failure.Module);
    }

    [Fact]
    public async Task Runtime_cancellation_stops_selection_work_without_opening_or_leaving_a_live_instance()
    {
        var runtime = new ActionRuntime(); var action = new ActionDefinition { Name = "open", Content = ActionModules.SmartOpenSelection() };
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var task = runtime.RunAsync(action, new() {
            OpenUrl = _ => Assert.Fail("unexpected URL"),
            ReadSelectedText = (_, cancelled) => {
                entered.SetResult();
                Assert.True(SpinWait.SpinUntil(cancelled, TimeSpan.FromSeconds(10))); throw new OperationCanceledException();
            },
            SmartOpen = (_, _) => Assert.Fail("cancelled before open")
        });
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(10)); runtime.CancelAll();
        var result = await task.WaitAsync(TimeSpan.FromSeconds(10)); Assert.True(result.Cancelled); Assert.False(result.ShouldReportFailure); Assert.False(runtime.IsRunning);
    }
}
