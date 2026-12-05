namespace Clockwork.Core;

// 手势让路的裁决与计时。判据是纯函数、计时器是纯状态机：钩子链堵住时，
// 我们唯一还能替用户做的选择是「先别抢右键」。这只影响右键手势，
// 中键唤面板不在范围内（面板是核心功能，孤立的中键抬起也比右键廉价得多）。
public enum GestureYieldChange
{
    None,
    Entered,
    Renewed,
    Exited,
    ForcedExit,
}

public static class GestureYieldRules
{
    public const long DefaultDurationMs = 4000;
    public const long MaxDurationMs = 30_000;
    public const int HealDeferredThreshold = 2;

    /// <summary>
    /// 「我们自己那一半」的预算 = 系统摘钩预算的百分之多少。
    ///
    /// 为什么要有这一格、为什么不是 100%：让路能缩短的**只有我们自己的活**（让路期间右键那条路
    /// 整段不走，见 MouseHook.CallbackCore 里的让路分支），链里等别人的那段时间它一点都动不了。
    /// 所以判据里必须有一格量「我们自己吃了多少」，否则「让路有没有用」只能靠猜。
    ///
    /// 为什么是 60% 而不是 100%：100% 那条线是**死亡线**——回调越过它，Windows 已经把钩子静默
    /// 摘掉了，那时让路救不了钩子（它已经不在链上），也拦不住右键（事件根本到不了我们）。
    /// 60% 说的是「还活着、但已经很挤」：这时候让路才真的能缩短回调、把钩子从死亡线上拉回来。
    ///
    /// **它不是 Windows 的另一个阈**——那一头是 LowLevelHooksTimeout，这里只是我们自己的策略线。
    /// </summary>
    public const int OursBudgetPercent = 60;

    /// <summary>「我们自己那一半」的预算（毫秒）。预算未知（≤0）时给 0，意思是「不按这一格判」。</summary>
    public static int OursBudgetMs(int hookBudgetMs)
        => hookBudgetMs > 0 ? (int)((long)hookBudgetMs * OursBudgetPercent / 100) : 0;

    /// <summary>
    /// 此刻该不该进入/续期让路。
    /// </summary>
    /// <param name="stranded">还有泵线程卡在链上（HookWatch 的 stranded 计数）。</param>
    /// <param name="healDeferred">自愈被连续推迟过几次。连续两次说明链堵不是一瞬。</param>
    /// <param name="callbackWindowMaxMs">本采样窗口内回调总时长的峰值（读后清零，见 MouseHook.TakeCongestionPeaks）。</param>
    /// <param name="oursWindowMaxMs">本采样窗口内**我们自己那一半**的峰值（总时长减去 CallNextHookEx）。
    ///   让路能缩短的只有它，所以它是唯一一条「让路能救回来」的触发。</param>
    /// <param name="replayWindowMaxMs">本采样窗口内补发注入的峰值。</param>
    /// <param name="thresholdMs">系统的 LowLevelHooksTimeout；回调总时长达到它就已经越过摘钩预算。</param>
    public static bool ShouldTrigger(bool stranded, int healDeferred, int callbackWindowMaxMs,
                                     int oursWindowMaxMs, int replayWindowMaxMs, int thresholdMs)
        => stranded
           || healDeferred >= HealDeferredThreshold
           // 预防性：我们自己吃了太多预算 → 让路把这条路整段跳过，回调短下来，钩子活过这一波。
           || (thresholdMs > 0 && oursWindowMaxMs >= OursBudgetMs(thresholdMs))
           // 链堵到越过摘钩预算：让路这时候救不了钩子，但能替用户保住这一次右键（别把按下吞掉）。
           || (thresholdMs > 0 && callbackWindowMaxMs >= thresholdMs)
           // 补发注入慢到离谱：那是输入链整体堵了的旁证（注入早就不在回调里了，见 MouseHook._replayMaxMs）。
           || (thresholdMs > 0 && replayWindowMaxMs >= thresholdMs);
}

/// <summary>
/// 「让路中」的计时器：进入默认 4 秒，判据仍成立就续期，但从**首次进入**起最多 30 秒。
/// 超过 30 秒强制解除——宁可重新抢一次右键，也不让降级状态永久挂着没人发现。
/// </summary>
public sealed class GestureYield
{
    public bool Active { get; private set; }
    public long SinceMs { get; private set; }
    public long UntilMs { get; private set; }

    /// <summary>
    /// 「在判据消失之前不要再自动让路」——用户点过「立即恢复手势」，或者 30 秒上限解除过。
    ///
    /// **它属于这里，不属于协调器**：换钩子、自愈重装这些钩子生命周期的事件
    /// 不该把用户那句话作废掉（用户要的是「链还堵着，但别再让路」），
    /// 而这件事的判据本来就只在这里。
    /// </summary>
    public bool Suppressed { get; private set; }

    /// <summary>压住下一次自动进入，直到判据自己消失。</summary>
    public void Suppress() => Suppressed = true;

    public GestureYieldChange Tick(long nowMs, bool trigger)
    {
        if (Active)
        {
            if (nowMs - SinceMs >= GestureYieldRules.MaxDurationMs)
            {
                Active = false;
                // **30 秒强制解除是一次真正的恢复，不是下一拍又进**：判据消失之前不再自动让路。
                Suppressed = true;
                return GestureYieldChange.ForcedExit;
            }
            if (trigger)
            {
                UntilMs = Math.Min(SinceMs + GestureYieldRules.MaxDurationMs,
                                   nowMs + GestureYieldRules.DefaultDurationMs);
                return GestureYieldChange.Renewed;
            }
            if (nowMs >= UntilMs)
            {
                Active = false;
                return GestureYieldChange.Exited;
            }
            return GestureYieldChange.None;
        }

        // **判据消失，压制就作废**：用户那句「先别再让路」只压到判据真的没了为止。
        if (!trigger)
        {
            Suppressed = false;
            return GestureYieldChange.None;
        }
        // **压着就不进**：用户点过「立即恢复手势」，或 30 秒上限解除过。
        // 这一档必须在「换钩子 / 自愈重装」之后照样成立——
        // 那些事件与用户的意思无关，却会让让路重新开始，用户按的那个按钮就等于没按过。
        if (Suppressed) return GestureYieldChange.None;
        Active = true;
        SinceMs = nowMs;
        UntilMs = nowMs + GestureYieldRules.DefaultDurationMs;
        return GestureYieldChange.Entered;
    }

    /// <summary>立即解除（用户点「立即恢复手势」/钩子被拆）。返回这次是否真的从让路中退出。</summary>
    public bool End()
    {
        if (!Active) return false;
        Active = false;
        return true;
    }
}
