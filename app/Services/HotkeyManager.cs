using System.Windows.Interop;
using Clockwork.Core;
using Clockwork.I18n;
using Clockwork.Native;

namespace Clockwork.Services;

// Function hotkeys have priority over scene-aware action-library rules.
// 自 App 拆出（纯结构重构）。主窗口句柄以回调取用（注册/挂接都发生在 BuildShell 之后）；
// 面板与提醒两条出站路径在装配后由 App 接线（OnPanelHotkey / OnDeviceEvent），
// 急停直接持有 RunOrchestrator；一键直达交给共同动作运行时。
internal sealed class HotkeyManager
{
    private readonly Func<RootConfig> _cfg;
    private readonly Func<nint> _mainHandle;   // 主窗口 EnsureHandle：注册与挂钩共用
    private readonly AppDiagnostics _diag;
    private readonly RunOrchestrator _runner;

    public HotkeyManager(Func<RootConfig> cfg, Func<nint> mainHandle, AppDiagnostics diag, RunOrchestrator runner, ActionHotkeyBindings? actionKeys = null)
    {
        _cfg = cfg; _mainHandle = mainHandle; _diag = diag; _runner = runner;
        _actionKeys = actionKeys ?? new((slot, key) => HotKey.RegisterHotKey(_hotkeyHwnd, slot, key.Modifiers | HotKey.MOD_NOREPEAT, key.Key),
            slot => HotKey.UnregisterHotKey(_hotkeyHwnd, slot));
    }

    // App 装配的出站接线（构造期还没有面板/提醒实例）。
    public Action? OnPanelHotkey;              // 面板热键按下
    public Action<nint>? OnQuickOpen;
    public Action<string>? OnDeviceEvent;      // U 盘插入事件（"usb"），归提醒事件线

    private RootConfig _config => _cfg();
    public Func<ActionLibraryDocument?> ActionCatalog = () => null;
    public Func<(nint Window, string Process)> ActionContext = () => {
        var target = Win32.ForegroundWindowOfOthers(); return (target, Win32.ProcessNameForWindow(target));
    };
    public Action<IReadOnlyList<ActionHotkeySelection>, nint>? RunActionHotkeys;
    private readonly ActionHotkeyBindings _actionKeys;
    private System.Windows.Threading.DispatcherTimer? _actionWatch;
    private ActionLibraryDocument? _actionDocument;
    private string? _actionProcess;
    private HashSet<ActionHotkeyChord> _actionConflicts = [];
    internal IReadOnlyDictionary<ActionHotkeyChord, bool> ActionHotkeyFailures
        => _actionKeys.Failures.Concat(_actionConflicts.Select(key => new KeyValuePair<ActionHotkeyChord, bool>(key, true)))
            .GroupBy(pair => pair.Key).ToDictionary(group => group.Key, group => group.First().Value);
    private HashSet<ActionHotkeyChord> FunctionKeys() => _config.Settings.FunctionHotkeys().Select(p => KeyInput.ToHotkeyParams(p.Key)?.Chord).OfType<ActionHotkeyChord>().ToHashSet();

    private volatile HashSet<ActionHotkeyChord> _reserved = [];
    private volatile HashSet<ActionHotkeyChord> _functions = [];
    internal bool IsFunctionHotkey(uint modifiers, System.Windows.Forms.Keys key) => _functions.Contains(new(modifiers, (uint)key));
    internal bool IsReserved(uint modifiers, System.Windows.Forms.Keys key) => _reserved.Contains(new(modifiers, (uint)key));

    internal void RefreshActionHotkeys()
    {
        if (_hotkeysSuspended) return;
        if (_hotkeyHwnd == 0 || !HotKey.IsWindow(_hotkeyHwnd))
        {
            _reserved = []; _functions = []; _actionConflicts.Clear();
            _actionKeys.ForgetWindow(); _actionDocument = null; _actionProcess = null;
            return;
        }
        var document = ActionCatalog();
        string process = ActionContext().Process;
        var functions = FunctionKeys();
        if (ReferenceEquals(document, _actionDocument) && string.Equals(process, _actionProcess, StringComparison.OrdinalIgnoreCase)
            && _functions.SetEquals(functions))
        {
            // A busy shortcut needs another native registration attempt with the same rules.
            if (_actionKeys.Failures.Count > 0) _actionKeys.ApplyRegistrations();
            return;
        }
        var wanted = document == null ? [] : ActionHotkeyRouter.Resolve(document, process).Keys.ToHashSet();
        _functions = functions;
        _actionConflicts = wanted.Where(chord => functions.Any(chord.ConflictsWith)).ToHashSet();
        _actionKeys.Update(wanted.Except(functions));
        _reserved = functions.Union(wanted.Where(chord => chord.Prefix == 0)).ToHashSet();
        _actionDocument = document; _actionProcess = process;
    }

    private void WatchActionHotkeys()
    {
        if (_actionWatch != null) return;
        _actionWatch = new System.Windows.Threading.DispatcherTimer(System.Windows.Threading.DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(200) };
        _actionWatch.Tick += (_, _) => { try { RefreshActionHotkeys(); } catch (Exception error) { AppendErrorLog(error.Message); } };
        _actionWatch.Start();
    }

    private void ShowToast(string title, string message, Views.ToastLevel level = Views.ToastLevel.Info,
                           int durationMs = -1, string? key = null, bool log = true)
        => _diag.ShowToast(title, message, level, durationMs, key, log);
    private void AppendErrorLog(string line) => _diag.AppendErrorLog(line);
    private static string Lf(string key, params object[] args) => Strings.Lf(key, args);

    private const int HotkeyId = 0xB001;          // 急停
    private const int PanelHotkeyId = 0xB002;     // 快捷面板（与急停同属「功能键」，占固定号，不进组的槽位区间）
    private const int QuickOpenHotkeyId = 0xB003; // 一键直达（选中即开）
    private nint _hotkeyHwnd;                     // 主窗口句柄，注册/注销共用
    private bool _hotkeysSuspended;               // 捕捉期间为真：SaveConfig 不得重建热键
    private string? _stopHotkeyFail;                                    // 急停键上次失败的组合：同一失败只 toast 一次（每次捕捉进出都会重注册）
    private string? _panelHotkeyFail;                                   // 面板键同上，各记各的：两个键失败的原因通常不同，去重不能共用一个格子
    private string? _quickOpenHotkeyFail;                               // 一键直达键，同上各记各的
    public void RegisterStopHotkey()
    {
        try
        {
            _hotkeyHwnd = _mainHandle();   // 即便主窗未显示也拿得到句柄
            HwndSource.FromHwnd(_hotkeyHwnd)?.AddHook(HotkeyHook);          // 钩子只挂一次
        }
        catch { return; }
        ResumeHotkeys();
    }

    // Function keys register first; action rules never take their reserved combinations.
    public void ResumeHotkeys()
    {
        _hotkeysSuspended = false;
        RebindFunctionHotkey(HotkeyId, _config.Settings.StopHotkey, ref _stopHotkeyFail);
        // 面板关掉就别占着这个组合键：留着它既会拦住别的程序，按下去又什么都不会发生
        // （TogglePanel 已经在开头返回了）。传空串走的正是 RebindFunctionHotkey 里「不注册」那条路。
        RebindFunctionHotkey(PanelHotkeyId, _config.Settings.PanelEnabled ? _config.Settings.PanelHotkey : "",
                             ref _panelHotkeyFail, Strings.Get("Settings_Panel"));
        RebindFunctionHotkey(QuickOpenHotkeyId, _config.Settings.QuickOpenHotkey, ref _quickOpenHotkeyFail,
                             Strings.Get("Settings_QuickOpenHotkey"));
        RefreshActionHotkeys();
        WatchActionHotkeys();
    }

    // Recording must not dispatch native hotkeys or re-register them during a save.
    public void SuspendHotkeys()
    {
        _hotkeysSuspended = true;
        if (_hotkeyHwnd == 0) return;
        try { HotKey.UnregisterHotKey(_hotkeyHwnd, HotkeyId); } catch { }
        try { HotKey.UnregisterHotKey(_hotkeyHwnd, PanelHotkeyId); } catch { }
        try { HotKey.UnregisterHotKey(_hotkeyHwnd, QuickOpenHotkeyId); } catch { }
        _actionKeys.Update([]);
        _actionDocument = null; _actionProcess = null;
    }

    // 每次保存配置后的即时重建（捕捉挂起期间一律不动键；捕捉一定以 ResumeHotkeys 收尾）。
    // 面板总开关管的是**热键注册**：关掉就得当场把 Ctrl+Alt+Space 让出来，开回来就得当场抢回。
    // 只有录键那条路会走 ResumeHotkeys（那里统一重建功能键），而设置页那个复选框不经过录键——
    // 不在这儿补一句，改完要等下一次录键或重启才生效。同样遵守 _hotkeysSuspended。
    public void RebindAfterConfigSave()
    {
        if (!_hotkeysSuspended) RefreshActionHotkeys();
        if (!_hotkeysSuspended)
        {
            RebindFunctionHotkey(PanelHotkeyId, _config.Settings.PanelEnabled ? _config.Settings.PanelHotkey : "",
                                 ref _panelHotkeyFail, Strings.Get("Settings_Panel"));
            RebindFunctionHotkey(QuickOpenHotkeyId, _config.Settings.QuickOpenHotkey, ref _quickOpenHotkeyFail,
                                 Strings.Get("Settings_QuickOpenHotkey"));
        }
    }

    // 功能键（急停 / 快捷面板）：先注销旧的、再注册新的（空/无效=停用）。失败/无效 toast 按组合去重——
    // 每次进出捕捉框都会重注册，被占用时不该每次都弹同一条。
    //
    // 两个键共用这一份而不是各抄一遍：它们的注册流程逐字相同（注销 → 空则停用 → 解析 → 拦保留组合 →
    // 注册 → 分类报错 → 去重记账），差别只有热键 id 和「上次失败的组合」记在哪个格子里。
    // 抄一遍的代价不是多 25 行，是日后修 bug 只修了一边——去重逻辑尤其容易只补一处。
    // lastFail 用 ref 传：去重状态必须留在字段里跨调用存活，两个键各记各的（失败原因通常不同）。
    private void RebindFunctionHotkey(int id, string? combo, ref string? lastFail, string? failSubject = null)
    {
        // 句柄已销毁（退出时主窗 Closed 触发的恢复）就跳过：否则在死句柄上注册失败、又弹「注册失败」气泡。
        if (_hotkeyHwnd == 0 || !HotKey.IsWindow(_hotkeyHwnd)) return;
        try { HotKey.UnregisterHotKey(_hotkeyHwnd, id); } catch { }
        if (string.IsNullOrWhiteSpace(combo)) { lastFail = null; return; }   // 空=禁用
        var p = KeyInput.ToHotkeyParams(combo);
        // 保留组合也在此拦：配置可手改/可带旧版遗留，只挡捕捉 UI 挡不住 JSON 里写进来的 Alt+F4。
        // 文案分开：解析不了 → 无法识别；解析得了但系统保留 → 明说保留，别让用户以为拼写错了反复试。
        if (p == null || HotkeyCapture.IsReserved(combo))
        {
            var msgKey = p == null ? "Hotkey_Unrecognized" : "Hotkey_Reserved";
            if (lastFail != combo) ShowToast("Clockwork", Lf(msgKey, HotkeyCapture.PrettyCombo(combo)), Views.ToastLevel.Warn);
            lastFail = combo;
            return;
        }
        bool ok = false;
        try { ok = HotKey.RegisterHotKey(_hotkeyHwnd, id, p.Modifiers | HotKey.MOD_NOREPEAT, p.Vk); } catch { }
        if (!ok)
        {
            // 「急停快捷键…托盘右键停止仍可用」只对急停成立。面板 / 一键直达失败时照抄那句，
            // 会把 Ctrl+Alt+Space 说成急停键、还让人去托盘「停止」找一个根本不相干的出口。
            // 带 failSubject 的两档改用现成的「动作『角色』的热键…」：点名的角色与组合是对的。
            if (lastFail != combo)
                ShowToast("Clockwork",
                    failSubject == null
                        ? Lf("Hotkey_RegisterFail", HotkeyCapture.PrettyCombo(combo))
                        : Lf("Hotkey_GroupRegisterFail", failSubject, HotkeyCapture.PrettyCombo(combo)),
                    Views.ToastLevel.Warn);
            lastFail = combo;
            return;
        }
        lastFail = null;
    }

    private IntPtr HotkeyHook(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        // U 盘插入：Windows 把 WM_DEVICECHANGE 广播给所有顶层窗口，不需要 RegisterDeviceNotification。
        // 搭这个钩子的车而不是另开一个消息窗口——主窗口的句柄本来就常驻（热键注册就依赖它），
        // 为一个事件再造一个隐藏窗口纯属多一份生命周期要管。
        // 不置 handled：设备通知是广播，吞掉它不礼貌也没好处（本程序不是唯一的收听者）。
        // 一个多分区的 U 盘会连发几条，靠提醒事件线门口的 3 秒去抖收敛成一次。
        if (msg == Native.Win32.WM_DEVICECHANGE)
        {
            // **异步派发，不在窗口过程里直接跑。** 这条消息是 Windows 用 SendMessage 广播的：
            // 我们不返回，它就一直卡在那儿等——而事件触发可能弹一个提醒框，
            // 那是个模态窗（自带消息循环），一等就是整个提醒时长，甚至等到用户来点。
            // 那段时间里整个即插即用广播被这一个窗口拖住。
            //
            // 其余每一个事件源（会话切换、电源、显示器、网络）本来就在工作线程上到达，
            // 靠事件入口自己编组回 UI 线程；只有这一条是在 UI 线程上
            // 直接进来的，于是那句编组是空转——只能在这里显式排队。
            if (wParam.ToInt32() == Native.Win32.DBT_DEVICEARRIVAL && Native.Win32.IsVolumeArrival(lParam))
                System.Windows.Application.Current.Dispatcher.BeginInvoke(new Action(() => OnDeviceEvent?.Invoke("usb")));
            return IntPtr.Zero;
        }
        if (msg != HotKey.WM_HOTKEY) return IntPtr.Zero;
        int id = wParam.ToInt32();
        if (id == HotkeyId)
        {
            _runner.RequestStop();
            handled = true;
        }
        else if (id == PanelHotkeyId)
        {
            OnPanelHotkey?.Invoke();
            handled = true;
        }
        else if (id == QuickOpenHotkeyId)
        {
            OnQuickOpen?.Invoke(ActionContext().Window);
            handled = true;
        }
        else if (_actionKeys.Registered.ContainsKey(id))
        {
            handled = true;
            if (!_hotkeysSuspended && _actionKeys.Resolve(id, lParam) is { } chord && !FunctionKeys().Contains(chord) && ActionCatalog() is { } document)
            {
                var context = ActionContext();
                var current = ActionHotkeyRouter.Resolve(document, context.Process);
                if (current.TryGetValue(chord, out var selections)) RunActionHotkeys?.Invoke(selections, context.Window);
            }
        }
        return IntPtr.Zero;
    }

}
