using System.Threading;

namespace Clockwork.Core;

// 启动队列及共享原生帮助器的可复用停止信号。动作实例另由 ActionRuntime 定向取消，
// 避免批量停止豁免或新调用被进程级的旧信号覆盖。
public static class StopSignal
{
    private static readonly ManualResetEventSlim _evt = new(false);

    public static void Request() => _evt.Set();
    public static void Clear() => _evt.Reset();
    public static bool IsRequested => _evt.IsSet;

    // 有意不暴露底层 WaitHandle：一旦有人等内核句柄、另一些人读 IsSet，Set/Reset 的非原子性就能留下
    // 「句柄置位、IsSet 为假」的永久分歧（见 RunCancel.InterruptibleSleep 的说明）。本信号只有
    // IsRequested 一个读法。动作运行时另持有自己的取消信号，由 RunOrchestrator.RequestStop 统一取消。

    // 可中断延时：等 ms 毫秒；期间置位立即返回 false（被停），睡满返回 true。
    // ms<=0：仅查当前是否已停。ms>int.MaxValue 夹到上限（Wait 上限 ~24.8 天）。
    public static bool InterruptibleSleep(long ms)
    {
        if (ms <= 0) return !IsRequested;
        if (ms > int.MaxValue) ms = int.MaxValue;
        return !_evt.Wait((int)ms);   // Wait 返回 true=被 Set → 被打断 → 返回 false
    }
}
