using System.Diagnostics;

namespace Clockwork.Core;

public static class ActionDelay
{
    public static async Task<bool> WaitAsync(long milliseconds, Func<bool> cancelled)
    {
        var timer = Stopwatch.StartNew();
        while (!cancelled())
        {
            long remaining = milliseconds - timer.ElapsedMilliseconds;
            if (remaining <= 0) return true;
            await Task.Delay((int)Math.Min(50, remaining)).ConfigureAwait(false);
        }
        return false;
    }
}
