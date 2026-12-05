namespace Clockwork.Core;

// 每个闸只允许自己的首个进入者清除旧序列停止信号，避免并发进入者抹掉在途停止。
// 常驻动作与启动队列分开计数；动作实例的取消独立保存在 ActionRuntime，不依赖此可复用信号。
public sealed class RunGate
{
    // 计数与清除必须原子完成，否则第二个进入者会先于第一次 Clear 观察到旧停止信号。
    private readonly object _gate = new();
    private int _active;

    // 「有没有东西在跑」发生变化。主窗口的急停按钮据此显示/隐藏——它只在真有东西在跑时出现，
    // 于是「出现」本身就是状态、「消失」就是停到了。Begin/End 来自后台线程，订阅方自己切回 UI 线程。
    public event Action? ActiveChanged;

    // 进入一路运行。首个并发运行(0→1)才清空急停信号；期间再进入的运行不清空，尊重在途急停。
    public void Begin()
    {
        lock (_gate) { if (++_active == 1) StopSignal.Clear(); }
        ActiveChanged?.Invoke();   // 广播在锁外：订阅方要切 UI 线程，持锁调用等着死锁
    }

    // 退出一路运行。
    public void End()
    {
        lock (_gate) { _active--; }
        ActiveChanged?.Invoke();
    }

    public int Active { get { lock (_gate) return _active; } }
}
