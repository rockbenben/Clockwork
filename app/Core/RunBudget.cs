namespace Clockwork.Core;

// 单次顶层运行（一次开机运行 / 一次组触发）的执行步数预算。
// 环引用由编辑器 DFS（FindCycle）+ 运行期重入集挡住，这里兜的是「引用 ×999 套 ×999」的有限爆炸——
// 急停能救人，但静默的失控运行本身就是缺陷。耗尽时回调一次（App 接 toast），此后 TryConsume 恒 false。
public sealed class RunBudget
{
    public const int MaxRunSteps = 5000;
    private readonly Action? _onExhausted;
    private int _left = MaxRunSteps;
    private int _exhausted;
    public bool Exhausted => Volatile.Read(ref _exhausted) != 0;

    public RunBudget(Action? onExhausted = null) => _onExhausted = onExhausted;

    public bool TryConsume()
    {
        if (Interlocked.Decrement(ref _left) >= 0) return true;
        if (Interlocked.Exchange(ref _exhausted, 1) == 0) _onExhausted?.Invoke();
        return false;
    }
}
