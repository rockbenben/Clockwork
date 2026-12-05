using System.Threading;

namespace Clockwork.Core;

// Cancellation token retained by the shared native helpers. A scoped owner calls Request to wake
// its event wait; IsStopped also observes the process-wide stop signal before work begins.
public sealed class RunCancel
{
    private readonly ManualResetEventSlim _evt = new(false);

    public void Request() => _evt.Set();

    // 这一份运行是否被单独取消（不含全局急停）。
    public bool IsRequested => _evt.IsSet;

    // 本次运行是否该停：单独取消 或 全局急停。执行循环里的判断一律用它。
    public bool IsStopped => _evt.IsSet || StopSignal.IsRequested;

    // 可中断延时：等 ms 毫秒；被停则立即返回 false，睡满返回 true。
    // ms<=0：仅查当前状态。语义与 StopSignal.InterruptibleSleep 保持一致，调用点可直接替换。
    //
    // Wait only on the scoped event; owners must request it to interrupt an already-running sleep.
    public bool InterruptibleSleep(long ms)
    {
        if (IsStopped) return false;         // 进门先查：本闸已取消，或睡下之前全局急停就已置位
        if (ms <= 0) return true;
        if (ms > int.MaxValue) ms = int.MaxValue;
        return !_evt.Wait((int)ms);          // Wait 返回 true=被取消 → 被打断 → 返回 false
    }

    // Without a scoped token, the native helper uses the process-wide stop signal.
    public static bool Stopped(RunCancel? cancel) => cancel?.IsStopped ?? StopSignal.IsRequested;

    // 可中断延时的同款分发。两条路径的返回值语义一致：睡满 true、被停 false。
    public static bool Sleep(RunCancel? cancel, long ms)
        => cancel != null ? cancel.InterruptibleSleep(ms) : StopSignal.InterruptibleSleep(ms);
}
