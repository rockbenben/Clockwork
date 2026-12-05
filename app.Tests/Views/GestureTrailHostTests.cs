using System.Collections.Concurrent;
using System.Windows;
using System.Windows.Threading;
using Clockwork.Views;

namespace Clockwork.Tests.Views;

[Collection("WPF")]
public sealed class GestureTrailHostTests(WpfHost host)
{
    [Fact]
    public async Task The_main_dispatcher_remains_responsive_while_the_overlay_dispatcher_is_blocked()
    {
        var timeout = TimeSpan.FromSeconds(15);
        var started = new TaskCompletionSource<Dispatcher>(TaskCreationOptions.RunContinuationsAsynchronously);
        var closed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var errors = new ConcurrentQueue<string>();

        using var trail = await host.Dispatcher.InvokeAsync(() => new GestureTrailHost(() =>
        {
            var window = new GestureTrailWindow(null, null) { Style = null };
            window.Closed += (_, _) => closed.TrySetResult();
            window.Dispatcher.BeginInvoke(() =>
            {
                started.TrySetResult(window.Dispatcher);
                release.Task.Wait(timeout + timeout);
            }, DispatcherPriority.Send);
            return window;
        }, error =>
        {
            errors.Enqueue(error);
            started.TrySetException(new InvalidOperationException(error));
        })).Task.WaitAsync(timeout);

        try
        {
            var overlay = await started.Task.WaitAsync(timeout);
            Assert.NotSame(host.Dispatcher, overlay);
            await host.Dispatcher.InvokeAsync(trail.Finish).Task.WaitAsync(timeout);
            Assert.True(trail.IsBusy);
            await host.Dispatcher.InvokeAsync(trail.Dispose).Task.WaitAsync(timeout);
        }
        finally { release.TrySetResult(); }

        await closed.Task.WaitAsync(timeout);
        Assert.Empty(errors);
    }
}
