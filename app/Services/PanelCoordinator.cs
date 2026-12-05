using System.Windows;
using System.Windows.Controls;
using Clockwork.Core;
using Clockwork.Engine;
using Clockwork.I18n;
using Clockwork.Native;

namespace Clockwork.Services;

// 面板生命周期和内置控制保留在此；动作位置与管理入口由 App 注入。
internal sealed class PanelCoordinator
{
    private readonly Func<RootConfig> _cfg;
    private readonly AppDiagnostics _diag;
    private readonly RunOrchestrator _runner;
    private readonly ReminderScheduler _reminders;
    public PanelCoordinator(Func<RootConfig> cfg, AppDiagnostics diag,
                            RunOrchestrator runner, ReminderScheduler reminders)
    {
        _cfg = cfg; _diag = diag; _runner = runner; _reminders = reminders;
    }

    // App 装配的出站接线。
    public Action? ShowMainEdge;
    public Action? OpenGestureManager;
    public Func<Window?>? DialogOwner;
    public Func<string?, IEnumerable<Views.PanelTilePage>>? ActionPages;
    public Action<Window?>? ShowPanelManager;
    public Func<ActionPanelMove, bool>? SaveTileOrder;
    public nint InvocationTarget { get; private set; }
    public ActionPointerSnapshot? InvocationPointer { get; private set; }
    public ActionMousePoint? InvocationMouseOrigin { get; private set; }
    public ActionScriptOrigin? InvocationScriptOrigin { get; private set; }

    private RootConfig _config => _cfg();
    private void AppendErrorLog(string line) => _diag.AppendErrorLog(line);
    private void ShowToast(string title, string message, Views.ToastLevel level = Views.ToastLevel.Info,
                           int durationMs = -1, string? key = null, bool log = true)
        => _diag.ShowToast(title, message, level, durationMs, key, log);
    private static string Lf(string key, params object[] args) => Strings.Lf(key, args);

    private Views.QuickPanelWindow? _panel;

    // 手势起笔/开管理器前收面板（App 接到 GestureCoordinator.DismissPanel）。
    public void Dismiss() => _panel?.Dismiss();

    // 面板是开关：热键再按一次收起来。这一点必须做对——面板没有标题栏也没有关闭按钮，
    // 而用户按出它之后的第一反应就是再按一次；那一下要是把面板重开一份（旧的还在），
    // 屏幕上会叠出两个一模一样的浮窗，谁也说不清该点哪个。
    public void TogglePanel()
    {
        // 总闸放在最前面。热键不注册、托盘那项不显示之后，理论上没人还能叫到这儿，
        // 但这个方法是 public 的（托盘、热键、中键钩子三条路都调它），闸门守在入口最省心。
        if (!_config.Settings.PanelEnabled) return;
        if (_panel != null)
        {
            // 僵尸与活面板要分开答（判据见 Core.PanelFocus.DecideToggle）：
            // 从未激活过的面板按「唤出」应该是救活它，而不是把用户看不见的面板关掉——
            // 那正是「长按了没反应」的观感来源。代价是清掉一块僵尸要多按一下
            //（先复活拿到焦点，再按一下才是收起），这是拿一次按键换「召唤不再落空」，
            // 不要把这条当 bug 改回无脑 Dismiss。
            if (PanelFocus.DecideToggle(_panel.EverActivated) == PanelToggleAction.Revive)
            {
                bool ok = _panel.Revive();
                AppendErrorLog(ok ? "panel revived on toggle (foreground acquired)"
                                  : "panel revive on toggle failed (foreground not acquired)");
            }
            else _panel.Dismiss();
            return;
        }
        // 前台进程必须**在建面板之前**问：面板一显示就把前台抢走了，那之后再问只会得到 Clockwork 自己。
        // HWND 与场景进程必须来自同一个外部窗口，不能在两次前台读取之间切换目标。
        //
        // **这一段要包一圈计时，别删。** 它是 `TogglePanel` 里唯一没有名字的部分（`Popup()` 的前台
        // 等待另有 `foreground-wait`），而它有具体嫌疑：2026-09-18 有一次 **2547ms** 的 UI 线程卡顿，
        // 同一秒落下的另一行是 `panel shown but foreground not acquired`。更要紧的是——
        // 那次跑的是 `8de52b4`，那个提交里 `trail-point` / `cursor-watch` / `config-write` **一个都没有**
        //（见 clockwork-build-deploy 的口径：判断「日志里没有某行」能不能当排除依据，先确认那个计时
        // 本来就在出故障的那个提交里）。所以当时「没有具名慢调用」**不构成任何排除**，这一段始终没被查过。
        // 它要在 UI 线程上同步建页、建动作格、建整扇窗，全是没被量过的活。
        Views.QuickPanelWindow w;
        long t0 = Core.UiStallWatch.Begin();
        try
        {
            InvocationTarget = Win32.ForegroundWindowOfOthers();
            InvocationPointer = WindowInformationNative.CapturePointer(out var mouseOrigin);
            InvocationMouseOrigin = mouseOrigin;
            InvocationScriptOrigin = ActionScriptContextNative.Capture(new(ActionEntrySource.Panel) { MouseOrigin = mouseOrigin, Pointer = InvocationPointer }, InvocationTarget);
            var foreground = Win32.ProcessNameForWindow(InvocationTarget);
            var look = Views.PanelLook.FromSettings(_config.Settings);
            // 一页就是一页：格子多了在面板的坑里往下滚，不再按容量切成好几屏。
            w = new Views.QuickPanelWindow(BuildPanelPages(foreground), BuildPanelOps(), look,
                                           BuildPanelWaistOps())
            {
                SaveTileOrder = SaveTileOrder,
                ReloadTilePages = () => BuildPanelPages(foreground),
            };
            _panel = w;
        }
        finally { Core.UiStallWatch.End("panel-build", t0); }
        // 清引用挂在 Closed 上而不是各处手动置 null：面板有三条关闭路径（热键再按 / Esc / 焦点离开），
        // 漏掉任何一条，_panel 就会一直指着一个已经关掉的窗口，此后热键永远只走 Dismiss 分支，
        // 面板再也打不开——而这种状态重启前自己不会恢复。
        w.Closed += (_, _) => { if (ReferenceEquals(_panel, w)) _panel = null; };
        // 失败每次都记（LogDedup 收敛连续重复，见 DialogForeground.cs 的同一口径）：
        // 一次性开关会让复发无从查起——「时有时无」的故障最需要知道它复发了多少次。
        // 中键长按这条路没有「刚响应用户输入」的前台锁豁免（见 QuickPanelWindow.Popup 注释）。
        // 抢不到前台时看门狗会在额度窗口内逐拍补抢，仍不成面板仍可见、可点，
        // 下一次「唤出」走上面的 Revive 分支救活它。
        if (!w.Popup())
            AppendErrorLog("panel shown but foreground not acquired");
    }

    internal List<Views.PanelTilePage> BuildPanelPages(string? foreground = null)
        => (ActionPages?.Invoke(foreground) ?? []).ToList();

    public void OpenPanelManager()
    {
        _panel?.Dismiss();
        try { (ShowPanelManager ?? throw new InvalidOperationException(Strings.Get("Flow_OpUnavailable")))(DialogOwner?.Invoke()); }
        catch (Exception error) { ShowToast("Clockwork", error.Message, Views.ToastLevel.Warn); }
    }

    // 面板底部那一片：程序自带的几个高频操作。与上面那片用分隔线隔开——
    // 混在一起时，格子一多就分不清哪些是「我配的动作」哪些是「程序自带的按钮」。
    //
    // **四颗，不多不少**：这排被均分到整条宽板上（宽 = 凹坑的宽），三颗时它们孤零零悬在
    // 三个等分里，中间空得发慌，读起来像没画完；四颗才是一排「开关带」。
    // 四颗也就是程序自带的全部动作：重跑清单 / 停止 / 勿扰 / 打开窗口。
    //
    // **重跑清单曾经被撤掉过**，理由是「误点一次就把清单里的关窗口、发按键全重做一遍」。
    // 那道闸现在由**内容**承担而不是由位置承担：手动重跑之前会弹一道整清单确认，
    // 把这一次会做哪几件事摊开给你看（见 RunOrchestrator.ConfirmRerunLaunchList），
    // 框本身还有 600ms 误触保护，连点两下也点不中「是」。于是位置的风险已经交给内容去挡，
    // 而「这个程序最核心的能力」不该只剩右键托盘这一个二级入口。
    //
    // **相对次序与托盘菜单一致**（重跑 → 停止 → 勿扰 → 打开窗口）：同一个操作在两处长得一样、
    // 排得也一样，认一次就够。前面两颗是「这份清单的两端」（重做一遍 / 停下来），
    // 后面两颗是「这台机器现在要不要说话、要不要把主界面叫出来」。
    // （托盘里「显示主窗」在最上面、「勿扰」在提醒段，两处并不相邻——这一排按
    // 「清单的两端在前」排，不是照抄托盘的绝对位置。）
    //
    // 文案复用托盘那几条（都已 18 语），不为面板另造一套说法：
    // 同一个操作在两个地方叫不同的名字，是最没必要的一种困惑。
    private List<Views.PanelTile> BuildPanelOps()
    {
        // 图标沿用托盘菜单那一套（TrayGlyph）：同一个操作在两处长得一样，认一次就够。
        var ops = new List<Views.PanelTile>
        {
            // 重跑走的是手动那条路（boot=false）——与托盘那一条是同一段代码，
            // 所以它**也会**先弹那道整清单确认（这是它能回到这一排的前提）。
            new(Strings.Get("Tray_Rerun"), TrayGlyph.Rerun, () => _runner.RunLaunchAsync(false)),
            new(Strings.Get("Tray_Stop"), TrayGlyph.Stop, _runner.RequestStop),
            // 勿扰是个开关，标签跟着当前状态走：生效中显示「恢复提醒（剩 N 分钟）」，否则「暂停 1 小时」。
            // 一格两态，而不是并排摆「暂停」和「恢复」两格——后者任何时刻都有一格是废的。
            //
            // 那一格要**说清是干什么的**：面板底栏这一排全是图标，提示气泡是唯一的文字，
            // 而只写「1 小时」说的是时长、不是动作——用户读完不知道按下去会发生什么。
            // 「暂停提醒」与「1 小时」都是现成的文案（托盘那一份，已 18 语），拼起来即可，
            // 与旁边三格（重跑 / 停止 / 显示主窗）一样是「一个动作」。
            _reminders.DndRemaining is TimeSpan left
                ? new(_reminders.DndResumeLabel(left), TrayGlyph.Run, _reminders.ResumeReminders)
                : new Views.PanelTile(Strings.Get("Tray_DndMenu") + " · " + Lf("Tray_Hours", 1), TrayGlyph.Dnd, () => _reminders.PauseReminders(1)),
            new(Strings.Get("Tray_Show"), TrayGlyph.Window, () => ShowMainEdge?.Invoke()),
        };
        return ops;
    }

    // 表圈右端那几颗。与夹板下沿那排分开，是因为两者答的不是同一个问题：
    // 这里是「关于这个程序自己」（去管面板 / 去管手势），那排是「拿这台机器做点什么」
    //（重跑 / 停止 / 勿扰 / 显示主窗）。它们一度都挂在腰栏上，理由见 QuickPanelWindow.xaml。
    //
    // 「管理面板」放在面板自己身上：要改面板的人此刻正看着面板，
    // 让他先去开主窗口、再翻到动作组页、再找一颗按钮，是把最近的路绕成最远的。
    // 表圈右端那几颗：都是「关于这个程序自己」的入口，不是你配的动作。
    // 手势那颗在这儿，是因为手势和面板是同一批人用的同一类东西（都是「不用键盘就能触发一个动作」），
    // 而在此之前它只在主界面的标题栏上有一个入口——想改一条手势得先把主窗口翻出来。
    private List<Views.PanelTile> BuildPanelWaistOps() => new()
    {
        // 0xE962 = MDL2 的 Mouse，与「鼠标动作」那类步骤的格子用的是同一个字形（PanelGlyph）。
        // 复用是有意的：都在说「鼠标」。代价是面板里一个「鼠标动作」格子和这颗按钮长得一样，
        // 但两者分处表圈与格子区、不挨着，比换一个语义更差的字形（触屏的手）强。
        // 主窗口上那个手势入口也画成同一只鼠标 —— 同一个入口在两处不该长成两个样子。
        new(Strings.Get("Gesture_Manager"), char.ConvertFromUtf32(0xE962), () => OpenGestureManager?.Invoke()),
        // fillsEmptyPanel：面板空着时那颗行动按钮指向这里——把面板填满的正是「管理面板」。
        // 显式标记而不是靠排在第几个：上面那条手势入口就是加在前面的，靠顺序的话它会把空态按钮劫走。
        //
        // 0xE8A9 = MDL2 的 Tiles（一盘方格）：「管理面板」管的就是这盘格子，语义最准。
        //
        // 这里一度用齿轮（E713），依据是「与管理器页眉那颗编辑齿轮同符号」——页眉后来没有那颗
        // 齿轮了，依据失效；更要命的是 system 类格子的字形同为 E713，同一窗口里两颗齿轮指向两处。
        // 中途还试过 0xE790，**注释里写着它是「Repair（扳手）」**——**那是错的**：
        // 渲染出来是一只**调色盘**（挑错私用区码位的典型后果：不报错、不留白，只是理直气壮地画错；
        // 「它到底是扳手还是调色盘」只有渲染出来看图才知道，见 IconLibrary 那条规矩）。
        // 而当年否决 Tiles 的理由「和 group/引用格子的 E71D 几乎同形」同样站不住：
        // E71D 渲染出来是一张**列表**（行 + 圆点），E8A9 是一张**方格网**，一眼可分。
        //
        // 改码位时 EmptyPanelCtaTests 的源形守卫与 DevChecks 的变体要一起改，
        // 并跑 --shots 用眼睛验收（字形对不对，只有图说了算）。
        new(Strings.Get("Panel_Manager"), char.ConvertFromUtf32(0xE8A9), OpenPanelManager, fillsEmptyPanel: true),
    };
}
