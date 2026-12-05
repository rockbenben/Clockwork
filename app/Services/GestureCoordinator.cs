using System.Windows;
using Clockwork.Core;
using Clockwork.I18n;
using Clockwork.Native;

namespace Clockwork.Services;

// 鼠标钩子与手势：中键长按/右键笔画的装、卸、自愈、重钩，笔迹覆盖窗，光标巡检与 UI 卡顿仪表。
// App 装配面板唤出、收起以及动作库派发；钩子只消费会话开始时发布的路由快照。
// OffUiThread / TrailGhosting / UiStallWatch / HookSuspects 四组按源码文本钉住的纪律
// （不在 UI 线程等安装、幽灵化先于建窗、仪表先于建窗、摘钩前抄账）全部跟着本文件走。
internal sealed class GestureCoordinator
{
    private readonly Func<RootConfig> _cfg;
    private readonly Action _saveConfig;
    private readonly AppDiagnostics _diag;

    public GestureCoordinator(Func<RootConfig> cfg, Action saveConfig, AppDiagnostics diag)
    {
        _cfg = cfg; _saveConfig = saveConfig; _diag = diag;
    }

    // App 装配的出站接线（面板窗与主窗在 BuildShell 之后才存在）。
    public Action? OnTogglePanel;
    public Action? DismissPanel;
    public Action? ShowGestureManager;
    public Func<ActionLibraryDocument?>? ActionCatalog;
    public Action<ActionGestureSelection, GestureOrigin>? RunLibraryGesture;
    private Func<string, string?, GestureMatch?> _gestureResolver = (_, _) => null;
    private ActionGestureRouter? _libraryRoutes;
    private bool _hasGestureRoutes;
    internal Func<string, string?, GestureMatch?> CaptureRoutes() => Volatile.Read(ref _gestureResolver);
    internal bool WantsGestures => _config.Settings.GesturesEnabled && _hasGestureRoutes;

    internal async Task WaitForTrailHiddenAsync(Func<bool> cancelled)
    {
        // Finish publishes an empty frame before hiding; bypassing that delay can revive the old bitmap.
        while (_trail?.IsBusy == true && !cancelled()) await Task.Delay(20);
    }

    internal void RefreshRoutes()
    {
        var document = ActionCatalog?.Invoke() ?? new();
        var library = new ActionGestureRouter(document);
        var actions = new Dictionary<string, GestureMatch>();
        GestureMatch? Resolve(string path, string? process)
        {
            if (library.Resolve(path, process) is { } selected)
            {
                if (selected.Rule.Blocked) return null;
                // Match objects are created on publication, never in the low-level hook callback.
                return actions[selected.Rule.Id];
            }
            return null;
        }
        foreach (var rule in document.GestureRules.Where(rule => !rule.Blocked))
        {
            var path = document.GestureShapes.Single(shape => shape.Id == rule.ShapeId).Path;
            var process = rule.SceneId.Length == 0 ? "" : document.Scenes.Single(scene => scene.Id == rule.SceneId).Process;
            var selection = library.Resolve(path, process)!;
            actions[rule.Id] = new(selection.Action!.Name, origin =>
                { DismissPanel?.Invoke(); RunLibraryGesture?.Invoke(selection, origin); });
        }
        _libraryRoutes = library;
        _hasGestureRoutes = library.HasRunnable;
        Volatile.Write(ref _gestureResolver, Resolve);
    }

    private static System.Windows.Threading.Dispatcher Disp => System.Windows.Application.Current.Dispatcher;
    private RootConfig _config => _cfg();
    private void WarnToast(string msg) => _diag.WarnToast(msg);
    private void AppendErrorLog(string line) => _diag.AppendErrorLog(line);

    // 退出收尾（App.ExitApp 调）。收笔也要在这里做：退出时手可能正按着，
    // 不收笔那条线会跟着桌面一直留到重启。
    //
    // 摘钩走 DisposeForExit：钩子**先离开链**（这一句在日志里从来没慢过），而那条可能永远不回来的
    // 泵线程一行都不等。顺序很重要——留着一条吞右键的钩子跟着壳进程挂在链上，比壳进程本身糟得多
    //（2026-10-06：点了退出，右键还是一路卡）。托管根也还活着：HandOff 那个闭包替系统保着 _proc。
    public void DisposeOnExit()
    {
        ApplyCursorWatch(false);
        _hookInstallToken++;
        _mouseHook?.DisposeForExit();
        _mouseHook = null;
        // 探针排在钩子**之后**收：钩子还可能再回调一次（HandOff 兜底那一路），
        // 先收探针会让那一次回调读到已 Dispose 的队列。
        _probe?.Dispose();
        _probe = null;
        CloseTrail();
    }

    private Native.MouseHook? _mouseHook;
    // 「这一下能不能接管成手势」与「起笔窗是谁家的程序」的后台探针（见 Native/HookProbe 类头：
    // 这两句要 OpenProcess，放在钩子回调里实测能卡住整条鼠标链 3~6 秒）。
    // 随钩子一起起、一起收：没装钩子时不需要它，也就没有那条后台线程。
    private Native.HookProbe? _probe;
    private int _mouseHookMs;          // 当前钩子是按哪个阈值装的：只有阈值真变了才重装（0=中键关着）
    private bool _mouseHookGesture;    // 当前钩子装没装手势那半
    // 当前那个 GestureGate 是按哪个最小笔画长度造的。GestureGate 不可变，所以换主屏 / 换分辨率
    // 之后必须整个重建——这一格就是「要不要重建」的判据（见 ApplyMouseHook 里那段）。
    private int _mouseHookMinLeg;
    // 当前中键拖拽容差（物理像素）。按主屏 DPI 换算，缩放变了要跟着重装，理由同 _mouseHookMinLeg。
    private int _mouseHookTolerance;
    // 画手势时屏幕上那条看得见的线。只在监听右键期间存在——没配手势的人不该多出一扇窗。
    private Views.GestureTrailHost? _trail;
    private bool _mouseHookFailed;     // 装失败已经报过一次：别在每次保存配置时反复弹同一条
    // 每次起一次安装就 +1，用来丢弃「已经在飞的那次」的结果（见 OnHookInstalled）。
    // 只增不减、不做回绕——它是比较相等的号，不是计数器，int 溢出要 21 亿次重装。
    private int _hookInstallToken;
    private Task<string?> _healTeardown = Task.FromResult<string?>(null);
    private Task _yieldLog = Task.CompletedTask;

    /// <summary>右键监听此刻是什么状态。手势管理器把它显示出来。</summary>
    //
    // 这个功能所有的失败模式都是**不可见**的：钩子装不上（受限令牌 / 组策略 / 安全软件拦）、
    // 装完被 Windows 静默卸掉（UI 线程占满 LowLevelHooksTimeout 就会，而且不通知任何人）、
    // 没提权因此看不到提权窗口上的输入。三件事在界面上一个字都没有，
    // 用户能看到的只有「按了没反应」——而那与「我这一笔画歪了」长得一模一样。
    // 报出来之后，「功能是不是活着」就不必再靠猜。
    public GestureWatchState GestureWatch
    {
        get
        {
            if (_mouseHookFailed) return GestureWatchState.Failed;
            if (_mouseHook == null || !_mouseHookGesture) return GestureWatchState.Off;
            if (_yield.Active) return GestureWatchState.Yielding;
            // **看心跳，不看「我们装没装」。** 这两个字段记的是当初的打算：Windows 把低级钩子
            // 静默卸掉之后它们原样不动，于是状态会在最需要说真话的那一次显示「监听中」。
            // 打开这扇窗必然刚动过鼠标，所以「几秒内没有回调」就是「它已经不在了」。
            // 「收得到抬起、从没收到按下」优先于其余判断：那时心跳是正常的（移动照收），
            // 状态会显示「监听中」，而手势永远起不了头——这正是最难查的那一种，
            // 它必须自己说出来，否则用户看到的又是一个「一切正常但没反应」。
            if (_mouseHook.RightDownSwallowed) return GestureWatchState.Blocked;
            if (_mouseHook.SinceBeatMs <= StaleBeatMs) return GestureWatchState.Live;
            // 「一次都没收到过」与「收到过、后来停了」分成两档：成因和补救完全不同，
            // 混成一句话的话，用户面对的又是一个「按了没反应」。
            return _mouseHook.EverBeat ? GestureWatchState.Stale : GestureWatchState.Deaf;
        }
    }

    // 多久没有回调就算它已经掉了。**这格是给「状态行」看的**：鼠标一动就有 WM_MOUSEMOVE，
    // 而人从动鼠标到看这一行，中间隔不了这么久，4 秒足够判「已经不在了」。
    private const long StaleBeatMs = 4000;

    // 自愈**没有**「沉默多少秒算死」这种固定阈值了：判据改成在同一个 500ms 采样区间里对齐
    // 「光标动了吗」与「钩子心跳新吗」两格信号（见 CursorWatchTick 与 HookWatch.ShouldHeal）。
    // 这一格只留对齐用的余量：活着的钩子在「区间内有移动」时心跳必然落在区间内
    //（SinceBeatMs ≤ 实测区间长度），余量只需盖住 DispatcherTimer 抖动与 TickCount64
    // 约 15.6ms 的时钟粒度。**不盖系统卡顿**——卡顿时实测区间自己就变长，界跟着长，
    // 不会把卡顿误判成死亡（HookWatchTests 里 A_long_sample_window_extends_the_freshness_bound
    // 钉着这一条）。
    //
    // 旧版在这儿放过一个 1500ms 的固定沉默阈值，配上「光标 2000ms 内动过」的活动窗，
    // 两扇窗错位，用户每次移动后停手 1.5~2 秒必被当成钩子死了。实测 clockwork.error.log，
    // 2026-09-15 一天 518 行 reinstall、silentFor 有 512 行落在 1515–2000ms 贴着阈值成簇，
    // prevEverFired 全是 yes——钩子一次都没死过。
    private const long HealBeatSkewMs = 250;

    // 两次自愈之间最短间隔。同区间对齐已经消掉了误报（停手的区间根本不检测），这条下限只是
    // 保险：真碰上「装上几秒就被 Windows 摘掉」的环境，别让循环摘装的频率高于此——
    // 每次摘装之间有个输入空窗，越频繁越可能正好压掉一次中键按下。
    // 这条上限治不了病（钩子该死还是死），只保证病发时不额外推高摘装频率。
    private const long HealMinGapMs = 3000;

    // 重装一次又哑，下一次就等多一倍，到 30 秒封顶（见 HookWatch.NextHealGap 的账）。
    // 固定 3 秒那条闸治不了这个：它只是把「17 秒重装 5 次」变成「17 秒重装 5 次」——
    // 因为 3 秒恰好就是判定死亡的节拍本身。心跳一恢复就复位，所以真掉了的钩子还是 3 秒内接回来。
    private const long HealMaxGapMs = 30_000;
    private long _healGapMs = HealMinGapMs;

    // 让路：判据在 Core.GestureYieldRules，这里只负责采样窗口、日志与 UI 通知。
    private readonly GestureYield _yield = new();
    private int _healDeferred;          // 自愈被连续推迟的次数（让路判据之一）
    // 「让路被人工/30 秒上限解除后，判据没消失之前不再自动进入」这件事住在
    // GestureYield 里（见 GestureYield.Suppress）——它是判据的一部分，
    // 而判据不该被换钩子这类生命周期事件顺手作废。
    private static readonly int HookBudgetMs = HookWatch.EffectiveHookTimeoutMs(Native.Win32.LowLevelHooksTimeoutMs());

    // 让路日志的节流：一分钟内只记第一对「进入/退出」。
    // 理由见 UpdateGestureYield 里那两行——判据抖一下就一轮，几十分钟就能写满 128KB。
    private const long YieldLogMinGapMs = 60_000;
    private long _yieldLoggedAtMs;
    private bool _yieldLoggedPair;
    public Action? OnYieldChanged;      // 托盘 tooltip / 菜单；管理器自己轮询状态行

    public bool GestureYieldActive => _yield.Active;

    /// <summary>钩子掉了就重新装上。</summary>
    //
    // **Windows 会把低级鼠标钩子静默卸掉**：回调占用超过 LowLevelHooksTimeout（默认 300ms）
    // 就会被摘，不通知任何人，而本进程这边句柄原样不动——于是「装着」这个状态一直是真的，
    // 手势却从此再也不响应，直到重启程序。这个项目里到处是为那 300ms 写的防线
    //（IconLoader 不阻塞、PathProbe 不阻塞、动作一律 post 出回调再跑），但防线不是保证：
    // 别的进程拖慢整机、调试器断下、系统卡顿都能踩到它。
    //
    // 所以补一条退路：心跳停了就重装。摘掉再装是廉价的（一次 SetWindowsHookEx），
    // 而代价是零——真没掉的时候这个判断根本不会成立。
    //
    // ponytail: 靠鼠标动才有心跳，所以「久坐不动」在心跳这一格上与「钩子死了」无法区分。
    //   现在的解法见 CursorWatchTick：只在**光标本采样区间真的动过**的区间里问心跳，
    //   停手的区间不检测——久坐不再白重装，也不需要另设一条旁路。
    private (int X, int Y) _lastCursor;
    private bool _cursorSeen;   // 采过第一次没有——第一次只定基线，见 CursorWatchTick
    // 上一个钩子的账，在摘掉它之前抄下来。**只有自愈、手动「重新挂钩」、开机后抢链首这三条路会填它**，
    // 而 ApplyMouseHook 也正是拿「它有没有值」当作「这次重装值不值得记一行」的判据。
    private string? _prevBeat, _prevRight, _prevMiddle, _prevSource;
    private long _prevSince;
    private int _prevRejected;
    // 上一个钩子装上以来，事件最长迟到了多久（见 MouseHook.UpstreamMaxMs）。与 _prevSince 一起读：
    //   死寂大 + 迟到也大 → 钩子链被排在我们前面的工具堵住了（重装治不了，只能抢链首）；
    //   死寂大 + 迟到不大 → 我们自己的钩子被系统摘了（LowLevelHooksTimeout，重装正是解药）。
    private uint _prevUpstream;
    // 上一个钩子**回调自身耗时**的峰值（见 MouseHook.CallbackMaxMs）。这一格和 _prevUpstream 是一对，
    // 回答的是两个相反的问题：
    //   upstreamMax 大 → **别人**堵了链（重装治不了）；
    //   callbackMax 接近 300 → **我们自己**正在被摘（LowLevelHooksTimeout 是回调的预算，重装只是解药）。
    //
    // 为什么非要有这一格：`hook-callback` 那行 slow 日志的阈值是 500ms，而预算是 300ms ——
    // 300~500ms 这一段正是「我们把自己搞死」的区间，却一声不响。摘掉之后 upstreamMax 还会
    // 停在最后那个小值上，看着一切正常；只有这一格会把那段历史带出来。
    private uint _prevCallbackMax;
    // 回调那段耗时的两个分量（链 vs 我们自己的注入），与上一格成对，见 MouseHook.Attribution。
    private uint _prevChainMax;
    // **回调总时长里「我们自己那一半」的峰值**（减去 CallNextHookEx 里等别人的那部分）。
    //
    // 为什么必须与 callbackMax 并排：那一格回答「离被摘还有多远」，这一格回答「**是谁**吃掉了它」。
    // ours≈0 = 慢的全在链上，是别人的钩子堵的，我们自己的路径没问题；
    // ours 大 = 是我们自己把自己搞死（该查我们的路径，而不是去关别人的软件）。
    // 这两种病在只看 callbackMax 时长得一模一样（都是「回调慢了」），而修法相反。
    private uint _prevOursMax;
    // 补发线程那三格读数（见 MouseHook.ReplayMaxMs）：注入移出回调之后接替 `injectMax=` 的正是它们。
    private int _prevReplayMax, _prevReplayQueued, _prevReplayDropped;
    // 拖拽救援被限深闸挡下的次数（见 MouseHook.RescueDragDown）：那一簇嵌套回调的最直接自证。
    private int _prevRescueSkipped;
    // 自愈那一刻**在跑的那些「会装低级鼠标钩子」的程序**（见 Core.HookSuspects）。
    //
    // 上游延迟只能证明「链被堵了」，证明不了「谁堵的」——Windows 不给枚举别人钩子的 API，
    // 唯一的旁证就是谁在场。这一格是整条诊断链的最后一环：`silentFor` 说死了多久、
    // `upstreamMax` 说是被堵还是被摘、`suspects` 说当时谁在场（一家一家关掉去试）。
    //
    // **只在摘钩那一刻采一次**，而且它证明的是「在不在场」不是「有没有罪」：
    // 在场不等于作案，名单外的工具堵了链这里一个字也不会有（理由全写在 Core.HookSuspects）。
    private string? _prevSuspects;
    // 上一次摘钩重装的时刻（TickCount64）：自愈和手动「重新挂钩」都写它。只供 HealMinGapMs 那条
    // 下限用，不参与日志。0 表示「从没摘过」——TickCount64 从开机起算不会撞到 0，拿它当哨兵安全。
    private long _lastHealAt;

    // 摘钩前抄一份中键的账，格式与右键那段对称。fired 是到点唤出次数，
    // dragEscapes 非零 = 「按住很久也不弹」其实是抖动容差把长按判成了拖拽。
    //
    // 右键与中键这两段的写法各有一份「活钩子」版与一份「上一任钩子的账」版，
    // 格式必须一模一样——抄错一处，日志就开始说另一件事，而日志是这类故障唯一的自证手段。
    // 所以格式只有这两个函数，抄写的地方一律调它们。
    private static string MiddleAccount(Native.MouseHook h)
        => MiddleAccount(h.EverMiddleDown, h.EverMiddleUp, h.MiddleFireCount, h.MiddleDragEscapeCount);

    private static string MiddleAccount(bool everDown, bool everUp, int fired, int dragEscapes)
        => "middle " + (everDown ? "down+" : "down-")
          + (everUp ? " up+" : " up-")
          + $" fired={fired} dragEscapes={dragEscapes}";

    // 右键那一格：按下与抬起分开记。合成一格（或）会把这个功能唯一能自证的信号抹掉：
    // 「收到过抬起、从没收到按下」只有一种成因——有人排在前面把按下吞了。
    private static string RightAccount(bool everDown, bool everUp)
        => (everDown ? "down+" : "down-") + (everUp ? " up+" : " up-");

    // 上一次采样的时刻（TickCount64）。量的是「本采样区间实测有多长」，
    // 与心跳年龄同一条时间轴——同区间对齐判据的一半，见 CursorWatchTick。
    private long _lastSampleAt;
    private const int CursorSampleMs = 500;
    private System.Windows.Threading.DispatcherTimer? _cursorWatch;
    private bool _cursorSamplePending;

    /// <summary>按「此刻装没装鼠标钩子」开关那个每半秒采样光标的计时器（手势与中键面板任一在听就要开）。</summary>
    //
    // 只在真的装了钩子时才跑：两样都关的人一次 GetCursorPos 都不会多花。
    private void ApplyCursorWatch(bool on)
    {
        if (on)
        {
            if (_cursorWatch != null) return;
            _cursorWatch = new System.Windows.Threading.DispatcherTimer
            { Interval = TimeSpan.FromMilliseconds(CursorSampleMs) };
            _cursorWatch.Tick += (_, _) => CursorWatchTick();
            _cursorWatch.Start();
            _lastSampleAt = 0;    // 刚开的这一轮不带上一轮的旧账
            _cursorSeen = false;  // 基线也要重新定，否则用的是上一轮关掉时的那个位置
            return;
        }
        _cursorWatch?.Stop();
        _cursorWatch = null;
    }

    // UI 线程卡顿仪表的拍长。250ms 而不是 500ms：幽灵化的阈值是 5 秒，而这里要的是
    // 「卡了多久」这个数本身——拍得越密，解卡后第一拍测出来的时长越准（误差上限就是一拍）。
    // 代价只是一次减法，比 _cursorWatch 那次 GetCursorPos 还便宜。
    private const int StallTickMs = 250;
    private System.Windows.Threading.DispatcherTimer? _stallWatch;

    /// <summary>开关 UI 线程卡顿仪表。跟着全屏笔迹窗一起开——只有那时卡顿才不只是「本程序慢」。</summary>
    //
    // **只在会摆出全屏覆盖窗的那条路上开**，与 Win32.DisableWindowGhosting 同一格理由、同一份代价观：
    // 没开手势的人一点没变。仪表本身不改任何行为，它只回答「卡了多久」，以及（配 Probe）
    // 「卡的时候在做什么」——这两格正是前两次故障事后追查时唯一缺的东西（见 Core.UiStallWatch）。
    //
    // 不用另起线程去戳 UI 线程：DispatcherTimer 在 UI 线程被卡住时**自己不会走**，
    // 所以解卡后第一拍的「实际间隔 − 名义间隔」就是卡顿时长。少一条线程、少一处竞态。
    private void ApplyStallWatch(bool on)
    {
        if (on)
        {
            if (_stallWatch != null) return;
            // 基线先定下来，否则第一次卡顿报出来的是「从开机到现在的全部 GC / 全部分配」，
            // 那串数字很大、看着很像元凶，其实跟这一次卡顿没有关系。
            // **两张快照都定成当前值**：第一拍的差值因此是 0，而不是「从开机到现在」。
            _stallGc2Prev = _stallGc2Now = GC.CollectionCount(2);
            _stallAllocBytesPrev = _stallAllocBytesNow = GC.GetTotalAllocatedBytes(precise: false);
            _trailUpPrev = false;
            Core.UiStallWatch.Start(AppendErrorLog, Environment.TickCount64,
                                    Environment.CurrentManagedThreadId,
                                    context: StallContext, tick: SnapshotStall);
            _stallWatch = new System.Windows.Threading.DispatcherTimer
            { Interval = TimeSpan.FromMilliseconds(StallTickMs) };
            _stallWatch.Tick += (_, _) => Core.UiStallWatch.Tick(Environment.TickCount64, StallTickMs);
            _stallWatch.Start();
            return;
        }
        _stallWatch?.Stop();
        _stallWatch = null;
        Core.UiStallWatch.Stop();
    }

    // **卡顿窗口的快照**（每拍采一次，见 SnapshotStall）。
    //
    // 为什么是「上一拍」与「这一拍」两张：卡住期间计时器不走，于是解卡后第一拍与上一拍之间
    // **就是**那一次卡顿的窗口。此前这两格是在**写卡顿行时**才采的，差值跨的是「距上一次写行」
    // ——那可能是一小时，于是那一行报出来的 `alloc=+605MB` 其实是这一小时里的分配，
    // 看着像「这次卡顿烧了 605MB」，其实与它毫无关系（2026-11-01 16:15:28 那行就是）。
    private int _stallGc2Prev, _stallGc2Now;
    private long _stallAllocBytesPrev, _stallAllocBytesNow;
    // 「上一拍里笔迹窗亮过吗」。与上面两张快照同一个窗口。
    private bool _trailUpPrev;

    /// <summary>每拍采一次快照，让卡顿行报的是「这一拍窗口内」的增量。</summary>
    //
    // **为什么每拍都要采**：卡住期间计时器不走，于是解卡后第一拍与上一拍之间**就是**那一次
    // 卡顿的窗口（外加至多一拍的名义间隔）。只在写行时采，量到的就是「距上一次写行」——
    // 那可能是一小时，于是那一行最关键的两个数字指向的是一段毫不相干的历史。
    //
    // 这两个 API 都是常数级读取（见 UiStallWatch.Start 的 tick 钩子），250ms 一次不心疼。
    private void SnapshotStall()
    {
        _stallGc2Prev = _stallGc2Now;
        _stallGc2Now = GC.CollectionCount(2);
        _stallAllocBytesPrev = _stallAllocBytesNow;
        _stallAllocBytesNow = GC.GetTotalAllocatedBytes(precise: false);
        // Read the overlay's visibility history without calling its dispatcher.
        _trailUpPrev = _trail?.TakeWasVisible() == true;
    }

    /// <summary>卡顿那一行尾巴上的补充事实：这一段时间里整机在干什么。</summary>
    //
    // 为什么必须有：2026-09-18 那次复现里，日志只写下了 `ui thread stalled 4594ms`——
    // **时长有了，名字没有**。而「我们自己的代码等在某处」和「一次阻塞式 GC 停了整个世界」
    // 在只有时长时**长得一模一样**，却要走两条完全不同的修法。前者的指纹是某个 Probe 行，
    // 后者没有名字，只能在整机计数上现形，所以这两格必须一起报。
    //
    // gc2 = 第 2 代回收次数增量（阻塞式、会停掉所有线程，包括钩子线程——而钩子回调超
    // LowLevelHooksTimeout 会被 Windows 静默摘掉，正是那次日志里 `silentFor=937ms` 的来源）。
    // alloc = 分配增量（MB）。整屏分层窗每帧要重新合成一遍 2560×1440 ≈ 14MB，
    // 这个数暴涨就说明渲染压力是元凶。
    // sinceBeat = 钩子距上次回调多久（- 表示没装钩子，never 表示装了但从没来过事件——
    // 刚装上的钩子在第一次鼠标移动前就是这个状态，别把 MaxValue 当数读）——
    // 它和卡顿同时发生，才谈得上「同一次事件」。
    //
    // 这两个 API 都是常数级读取，不会给「刚解卡」的 UI 线程再添负担。
    private string StallContext()
    {
        // **差值只跨这一拍窗口**（上一拍 → 这一拍），不是「距上一次写行」。
        // 这一点是承重的：卡顿行唯一的用途是回答「**这一次**卡顿里发生了什么」，
        // 而此前基线在写行时才重置，于是第一次卡顿（隔了很久才有下一次）报出来的是
        // 「从上次写行到现在」的累计——2026-11-01 16:15:28 那行 `alloc=+605MB gc2=+2`
        // 就是这么来的：它量的是那之前一整段，而那一段与这次 2.6 秒的停顿毫无关系。
        int dGc2 = _stallGc2Now - _stallGc2Prev;
        long dAllocMb = (_stallAllocBytesNow - _stallAllocBytesPrev) / (1024 * 1024);
        long beat = _mouseHook?.SinceBeatMs ?? -1;
        // 上游延迟与 sinceBeat 必须**同时**出现在这一行：单看任何一个都分不出
        // 「链被排在前面的工具堵住」和「我们自己的钩子被系统摘掉」——而这台机器上
        // Logi Options+ / PowerToys / 热键助手 三家都装着 WH_MOUSE_LL（见 MouseHook._upstreamMax）。
        uint upstream = _mouseHook?.UpstreamMaxMs ?? 0;
        // 与上一格成对：那个量别人堵了我们多久，这个量我们自己离被摘还有多远（见 MouseHook.CallbackMaxMs）。
        // 卡顿行里两格一起报，才分得开「一次阻塞式 GC 停掉了整个世界（两个都会大）」
        // 和「上游某个工具堵了链（只有 upstreamMax 大）」。
        uint cbMax = _mouseHook?.CallbackMaxMs ?? 0;
        // `chainMax` 量的是回调里 CallNextHookEx 那段——别人的链堵了我们多久。
        // 从前它旁边站着 `injectMax`（我们自己的 SendInput 在回调里堵了多久）。两格拆开之后
        // 才第一次把「不是我们的计算」与「不是我们造成的」分开；拆完当天（21:07）的读数是
        // `callbackMax=313ms chainMax=125ms injectMax=313ms`——慢的是我们自己的注入，
        // 于是它越过了系统摘钩的预算。补发改到补发线程之后那一格退役，接替它的是下面的
        // `replayMax=`：同一次注入，换一条线程，不再按住整条输入链。
        uint chainMax = _mouseHook?.ChainMaxMs ?? 0;
        int replayMax = _mouseHook?.ReplayMaxMs ?? 0;
        int replayQueued = _mouseHook?.ReplayQueued ?? 0;
        int replayDropped = _mouseHook?.ReplayDropped ?? 0;
        // 限深闸挡下过几次（见 MouseHook.RescueDragDown）。这一格与上面几格读法不同：
        // 它**不描述卡顿本身**，而是回答「那段时间里钩子链是不是正在堵」——
        // 2026-10-14 06:42–06:49 那批嵌套回调 ours=0ms chain=Nms 就是这个形状。
        int rescueSkipped = _mouseHook?.RescueSkipped ?? 0;
        // trailUp 用**锁存值**（见 SnapshotStall）：问的是「这段时间里覆盖窗在不在屏幕上」，
        // 不是「此刻在不在」——解卡那一刻它必然已经藏了，现读只会给出一个误导的 hidden。
        // 名字从 trail= 改成 trailUp= 是承重的：语义变了，沿用旧名字会让读过旧日志的人
        // 以为两者可比（旧的那一半几乎恒为 hidden）。
        // 报的是**上一拍**的锁存（见 SnapshotStall）：窗口与 gc2/alloc 严格对齐。
        string trail = _trail == null ? "none" : (_trailUpPrev ? "up" : "never");
        return $"gc2=+{dGc2} alloc=+{dAllocMb}MB sinceBeat={(beat < 0 ? "-" : beat == long.MaxValue ? "never" : beat + "ms")} "
             + $"upstreamMax={(_mouseHook == null ? "-" : upstream + "ms")} "
             + $"callbackMax={(_mouseHook == null ? "-" : cbMax + "ms")} "
             + $"chainMax={(_mouseHook == null ? "-" : chainMax + "ms")} "
             + $"replayMax={(_mouseHook == null ? "-" : replayMax + "ms")} "
             + $"replayQueued={replayQueued} replayDropped={replayDropped} rescueSkipped={rescueSkipped} hookTotals=generation trailUp={trail}";
    }

    /// <summary>每半秒看一眼光标。装了钩子（手势或中键面板）期间跑。</summary>
    //
    // 判据在这儿采，而且必须**采得够密、且两格信号在同一区间对齐**。
    // 一度是搭在 30 秒的提醒计时器上：那时「光标动过」比的是相隔 30 秒的两次位置，
    // 于是「10 秒前动过鼠标、之后停下来看屏幕」——一个再常见不过的状态——
    // 会被判成「钩子死了」，白摘白装一次，还把日志刷满、让状态行一直挂着「已失效」。
    // 后来改成独立计时器，却又用过两扇各自计时的窗（活动 2000ms / 沉默 1500ms），
    // 用户移动后停手 1.5~2 秒必落进重叠带：一天 518 行 reinstall 就是这么来的。
    //
    // 现在每拍只回答一个问题：**这一个区间里光标动了吗？动了，那同一区间里心跳新不新？**
    // 不保留跨区间的「活动窗」，停手的区间直接不检测，重叠带在数学上不存在。
    //
    // 半秒而不是 1 秒：钩子真在连续使用中被摘掉时，最坏要到第二个移动区间才认得出
    //（死亡发生的那个区间里可能还留着死亡前的心跳），检测上界 ≈ 两个采样间隔。
    // 代价仍是一次 GetCursorPos，而且只在真的装了钩子（手势或中键面板）时才开——
    // 两样都关的人一次都不会跑到这儿。
    private void CursorWatchTick()
    {
        // Congestion handling must continue even when Windows is slow to return
        // a cursor position. Only one sample may be in flight across restarts.
        long t0 = Core.UiStallWatch.Begin();
        try { UpdateGestureYield(Environment.TickCount64); }
        finally { Core.UiStallWatch.End("cursor-watch-dispatch", t0); }
        if (_cursorSamplePending || _mouseHook is not { } hook || _cursorWatch is not { } watch) return;
        _cursorSamplePending = true;
        _ = SampleCursorAsync(hook, watch, _probe);
    }

    private async Task SampleCursorAsync(Native.MouseHook hook,
                                         System.Windows.Threading.DispatcherTimer watch, Native.HookProbe? probe)
    {
        try
        {
            var sample = await Task.Run(() =>
            {
                long t0 = Core.UiStallWatch.Begin();
                try { probe?.Refresh(); }
                finally { Core.UiStallWatch.End("cursor-probe-refresh", t0); }

                t0 = Core.UiStallWatch.Begin();
                try
                {
                    var ok = Win32.TryCursorPosition(out int x, out int y);
                    return (Ok: ok, Position: (x, y), At: Environment.TickCount64);
                }
                finally { Core.UiStallWatch.End("cursor-position", t0); }
            });
            if (!ReferenceEquals(watch, _cursorWatch) || !ReferenceEquals(hook, _mouseHook)) return;
            if (!sample.Ok || Environment.TickCount64 - sample.At > CursorSampleMs)
            {
                _cursorSeen = false;
                return;
            }
            // A failed or stale sample cannot invent movement from a fallback
            // coordinate. The first successful sample establishes the baseline.
            bool hasBaseline = _cursorSeen;
            bool moved = hasBaseline && sample.Position != _lastCursor;
            long intervalMs = sample.At - _lastSampleAt;
            _lastCursor = sample.Position;
            _lastSampleAt = sample.At;
            _cursorSeen = true;
            if (hasBaseline) HealMouseHookIfDead(moved, intervalMs);
        }
        catch (Exception ex)
        {
            _cursorSeen = false;
            AppendErrorLog($"cursor watch failed: {ex}");
        }
        finally { _cursorSamplePending = false; }
    }

    // movedInSample / intervalMs 是**同一个** 500ms 采样区间的两面（见 CursorWatchTick）：
    // 区间里光标确实动了、同一区间的心跳却老于区间长度，才是「移动发生了、回调没来」。
    /// <summary>摘掉鼠标钩子，并给这次等待计时。<paramref name="why"/> 进日志名（heal / manual / off / reapply）。</summary>
    ///
    /// <paramref name="accountLineFollows"/>：这一次摘钩**后面会不会跟一条带账的重装行**。
    /// 跟了 → 摘钩那一行不写（它已被那一行完全覆盖，见下面的长注释）；不跟 → 照写。
    ///
    // 为什么值得单独封一层：`MouseHook.Dispose()` 在 UI 线程上**等钩子线程退出**，
    // 而它是在 UI 线程上被调的（自愈那条路就跑在 500ms 的光标看门狗里）。
    //
    // **这一段的预算是 200ms，不是 2 秒。** 旧写法是两次 `Join(1000)`，双双等满就是 UI 线程
    // 卡 2 秒——2026-10-03 实测 `hook-dispose:heal 2015ms`，而那恰恰发生在用户已经在出问题
    // 的时候（自愈就是被钩子沉默触发的），于是「有点卡」被放大成「点不动」。
    // 现在 UI 线程只等 200ms（`MouseHook.UiJoinBudgetMs`），等不满就把钩子线程交给后台去收
    // （`hook-join-background`，30 秒预算，不占 UI 线程）。**改这个预算时先看 MouseHook 那边的注释。**
    //
    // 此前这里一个计时都没有，所以 2026-09-18 的日志里只有一句没有名字的
    // `ui thread stalled 4594ms`。名字是承重的：它和 `hook-install-wait`（在后台线程上）
    // 是**完全不同**的两条路，修法也不同，混在一起只能靠猜。
    /// <summary>拆钩那一行的内容（纯函数，好让「写了哪几格」能被断言钉住）。</summary>
    internal static string HookDetachLine(string why, bool gestures, bool panel, int minLeg,
                                          int middleTolerance, int stranded)
        => $"mouse hook detached: source={why} gestures={gestures} panel={panel} "
         + $"minLeg={minLeg} middleTolerance={middleTolerance} stranded={stranded}";

    private void DisposeMouseHook(string why, bool accountLineFollows = false)
    {
        if (_mouseHook == null) return;
        // **拆钩要留一行，哪怕一切正常。** 从前只有「重装」才记（`_prevBeat == null` 就 return），
        // 于是「用户把手势关了」这条路在日志里完全沉默。2026-10-06 就吃过这个亏：用户 19:14 把
        // gesturesEnabled 改成 false，之后卡顿照旧，而日志从 19:06 起一个字没写——「开关到底生效
        // 没有」判不出来，而「右键被吞」的两种解释恰恰要靠这一格分开。
        // 两个开关的当前读数一并写出去：off / reapply / heal / manual 每条路都经过这里。
        //
        // **但后面会跟一条带账的重装行时，这一行不写。**
        //
        // 理由是它已经被那一行完全覆盖：2026-11-01 那份日志里 29 次自愈各带一行，而 29 行
        // **逐字节完全一样**（`source=heal gestures=True panel=True minLeg=57 middleTolerance=9 stranded=0`）
        // ——零信息量，却占掉 15.5% 的日志体积。而重装行（`mouse hook reinstalled: source=heal …`）
        // 带的是同一任钩子的账，连 `gestures` / `middleTolerance` 都有，只多两格 `minLeg` 与 `stranded`。
        //
        // **而 `stranded` 那一格在这条路上恒为 0，是-tautology 不是事实**：它在摘钩**之前**读，
        // 而正是这次摘钩（Join 等不满 → HandOff）才把 stranded 加一（见 MouseHook.DisposeCore）。
        // 自愈那条路更是在进到这里之前就要求 stranded==0（否则走「mouse heal deferred」那档）。
        //
        // 于是结论很干净：**这一行只在「后面没有带账的重装行」时才写**——off / reapply 两条路。
        // 那两条路正是它当初被加进来要留痕的（「用户把手势关了」在日志里完全沉默）。
        if (!accountLineFollows)
            AppendErrorLog(HookDetachLine(why, _mouseHookGesture, _mouseHookMs > 0, _mouseHookMinLeg,
                                         _mouseHookTolerance, Clockwork.Native.MouseHook.StrandedTeardowns));
        // 让路状态属于这一代钩子：摘掉就结束。新钩子从干净状态开始；
        // 判据还在的话下一次 tick 会自动再进——**除非用户压过它**
        // （「立即恢复手势」或 30 秒上限：压制住在 GestureYield 里，换钩子碰不到它，
        // 要等判据自己消失才作废，见 GestureYield.Tick）。
        ClearGestureYield(why);
        var hook = _mouseHook;
        _mouseHook = null;
        _hookInstallToken++;
        _trail?.Finish();
        if (why == "heal")
        {
            _healTeardown = Task.Run<string?>(() =>
            {
                string suspects;
                long t0 = Core.UiStallWatch.Begin();
                try { suspects = HookSuspects.Describe(HookSuspects.RunningProcessNames()); }
                finally { Core.UiStallWatch.End("hook-suspects", t0); }

                t0 = Core.UiStallWatch.Begin();
                try { hook.Dispose(); }
                finally { Core.UiStallWatch.End("hook-dispose:heal", t0); }
                return suspects;
            });
            return;
        }

        long start = Core.UiStallWatch.Begin();
        try { hook.Dispose(); }
        finally { Core.UiStallWatch.End("hook-dispose:" + why, start); }
    }

    private void LogGestureYield(string message, bool includeSuspects = true)
    {
        // Preserve transition order even if enumerating processes takes longer
        // than the yield itself. The transition and its UI feedback are immediate.
        var previous = _yieldLog;
        _yieldLog = Task.Run(async () =>
        {
            await previous.ConfigureAwait(false);
            if (!includeSuspects) { AppendErrorLog(message); return; }
            long t0 = Core.UiStallWatch.Begin();
            string suspects;
            try { suspects = HookSuspects.Describe(HookSuspects.RunningProcessNames()); }
            finally { Core.UiStallWatch.End("hook-suspects", t0); }
            AppendErrorLog($"{message} suspects={_diag.StickyCell(suspects)}");
        });
    }

    // 让路的唯一采样点（UI 线程，500ms 一拍）。判据用的是**读后清零**的窗口峰值：
    // lifetime 峰值只给重装日志；拿它当让路判据会让一次尖峰把状态永久锁死。
    private void UpdateGestureYield(long nowMs)
    {
        if (_mouseHook == null || !_mouseHookGesture) { ClearGestureYield("no-gestures"); return; }
        var (callbackMax, oursMax, replayMax) = _mouseHook.TakeCongestionPeaks();
        bool trigger = GestureYieldRules.ShouldTrigger(
            Native.MouseHook.StrandedTeardowns > 0, _healDeferred, callbackMax, oursMax, replayMax, HookBudgetMs);
        // 压制（用户点过「立即恢复手势」/30 秒上限解除过）在 GestureYield 里面：
        // 判据还在就不进，判据消失才作废——见 GestureYield.Tick。
        var change = _yield.Tick(nowMs, trigger);
        if (change == GestureYieldChange.Entered)
        {
            _mouseHook.SetYielding(true);
            // **进入/退出这一对日志要节流**：判据抖一下就进一次、出一轮（每 4 秒一轮），
            // 几十分钟就能把 128KB 的错误日志写满——而那正是用户要贴进 issue 的那份诊断。
            // 所以一分钟里只记第一对；期间的状态在那条周期性状态行里。
            if (nowMs - _yieldLoggedAtMs >= YieldLogMinGapMs)
            {
                _yieldLoggedAtMs = nowMs;
                _yieldLoggedPair = true;
                LogGestureYield($"gesture yield: entered callbackMax={callbackMax}ms oursMax={oursMax}ms replayMax={replayMax}ms "
                               + $"stranded={Native.MouseHook.StrandedTeardowns} healsDeferred={_healDeferred} "
                               + $"threshold={HookBudgetMs}ms");
            }
            else _yieldLoggedPair = false;
            OnYieldChanged?.Invoke();
        }
        else if (change is GestureYieldChange.Exited or GestureYieldChange.ForcedExit)
        {
            _mouseHook.SetYielding(false);
            // 30 秒强制解除是一次真正的恢复，不是下一拍又进——压制由 GestureYield 自己落
            // （见 GestureYield.Tick 的 ForcedExit 那一档），换钩子碰不到它。
            if (_yieldLoggedPair)
                LogGestureYield($"gesture yield: exited reason={(change == GestureYieldChange.ForcedExit ? "forced" : "timeout")} "
                               + $"held={nowMs - _yield.SinceMs}ms callbackMax={callbackMax}ms oursMax={oursMax}ms replayMax={replayMax}ms "
                               + $"stranded={Native.MouseHook.StrandedTeardowns} healsDeferred={_healDeferred} "
                               + $"threshold={HookBudgetMs}ms");
            _yieldLoggedPair = false;
            OnYieldChanged?.Invoke();
        }
        else if (_yield.Active)
        {
            // 让路还在进行中：**每一拍都再问一次钩子「你在让路吗」**。
            // SetYielding 是幂等的（标志已经是对的就直接返回、不投消息），所以这一句平时什么也不做；
            // 它接的是「上一拍投递失败、标志被退回去」那一档——
            // 那一档若没人重问，让路就永远停在「协调器以为在让路、钩子其实没让路」。
            _mouseHook.SetYielding(true);
        }
    }

    /// <summary>用户点「立即恢复手势」：立刻结束让路，并在判据消失前不再自动进入。</summary>
    public void EndGestureYield()
    {
        if (!Disp.CheckAccess()) { Disp.Invoke(EndGestureYield); return; }
        if (!_yield.Active) return;
        long held = Environment.TickCount64 - _yield.SinceMs;
        _yield.Suppress();
        _yield.End();
        try { _mouseHook?.SetYielding(false); } catch { }
        LogGestureYield($"gesture yield: exited reason=manual held={held}ms threshold={HookBudgetMs}ms");
        OnYieldChanged?.Invoke();
    }

    // 拆钩/关手势/装失败：让路状态跟着这一代钩子一起结束。新钩子从干净状态开始，
    // 若判据仍成立，下一次 cursor tick 会重新进入并重新记一行——
    // **除非用户压过它**（压制住在 GestureYield 里，见 GestureYield.Tick）。
    /// <summary>
    /// 人工逃生口：把系统里还按着的那个鼠标键松开。返回补了几个抬起。
    /// </summary>
    /// <remarks>
    /// **为什么要有这条**：看门狗只认「账上欠着的」。真抬起被安全桌面吃掉、
    /// 而那次按下又不在账上的时候（交还给程序的那一次），只有下一次右键才会被认领——
    /// 在那之前用户的右键一直是死的。托盘菜单是用户此刻唯一确定够得着的入口
    /// （管理器可能没开），所以逃生口挂在托盘上，不藏在设置里。
    /// </remarks>
    public int ReleaseStuckMouseButtons()
    {
        if (_mouseHook == null) return 0;
        // 「交还给程序的那次按下」：它的真抬起没了 → 先变成一笔欠账，一并还掉。
        _mouseHook.UpLedger.ClaimHandedDown(Environment.TickCount64, 0, out _);
        int paid = _mouseHook.PayAllOwedUpsNow();
        AppendErrorLog($"gesture: released {paid} owed mouse-up(s) by hand");
        return paid;
    }

    /// <summary>此刻有没有「系统里还按着、而我们欠着一个抬起」的键（决定托盘里显不显示逃生口）。</summary>
    public bool HasStuckMouseButton => _mouseHook?.HasOwedUps == true;

    private void ClearGestureYield(string reason)
    {
        // 钩子那一侧也让路状态归零：协调器这一层结束、钩子那一层还开着，
        // 两边的「在不在让路」就对不上了（钩子会一直放行右键 = 手势静默失效）。
        // SetYielding 是幂等的（标志已经是对的就直接返回、不投消息），所以这句平时什么也不做。
        try { _mouseHook?.SetYielding(false); } catch { }
        // **这里不动「用户手动按过的压制」**：换钩子、自愈重装、手动重挂——
        // 那些都是钩子生命周期的事，与用户那句「链还堵着，但别再让路」无关。
        // 从前这一格把压制清掉了，于是用户点完「立即恢复手势」不到一秒，
        // 判据还在（链还堵着）时就又进了让路——那个按钮等于没按过，
        // 而文档里写的正是「在链真正疏通之前，它不会再自动让路」。
        if (!_yield.End()) return;
        long held = Environment.TickCount64 - _yield.SinceMs;
        LogGestureYield($"gesture yield: exited reason={reason} held={held}ms", includeSuspects: false);
        OnYieldChanged?.Invoke();
    }

    private void HealMouseHookIfDead(bool movedInSample, long intervalMs)
    {
        // 手势与中键面板共用同一个钩子：只开中键面板（没配手势）时钩子一样会被静默摘掉，
        // 这一档不能只给手势用户兜底。
        if (_mouseHook == null) return;
        // **从没跳过一次的钩子不算「死了」，压根别自愈。**
        //
        // SinceBeatMs 在从未收到输入时返回 long.MaxValue，于是一个**刚装上、还没被用过**的钩子
        // 和一个真死了的钩子长得一模一样：用户第一次移动鼠标的那个区间，moved=true、心跳却是
        // MaxValue，不挡这一格每次启动都会稳定地空转重装——实测日志里那 3 行一簇（yes → no → no）
        // 就是它，装到那个「试三次就放弃」的计数器封顶才停。85 行日志里 78 行是这么来的。
        //
        // 而这个方向本来就是错的：「掉了就重装」只对**装对了、事后被摘掉**那一种有效
        //（Windows 因 LowLevelHooksTimeout 把它静默摘走）。一次输入都没收到过则是另一回事——
        // 那是装的那一刻就不成立（进程没提权、有人排在输入链前面），重装一百次也一样。
        // 界面上那一档本来就叫 Deaf，与 Stale 分开报，说的正是「这条路重装治不了」。
        //
        // 于是判据从「试三次再放弃」改成「根本不试」：少了三次无谓的装卸，日志里那 3 行一簇没了，
        // 而真正的自愈（收到过输入、后来停了）一次都没少——那一档 EverBeat 恒为真。
        if (!_mouseHook.EverBeat) return;
        // **让路中不摘钩。**
        //
        // 让路是「链堵了、我们退一步别抢右键」的降级状态；而摘钩重装是**更重**的动作：
        // 它在链正堵的时候换掉钩子，留下一截输入空窗，新钩子又排在链首、面对的是同一条堵着的链
        // ——于是它多半再死一次。2026-11-01 16:14:54→16:14:58 那两行就是这个形状：
        // 让路刚进（16:14:56）就被一次自愈摘钩顶掉（`gesture yield: exited reason=heal`）。
        //
        // **这不是把修复丢掉**：让路最多 30 秒自己解除（见 GestureYield.MaxDurationMs），
        // 那时心跳仍旧老着，下一拍看门狗照样会摘。钩子死了这一阵右键本来就直通系统
        //（事件到不了我们），让路替用户保住的那一次右键并不因此少掉。
        if (_yield.Active) return;
        // **心跳新就是链通了，退避立刻复位。** 下面那格的增长只针对「装了又哑、哑了又装」那个循环；
        // 一次性的真掉钩（回调自己超了 300ms 被系统摘掉）隔几小时再来一次，还是该 3 秒内接回来。
        if (_mouseHook.SinceBeatMs <= intervalMs + HealBeatSkewMs)
        {
            _healGapMs = HealMinGapMs;
            _healDeferred = 0;   // 心跳新鲜 = 链又通了，连续推迟的判据从零开始
        }
        // 三条守卫合起来才动手（区间内有移动、心跳老于本区间、距上次摘钩够久）：
        // 抽成 HookWatch.ShouldHeal 就是要让每条都有断言盯着（挪错一条阈值、或把下限删掉，
        // 都有测试变红）。状态行用的 StaleBeatMs 与此无关：那格取宽是给人看的，这里只要
        // 同一个采样区间里的事实。
        // _lastHealAt == 0 表示「从没自愈过」。TickCount64 从开机起算，实际不会撞到 0，拿它当哨兵是安全的；
        // 不做这一步的话，开机不到 HealMinGapMs 就启动的程序，第一次真故障会被那条下限误挡住。
        long sinceLastHeal = _lastHealAt == 0 ? long.MaxValue : Environment.TickCount64 - _lastHealAt;
        if (!HookWatch.ShouldHeal(movedInSample, _mouseHook.SinceBeatMs, intervalMs,
                                  sinceLastHeal, HealBeatSkewMs, _healGapMs))
            return;
        // **上一次重装把泵线程扣在了链里，这一次就别装第二个。** 新钩子只会用同样的方式再扣住一次
        //（它排在链首，第一件事就是替整条链走一遍 CallNextHookEx），而每一次摘装之间都有一截输入
        // 空窗——2026-10-06 那 17 秒重装 5 次的账就是这么叠出来的。这一格到 0 之前不动手，
        // 而它自己会到 0：那边放弃等待（30 秒）时计数就减掉了，不会把自愈永久拦住。
        if (Native.MouseHook.StrandedTeardowns > 0)
        {
            _healGapMs = HookWatch.NextHealGap(_healGapMs, HealMinGapMs, HealMaxGapMs);
            // 这一跳也算「动过一次手」：不改 _lastHealAt 的话，ShouldHeal 里那条闸量的还是
            // 上一次**真摘钩**的时刻，于是每 500ms 一拍就重复一行 deferred（2026-10-06 实测
            // 06:58:25 与 :26 连着两行），而这一格一堵就是 30 秒。
            _lastHealAt = Environment.TickCount64;
            // 连续推迟是让路的第二条判据：链已经被证明堵住了，别再等一个「真掉钩」的读数。
            _healDeferred++;
            AppendErrorLog($"mouse heal deferred: stranded={Native.MouseHook.StrandedTeardowns}"
                           + $" gap={_healGapMs}ms silentFor={_mouseHook.SinceBeatMs}ms");
            return;
        }
        // **先把上一个钩子的账记下来，再摘掉它。** 这两格（收到过输入吗、收到过右键吗）
        // 是判断「为什么没工作」的全部依据，而摘掉之后就再也问不到了——
        // 此前这里先置空再走 ApplyMouseHook，于是自愈这条路上日志永远是「-」：
        // 恰恰在唯一反复触发的那条路上，诊断是瞎的。
        _prevSource = "heal";
        _prevBeat = _mouseHook.EverBeat ? "yes" : "no";
        // 按下与抬起**分开记**。合成一格（或）会把这个功能唯一能自证的信号抹掉：
        // 「收到过抬起、从没收到按下」只有一种成因——有人排在前面把按下吞了。
        _prevRight = RightAccount(_mouseHook.EverRightDown, _mouseHook.EverRightUp);
        _prevMiddle = MiddleAccount(_mouseHook);
        _prevSince = _mouseHook.SinceBeatMs;
        _prevRejected = _mouseHook.InjectRejected;
        _prevUpstream = _mouseHook.UpstreamMaxMs;
        // 与上一格成对：那个量别人堵了我们多久，这个量我们自己离被摘还有多远（见 _prevCallbackMax）。
        _prevCallbackMax = _mouseHook.CallbackMaxMs;
        _prevChainMax = _mouseHook.ChainMaxMs;
        _prevOursMax = _mouseHook.OursMaxMs;   // 与上面两格并排：是我们自己慢，还是链在堵
        // 注入已经不在回调里了，`injectMax=` 那格跟着退役（留着一部永远答 0 的仪表比没有更坏，
        // 因为它看起来像在读数）。耗时没消失，它换了地方，所以名字也换。
        _prevReplayMax = _mouseHook.ReplayMaxMs;
        _prevReplayQueued = _mouseHook.ReplayQueued;
        _prevReplayDropped = _mouseHook.ReplayDropped;
        // 拖拽救援的限深退让（见 MouseHook.RescueDragDown）：非零 = 那段时间链在堵，
        // 而我们是主动不再往里叠注入。它与 replayDropped 分得开「主动退」与「投不进去」。
        _prevRescueSkipped = _mouseHook.RescueSkipped;
        _prevSuspects = null; // The teardown worker captures the census before unhooking.
        var wasGesture = _mouseHookGesture;
        _lastHealAt = Environment.TickCount64;   // 记在真动手之前：万一重装又失败，下限仍得拦住立刻再摘一次
        // 这一跳之后要是输入回来了，下面那格复位会把它抹掉；没回来就是「装了又哑」，下一跳等双倍。
        _healGapMs = HookWatch.NextHealGap(_healGapMs, HealMinGapMs, HealMaxGapMs);
        _healDeferred = 0;                       // 真的动手了，连续推迟的计数归零
        DisposeMouseHook("heal", accountLineFollows: true);   // 后面会跟一条带账的重装行，摘钩那行不重复写
        _mouseHookMs = -1;                 // 逼 ApplyMouseHook 走完整的重装，别被那句「已经是想要的状态」挡回去
        _mouseHookGesture = !wasGesture;
        ApplyMouseHook();
    }

    /// <summary>把鼠标钩子摘掉再装一次，插到钩子链最前面。</summary>
    //
    // **钩子链里后装的排在前面**，而排在前面的那个若吞掉右键按下，后面的人根本收不到。
    // 所以「另一个程序抢走了右键」这件事，唯一的解法就是重装一次抢回队首——
    // 同类工具（Quicker）为此专门有一条「重新挂钩键鼠」的命令，理由一模一样。
    //
    // 自愈够不着这一格：被抢在前面时我们的钩子**活得好好的**（鼠标移动照收、心跳正常），
    // 只是右键先被人吞了，于是「掉了就重装」永远不触发，也就永远排在后面。
    // 那台机器上什么时候会有人插到前面，我们无从预知，所以这件事只能留给用户按。
    /// <summary>鼠标钩子此刻装着没有（不区分手势还是中键面板）。托盘菜单据此决定要不要给「重新挂钩」入口。</summary>
    public bool MouseHookActive => _mouseHook != null;

    // source 写进 error.log 的 source= 字段：自愈与手动摘钩的**表现完全一样**（都是一行
    // reinstalled + 一份前任账），但成因与处理方式不同——手动那几行通常只是用户在排障时点的，
    // 不该被当成故障。分不清的话，日志里每一次摘钩都要去问用户「你当时点了吗」。
    public void RehookMouse(string source = "manual")
    {
        if (!Disp.CheckAccess()) { Disp.Invoke(() => RehookMouse(source)); return; }
        // 这条路也要记账。此前不记，于是日志里连按几下「重新挂钩」全是「上一个 = -」——
        // 而那几下恰恰是用户在排障时按的，最需要知道上一个钩子到底收到过什么。
        if (_mouseHook != null)
        {
            _prevSource = source;
            _prevBeat = _mouseHook.EverBeat ? "yes" : "no";
            _prevRight = RightAccount(_mouseHook.EverRightDown, _mouseHook.EverRightUp);
            _prevMiddle = MiddleAccount(_mouseHook);
            _prevSince = _mouseHook.SinceBeatMs;
            _prevRejected = _mouseHook.InjectRejected;
            _prevUpstream = _mouseHook.UpstreamMaxMs;
            _prevCallbackMax = _mouseHook.CallbackMaxMs;   // 同上：与上一格成对
            _prevChainMax = _mouseHook.ChainMaxMs;
            _prevOursMax = _mouseHook.OursMaxMs;   // 同上：是我们自己慢，还是链在堵
            _prevReplayMax = _mouseHook.ReplayMaxMs;
            _prevReplayQueued = _mouseHook.ReplayQueued;
            _prevReplayDropped = _mouseHook.ReplayDropped;
            _prevRescueSkipped = _mouseHook.RescueSkipped;
            // 手动「重新挂钩」也记这一格：那几下恰恰是用户排障时按的，
            // 而「他按的时候链上都有谁」正是他下一步要问的（见 _prevSuspects）。
            _prevSuspects = HookSuspects.Describe(HookSuspects.RunningProcessNames());
        }
        // **source 传下去，不要写死。** 这一行是日志里唯一的分支点：它把「用户在排障时点的」
        // 与「开机后自动抢链首的正常一次」分开——而分错了就去问用户「你当时点了吗」。
        // 写死成 "manual" 的那版，**开机抢链首那几次全被记成了手动**：
        // 用户机器上的 clockwork.error.log 里，7 次开机重装全是
        // 「detached: source=manual」配「reinstalled: source=boot」——同一件事，两种说法。
        // 读日志的人于是以为用户在反复手动点「重新挂钩」，去查一个不存在的故障。
        DisposeMouseHook(source, accountLineFollows: true);   // 手动/开机重挂同理：后面跟着带账的重装行
        _mouseHookMs = -1;               // 逼 ApplyMouseHook 走完整重装，别被「已经是想要的状态」挡回去
        _lastHealAt = Environment.TickCount64;  // 手动摘钩也算摘钩：否则紧接着的真故障会立刻再摘一次
        _healGapMs = HealMinGapMs;              // 人按的那一下是意图，不是循环：退避从头算
        _healDeferred = 0;                      // 这一次是人的决定，不让推迟计数把让路带回来
        _mouseHookFailed = false;        // 上一次装失败不该让这一次连报错都不报
        ApplyMouseHook();
    }

    /// <summary>开机清单跑完后重挂一次鼠标钩子抢回链首。</summary>
    //
    // 钩子链**后装的排在前面**：开机清单里延迟启动的 AHK / 启动器类工具在 Clockwork 之后装钩，
    // 它们若吞中键，排在后面的我们连 MBUTTONDOWN 都收不到——开机首次唤出无效、之后又时好时坏，
    // 这是主要嫌疑之一。自愈治不了这一种：中键被单独吞掉时移动心跳照常，不满足「全钩死寂」。
    // 清单跑完意味着那些工具都已启动并装完钩子，此刻重装一次就把队首抢回来（同类工具 Quicker
    // 专门有一条「重新挂钩键鼠」的命令，理由相同；我们把它自动化在唯一知道「开机启动结束了」的时刻）。
    // 手动「重跑清单」（boot=false）不调：那时用户正在用机器，没必要白抖一次钩子。
    public void RehookMouseAfterBoot()
    {
        if (!Disp.CheckAccess()) { Disp.Invoke(RehookMouseAfterBoot); return; }
        // 没装（面板和手势都关着）或上一次装失败：别在开机后制造一次新的失败弹窗。
        if (_mouseHook == null || _mouseHookFailed) return;
        RehookMouse("boot");
    }

    /// <summary>打开手势管理器。面板表圈上那颗按钮与主界面那颗走同一条路。</summary>
    public void OpenGestureManager()
    {
        DismissPanel?.Invoke();
        ShowGestureManager?.Invoke();
    }

    // 按当前设置装 / 卸中键长按的钩子。启动时与每次保存配置后都会调，故必须是幂等的。
    //
    // 阈值改了要重装：LongPressGate 的阈值在构造时就定了（那是它保持纯粹、可测的代价），
    // 所以调阈值等于换一个 gate。比较 _mouseHookMs 而不是无条件重装——每次保存配置都摘一次
    // 再装一次全局钩子是没必要的抖动，而钩子重装的瞬间正按着的中键会丢掉状态。
    public void ApplyMouseHook()
    {
        // **必须在 UI 线程上跑这个方法**——但原因已经不是钩子本身：MouseHook 现在自带专用
        // 钩子线程装钩（见 MouseHook 类头第 1 条，回调存活不再受 WPF/DWM 卡顿影响）。真正要求
        // UI 线程的是下面那扇 WPF 笔迹窗（_trail）的创建。这个方法还从 SaveConfig 末尾被调，
        // 而 SaveConfig 有若干调用点（跑完动作、提醒到点自行停用），并不都在 UI 线程上。
        // 与其逐个去审那些调用点、并指望以后加的每一个也记得，不如在入口处一次夹住。
        if (!Disp.CheckAccess()) { Disp.Invoke(ApplyMouseHook); return; }
        RefreshRoutes();

        // 面板总开关是**前置条件**：关了就没有「长按中键唤出面板」这件事可谈，
        // 那半个钩子（以及它必须先吞掉每一次中键按下的那套机制）也就不该装。
        bool wantPress = LongPressGate.ShouldWatch(_config.Settings.PanelEnabled, _config.Settings.PanelMiddleLongPress);
        // Publishing changes the next stroke without changing a pending stroke's resolver.
        // The master switch still prevents right-button capture, including when rules exist.
        bool wantGesture = WantsGestures;
        // 夹在这里而不是只夹在设置页：这个值能从手改 / 导入的 json 直接进来，
        // 而太小的阀值会让每一次普通中键点击都开面板、中键从此全系统失效（见 ClampLongPressMs）。
        int ms = wantPress ? StepHelpers.ClampLongPressMs(_config.Settings.PanelLongPressMs) : 0;   // 0 = 钩子里不管中键
        if (!wantPress && !wantGesture)
        {
            DisposeMouseHook("off");
            // 号也要动：此刻可能有一次安装飞在半空（见 OnHookInstalled）。不动号的话，
            // 它回来时会以为自己还算数，于是拿一个已经 Dispose 过的钩子去报成功/失败，
            // 并把 `_mouseHook` 重新置回非 null——「关了手势却还挂着钩子」。
            _hookInstallToken++;
            CloseTrail();
            ApplyCursorWatch(false);
            _mouseHookFailed = false;   // 关掉再开时允许重新报错
            return;
        }
        // 最小笔画长度跟着主屏宽度走（见 GestureGate.MinLegForScreen）——固定 40px 在大屏上小得离谱，
        // 右键点一下的手抖就够格成一条腿，把菜单吞了还弹一句没匹配。
        //
        // **它也要进「已经是想要的状态」那个判据。** GestureGate 是不可变的，这个数在构造时就烧进去了；
        // 而下面那个早退只比中键阈值和总开关，于是换分辨率、或者插拔外屏让主屏换了一块之后，
        // 钩子根本不会重建：4K 上装好的 96px 门槛留在 1080p 上（等于要求画满屏宽的 5%，短腿一律被
        // Analyze 判成 ""，手势全部失配、右键菜单照常弹，看起来就是「手势忽然不灵了」，重启才好），
        // 反过来 1080p 装好的 40px 留在 4K 上，正是这个函数存在的意义——过于灵敏——的原样重现。
        // 已知局限（取舍，不是疏漏）：这一个阀值给**所有**屏幕用。上面那段说的是
        // 「主屏换了要重建钩子」，而 4K 主屏 + 1080p 副屏 **同时存在**时，副屏上用的仍是
        // 按主屏算出的 96px（占 1920 宽的 5%，而在 4K 上只占 2.5%）——副屏上手势会难画一些。
        // 没改成逐屏查：那要在右键按下那一刻拿光标去 MonitorFromPoint，而那是钩子回调里的
        // 300ms 硬预算上又多一次 P/Invoke，换来的是副屏上略微好一点的手感。让用户按主屏
        // 调一次更划得来。（选 SM_CXSCREEN 而不是 SM_CXVIRTUALSCREEN 的理由见 PrimaryScreenWidth。）
        int minLeg = wantGesture ? GestureGate.MinLegForScreen(Win32.PrimaryScreenWidth(), _config.Settings.GestureSensitivity) : 0;
        // 中键拖拽的抖动容差按主屏缩放换算成物理像素：低级钩子坐标是物理像素，gate 里那个 6
        // 是逻辑像素的手感。不换算的话 150% 屏上只剩 4 物理像素（约 1mm），按下去那一下抖动
        // 就把长按判成了拖拽，面板永远不弹（见 MouseHook._dragEscapes 注释）。
        // 下界 6：100% 缩放时与旧行为一字不差。
        int middleTolerance = wantPress
            ? Math.Max(6, (int)Math.Round(6 * Win32.PrimaryScale()))
            : 0;
        if (_mouseHook != null && _mouseHookMs == ms && _mouseHookGesture == wantGesture
            && _mouseHookMinLeg == minLeg && _mouseHookTolerance == middleTolerance)
        {
            UpdateTrailLook();
            return;
        }
        DisposeMouseHook("reapply");
        var gesture = wantGesture
            // liveEveryPoints: 8 —— LiveMatch 只为笔迹变色服务，按新采样点节流（判据与理由见
            // GestureGate.LiveMatch）。测试里的 gate 默认不节流，语义保持「每点即答」。
            //
            // 用**解析版**构造器（返回命中的那一步，而不是一个 bool）：笔迹旁要报「这将是哪件事」，
            // 而手势是分应用的——同一个 ↑ 在浏览器里是「搜索」、在编辑器里是「复制」，
            // 于是「亮了」本身是有歧义的，只答一个 bool 就把那点信息丢掉了。
            ? new GestureGate(CaptureRoutes, minLeg, liveEveryPoints: 8)
            : null;
        // 覆盖窗跟着 gate 走：装了手势才建，卸了就关——没配手势的人不该多出一扇窗，哪怕它是隐藏的。
        if (wantGesture)
        {
            // Collect diagnostics before starting the overlay dispatcher.
            ApplyStallWatch(true);
            _trail ??= new Views.GestureTrailHost(AppendErrorLog);
            UpdateTrailLook();
            // 探针跟钩子同起同收。**起在钩子装上之前**：钩子一装上就可能收到右键，
            // 而那一刻它要问的两句答案得有人在算。
            _probe ??= new Native.HookProbe();
            _probe.Start();   // 幂等；不在构造函数里起线程（与 MouseHook 同一条纪律）
        }
        else
        {
            CloseTrail();
            // 手势关掉就收掉探针：没装手势的人不该多留一条睡在队列上的后台线程。
            // 排在钩子拆除之后——ApplyMouseHook 末尾还会 DisposeMouseHook，那一次回调
            // 仍可能读到探针。
            _probe?.Dispose();
            _probe = null;
        }
        // `ui-post` 那一格是承重的：BeginInvoke 只是入队，正常情况下微秒级返回，但它要拿
        // WPF 调度器的锁。钩子线程在回调里等这把锁 = 回调超过 LowLevelHooksTimeout = 系统静默摘钩
        // = 收不到抬起 = 屏幕上那条线没人收（正是用户报的「轨迹卡住」）。不包这一格，
        // 这条路在日志里与「上游钩子链被别人堵住」长得一模一样。
        int token = ++_hookInstallToken;
        _mouseHook = new Native.MouseHook(ms, () => OnTogglePanel?.Invoke(), a =>
        {
            long t0 = Core.UiStallWatch.Begin();
            try { Disp.BeginInvoke(a); }
            finally { Core.UiStallWatch.End("ui-post", t0); }
        }, gesture, null,
            trailPoint: (x, y, armed, hit) =>
            {
                if (token == _hookInstallToken) _trail?.Point(x, y, armed, hit);
            },
            trailEnd: () =>
            {
                if (token == _hookInstallToken) _trail?.Finish();
            },
            unmatched: path =>
            {
                if (token == _hookInstallToken) GestureUnmatched(path);
            }, moveTolerancePhysical: middleTolerance,
            probe: _probe,
            // 「这个程序里不接管手势」的名单：命中时整笔右键原样放行，
            // 那个程序自己管右键（远程桌面、虚拟机、游戏、3D 视口…）。
            // 判据是纯函数（GestureGate.IsIgnoredApp），钩子那边只负责把进程名问出来。
            ignoredApp: name => GestureGate.IsIgnoredApp(name, _config.Settings.GestureIgnoreApps),
            // A3：钩子线程自救成功后把上一代账交回来。回调必须在 UI 线程上记账/写日志，
            // 所以这里只做一次 BeginInvoke，绝不在钩子线程上碰 UI 或文件。
            selfRecovered: (source, report) =>
            {
                try { Disp.BeginInvoke(() => OnHookSelfRecovered(source, report)); } catch { }
            },
            // 抬起账的两行诊断（补发重试、交还按下的收尾）：AppendErrorLog 只入队，
            // 写在看门狗线程上也安全（见 AppDiagnostics 的入队注释）。
            diag: AppendErrorLog);
        _mouseHookMs = ms;
        _mouseHookGesture = wantGesture;
        _mouseHookMinLeg = minLeg;
        _mouseHookTolerance = middleTolerance;
        // 手势与中键面板任一在监听，就要判「钩子还活着吗」：只勾中键面板的用户同样会被静默摘钩。
        ApplyCursorWatch(wantGesture || wantPress);
        // **安装这一步挪到后台线程去等，绝不在 UI 线程上等。**
        //
        // 原先这里是直接 `if (_mouseHook.Install())`，而 Install 内部是 `_installed.Wait(5000)`。
        // 那个 5000 与系统的 `HungWindowTimeout` **一模一样**：一旦真等满，这一轮结束时 UI 线程
        // 恰好被卡在幽灵化阈值上，同一轮里再多做一点点事就越线——于是 DWM 在全屏笔迹窗上盖一块
        // 点得中的幽灵窗，整个桌面点不动（来龙去脉见 Core.UiStallWatch 与 MouseHook.Install 的注释）。
        //
        // 而 ApplyMouseHook 之所以被钉在 UI 线程上，理由是**建那扇 WPF 笔迹窗**（见本方法开头那段），
        // 不是安装钩子。窗已经在上面建好了，安装没有任何理由再占着这条线程——它是纯粹的等待。
        //
        // 号（token）解决「结果回来时已经换人了」：改配置 / 自愈 / 手动重钩都可能在一次安装还在飞的
        // 时候再起一次。那时旧结果必须整个丢掉——不丢的话，旧那次若报了失败，会拿新钩子当失败收尾
        //（Dispose 掉一个已经装好的钩子、关掉笔迹窗、还弹一句「装不上」）。
        //
        // 用裸 Thread 而不是 Task.Run：这里要阻塞最多 5 秒，占着一个线程池线程不值当
        //（线程池被占满时其他 Task 会排队），而安装本来就是个低频动作，一条专属线程最省事。
        // 同 MouseHook 的钩子线程、ReminderActions 的播报线程：都是「一条线程只为一件慢事」。
        var hook = _mouseHook;
        _cursorSeen = false;
        CursorWatchTick();
        var teardown = _healTeardown;
        new System.Threading.Thread(() =>
        {
            bool ok;
            string? suspects = null;
            try
            {
                suspects = teardown.GetAwaiter().GetResult();
                if (token != Volatile.Read(ref _hookInstallToken)) return;
                ok = hook.Install();
            }
            catch { ok = false; }
            // 调度器正在关闭时 BeginInvoke 会抛：那是退出路径，本来也不需要这份结果。
            try { Disp.BeginInvoke(() => OnHookInstalled(hook, token, ok, suspects)); } catch { }
        })
        { IsBackground = true, Name = "Clockwork.HookInstall" }.Start();
    }

    /// <summary>安装结果回到 UI 线程才处理：成功只记日志，失败要收尾（Dispose / 关窗 / 弹气泡）。</summary>
    //
    // 两格都要对：号必须还是最新那一个，且 `_mouseHook` 必须还是本次安装的那个对象。
    // 号是主判据（每一次改动 `_mouseHook` 的路都会动它）；引用那格是兜底——
    // 号只增不减、又是 int，万一哪天有人加了条改 `_mouseHook` 的路却忘了动号，
    // 这一格还能拦住「结果落在一个已经不存在的对象上」。两格都便宜，没必要只留一个。
    private void OnHookInstalled(Native.MouseHook hook, int token, bool ok, string? suspects)
    {
        if (token != _hookInstallToken || !ReferenceEquals(hook, _mouseHook)) return;
        if (ok)
        {
            if (_prevSource == "heal") _prevSuspects = suspects;
            _mouseHookFailed = false;
            _healDeferred = 0;
            // **只在有「前任的账」时记一行，也就是只在自愈、手动「重新挂钩」、开机后抢链首之后。**
            //
            // 此前这里对**每一次**装上都记一行成功，于是：每次启动一行、每次改中键阈值或手势开关
            // （SaveConfig 末尾会调到这儿）再一行。它们全是「一切正常」，而这个文件是唯一的事后线索、
            // 又只有 128KB——用成功刷掉真故障的历史，恰恰废掉了它存在的理由。
            // 「装上了」这件事状态行已经在报（Deaf / Stale 两档），不必再往错误日志里记一笔。
            //
            // 剩下这几条路值钱，因为它们各自在摘掉旧钩子**之前**抄了一份账（_prevBeat/_prevRight）：
            //   收到过输入吗：一次都没有 = 装的那一刻就不对；有过、停了 = 被 Windows 摘的。两者修法完全不同。
            //   收到过右键吗（按下与抬起分开）：前者 yes 而后者 no，说明右键在到达钩子链之前就被
            //   别人拿走了（鼠标驱动改键、或别的程序的低级钩子吞了它）——那时本程序一切正常，
            //   光看前一格永远查不出来。
            // 而这两条路上 _mouseHook 都已被调用方置空，所以这里不必再自己抄一份 prev：
            // 那个捕获只在「改设置触发的重装」上非空，而那一条正是现在不记的。
            if (_prevBeat == null) return;
            // 英文常量，不走 resx：这个文件是拿去贴 issue 的，读它的人未必读得懂用户那门语言，
            // 而 18 份译文里同一条线索会长出 18 种写法，grep 不到一起。用户要读的那份日志是
            // clockwork.run.log（托盘「查看上次启动日志」），那一份仍然全本地化。
            // source 放最前：它是唯一的分支点，决定后面这些数字该往哪个方向读。
            // heal = 看门狗判死了（可能真的被摘，也可能只是上游钩子卡了一下）；
            // manual = 用户在排障时点的；boot = 开机抢链首的正常一次。
            // 三个数值取自 `_mouseHook*` 那组字段而不是局部变量：安装结果现在是**异步**回来的，
            // 局部变量早就不在作用域里了；而号与引用那两道闸保证了字段里此刻装的就是本次那套参数。
            AppendErrorLog($"mouse hook reinstalled: source={_prevSource} middleHoldMs={_mouseHookMs} "
                           + $"middleTolerance={_mouseHookTolerance} gestures={_mouseHookGesture} "
                           + $"prevEverFired={_prevBeat} prevRightButton={_prevRight ?? "-"} "
                           + $"prev{_prevMiddle ?? "-"} "
                           + $"silentFor={(_prevSince == long.MaxValue ? "never" : _prevSince + "ms")} "
                           // 发不出去 vs 收不到，是两种表现一样、修法完全相反的故障（见 MouseHook.InjectRejected）。
                           + $"injectRejected={_prevRejected} "
                           // 与 silentFor 合看才分得开「链被上游堵」和「钩子被系统摘」（见 _prevUpstream）。
                           // 只报峰值，所以它是**这一任钩子**的账，不是这一刻的瞬时值。
                           + $"upstreamMax={_prevUpstream}ms "
                           // 与 upstreamMax 成对，回答的是**相反**的那个问题：别人堵了我们多久 / 我们自己
                           // 离被摘还有多远（LowLevelHooksTimeout 是回调的预算，本机实测 300ms）。
                           // 这一格非零且接近 300，就说明「钩子被摘」是我们自己造成的，别再去查上游。
                           + $"callbackMax={_prevCallbackMax}ms "
                           // **oursMax 与 callbackMax 成对**：那一格量离被摘还有多远，这一格量**是谁**吃掉了它。
                           // ours≈0 = 慢的全在链上（别人的钩子堵的）；ours 大 = 我们自己把自己搞死。
                           // 只看 callbackMax 时这两种病长得一模一样，而修法相反（见 MouseHook._oursWindowMax）。
                           + $"oursMax={_prevOursMax}ms "
                           // callbackMax 那一格再往下劈两半：链（别人的）与注入（我们自己的 SendInput）。
                           // 缺这两格时 `ours=0ms` 只能证明「不在我们自己的计算里」，
                           // 证不了「不是我们的注入堵的」——而那两种病修法相反（见 MouseHook._injectMs 处）。
                           + $"chainMax={_prevChainMax}ms replayMax={_prevReplayMax}ms replayQueued={_prevReplayQueued} replayDropped={_prevReplayDropped} "
                           // 与上面 replayDropped 并排：重入层数被限住时留下的痕迹。
                           // 非零说明那段时间链在堵、我们主动不再往里叠注入（见 MouseHook.RescueDragDown）。
                           + $"rescueSkipped={_prevRescueSkipped} "
                           // 链被堵时唯一拿得到的人证：那一刻谁在场（见 _prevSuspects）。
                           // 只有 `upstreamMax` 大才有意义——那时是别人堵的，这一格是唯一的线索；
                           // 而它只是候选，不是判决，所以写 `suspects=` 而不是 `culprit=`。
                           + $"suspects={_diag.StickyCell(_prevSuspects)}");
            _prevBeat = _prevRight = _prevMiddle = _prevSource = null;   // 这份账只用一次，别让它污染下一条非自愈的记录
            _prevSuspects = null;
            return;
        }
        // 装不上（受限令牌、组策略、被安全软件拦）：如实说。静默失败的话，用户会以为
        // 自己按得不够久，一直加长按时间去试一个根本没装上的钩子。
        //
        // **这一类才是这个文件该记的。** 改之前刚好相反：每次装上都记一行成功，装不上却只弹一句气泡——
        // 气泡关掉就没了，于是唯一真正需要事后追查的那种故障，日志里一个字都没有。
        // 和气泡同受 _mouseHookFailed 夹一次：ApplyMouseHook 每次保存配置都会走到，
        // 不夹的话一个装不上的钩子会把日志按保存次数刷满——那正是这轮要修的毛病。
        var win32 = hook.LastError;   // 先取错码，Dispose 之后就没人能问了
        ClearGestureYield("install-failed");
        // **按不上也要按关掉那条路收尾**，与上面 `!wantPress && !wantGesture` 那个分支同一套。
        // 漏了不是漏一次：ApplyMouseHook 在每次 SaveConfig 末尾都会走到，而 `_mouseHook` 已经是 null
        // 让上面那个「已经是想要的状态」早退永远不成立——于是每保存一次就新建一个 MouseHook，
        // 每个都带两个 System.Threading.Timer（_alarm 与抬起账的看门狗 _upWatchdog），上一个连 Dispose 都没调就被丢了。
        // 轨迹窗与 2 Hz 的「钩子还活着吗」同理：前面刚建完 / 刚上弦，而自愈那一句一看 `_mouseHook == null`
        // 就立即返回，于是那个计时器永远转着、每半秒一次 GetCursorPos，什么也不做。
        hook.Dispose();
        _mouseHook = null;
        _hookInstallToken++;
        CloseTrail();
        ApplyCursorWatch(false);
        if (!_mouseHookFailed)
        {
            AppendErrorLog($"mouse hook install failed: middleHoldMs={_mouseHookMs} gestures={_mouseHookGesture} win32={win32}");
            WarnToast(Strings.Get("Warn_MouseHookFail"));
        }
        _mouseHookFailed = true;
    }

    // A3 自救回来的账。字段与 OnHookInstalled 那条同口径；source=selfrecover 让排障时
    // 一眼分清「UI 看门狗判死」与「钩子线程自己超时后重装」。
    private void OnHookSelfRecovered(Native.MouseHook source, Native.MouseHook.HookRecoveryReport report)
    {
        if (!Disp.CheckAccess()) { try { Disp.BeginInvoke(() => OnHookSelfRecovered(source, report)); } catch { } return; }
        // 自救结果回到 UI 时，这个钩子可能已经被换配置/自愈拆掉了；旧结果不许改新钩子的状态。
        if (!ReferenceEquals(source, _mouseHook)) return;
        var a = report.Previous;
        var prevRight = RightAccount(a.RightDown, a.RightUp);
        var prevMiddle = MiddleAccount(a.MiddleDown, a.MiddleUp, a.MiddleFired, a.DragEscapes);
        var silent = a.SilentForMs == long.MaxValue ? "never" : a.SilentForMs + "ms";
        if (!report.Ok)
        {
            // 重装也失败：不偷偷留在「看起来还装着」的状态；交给状态行/管理器去说。
            ClearGestureYield("selfrecover-failed");
            _mouseHookFailed = true;
            CloseTrail();
            ApplyCursorWatch(false);
            AppendErrorLog($"mouse hook self-recover failed: middleHoldMs={_mouseHookMs} gestures={_mouseHookGesture} "
                           + $"prevEverFired={(a.EverBeat ? "yes" : "no")} prevRightButton={prevRight} "
                           + $"silentFor={silent} callbackMax={a.CallbackMaxMs}ms chainMax={a.ChainMaxMs}ms "
                           + $"replayMax={a.ReplayMaxMs}ms suspects={_diag.StickyCell(HookSuspects.Describe(HookSuspects.RunningProcessNames()))}");
            OnYieldChanged?.Invoke();
            return;
        }
        _mouseHookFailed = false;
        _healDeferred = 0;
        AppendErrorLog($"mouse hook reinstalled: source=selfrecover middleHoldMs={_mouseHookMs} "
                       + $"middleTolerance={_mouseHookTolerance} gestures={_mouseHookGesture} "
                       + $"prevEverFired={(a.EverBeat ? "yes" : "no")} prevRightButton={prevRight} prev{prevMiddle} "
                       + $"silentFor={silent} injectRejected={a.InjectRejected} upstreamMax={a.UpstreamMaxMs}ms "
                       // oursMax 与 callbackMax 成对：ours≈0 = 慢的全在链上（别人的钩子），ours 大 = 我们自己慢。
                       + $"callbackMax={a.CallbackMaxMs}ms oursMax={a.OursMaxMs}ms chainMax={a.ChainMaxMs}ms "
                       + $"replayMax={a.ReplayMaxMs}ms replayQueued={a.ReplayQueued} replayDropped={a.ReplayDropped} "
                       + $"rescueSkipped={a.RescueSkipped} "
                       + $"suspects={_diag.StickyCell(HookSuspects.Describe(HookSuspects.RunningProcessNames()))}");
    }

    private void UpdateTrailLook() =>
        _trail?.ApplyLook(_config.Settings.GestureTrailWidth,
                          _config.Settings.GestureTrailStyle,
                          _config.Settings.GestureTrailFade,
                          _config.Settings.GestureShowActionLabel);

    private void CloseTrail()
    {
        // 仪表跟着覆盖窗一起收。放在 null 早退**之前**：两者由 ApplyMouseHook 同时置位，
        // 但收尾这条路有多个入口（关手势、装钩失败、退出），漏关一格就会留下一个空转的计时器。
        ApplyStallWatch(false);
        if (_trail == null) return;
        _trail.Dispose();
        _trail = null;
    }

    // 画出来了却没绑任何东西：说一句，别沉默地吞掉。
    //
    // 沉默把三件完全不同的事混成一件——「手势总开关关着」「这条笔画没绑动作」「动作跑失败了」，
    // 在用户眼里都是「按了没反应」，而这三件事要做的补救完全不同。报出**画出来的那一串**，
    // 用户当场就能对照管理器里的列表：形状对不上就再画一次，形状对得上就是别处出了问题。
    // **就地说，别弹通知卡。** 从前这里走 ShowToast：一张带标题带图标、从屏幕角落滑进来的卡片，
    // 只为说一句「↑↓ 没绑动作」。份量和事情完全不匹配——手势是一划而过的操作，反馈却比操作本身还重，
    // 而且出现在离你的手一整个屏幕远的地方，眼睛得先找到它。
    // 现在把这一串画在笔迹那扇覆盖窗上、收笔点旁边，亮 0.9 秒自己消失：你在哪收的笔，答案就出在哪。
    // 要报的信息一个字没少（画出来的那一串），只是不再打断你。
    private void GestureUnmatched(string path)
    {
        // 这一划没绑上，但它也许**在别的程序里**绑着。
        //
        // 「↑↓ 没绑动作」与「↑↓ 只在 Chrome 里」在用户眼里是同一种沉默：按了没反应。
        // 而这两件事的补救完全不同——前者要去绑，后者要换个程序画。
        // 分应用绑定一多，这两件事在界面上就再也分不开了，于是药丸得说出是哪一个程序。
        var apps = _libraryRoutes?.BoundApps(path) ?? [];
        _trail?.Note(apps.Count > 0
            ? Strings.Lf("Gesture_BoundElsewhere", Core.GestureGate.Arrows(path), string.Join(", ", apps))
            : Core.GestureGate.Arrows(path));
    }


}
