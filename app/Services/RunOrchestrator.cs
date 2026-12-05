using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;
using Clockwork.Core;
using Clockwork.Engine;
using Clockwork.I18n;

namespace Clockwork.Services;

// Action-library execution and startup references share stop, admission and completion reporting.
// _config 以回调现取——App 在启动时会把
// 字段整个换掉（LoadConfig），服务不能抓旧引用。UI 编组走 Application.Current.Dispatcher，
// 与原来「App 实例的 Dispatcher」同一个调度器。
internal sealed class RunOrchestrator
{
    private readonly Func<RootConfig> _cfg;
    private readonly Func<string> _cfgDir;
    private readonly AppDiagnostics _diag;

    public RunOrchestrator(Func<RootConfig> cfg, Func<string> cfgDir, AppDiagnostics diag)
    {
        _cfg = cfg; _cfgDir = cfgDir; _diag = diag;
        _actionRuntime.InstanceStarted += _runGate.Begin;
        _actionRuntime.InstanceFinished += _runGate.End;
        StateValues.PersistenceFailed += error => Disp.BeginInvoke(() => WarnToast(Strings.Lf("Mark_Exception", error.Message)));
    }

    // Configuration is read on admission; background execution receives its frozen plan.
    private static Dispatcher Disp => System.Windows.Application.Current.Dispatcher;
    private RootConfig _config => _cfg();
    private string CfgDir => _cfgDir();
    private void ShowToast(string title, string message, Views.ToastLevel level = Views.ToastLevel.Info,
                           int durationMs = -1, string? key = null, bool log = true)
        => _diag.ShowToast(title, message, level, durationMs, key, log);
    private void WarnToast(string msg) => _diag.WarnToast(msg);
    private static string Lf(string key, params object[] args) => Strings.Lf(key, args);

    // —— 运行状态（主窗口急停按钮据此显示/隐藏）——
    // Include detached invocations that outlive their parent action.
    private readonly RunGate _runGate = new();
    // Resident actions must not keep the startup list's previous stop signal latched forever.
    private readonly RunGate _startupGate = new();
    private readonly ActionRuntime _actionRuntime = new();
    internal ActionButtonStates ButtonStates { get; } = new();
    internal ActionStateValues StateValues => _actionRuntime.StateValues;
    private int _launchRunning;   // 0/1 并发守卫
    private int _retired;
    public Func<ActionLibraryDocument?>? ActionCatalog;
    public Func<ActionInvocation, nint, ActionFlowHost>? CreateLibraryHost;
    public Func<ActionAppointmentRequest, Func<bool>, string>? ScheduleLibraryAction;
    public Func<ActionAppointmentTiming, Func<bool>, ActionAppointmentTiming?>? PickAppointmentTiming;

    public bool IsRunning => _runGate.Active > 0 || _actionRuntime.IsRunning;
    internal bool IsRetired => Volatile.Read(ref _retired) != 0;

    // Imported files invalidate every old entry, even after an ordinary run clears the stop signal.
    internal void Retire()
    {
        if (Interlocked.Exchange(ref _retired, 1) != 0) return;
        StopSignal.Request();
        _actionRuntime.CancelAll();
        if (StateValues.Retire() is { } error) WarnToast(Strings.Lf("Mark_Exception", error.Message));
    }

    public async Task<ActionFlowResult> RunLibraryAsync(ActionDefinition action, ActionFlowHost host,
                                                       Func<Func<bool>, Task>? prepare = null, ActionLibraryDocument? document = null,
                                                       string? inputParameter = null, RunBudget? budget = null, IReadOnlyDictionary<string, object>? initialVariables = null)
    {
        if (IsRetired) return new(false, true, new Dictionary<string, object>(), [], Invocation: host.Invocation);
        try
        {
            _runGate.Begin();
            return await _actionRuntime.RunAsync(action, host with
            {
                IsCancelled = () => IsRetired || host.IsCancelled(),
                ScheduleAction = host.ScheduleAction ?? ScheduleLibraryAction,
                InitialVariables = initialVariables ?? host.InitialVariables,
                PickAppointmentTiming = host.PickAppointmentTiming ?? PickAppointmentTiming,
                SavedActionIds = ActionCatalog?.Invoke()?.Actions.Select(action => action.Id).ToHashSet(StringComparer.Ordinal),
                SetActionBadge = (actionId, badge) => ButtonStates.For(actionId).SetBadge(badge),
                SetActionOverlay = ButtonStates.PersistentStorageAvailable ? (actionId, overlay) => ButtonStates.SetOverlay(actionId, overlay) : null,
                SetActionContextMenu = ButtonStates.PersistentStorageAvailable ? (actionId, menu) => ButtonStates.SetContextMenu(actionId, menu) : null,
                ReadActionContextMenu = actionId => ButtonStates.For(actionId).ContextMenu,
                ReadSavedScriptSource = actionId => (ActionCatalog?.Invoke()?.Actions.FirstOrDefault(saved => saved.Id == actionId)?.Content as ScriptOperation)?.Source,
            }, document, inputParameter,
                prepare: prepare == null ? null : cancelled => IsRetired ? Task.CompletedTask : prepare(cancelled), budget: budget);
        }
        finally { _runGate.End(); }
    }

    public event Action? RunStateChanged;

    // 运行闸的变化搬到 UI 线程再广播：Begin/End 都在后台运行线程上调，订阅方（急停按钮）要动控件。
    // 单独一步装配而不是构造里干：Dispatcher 要等 Application 存在（App 字段初始化时还没有）。
    public void Attach()
    {
        _runGate.ActiveChanged += () => Disp.BeginInvoke(() => RunStateChanged?.Invoke());
        _actionRuntime.ActiveChanged += () => Disp.BeginInvoke(() => RunStateChanged?.Invoke());
        _actionRuntime.StopRequested += action => ShowToast(action.Name, Strings.Lf("Flow_ActionStopped", action.Name));
        _actionRuntime.DetachedCompleted += (action, result) =>
        {
            if (!string.IsNullOrEmpty(result.Message)) ShowToast(action.Name, result.Message);
            if (result.ShouldReportFailure)
                WarnToast(result.Failure?.Error ?? Strings.Get("Flow_SelectionFailed"));
        };
    }

    // 急停唯一出口：全局热键、托盘菜单、主窗口按钮三个入口都走这里，免得日后长出第四种写法。
    // 置位后由各运行线程在动作边界自查退出，长等待（启动延迟/等窗口）被 InterruptibleSleep 立刻打断。
    // 气泡是必须的：按下去当场没有任何反应，用户会以为按钮是坏的、然后接着乱按。
    public void RequestStop()
    {
        StopRunningActions();
        ShowToast("Clockwork", Strings.Get("Hotkey_Stopped"), Views.ToastLevel.Warn);
        // 不在这儿动急停按钮：它只由「有没有东西在跑」决定，而那个变化由运行闸(RunGate)统一广播。
        // 被豁免的常驻动作仍占用运行闸；发出停止请求不意味着所有实例已经结束。
    }

    internal void StopRunningActions()
    {
        StopSignal.Request();
        _actionRuntime.RequestGlobalStop();
    }

    // 开机清单跑完后的「重装鼠标钩子抢链首」——钩子域归 GestureCoordinator，这里只留一个出口，
    // 由 App 在装配时接上（见 RunLaunchAsync 里的那一句）。
    public Action? OnBootSequenceDone;

    internal async Task<ActionStartupResult> RunStartupActionsAsync(ActionStartupPlan plan, bool boot, nint target, ActionStartupBootOptions? bootOptions = null,
        Action<ActionFlowResult>? onActionCompleted = null)
    {
        if (IsRetired) return new(new(0, 0, true, false), [], null);
        try
        {
            _startupGate.Begin();
            _runGate.Begin();
            return await plan.RunAsync(async (entry, action, document, budget) =>
            {
                var host = CreateLibraryHost!(new(ActionEntrySource.Startup, entry.Id, Interactive: !boot), boot ? nint.Zero : target);
                var result = await RunLibraryAsync(action, host, document: document, inputParameter: entry.InputParameter, budget: budget);
                if (!result.Completed && !result.Cancelled)
                    _diag.AppendErrorLog($"startup action failed mode={(boot ? "boot" : "manual")} action={System.Text.Json.JsonSerializer.Serialize(action.Id)} entry={System.Text.Json.JsonSerializer.Serialize(entry.Id)}");
                if (!string.IsNullOrEmpty(result.Message)) ShowToast(action.Name, result.Message);
                onActionCompleted?.Invoke(result);
                return result;
            }, ms => Task.Run(() => StopSignal.InterruptibleSleep(ms)), () => IsRetired || StopSignal.IsRequested,
                boot: bootOptions, ready: () => Task.Run(() => ReadyGate.WaitSystemReady()));
        }
        finally { _startupGate.End(); _runGate.End(); }
    }

    // 后台跑启动清单（手动重跑或 --boot）。并发守卫防重入交错。
    public void RunLaunchAsync(bool boot)
    {
        if (IsRetired) return;
        if (Interlocked.Exchange(ref _launchRunning, 1) == 1) return;   // 已有一次在跑，忽略
        Native.WindowManager.MarkForegroundBaseline();   // 「恢复活动窗口」要回的就是此刻这个
        var target = boot ? nint.Zero : Native.Win32.ForegroundWindowOfOthers();
        ActionStartupBootOptions? bootOptions;
        ActionStartupPlan startup;
        try
        {
            bootOptions = boot ? new(_config.Settings.StartupDelaySeconds, _config.Settings.StartupWaitForReady) : null;
            startup = new(ActionCatalog?.Invoke() ?? new());
            // Capture the target, bodies and options before confirmation can take focus.
            if (!boot)
            {
                var names = startup.Names;
                if (names.Count == 0 || !ConfirmRerunLaunchList(names))
                {
                    Interlocked.Exchange(ref _launchRunning, 0);
                    if (names.Count == 0) ShowToast("Clockwork", Strings.Get("Startup_NoRun"));
                    return;
                }
            }
        }
        catch (Exception ex)
        {
            Interlocked.Exchange(ref _launchRunning, 0);
            WarnToast(Lf("Warn_LaunchRunCrashed", ex.Message));
            return;
        }
        var cfgDir = CfgDir;
        Task.Run(async () =>
        {
            try
            {
                // Begin 在 try **里面**：它（连同广播 ActiveChanged 的订阅方）可能抛，
                // 抛在 try 外的话 finally 不跑，_runGate.End() 与 _launchRunning 的复位一起被跳过——
                // 主窗口的急停按钮从此永远亮着，而 _launchRunning 卡在 1 会让「重跑清单」再也点不动。
                _startupGate.Begin();
                _runGate.Begin();
                var result = await RunStartupActionsAsync(startup, boot, target, bootOptions);
                try { StartupRunLog.Write(Path.Combine(cfgDir, "clockwork.run.log"), result, DateTime.Now); }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException) { WarnToast(Lf("Mark_Exception", error.Message)); }
                Disp.Invoke(() =>
                {
                    if (IsRetired) return;
                    // 开机那一次以前被排除在回执之外（原写法 if (!boot)），本意大概是「登录时别吵」。
                    // 但 NotifyRunResult 成功时本来就一言不发，只在撞步数上限 / 被急停 / 有步骤失败时开口——
                    // 于是「排除开机」实际排掉的只有坏消息：12 步里 3 步失败，屏幕上一声不响，
                    // 真相躺在一个要用户自己想起来去翻的日志文件里。而这恰恰是最该被告知的一次运行:
                    // 手动重跑时人就在屏幕前，失败当场就看见了；开机那次没人看着，日志是唯一的证人。
                    NotifyRunResult(result);
                    if (!boot && result.Summary is { Total: 0, Stopped: false })
                        ShowToast("Clockwork", Strings.Get("Startup_NoRun"));
                    // 开机这一趟跑完，清单里延迟启动、且装了低级钩子的工具（AHK / 启动器类）都已装钩，
                    // 此刻重装一次把钩子链首抢回来（接线见 OnBootSequenceDone）。
                    if (boot) OnBootSequenceDone?.Invoke();
                });
            }
            // 没有 catch 时任何异常都让整个开机序列静默中止（无日志/无 toast/什么都没启动）——如实报出来。
            catch (Exception ex) { WarnToast(Lf("Warn_LaunchRunCrashed", ex.Message)); }
            finally { _startupGate.End(); _runGate.End(); Interlocked.Exchange(ref _launchRunning, 0); }
        });
    }

    private void NotifyRunResult(ActionStartupResult r)
    {
        var s = r.Summary;
        // 截停要先判：撞步数上限时 Stopped 也是 true（循环因此提前退出），但告诉用户「已手动停止」是在说
        // 一件他没做过的事——真相只躺在他得手动打开的日志里。与 WriteLog 的 stopHdr 用同一优先级。
        if (s.Truncated) ShowToast("Clockwork", Strings.Get("Warn_RunBudget"), Views.ToastLevel.Warn);
        else if (s.Stopped) ShowToast("Clockwork", Lf("Tray_LaunchStopped", s.Total), Views.ToastLevel.Warn);
        else if (s.Fail > 0) ShowToast("Clockwork", Lf("Tray_LaunchWarn", s.Total, s.Fail), Views.ToastLevel.Warn);
    }

    // 手动重跑整份启动清单的确认框：把「这一次会做哪几件事」摊开，让人看着内容按下去。
    //
    // 为什么要有这道：托盘菜单里那一句「重新运行启动清单」只有七个字，而清单里的步骤多半不可逆
    // （关窗口、发按键、结束程序）。点下去就没有回头路——补救只能靠日志，而日志要跑完才写。
    // **面板底栏那颗与托盘那一条走的是同一段代码**（见 PanelCoordinator.BuildPanelOps），
    // 所以两处都会先弹这道确认——闸不在「哪一处入口」上，而在「手动重跑」这条路上。
    //
    // 为什么只问这一次、不是逐条问：逐条问会把一次重跑变成十几次点击，而连点十几次的人早就不看
    // 内容了——那道闸就白设了，还把「重跑」变成一件比开机还费劲的事。
    // 真正不可逆的那几步（关机/重启/注销）仍由模块单独确认，
    // 两道闸问的是两件事：这一道问「整份清单现在跑不跑」，那几道问「这一件现在做不做」。
    //
    // owner=null：托盘与面板底栏两处点进来的，都没有「属于谁」的主窗可认。无主时 BrandDialog
    // 自己置顶，见得着，也不会把主界面一起拽到前台（见 BrandDialog.Show 的说明）。
    private bool ConfirmRerunLaunchList(IReadOnlyList<string> actionNames)
    {
        var (_, lines, more) = LaunchPreview.Build(actionNames);
        // 「是」那颗印动作名（重新运行启动清单）：
        // 手在键盘上、屏幕上还是别人的程序时，用户要看见自己按下去的是哪件事。
        return Disp.Invoke(() => Views.BrandDialog.Confirm(
            null, Strings.Get("Confirm_Title"), LaunchPreview.Message(lines, more), Views.ToastLevel.Warn,
            Strings.Get("Tray_Rerun"), Strings.Get("Ed_Cancel")));
    }
}
