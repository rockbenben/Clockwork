using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;
using Clockwork.Core;
using Clockwork.Engine;
using Clockwork.I18n;
using Clockwork.Native;
using Microsoft.Win32;

namespace Clockwork;

// 应用外壳：单实例 + AUMID + 崩溃兜底 + 配置加载 + --boot 分发 + 托盘 + 隐到托盘。
// Application 在 WPF/WinForms 间歧义，显式限定为 WPF。
public partial class App : System.Windows.Application
{
    private const string Aumid = "rockbenben.clockwork";

    private Mutex? _mutex;
    private EventWaitHandle? _showEvent;
    private EventWaitHandle? _runEvent;        // --run-action 的跨实例投递信号
    private ActionRunRequest? _initialActionRequest;
    private RegisteredWaitHandle? _showWait;   // 持引用防注册等待被回收；随进程退出
    private RegisteredWaitHandle? _runWait;    // 同上，监听 _runEvent
    private TrayIcon? _tray;
    private MainWindow? _main;
    private RootConfig _config = new();
    // toast / 错误日志 / 最近通知的整体出口（Services/AppDiagnostics.cs）。配置目录归属仍在 App，以回调传入。
    private readonly Services.AppDiagnostics _diag;

    public App()
    {
        _diag = new(() => CfgDir);
        // _config 此刻还是占位对象——编排器拿的是 () => _config 回调，现取不抓旧引用。
        _runner = new(() => _config, () => CfgDir, _diag);
        _hotkeys = new(() => _config, () => new WindowInteropHelper(_main!).EnsureHandle(), _diag, _runner);
        _keyboardAssistant = new(Dispatcher, _hotkeys.IsReserved, (message, warning) =>
            ShowToast(Strings.Get("Assist_Title"), message, warning ? Views.ToastLevel.Warn : Views.ToastLevel.Info, key: "keyboard-assistant"), runAction: RunPrefixHotkey, functionKey: _hotkeys.IsFunctionHotkey);
        _reminders = new(() => _config, () => CfgDir, SaveConfig, _diag, _runner);
        _gesture = new(() => _config, SaveConfig, _diag);
        _panelHub = new(() => _config, _diag, _runner, _reminders);
    }
    private readonly Services.KeyboardAssistantService _keyboardAssistant;
    private bool _assistantStarted, _assistantSuspended;
    private string _cfgPath = "";
    private bool _configSuperseded;   // 导入成功或恢复失败：旧内存不再代表磁盘，禁止回写（见 MarkConfigSuperseded）

    // 面板位置统计独立于定义与配置保存；键的边界见 Services/PanelUsageTracker.cs。
    private readonly Services.PanelUsageTracker _usage = new();
    // （面板统计的传参接线随面板域迁到 PanelCoordinator，文本守卫也跟着走。）
    private string _exeDir = "";
    private string _exePath = "";
    // 运行编排（单步/整组/启动清单/急停）的整体实现，见 Services/RunOrchestrator.cs。
    // 在 App 构造里装配：DevChecks 的 --smoke 也会建主窗口并订阅 RunStateChanged，不能等到 OnStartup。
    private readonly Services.RunOrchestrator _runner;
    // 全局热键（急停/面板/一键直达/组键）的整体实现，见 Services/HotkeyManager.cs。
    private readonly Services.HotkeyManager _hotkeys;

    // 提醒引擎的运行时外壳（计时器/触发/事件线/勿扰/耐久态），见 Services/ReminderScheduler.cs。
    private readonly Services.ReminderScheduler _reminders;
    // 鼠标钩子与手势（装/卸/自愈/笔迹/仪表），见 Services/GestureCoordinator.cs。
    private readonly Services.GestureCoordinator _gesture;
    // 快捷面板（浮窗开关/瓦片构建/管理器），见 Services/PanelCoordinator.cs。
    private readonly Services.PanelCoordinator _panelHub;

    /// <summary>接管等待的「分片」长度：每等这么久醒一次，看看是该继续等还是该退（见 ClaimSingleInstance
    /// 的循环）。它同时是「双击 exe 而老实例活得好好的」这条常态路径的总耗时——第一片等完、查到同伴进程
    /// 还活着就立即退。原来是单次 1200 毫秒的死等，每次双击都白转 1.2 秒的忙碌光标。</summary>
    private static readonly TimeSpan HandoffTakeoverWait = TimeSpan.FromMilliseconds(250);

    /// <summary>接管尝试的总上限。两类进程会等到这么久：被 <see cref="RelaunchForLanguage"/> /
    /// <see cref="RelaunchElevated"/> 派出来顶替老实例的（接管是它唯一的目的），以及双击后发现同伴进程
    /// 已消失的（没人会替它显示窗口，退出等于一个实例都不剩）。接管失败的后果不对称——等长一点的代价
    /// 只是一个看不见的进程多活几秒，而放弃得太早的代价是托盘应用凭空消失、用户只会以为程序崩了。</summary>
    private static readonly TimeSpan RelaunchTakeoverWait = TimeSpan.FromSeconds(3);

    // 启动只做编排，每一步的细节和理由都在各自的方法里。
    //
    // 提权子任务在 Program 中分流。这里的顺序有三处硬约束：
    //   · 单实例判定要早于任何进程级副作用，否则一个马上要退出的多余进程会先去改共享状态；
    //   · AUMID 声明必须早于第一个 UI 对象（微软的要求），否则任务栏分组认不出是同一个应用；
    //   · UI 文化与 RTL 元数据必须早于建第一个窗口，XAML 的本地化在加载时就解析完了。
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        ShutdownMode = ShutdownMode.OnExplicitShutdown;   // 关窗=隐到托盘；退出仅经托盘
        DispatcherUnhandledException += (s, ex) => { ShowCrash(ex.Exception); ex.Handled = true; };
        AppDomain.CurrentDomain.UnhandledException += (s, ex) => ShowCrash(ex.ExceptionObject as Exception);
        // 第三个入口：没 await 的 Task 吞掉的异常，在 GC 回收该 Task 时才冒出来（终结器线程、非致命）。
        // 只记日志不弹窗——冒出来的时机和出错的时机隔着一次 GC，弹窗没有上下文可指；SetObserved 防止
        // 宿主策略把它升级成进程退出。
        TaskScheduler.UnobservedTaskException += (s, ex) => { ex.SetObserved(); _diag.LogError(ex.Exception); };

        // 开发期自查（--smoke / --selftest / --keysend / --shots / --screenshots / --trayshot / --hookprobe，
        // 见 DevChecks.cs）：在单实例之前——托盘里正在用的实例照常工作。
        if (e.Args.Contains("--smoke") || e.Args.Contains("--shots") || e.Args.Contains("--selftest")
            || e.Args.Contains("--screenshots") || e.Args.Contains("--hookprobe") || e.Args.Contains("--trayshot")
            || e.Args.Contains("--keysend"))
        { RunDevCheck(e.Args); return; }

        try
        {
            _initialActionRequest = RunRequest.ParseActionArgs(e.Args);
            if (_initialActionRequest != null)
                _initialActionRequest = _initialActionRequest with { TargetWindow = Win32.ForegroundWindowOfOthers().ToInt64(), MouseOrigin = ActionOriginCapture.CurrentPosition() };
        }
        catch (InvalidDataException) { Shutdown(2); return; }

        if (!ClaimSingleInstance(e.Args)) return;     // 已有实例在跑：叫醒它，自己退出

        ResolveSelfPaths();
        DeclareAppUserModelId();
        LoadConfig();
        _diag.AppendErrorLog($"session started version={Clockwork.MainWindow.AppVersion()} boot={e.Args.Contains("--boot")}");
        ApplyUiCulture();
        LoadActionLibrary();
        LoadReminderState();
        StartExplorerPaths();
        // 出厂示例跟着界面语言走。换过语言、导入过别处的配置、或者首启时系统语言
        // 不在支持列表里，配置里都可能留着一屏别的语言的示例——而那些示例正是
        // 用户用来搞懂这个程序的东西。没被用户改过的换成当前语言的；改过的一个字不动。
        // 必须在 ApplyUiCulture 之后：当前文化就是界面语言，换出来的才是这一门。
        if (Core.SampleText.Relocalize(_config)) SaveConfig();
        ApplyTheme(_config.Settings.Theme);
        WatchSystemTheme();

        BuildShell();          // 主窗口 + 托盘
        // 配置读不出来的告警要等到这里才发得出去：LoadConfig 跑在托盘之前，那时没有任何可用的提示通道。
        if (_configUnreadable)
            WarnToast(_configBackupError == null
                ? Lf("Warn_ConfigUnreadable", _cfgPath + ".bad")
                : Lf("Warn_ConfigBackupFailed", _cfgPath, _configBackupError));
        StartEngines();        // 提醒计时器 / 系统事件 / 全局热键 / 跨实例显示信号
        ShowInitialWindow(e.Args);

        // 放在最后、且不等它：注册表 + 图标解压是给「通知弹出时系统去读」用的，最快也要等到第一条提醒，
        // 而它此前堵在读配置和显示窗口之前。整体 try/catch 兜住——注册表被策略锁死之类的场景不该拖累启动，
        // 后果只是通知里没有应用图标。
        Task.Run(() => { try { RegisterAumidBranding(); } catch { } });

        // 开机检查更新：**默认关**（AppSettings.CheckUpdates），勾上之后每次启动问一次 GitHub——
        // 这是本程序唯一会联网的行为。fire-and-forget：慢网或没网都不该拖住启动。
        // 没勾上就一步都不走，连请求都不发。
        if (_config.Settings.CheckUpdates) _ = CheckForUpdatesOnStartup();
    }

    private async Task CheckForUpdatesOnStartup()
    {
        var info = await UpdateChecker.RunAsync(Clockwork.MainWindow.AppVersion());
        if (info.Status == UpdateStatus.Ready)
            ShowToast("Clockwork", Lf("Update_Ready", info.Latest, info.ExePath ?? ""));
        else if (info.Status == UpdateStatus.SetupAvailable)
            ShowToast("Clockwork", Lf("Update_SetupAvailable", info.Latest));
    }

    // 命令行解析在 Core.RunRequest；接收方使用新动作库解析目标。

    // 单实例（best-effort）：已运行则置信号让旧实例显示窗口，自己退出。同步对象创建/打开失败
    // （另有提权实例持有同名命名对象、ACL 受限等）绝不因此崩溃——按「本实例照常运行」放行。
    // 返回 false = 本进程该退出。
    private bool ClaimSingleInstance(string[] args)
    {
        try
        {
            // Local\ = 每登录会话一实例（曾是 Global\ 整机一实例）：快速切换用户时，第二个会话双击 exe
            // 本该开出自己的实例——Global 下信号会去唤醒第一个会话里的窗口，第二个用户什么都看不见。
            // 托盘应用是每用户的（配置、自启注册表全在 HKCU），单实例的边界理应跟配置一致。
            // 同会话内的提权重开不受影响：管理员进程和普通进程共享同一个会话的 Local 命名空间。
            _mutex = new Mutex(true, @"Local\rockbenben.clockwork.mutex", out bool createdNew);
            _showEvent = new EventWaitHandle(false, EventResetMode.AutoReset, @"Local\rockbenben.clockwork.show");
            _runEvent = new EventWaitHandle(false, EventResetMode.AutoReset, RunRequest.EventName);
            if (createdNew) return true;

            // 外部调用不显示设置；接收与最终运行结果分开。
            if (_initialActionRequest is { } request)
            {
                // 写不进去就明说：静默退出会让调用方（计划任务 / 快捷方式）以为跑过了。
                // 退出码给非 0，脚本里 if errorlevel 判得到。
                Environment.ExitCode = RunRequest.Write(request) ? 0 : 2;
                Shutdown(Environment.ExitCode);
                return false;
            }

            // 先发信号、再争互斥体。顺序反过来（原来的写法）会让每一次「已在托盘时双击 exe」都白等满
            // 这段超时才去叫醒老实例——而常态恰恰是老实例活得好好的，等待必然超时。
            // 先 Set 之后老实例并行去显示窗口，我们这边照旧等自己的接管窗口，两件事重叠。
            // 万一真抢到了互斥体（老实例确实在退出），这次多发的信号也无害：AutoReset 事件没人在等
            // 就自己落地；即便被本实例随后注册的等待接住，结果也只是把窗口显出来——而用户正是双击了 exe。
            _showEvent.Set();
            // 分片等 + 查同伴进程，两个方向都严格变好：
            //   · 双击 exe（常态）：第一片等完发现另一个 Clockwork 进程活着 → 它去显示窗口，我们立即退，
            //     总耗时仍是一片（250ms），不比原来慢；
            //   · 托盘退出后立刻双击 / 覆盖 exe 后立刻启动（竞态）：同伴进程已消失（或很快消失），
            //     此时退出等于一个实例都不剩——继续分片重试直到拿下互斥体，上限 3 秒。
            //     原来单次 250ms 就放弃，正是这个竞态的输法。
            // --show（切语言/提权重开派来的）从不因「同伴还活着」提前退：接管一个正在退出的实例
            // 是它唯一的目的，同伴活着恰是预期状态。
            bool relaunch = args.Contains("--show");
            var deadline = DateTime.UtcNow + RelaunchTakeoverWait;
            bool got = false;
            while (true)
            {
                try { got = _mutex.WaitOne(HandoffTakeoverWait); } catch (AbandonedMutexException) { got = true; }
                if (got || DateTime.UtcNow >= deadline) break;
                if (!relaunch && AnotherInstanceAlive()) break;
            }
            if (got) return true;   // 老实例确实在退出/已退出，本进程顶上
            Shutdown();
            return false;
        }
        catch { _mutex = null; _showEvent = null; return true; }
    }

    // 是否还有别的 Clockwork 进程在跑（按进程名，排除自己；只看本会话——互斥体是 Local\ 的，
    // 别的用户会话里的实例与本会话互不相干，把它算成同伴会在竞态分支里错误地提前放弃接管）。
    // 查不了（权限受限等）按「活着」处理：宁可这次双击白按一下，也别冒双实例或全灭的险。
    private static bool AnotherInstanceAlive()
    {
        try
        {
            using var self = Process.GetCurrentProcess();
            var peers = Process.GetProcessesByName(self.ProcessName);
            bool alive = false;
            foreach (var p in peers)
            {
                try { alive |= p.Id != self.Id && p.SessionId == self.SessionId; } catch { alive = true; }
                p.Dispose();
            }
            return alive;
        }
        catch { return true; }
    }

    private void ResolveSelfPaths()
    {
        _exePath = Environment.ProcessPath ?? "";
        _exeDir = Path.GetDirectoryName(_exePath) ?? AppContext.BaseDirectory;
    }

    // AUMID 拆成两半：声明必须留在启动路径上（微软的要求是「在进程创建任何 UI 对象之前」，
    // 晚了任务栏分组/固定就认不出是同一个应用），而它只是一次 P/Invoke，没有 I/O。
    // 品牌信息的落盘（注册表 + 把内嵌图标解到 %LOCALAPPDATA%）挪到后台去（见 RegisterAumidBranding）——
    // 那是通知弹出时才用得上的东西，却堵在读配置和显示窗口前面，是启动路径上白付的一笔文件与注册表 I/O。
    private void DeclareAppUserModelId()
    {
        try { Native.Shell.SetCurrentProcessExplicitAppUserModelID(Aumid); } catch { }
    }

    private void LoadConfig()
    {
        _cfgPath = ConfigPath.Resolve(_exeDir);
        EnsureConfigFile();
        _config = ConfigStore.Read(_cfgPath, out var normalized, out _configUnreadable);
        // 读不出来（漏个逗号 / 上次断电留下半截文件）：先把原文件留一份 .bad 再往下走。
        // 原文件由公共保存入口保护；另留一份备份，方便用户修复和恢复。
        if (_configUnreadable)
        {
            _configBackupError = ConfigStore.TryBackupUnreadable(_cfgPath);
        }
        // 规范化界面语言到「必是受支持的一门」：空→跟随系统；不在 18 项列表里的有效文化→映射最接近（pt-BR→pt）；
        // 无效→跟随系统。既尊重示例配置指定的语言，又保证送进 MainWindow 下拉的语言必能匹配——
        // 否则「非空但不在列表」会被下拉初始化当不匹配、强存 zh-CN 并重启，弄丢用户/系统语言。变了就落盘。
        var normLang = Languages.Normalize(_config.Settings.Language);
        if (!string.Equals(normLang, _config.Settings.Language, StringComparison.Ordinal))
        { _config.Settings.Language = normLang; normalized = true; }
        // 读入时若发生了重启后有影响的规范化（剔 null / 补生或重发 id / 补语言），立即写回——
        // 尤其去重重发的提醒 id：不落盘则每次启动都换新 id，运行态接不上、被去重那条每次重启都重弹。
        // 解析失败时绝不写回。这里的 _config 是与用户内容毫无关系的默认配置，而 normalized 一定会被
        // 上面那段语言规范化翻成 true（默认配置的 Language 是空串，Normalize 必返回具体语言码）——
        // 于是「解析失败落回默认」这个本意是止损的分支，反而在启动那一刻就把坏配置抹平成默认配置，
        // 用户漏打一个逗号就永久失去全部设置。ConfigStore.Read 承诺的「不损坏」必须在这里兑现。
        if (normalized && !_configUnreadable) { try { ConfigStore.Write(_config, _cfgPath); } catch { } }
    }

    // 配置读不出来：本次以默认配置启动。true 时既不写回配置，也在托盘就绪后弹一条告警——
    // 不说的话用户只会看到一个空界面，无从知道原因，更不会想到原文件还在、修好就能恢复。
    private bool _configUnreadable;
    private string? _configBackupError;

    // 提醒耐久态 + 面板点击统计：都是「配置之外的运行态」，同一段代码读盘（实现各归
    // ReminderScheduler.LoadState / PanelUsageTracker.LoadFrom）。快速提醒清理必须赶在建
    // MainWindow（列表 VM 由 _config.Reminders 建行）之前做——LoadState 里写着原因。
    private void LoadReminderState()
    {
        _reminders.LoadState();
        _usage.LoadFrom(Path.Combine(CfgDir, "clockwork.usage.json"),
                        LivePanelUsageIds());
    }

    private IEnumerable<string>? LivePanelUsageIds()
        => _actions == null ? null : _actions.Document.PanelLocations.Select(p => ActionPanelLayout.UsageKey(p.Id));

    // OnExit 用的同步收尾。
    private void FlushUsageNow() => _usage.FlushUsageNow();

    private bool _watchingSystemTheme;

    private void WatchSystemTheme()
    {
        try
        {
            SystemEvents.UserPreferenceChanged += SystemPreferenceChanged;
            _watchingSystemTheme = true;
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.Runtime.InteropServices.ExternalException)
        {
            _diag.LogError(ex);
        }
    }

    private void SystemPreferenceChanged(object sender, UserPreferenceChangedEventArgs e)
    {
        _ = Dispatcher.BeginInvoke(() =>
        {
            if (_config.Settings.Theme == "system") ApplyTheme("system");
        });
    }

    internal static void ApplyTheme(string? theme, bool? systemPrefersLight = null)
    {
        bool dark = Themes.IsDark(theme, systemPrefersLight ?? Native.SystemTheme.PrefersLight());
        var dictionaries = Current.Resources.MergedDictionaries;
        string name = dark ? "Palette.Dark.xaml" : "Palette.Light.xaml";
        var palette = dictionaries.FirstOrDefault(dictionary => dictionary.Source?.OriginalString.Contains("Palette.") == true);
        if (palette?.Source?.OriginalString.EndsWith(name, StringComparison.Ordinal) != true)
        {
            var updated = new ResourceDictionary { Source = new Uri($"pack://application:,,,/Clockwork;component/{name}") };
            if (palette == null) dictionaries.Insert(0, updated);
            else dictionaries[dictionaries.IndexOf(palette)] = updated;
            ThemeColors.Current.Refresh();
        }
        if (Native.DarkWindow.Dark != dark)
        {
            Native.DarkWindow.Dark = dark;
            Native.DarkWindow.RefreshTitleBars();
        }
    }

    private void ApplyUiCulture()
    {
        Strings.ApplyCulture(_config.Settings.Language);   // 建任何窗口前设 UI 文化
        if (Strings.IsRightToLeft)                          // 阿拉伯语等：全窗口默认从右向左（须在建任何窗口前覆盖元数据）
            FrameworkElement.FlowDirectionProperty.OverrideMetadata(
                typeof(Window), new FrameworkPropertyMetadata(System.Windows.FlowDirection.RightToLeft));
    }

    private void BuildShell()
    {
        // 运行闸的 UI 线程广播 + 开机清单跑完后的「重挂鼠标钩子抢链首」接线（见 RunOrchestrator）。
        _runner.Attach();
        _runner.OnBootSequenceDone = RehookMouseAfterBoot;
        _main = new MainWindow(_config, SaveConfig, MigrateReminderState,
                               r => _reminders.PeekState(r)?.SkippedDate == ReminderEngine.DateKey(DateTime.Now),
                               () => SavedActionCatalog, document => (_actions ?? throw new InvalidOperationException(
                                   Strings.Get("ActionLibrary_SaveFailed"))).Save(document), trySaveSettings: TrySaveConfig);
        _main.EnableAutostartSettings();
        _actionClipboard.Observe(_main);
        // 提醒行必须经主窗列表 VM 增删（Rows 与 Models 是两份平行集合，绕开 VM 会错位一位）；
        // 显示器变更后按新主屏宽度重挂钩子。出站接线在这里，构造期还没有 _main。
        _reminders.AddReminderRow = r => _main!.AddReminderRow(r);
        _reminders.RemoveReminderRow = r => _main!.RemoveReminderRow(r);
        _reminders.RefreshReminderRows = () => _main?.RefreshReminderRows();
        _reminders.RebuildReminderRows = () => _main!.RebuildReminderRows();
        _reminders.WriteAppointmentConfig = snapshot =>
        {
            if (_configSuperseded || _configUnreadable) throw new IOException(Strings.Get("Schedule_Invalid"));
            ConfigStore.Write(snapshot, _cfgPath);
        };
        _reminders.OnDisplayChangedRehook = ApplyMouseHook;
        // 手势执行和编辑均由动作库装配，钩子只负责会话与原生监听。
        _gesture.OnTogglePanel = TogglePanel;
        _gesture.DismissPanel = _panelHub.Dismiss;
        _gesture.ShowGestureManager = () => OpenActionGestures(_main is { IsVisible: true } ? _main : null);
        // 面板→壳的出站接线：显示主窗与打开动作库手势管理器。
        _panelHub.ShowMainEdge = ShowMain;
        _panelHub.OpenGestureManager = _gesture.OpenGestureManager;
        _panelHub.DialogOwner = () => _main is { IsVisible: true } ? _main : null;
        _tray = new TrayIcon(this);
        // 托盘状态灯的两个刷新源：运行闸（即时）与提醒 tick（30s 心跳，兜住勿扰到点自解）。
        _runner.RunStateChanged += _tray.SyncTip;
        _reminders.Tick += _tray.SyncTip;
        // 让路进入/退出是低频事件，但托盘 tooltip 与菜单都得当场变，不能等下一次提醒 tick。
        _gesture.OnYieldChanged = _tray.SyncTip;
    }

    private void StartEngines()
    {
        // 提醒计时器 + 系统事件订阅（启动时刻/开机分钟数的记录在 Start 里）。
        _reminders.Start();
        // 热键出站接线：面板键归面板，U 盘事件归提醒事件线（装配点在 StartEngines，
        // 此刻 _main/提醒状态都已就位，而注册动作还没有开始跑）。
        _hotkeys.OnPanelHotkey = TogglePanel;
        _hotkeys.OnDeviceEvent = _reminders.FireReminderEvent;
        RegisterStopHotkey();
        _assistantStarted = true;
        ApplyKeyboardAssistant();
        ApplyMouseHook();   // 默认关，所以常态下这里什么都不做

        // 跨实例「显示窗口」信号：事件驱动等待（原每秒轮询）。AutoReset 事件被 Set 才回调，常态零唤醒；
        // executeOnlyOnce:false = 每次信号都再等下一次。（单实例对象创建失败时 _showEvent 为 null，跳过。）
        if (_showEvent != null)
            _showWait = ThreadPool.RegisterWaitForSingleObject(_showEvent,
                (_, _) => Dispatcher.BeginInvoke(ShowMain), null, Timeout.Infinite, executeOnlyOnce: false);
        // 动作投递信号只取请求，不显示设置。
        if (_runEvent != null)
            _runWait = ThreadPool.RegisterWaitForSingleObject(_runEvent,
                (_, _) => Dispatcher.BeginInvoke(DrainRunRequest), null, Timeout.Infinite, executeOnlyOnce: false);
        // A sender may have published just before this instance took over its predecessor's mutex.
        Dispatcher.BeginInvoke(DrainRunRequest, DispatcherPriority.ApplicationIdle);
    }

    private void ShowInitialWindow(string[] args)
    {
        bool forceShow = args.Contains("--show");   // 语言切换重启后：强制显示窗口，忽略「启动时最小化」
        if (_initialActionRequest != null)
        {
            if (forceShow) _main!.Show();
            else _main!.ShowInTaskbar = false;
        }
        else if (args.Contains("--boot"))
        {
            _main!.ShowInTaskbar = false;   // 自启：不显窗、只入托盘
            // 逃生口先判：跳过时连计时器都不排，别给自己留一条 800 毫秒后照样开跑的暗路。
            // 直接把 why 送进 toast：SkipStartupReason 返回的**已经是本地化好的整句**（见其注释）。
            // 原来这里又包了一层 Lf("Warn_StartupSkipped", why)，而那个键在 18 份 resx 里一个都没有 ——
            // Strings.Get 的兜底是「找不到就返回键名」，于是这条救援提示会显示成字面的
            // 「Warn_StartupSkipped」，而且 {0} 不存在、路径被 string.Format 丢掉。
            // 这恰恰是用户已经进不去、正靠删文件自救的那条路径：他最需要知道该删哪个文件。
            if (SkipStartupReason() is string why) WarnToast(why);
            else
            {
                var bt = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(800) };
                bt.Tick += (s, _) => { bt.Stop(); RunLaunchAsync(true); };
                bt.Start();
            }
        }
        else if (_config.Settings.StartMinimized && !forceShow)
        {
            _main!.ShowInTaskbar = false;
        }
        else
        {
            _main!.Show();
        }

        // First invocation becomes the resident tray instance and submits its request once.
        if (_initialActionRequest is { } request)
            Dispatcher.BeginInvoke(() => RunExternalAction(request), DispatcherPriority.ApplicationIdle);

        // 这次不显示 ≠ 不会被显示。开机自启之后，当天第一次双击托盘要现场把整棵可视树建出来
        // （现为 6 个 Tab、5 个 DataGrid、1119 行 Theme.xaml 的模板）。
        // 141 毫秒 / 跑过一次后 15 毫秒 是这棵树还是 5 Tab、4 DataGrid、943 行 Theme 时的实测值，
        // 之后只长不缩，所以现在只会更久——这条结论的方向没变，别把那两个数字当成当前读数。
        // 那 141 毫秒以前是「白着」——看着像窗口已经开了；cloak 之后变成「空着」，反而更像卡住。
        // 所以别让它发生：趁没人看的时候把布局先跑一遍。
        // ApplicationIdle 是关键——等 UI 线程真的闲下来才做，绝不去和开机清单抢登录那几秒。
        if (!_main.IsVisible) Dispatcher.BeginInvoke(WarmMainWindow, DispatcherPriority.ApplicationIdle);
    }

    // 把窗口的布局先跑一遍，不显示它。贵的是模板展开与 DataGrid 行实例化，这两件都发生在
    // Measure/Arrange 里，Show() 只是在此之上再加一次合成——所以不 Show 也能把大头付掉。
    // 失败无所谓：最坏就是回到「第一次打开慢一点」，不该牵连任何别的东西。
    private void WarmMainWindow()
    {
        if (_main == null || _main.IsVisible) return;
        try
        {
            // 显式限定到 WPF：UseWindowsForms 的全局 using 让 Size/Point 与 System.Drawing 的同名类型撞车。
            var size = new System.Windows.Size(_main.Width, _main.Height);
            _main.Measure(size);
            _main.Arrange(new System.Windows.Rect(new System.Windows.Point(), size));
            _main.UpdateLayout();
            // 试过再往前付一步——用 RenderTargetBitmap 离屏渲一遍，想把光栅化也提前。实测无效
            //（83ms vs 79ms，噪声之内），只换来一次几 MB 的分配，故删掉。
            // 剩下那 ~65ms 不在内容上，而在窗口呈现本身（HwndTarget 建面、DWM 首次合成握手），
            // 不 Show 就付不掉。要再压只剩「cloak 着 Show 一次再 Hide」那条路，代价是登录时抢焦点
            // 和一次真实的显示循环——为 65ms 不值。
        }
        catch { }
    }

    public void ShowMain()
    {
        if (_main == null) return;
        _main.Show();
        if (_main.WindowState == WindowState.Minimized) _main.WindowState = WindowState.Normal;
        _main.ShowInTaskbar = true;
        // Activate 在前台锁拒绝时只闪任务栏、不抛异常。托盘点击通常附带前台权，失败少见，
        // 但与面板 Popup 同一套补救：Activate 没拿到就 ForceForeground（AttachThreadInput），
        // 再不行留一行一次性证据，别让「点了托盘主界面没上来」查无此案。
        if (!_main.Activate() || !_main.IsActive)
        {
            var h = new System.Windows.Interop.WindowInteropHelper(_main).Handle;
            // 失败每次都记：AppendErrorLog 自带 LogDedup，连续重复会收敛成一行，
            // 不必再夹一次性开关（与 DialogForeground 同一口径）。
            if (!Native.ForegroundNudge.Activate(h))
                AppendErrorLog("main window shown but foreground not acquired");
        }
    }

    /// <summary>托盘里那条「新建定时任务…」的落点。</summary>
    //
    // 顺序是有讲究的：**先切页、再显示、最后拉对话框**。
    // 切页在前，是因为窗口显示之前切与显示之后切效果一样（标签页在 XAML 里就建好了），
    // 而显示在前会让用户看见主窗先亮在「启动清单」那一页、再跳到「定时任务」——一次多余的跳动。
    // 对话框放最后：主窗拿到前台之后，对话框才有得可依（它是主窗的子窗）。
    public void NewScheduledTask()
    {
        if (_main == null) return;
        _main.ShowReminderPage();
        ShowMain();
        _main.NewReminder();
    }

    private bool _exitRequested, _relaunching;
    private async Task ObserveInputDrain(Task<Exception?> drain)
    {
        if (!drain.IsCompleted && await Task.WhenAny(drain, Task.Delay(200)) != drain) _diag.ShowToast("Clockwork", Strings.Get("Flow_InputScriptPending"));
        if (await drain is { } failure) AppendErrorLog(failure.ToString());
    }
    public async void ExitApp()
    {
        if (_exitRequested) return; _exitRequested = true;
        _assistantStarted = false;
        _keyboardAssistant.Stop();
        _runner.Retire();
        await ObserveInputDrain(_inputScripts.StopAsync());
        ArmExitWatchdog();
        DisposeExplorerPaths();
        DisposeWindowEdges();
        _actionNotifications?.Dispose();
        _monitorOsds?.Dispose();
        _reminders.Stop();
        _gesture.DisposeOnExit();   // 摘钩 + 收笔（理由见 GestureCoordinator.DisposeOnExit）
        if (_main != null) _main.AllowClose = true;
        _tray?.Dispose();
        try { _mutex?.ReleaseMutex(); } catch { }
        Shutdown();
    }

    // 看门狗到点硬退；给补写的时间上限。
    //
    // 5000 不是随手取的：它等于系统的 HungWindowTimeout。超过这个数，窗口已经被判「未响应」，
    // 用户看到的正是「点了退出没反应」——这时进程已经没有可挽回的部分了，硬退比挂着好。
    // 1000 是「三步补写串起来跑一遍」的预算：它们各自带超时（日志 300ms、提醒快照写盘重试），
    // 正常远用不满；超了就放弃补写直接退，看门狗不能自己也赖着。
    private const int ExitWatchdogMs = 5000;
    private const int ExitFlushBudgetMs = 1000;

    /// <summary>给退出上一道兜底：到点进程还在就尽力补写、然后硬退。</summary>
    //
    // **先说清它能兜什么、兜不了什么。** 2026-10-06 那种壳进程（点了退出，`Get-Process` 只剩一条线程、
    // `taskkill /F` 回「没有此任务的实例在运行」）它兜不了：那条线程卡在 win32k 里，替整条输入链
    // 等一个不回话的第三方钩子，这种内核等待连给自己 TerminateProcess 都完不成。
    // 那种局面的正解在 MouseHook.DisposeForExit——**别让钩子跟着壳进程留在链上**：
    // 壳只是难看，还吞着右键的壳才是「退出之后一直卡」。
    //
    // 这一颗管的是另一类：托管收尾自己吊住（托盘、互斥体、WPF 关窗、写盘队列拿着不返回的锁），
    // 那时进程还活着也还肯收 TerminateProcess，到点硬退就有意义。逐个证明「它们都不会」是不成立的。
    //
    // 为什么补写要**再起一条线程**、而不是看门狗自己直接调：这一步唯一的可能就是「有别的东西不返回」，
    // 而卡住那条线程手里的锁（磁盘、`_usageLock`、写盘队列）看门狗自己去拿就是一起死。
    // 两条都是后台线程：硬退之后没有遗留，也不会有第二次僵尸。
    private void ArmExitWatchdog()
    {
        var t = new Thread(() =>
        {
            try { Thread.Sleep(ExitWatchdogMs); } catch { }
            var flush = new Thread(() => { try { FlushForExit(); } catch { } })
            { Name = "Clockwork.ExitFlush", IsBackground = true };
            flush.Start();
            try { flush.Join(ExitFlushBudgetMs); } catch { }
            Native.Win32.TerminateSelf();
        })
        { Name = "Clockwork.ExitWatchdog", IsBackground = true };
        t.Start();
    }

    // OnExit 那三步（见下方），看门狗自己走一遍：卡死多半发生在**走到 OnExit 之前**，
    // 那时这三步一次都没做过，而没落盘的正是「稍后/今天已弹」和点击统计。
    // 三步都是幂等的（写完清脏标记/清待写快照），与 UI 线程那一遍撞上也只会有一边白做一次。
    private void FlushForExit()
    {
        Core.ReminderStateStore.FlushPending();
        FlushUsageNow();
        FlushErrorLog();
    }

    // 所有退出路径（托盘退出/语言切换重启/提权重启）都过 Shutdown → 在此兜底：
    // 提醒状态的后台补写是 fire-and-forget，进程退出会带走未落盘的快照，退出前同步补写最后一份。
    //
    // 错误日志同理：AppendErrorLog 改成入队之后，最后那几行正躺在 AppDiagnostics 的写盘队列里等写盘线程，
    // 而写盘线程是 IsBackground——进程一走它就没了，队列跟着一起没。所以这里补一次同步排空。
    // 它带 300ms 超时（见 AppDiagnostics 的 LogFlushTimeoutMs），最坏情况是少写最后几行，绝不会让「点退出」变成「程序赖着不走」。
    protected override void OnExit(ExitEventArgs e)
    {
        _assistantStarted = false;
        _keyboardAssistant.Stop();
        if (_watchingSystemTheme) SystemEvents.UserPreferenceChanged -= SystemPreferenceChanged;
        _runner.Retire();
        var inputDrain = _inputScripts.StopAsync();
        if (!inputDrain.Wait(TimeSpan.FromMilliseconds(500))) AppendErrorLog("Input sequence is still inside a native call during system shutdown.");
        else if (inputDrain.Result is { } inputFailure) AppendErrorLog(inputFailure.ToString());
        DisposeExplorerPaths();
        DisposeWindowEdges();
        _actionNotifications?.Dispose();
        _monitorOsds?.Dispose();
        _actionClipboard.Dispose();
        ReminderStateStore.FlushPending();
        FlushUsageNow();
        FlushErrorLog();
        base.OnExit(e);
    }

    // 语言切换：重开自身（--show 强制显示窗口）后退出当前实例。新实例读到已保存的新语言，
    // 建窗前 ApplyCulture 即全量生效。单实例：本实例先释放互斥体/退出，新实例的等待(HandoffTakeoverWait 250ms)随即接管。
    public async void RelaunchForLanguage()
    {
        if (_relaunching || _exitRequested) return; _relaunching = true;
        using var pause = await _inputScripts.PauseAsync();
        if (pause.Failure != null) AppendErrorLog(pause.Failure.ToString());
        if (_exitRequested) { _relaunching = false; return; }
        // 重开失败也必须退出：导入只改了磁盘文件、切换语言只改了 _config，都靠新实例重读生效。
        // 若留着旧实例不退，它内存里的旧 _config 会被之后任一次 SaveConfig 覆盖回磁盘——把刚导入的配置无声还原（数据丢失）。
        // 故失败时先弹「模态」提示手动重开（toast 会随进程退出看不到），再照常退出。
        try { Process.Start(new ProcessStartInfo { FileName = _exePath, Arguments = "--show", UseShellExecute = true }); }
        catch (Exception ex) { if (_main != null) Views.BrandDialog.Warn(_main, "Clockwork", Lf("Relaunch_Fail", ex.Message)); }
        ExitApp();
        _relaunching = false;
    }

    // 以管理员身份重开自身（系统启动项开关/接管遇 NeedsAdmin 时用；旧版 Show-NeedsAdminPrompt 的移植）。
    // 仅用户取消 UAC（Win32 1223）静默留在当前实例；其他启动失败（exe 被删/被策略拦）如实报警——
    // 用户刚点了「是，以管理员重开」，静默不动会让人以为提权坏了。新实例对单实例互斥有 3s（RelaunchTakeoverWait）接管等待。
    public async void RelaunchElevated()
    {
        if (_relaunching || _exitRequested) return; _relaunching = true;
        using var pause = await _inputScripts.PauseAsync();
        if (pause.Failure != null) AppendErrorLog(pause.Failure.ToString());
        if (_exitRequested) { _relaunching = false; return; }
        try
        {
            Process.Start(new ProcessStartInfo { FileName = _exePath, Arguments = "--show", Verb = "runas", UseShellExecute = true });
        }
        catch (System.ComponentModel.Win32Exception ex) when (ex.NativeErrorCode == 1223) { _relaunching = false; return; }   // 取消 UAC：保持现状
        catch (Exception ex) { WarnToast(Lf("Autostart_Fail", ex.Message)); _relaunching = false; return; }
        ExitApp();
        _relaunching = false;
    }

    /// <summary>开机清单的逃生口标记文件名（放在配置旁）。存在即跳过自动运行，直到用户删掉它。</summary>
    public const string SkipStartupFileName = "clockwork.disable-startup";

    // 这一次自动运行该不该跳过。返回 null=照常跑，非 null=已经本地化好的整句话（直接进 toast）。
    // 返回整句而不是「原因片段」：两条口子要说的下一步完全不同（一条要你去删文件、一条是本次有效），
    // 塞进同一个 {0} 占位的话，句子只能写成两边都不得罪的废话。
    //
    // 两种登录自启都通过 --boot 自动跑整份清单。
    // 清单里只要有一步会抢焦点、锁屏、注销或关机，登录就成了一个闭环——每次进桌面都被同一步顶出去，
    // 而修正它需要先进得去。急停键不算退路：它要求你在那一步动手之前抢先按到，且程序已经起来了。
    //
    // 两条口子刻意都留着，因为它们救的是两种不同的困境：
    //   · 标记文件 —— 你还能进桌面，只是不想让清单再跑（调试某一步、今天不想开那一堆软件）。
    //     持久生效，与 Quicker 的 qk_disable_auto.txt 同一思路；不自动删是有意的，
    //     自动删就等于「只保一次」，而人往往要连试几次才找到那一步。
    //   · 开机时按住 Shift —— 你已经进不去了。这时没有任何机会去创建文件，
    //     唯一还能用的输入就是登录那一刻按住一个键。这条不持久，本次有效。
    // 只有文件那条会写进 toast 的原因串里带路径——它需要用户回头去删；Shift 那条说完就完了。
    private string? SkipStartupReason()
    {
        try
        {
            var flag = Path.Combine(CfgDir, SkipStartupFileName);
            if (File.Exists(flag)) return Lf("Warn_StartupSkippedFile", flag);
        }
        catch { }   // 配置目录读不了：当成没有标记，照常跑（同 ShiftHeld 的兜底方向）
        return Win32.ShiftHeld() ? Strings.Get("Warn_StartupSkippedShift") : null;
    }

    // —— 全局热键：实现整体在 Services/HotkeyManager.cs，这里只留门面转发。 ——
    // 供 Views 层取 App 实例（挂起/恢复热键等），唯一出处——别再各处手写 Application.Current as App。
    public static App? Instance => System.Windows.Application.Current as App;

    private void RegisterStopHotkey() => _hotkeys.RegisterStopHotkey();

    // 捕捉结束/配置变更后按当前配置重注册全部热键（急停先、组后）。
    private void ApplyKeyboardAssistant()
    {
        if (_assistantStarted && !_assistantSuspended && !_configSuperseded)
            _ = _keyboardAssistant.ConfigureAsync(_config.Settings.KeyboardAssistant, SavedActionCatalog);
    }

    public void ResumeHotkeys() { _hotkeys.ResumeHotkeys(); _assistantSuspended = false; ApplyKeyboardAssistant(); }

    // 录键期间暂时注销全部热键（e.Handled 拦不住 OS 级 WM_HOTKEY）。
    public void SuspendHotkeys() { _assistantSuspended = true; _keyboardAssistant.Stop(); _hotkeys.SuspendHotkeys(); }


    // —— 鼠标钩子 / 手势：实现整体在 Services/GestureCoordinator.cs，这里只留门面转发 ——
    internal bool MouseHookActive => _gesture.MouseHookActive;
    internal GestureWatchState GestureWatch => _gesture.GestureWatch;
    internal bool GestureYieldActive => _gesture.GestureYieldActive;
    // 托盘/手势管理器给的「重新挂钩抢链首」入口。
    internal void RehookMouse(string source = "manual") => _gesture.RehookMouse(source);
    // 托盘的「立即恢复手势」入口（让路中才出现）。
    internal void EndGestureYield() => _gesture.EndGestureYield();
    // 托盘的「松开卡住的鼠标键」入口：人工逃生口，账上还欠着抬起时才出现。
    internal int ReleaseStuckMouseButtons() => _gesture.ReleaseStuckMouseButtons();
    internal bool HasStuckMouseButton => _gesture.HasStuckMouseButton;
    /// <summary>打开手势管理器。面板表圈上那颗按钮与主界面那颗走同一条路。</summary>
    public void OpenGestureManager() => _gesture.OpenGestureManager();
    // 按当前设置装/卸中键长按与手势钩子（幂等，UI 线程编组在实现里）。
    private void ApplyMouseHook() => _gesture.ApplyMouseHook();
    // 开机清单跑完后重挂一次抢回钩子链首。
    private void RehookMouseAfterBoot() => _gesture.RehookMouseAfterBoot();

    // —— 快捷面板：实现整体在 Services/PanelCoordinator.cs，这里只留门面转发 ——
    // 面板是开关：热键再按一次收起来（僵尸/活面板的分辨在实现里）。
    public void TogglePanel() => _panelHub.TogglePanel();

    /// <summary>编辑站点映射表。入口在 siteMap 步骤的编辑器里；表仍是全局共享的那一份。</summary>
    internal void EditSiteMap(Window owner)
    {
        if (Views.SiteMapEditorWindow.Edit(owner, _config.Sites) is not List<SiteEntry> edited) return;
        _config.Sites = edited;
        SaveConfig();   // 表是 siteMap 步骤运行时要查的，改完立刻落盘
    }
    public void OpenPanelManager() => _panelHub.OpenPanelManager();

    // —— 提醒：实现整体在 Services/ReminderScheduler.cs，这里只留门面转发。 ——
    public TimeSpan? DndRemaining => _reminders.DndRemaining;
    // 勿扰恢复钟点（托盘状态灯用）；判空语义与 DndRemaining 同源。
    public DateTime? DndUntil => _reminders.DndUntil;
    public void PauseReminders(int hours) => _reminders.PauseReminders(hours);
    public void PauseRemindersUntilEndOfDay() => _reminders.PauseRemindersUntilEndOfDay();
    public string DndResumeLabel(TimeSpan left) => _reminders.DndResumeLabel(left);
    public void ResumeReminders() => _reminders.ResumeReminders();
    // 托盘「快速提醒」：N 分钟后响一次，响完自删。
    public void QuickReminder(int minutes) => _reminders.QuickReminder(minutes);
    public void SkipReminderToday(Reminder r) => _reminders.SkipReminderToday(r);
    public void PreviewReminder(Reminder r) => _reminders.PreviewReminder(r);

    // 配置所在目录（state/run.log/error.log 都落在配置旁）：一处定义，5 个落点共用。
    private string CfgDir => Path.GetDirectoryName(_cfgPath) ?? _exeDir;

    // 运行编排归服务；生产视图仍通过这些门面读取状态与诊断。
    public bool IsRunning => _runner.IsRunning;
    public event Action? RunStateChanged { add => _runner.RunStateChanged += value; remove => _runner.RunStateChanged -= value; }
    // 急停唯一出口：全局热键、托盘菜单、主窗口按钮三个入口都走这里（实现在 RunOrchestrator）。
    public void RequestStop() => _runner.RequestStop();
    // 后台跑启动清单（手动重跑或 --boot）。
    public void RunLaunchAsync(bool boot) => _runner.RunLaunchAsync(boot);
    public bool PanelEnabled => _config.Settings.PanelEnabled;
    public string ConfigFilePath => _cfgPath;

    private void ShowToast(string title, string message, Views.ToastLevel level = Views.ToastLevel.Info,
                           int durationMs = -1, string? key = null, bool log = true)
        => _diag.ShowToast(title, message, level, durationMs, key, log);
    private void WarnToast(string msg) => _diag.WarnToast(msg);
    internal void AppendErrorLog(string line) => _diag.AppendErrorLog(line);
    private void FlushErrorLog() => _diag.FlushErrorLog();
    public IReadOnlyList<NotificationEntry> RecentNotifications => _diag.RecentNotifications;
    public void ReplayNotification(NotificationEntry n) => _diag.ReplayNotification(n);
    public void OpenRunLog() => _diag.OpenRunLog();

    private void ShowCrash(Exception? ex) => _diag.ShowCrash(ex);

    private static string Lf(string key, params object[] args) => Strings.Lf(key, args);

    // 配置存盘（原子写）。ViewModel 增删改移时回调。持续写失败（OneDrive/杀软锁死超过重试）不再静默吞——
    // 界面看着已保存、重启全回退是静默数据丢失，至少弹个警告让用户知道改动只在内存里。
    public void SaveConfig() => TrySaveConfig();

    public bool TrySaveConfig()
    {
        // 整条保存路径计时（含末尾那次 ApplyMouseHook）。这条路上有三件在 UI 线程上跑、
        // 又都可能以「秒」为单位的事：序列化 180KB 配置、走 ConfigStore 的带睡眠重试写盘
        // （见那边的注释：本机有坚果云的过滤驱动与 GoodSync 在持句柄）、以及重建热键 + 重装钩子。
        // 此前一句计时都没有，所以「保存配置时点不动」在日志里不留任何痕迹。
        long t0 = Core.UiStallWatch.Begin();
        try { return SaveConfigCore(); }
        finally { Core.UiStallWatch.End("config-save", t0); }
    }

    private bool SaveConfigCore()
    {
        if (_configSuperseded) return false;   // 内存里的 _config 已作废，任何回写都是「无声还原」——见 MarkConfigSuperseded
        // 默认模型不能覆盖尚待修复的原文件，包括启动时的示例本地化和之后的设置操作。
        if (_configUnreadable) return false;
        bool saved = true;
        try { ConfigStore.Write(_config, _cfgPath); }
        // 写盘失败=界面看着已保存、重启全回退的静默数据丢失。这条不给它自动消失：常驻到用户点掉。
        // 同键合并：连续几次保存失败只留一张（标 ×N），不至于把屏幕糊满。
        catch (Exception ex) { saved = false; ShowToast("Clockwork", Lf("Warn_SaveConfigFail", ex.Message), Views.ToastLevel.Warn, 0, key: "saveconfig"); }
        // 热键的即时重建（组 + 功能键；捕捉挂起期一律不动键）见 HotkeyManager.RebindAfterConfigSave；
        // 面板的中键长按开关与阈值，跟着同一次保存生效（ApplyMouseHook 幂等）。
        _hotkeys.RebindAfterConfigSave();
        if (saved) ApplyKeyboardAssistant();
        ApplyMouseHook();
        return saved;
    }

    // 导入成功或恢复失败时，旧内存都不能再代表两份文件，必须同时阻止配置和动作库回写。
    // 成功／错误提示会进入嵌套消息循环：提醒计时器和仍打开的编辑器可能继续保存旧快照。
    // 冻结发生在弹窗之前；成功时重启读取新文件，恢复失败时关闭并保留恢复 ZIP。
    public void MarkConfigSuperseded()
    {
        _configSuperseded = true;
        _keyboardAssistant.Stop();
        _actions?.MarkSuperseded();
        _runner.Retire();
        _reminders.Stop();
    }

    // 编辑提醒换新 id 时在途耐久投递的迁移（判据见 ReminderScheduler.MigrateReminderState）。
    public void MigrateReminderState(string oldId, Reminder updated) => _reminders.MigrateReminderState(oldId, updated);

    // AUMID 的品牌信息落盘（注册表项 + 图标文件）。只在通知弹出时才被系统读到，与启动无关，
    // 故整个搬到后台线程、由 OnStartup 末尾 fire-and-forget 调用（见那里的注释）。
    // 进程内的 AUMID 声明不在这儿——它必须在建 UI 之前同步做完，留在 OnStartup 里。
    private void RegisterAumidBranding()
    {
        try
        {
            using var key = Registry.CurrentUser.CreateSubKey($@"Software\Classes\AppUserModelId\{Aumid}");
            key?.SetValue("DisplayName", "Clockwork");
            // 通知在操作中心的品牌图标。不能指向 exe 旁的 assets\logo.ico——单文件发布那里没有；
            // 把内嵌图标解压到 %LOCALAPPDATA%\Clockwork\logo.ico 再注册，toast 分组头才带应用图标。
            var ico = ExtractBrandIcon();
            if (ico != null) key?.SetValue("IconUri", ico);
        }
        catch { }
    }

    // 把内嵌 logo.ico 解压到 LocalAppData 的稳定路径并返回。判据与理由见 Core/BrandIconCache：
    // 比的是内容，不是「文件在不在」——否则标识换过之后老用户永远看到旧图标。
    private static string? ExtractBrandIcon()
    {
        try
        {
            var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Clockwork");
            Directory.CreateDirectory(dir);
            var res = System.Windows.Application.GetResourceStream(new Uri("logo.ico", UriKind.Relative));
            if (res == null) return null;
            using var ms = new MemoryStream();
            res.Stream.CopyTo(ms);
            return BrandIconCache.Refresh(Path.Combine(dir, "logo.ico"), ms.ToArray());
        }
        catch { return null; }
    }

    private void EnsureConfigFile()
    {
        if (File.Exists(_cfgPath)) return;
        var example = Path.Combine(_exeDir, "clockwork.settings.example.json");
        try
        {
            if (File.Exists(example)) File.Copy(example, _cfgPath, false);
            // 首启还没有配置文件，语言只能是「跟随系统」——而这正是 ApplyUiCulture 稍后会用上的那一门
            // （LoadConfig 把空串规范化成同一个 code 再落盘）。示例文案要按它写，
            // 否则进程默认文化不在支持列表里时写进去的是中文，而界面是英文。
            else ConfigStore.WriteFirstRun(_cfgPath, Languages.ResolveForSystem());
        }
        catch { }
    }

}
