using System.Drawing;
using Clockwork.Core;
using Clockwork.I18n;
using WinForms = System.Windows.Forms;

namespace Clockwork;

// 托盘图标与右键菜单。WPF 无原生托盘，用 WinForms NotifyIcon。
// 菜单每次打开前重建：动作与托盘引用 / 勿扰剩余时间 / 恢复项的出现与消失即时反映。
// 外观（暗色仪表盘：字形列 + 悬停强调色刻度 + 区段小标题）见 TrayMenuRenderer。
public sealed class TrayIcon : IDisposable
{
    private readonly WinForms.NotifyIcon _icon;
    private readonly App _app;

    public TrayIcon(App app)
    {
        _app = app;
        _icon = new WinForms.NotifyIcon { Visible = true, Text = "Clockwork" };
        // 从内嵌 WPF 资源读图标（不是磁盘文件）——单文件发布时 exe 旁没有 assets\logo.ico，
        // 按文件路径读会落空、托盘图标变成系统默认图，通知(Win10 把气泡渲染成 toast)也就没了应用图标。
        try
        {
            var res = System.Windows.Application.GetResourceStream(new Uri("logo.ico", UriKind.Relative));
            _icon.Icon = res != null ? new Icon(res.Stream) : SystemIcons.Application;
        }
        catch { _icon.Icon = SystemIcons.Application; }

        var menu = new WinForms.ContextMenuStrip
        {
            Renderer = new TrayMenuRenderer(),
            BackColor = TrayPalette.Ink,
            // 显式设菜单字体：项自动测宽与渲染器绘制都用它（e.TextFont），两侧一致，标签不会被省略号截断。
            Font = new System.Drawing.Font("Segoe UI", 9.75f),
            ShowImageMargin = false,
            ShowCheckMargin = false,
        };
        menu.Opening += (s, e) => { Rebuild(menu, app, SyncTip); SyncTip(); };
        Rebuild(menu, app, SyncTip);   // 初始也建一份：空菜单在部分系统上首次右键不弹
        _icon.ContextMenuStrip = menu;
        _icon.Text = TrayTip.Build(app.IsRunning, app.DndUntil, DateTime.Now, YieldLabel(app));
        _icon.DoubleClick += (s, e) => app.ShowMain();
    }

    internal static void AddActionItems(WinForms.ContextMenuStrip menu, ActionLibraryDocument document, Action<string> run)
    {
        var actions = ActionTray.Actions(document);
        if (actions.Count == 0) return;
        menu.Items.Add(TrayMenu.Header(Strings.Get("Tab_Group")));
        foreach (var action in actions) {
            string id = action.Id;
            menu.Items.Add(TrayMenu.Item(Strings.Lf("Tray_RunGroup", action.Name), PanelGlyph.ForKind(ActionLaunch.Kind(action.Content)), (_, _) => run(id)));
        }
    }

    /// <param name="forShots">截图用：把「修复」段的三项**强制摆出来**。
    /// 它们平时只在出问题时才出现（钩子被抢 / 让路中 / 鼠标键卡住），
    /// 而截图里看不到的那一段，就是最需要看的那一段。</param>
    internal static void Rebuild(WinForms.ContextMenuStrip menu, App app, Action? syncTip = null, bool forShots = false, ActionLibraryDocument? actionDocument = null)
    {
        void AfterDismiss(Action command)
            => app.Dispatcher.BeginInvoke(command, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
        // 清空前先释放上一轮的项：TrayMenu.SubMenu 会实体化 DropDown（一个 ToolStripDropDownMenu，是 Control），
        // 展开过一次就持有窗口句柄——只 Items.Clear() 不 Dispose 的话每次开菜单都漏一批 USER 对象，
        // GC/终结器都收不回（每进程默认上限 10000，而本程序设计成常驻托盘数周）。
        // 这里 Dispose 与 Dispose() 里「故意不释放菜单」并不矛盾：本方法由 Opening 触发、在菜单显示之前跑，
        // 释放的是上一轮的旧项，没有任何一项在派发栈上；而「退出」是从菜单项自身的 Click 里回调过来的，
        // 那时 ContextMenuStrip 仍在派发点击，释放它才会重入崩溃。别为了「一致」把这里也删掉。
        DisposeItems(menu.Items);
        menu.Items.Clear();
        menu.Items.Add(TrayMenu.Item(Strings.Get("Tray_Show"), TrayGlyph.Window, (s, e) => app.ShowMain()));
        // **托盘里唯一一条「造东西」的入口**，紧挨着「显示主窗」——它做的事比亮出主窗多一步：
        // 直接把「新建定时任务」那个对话框拉起来（见 App.NewScheduledTask）。
        //
        // 为什么要有它：托盘此前**一件东西也造不出来**——菜单里全是「跑」「停」「暂停」「看日志」，
        // 动作是对**已有的东西**的。而定时任务是本程序最大的一类活，
        // 用户在别处忙着手上的事、忽然想起「每天九点该跑那条命令」时，手边最近的入口就是托盘；
        // 那时让他先找到主窗、再翻到「定时任务」那一页、再点那颗「+ 新建」，是三步。
        // 这一条把那三步收成一步。
        //
        // 字形用**秒表**（与「快速提醒」同一个）：定时任务就是「到点做一件事」。
        menu.Items.Add(TrayMenu.Item(Strings.Get("Tray_NewReminder"), TrayGlyph.Timer, (s, e) => AfterDismiss(app.NewScheduledTask)));
        // 快捷面板也留一个菜单入口：热键可以被用户清空、也可能被别的程序占掉注册不上，
        // 那时功能不该跟着一起消失——菜单是它永远够得着的那条路。
        // 面板在光标处弹出，而此刻光标正好在托盘菜单上，于是它就出现在手边，位置反而正合适。
        //
        // 但总开关关掉时这一项要收掉：那是「我不用这个功能」，而不是「热键没注册上」。
        // 留着一个点了什么都不发生的菜单项，比没有这一项更糟。
        //
        // 字形用**方格网**（与面板里「管理面板」同一个）：这一项开的就是那盘格子。
        if (app.PanelEnabled)
            menu.Items.Add(TrayMenu.Item(Strings.Get("Tray_Panel"), TrayGlyph.Tiles, (s, e) => app.TogglePanel()));
        // ── 修复段 ──
        // 钩子被别的程序抢了链首（中键/手势按了没反应、心跳却正常，自愈不管这一种）时，
        // 任何配置形态都够得着的手动入口——手势管理器里那颗按钮只在开着手势时才看得见。
        // 文案复用 Gesture_Rehook（各语言已齐），字形用**扳手**（修复的意思，与「刷新」分得开）。
        //
        // **这一段带自己的小标题**：这几项只在出问题时才出现，平时根本不在菜单里。
        // 它们和「显示主窗」这类日常项混在一起、又没有标题，于是出了事（右键是死的）
        // 用户得在一堆日常项里找那条修问题的——而那正是最急的时候。
        if (app.MouseHookActive || app.GestureYieldActive || app.HasStuckMouseButton || forShots)
            menu.Items.Add(TrayMenu.Header(Strings.Get("Tray_SectionRepair")));
        if (app.MouseHookActive || forShots)
            menu.Items.Add(TrayMenu.Item(Strings.Get("Gesture_Rehook"), TrayGlyph.Wrench, (s, e) => app.RehookMouse()));
        // 让路中给一条「立即恢复」：菜单是用户此刻唯一确定够得着的入口（管理器可能没开）。
        // 字形用实心上箭头（抬起来 / 恢复）——「播放」留给「运行某个动作组」。
        if (app.GestureYieldActive || forShots)
            menu.Items.Add(TrayMenu.Item(Strings.Get("Gesture_YieldResume"), TrayGlyph.ArrowUp, (s, e) => app.EndGestureYield()));
        // **人工逃生口**：系统里还有哪个鼠标键按着、而我们欠着一个抬起时，
        // 给用户一条手动松开的路——看门狗只认账上欠着的，真抬起被安全桌面吃掉的那一次
        // 要等下一次右键才被认领，在那之前用户的右键一直是死的。
        // 字形用鼠标（这件事就是鼠标键的事）。
        if (app.HasStuckMouseButton || forShots)
            menu.Items.Add(TrayMenu.Item(Strings.Get("Gesture_ReleaseStuck"), TrayGlyph.Mouse, (s, e) => app.ReleaseStuckMouseButtons()));

        // 启动清单区（小标题复用「启动清单」标签页名，已多语言）
        menu.Items.Add(TrayMenu.Header(Strings.Get("Tab_Launch")));
        menu.Items.Add(TrayMenu.Item(Strings.Get("Tray_Rerun"), TrayGlyph.Rerun, (s, e) => app.RunLaunchAsync(false)));
        menu.Items.Add(TrayMenu.Item(Strings.Get("Tray_Stop"), TrayGlyph.Stop, (s, e) => app.RequestStop()));
        // Tray_LaunchWarn 的气泡文案让用户「右键托盘→查看上次启动日志」——菜单里必须真有这一项。
        menu.Items.Add(TrayMenu.Item(Strings.Get("Tray_ViewLog"), TrayGlyph.Log, (s, e) => app.OpenRunLog()));

        // Let the notification-area menu finish restoring foreground before an action opens a dialog.
        AddActionItems(menu, actionDocument ?? app.SavedActionCatalog, id => AfterDismiss(() => app.RunTrayAction(id)));

        // 提醒区——勿扰折成子菜单：1/2/4/8 小时加「到今天结束」共五行，而它们都是低频操作，摊平不值当（动作组段则保持扁平，
        // 「运行：某组」是托盘最高频的动作，不能埋进 hover）。生效期间追加「恢复提醒（剩 N 分钟）」。
        //
        // **这一段的小标题叫「提醒」，不叫「定时任务」**：它装的是「暂停提醒 / 快速提醒 / 恢复提醒」，
        // 跟定时任务不是一回事。「定时任务」是主窗口那一页的名字（Tab_Reminder），
        // 抄过来当托盘段标题，人会以为这里能管定时任务——点进去却只有勿扰与快速提醒。
        menu.Items.Add(TrayMenu.Header(Strings.Get("Tray_SectionRemind")));
        var dnd = TrayMenu.SubMenu(Strings.Get("Tray_DndMenu"), TrayGlyph.Dnd, menu.Renderer, menu.Font);
        // 加了 8 小时：4 小时到「今天结束」之间原本是空的，而「一个工作日别吵我」正落在那儿。
        foreach (int h in new[] { 1, 2, 4, 8 })
        {
            int hh = h;
            dnd.DropDownItems.Add(TrayMenu.Item(Strings.Lf("Tray_Hours", hh), TrayGlyph.Dnd, (s, e) => { app.PauseReminders(hh); syncTip?.Invoke(); }));
        }
        // 「到今天结束」摆在小时档之后：它是这一列里唯一不用算的那一项，
        // 也是真实场景里最常说的那一句（今天在出差 / 在录屏 / 在开会）。到点自动失效，不必记得回来开。
        dnd.DropDownItems.Add(TrayMenu.Item(Strings.Get("Tray_DndEndOfDay"), TrayGlyph.Dnd,
                                            (s, e) => { app.PauseRemindersUntilEndOfDay(); syncTip?.Invoke(); }));
        menu.Items.Add(dnd);
        // 快速提醒——同样折成子菜单。它和勿扰是一对：一个让接下来安静，一个在接下来某刻叫你。
        // 五个档位覆盖绝大多数临场需求（煮面 / 番茄 / 会议前），要别的时长就去定时任务里建一条。
        var quick = TrayMenu.SubMenu(Strings.Get("Tray_QuickRemind"), TrayGlyph.Timer, menu.Renderer, menu.Font);
        foreach (int m in new[] { 5, 15, 25, 30, 60 })
        {
            int mm = m;
            quick.DropDownItems.Add(TrayMenu.Item(Strings.Lf("Unit_Minutes", mm), TrayGlyph.Timer, (s, e) => app.QuickReminder(mm)));
        }
        menu.Items.Add(quick);
        // 文案走 App.DndResumeLabel（面板底栏那一项用的是同一份）：一小时以内按分钟、超过按小时。
        // 各写一份的话，加了 8 小时和「到今天结束」两档之后，这里会说「剩 480 分钟」而那边说「剩 8 小时」。
        if (app.DndRemaining is TimeSpan left)
            menu.Items.Add(TrayMenu.Item(app.DndResumeLabel(left), TrayGlyph.Run, (s, e) => { app.ResumeReminders(); syncTip?.Invoke(); }));

        // 最近通知区——回看被点掉 / 被挤掉 / 已自动消失的卡片；点一条把它重新弹出来。
        // 会话级：重启即空，所以没通知时整区不出现（不留一个常年空着的小标题）。
        var recent = app.RecentNotifications;
        if (recent.Count > 0)
        {
            var hist = TrayMenu.SubMenu(Strings.Get("Tray_History"), TrayGlyph.Message, menu.Renderer, menu.Font);
            foreach (var n in recent)
            {
                var nn = n;
                hist.DropDownItems.Add(TrayMenu.Item($"{n.At:HH:mm}  {StepHelpers.Ellipsis(OneLine(n.Message), 36)}", TrayGlyph.Message,
                    (s, e) => app.ReplayNotification(nn)));
            }
            menu.Items.Add(hist);
        }

        menu.Items.Add(new WinForms.ToolStripSeparator());
        menu.Items.Add(TrayMenu.Item(Strings.Get("Tray_Exit"), TrayGlyph.Exit, (s, e) => app.ExitApp()));
    }

    // 递归释放菜单项。必须连子项一起：漏的句柄挂在父项的 DropDown 上，子项本身也是 IDisposable，
    // 只释放顶层项收不干净。倒序按下标取——ToolStripItem.Dispose 会把自己从 Owner.Items 里摘掉，
    // 正序 foreach 会在集合被就地改动时抛「集合已修改」。
    private static void DisposeItems(WinForms.ToolStripItemCollection items)
    {
        for (int i = items.Count - 1; i >= 0; i--)
        {
            var it = items[i];
            if (it is WinForms.ToolStripMenuItem { HasDropDownItems: true } sub) DisposeItems(sub.DropDownItems);
            it.Dispose();
        }
    }

    // 状态灯刷新：运行/勿扰两个来源都汇到这里。只在变了时赋值——
    // 提醒 tick 是 30 秒一次的常态，每拍都往 shell 发一条修改消息纯属白事。
    public void SyncTip()
    {
        var t = TrayTip.Build(_app.IsRunning, _app.DndUntil, DateTime.Now, YieldLabel(_app));
        if (_icon.Text != t) _icon.Text = t;
    }

    // 让路的托盘短句。状态是即时切换的，文案随语言走；空串表示不在让路。
    private static string? YieldLabel(App app)
        => app.GestureYieldActive ? Strings.Get("Gesture_WatchYielding") : null;

    // 摘要压成单行：提醒/消息步骤的文本框允许多行，而 ToolStrip 菜单按单行测绘，
    // 硬换行会把自绘菜单画花（第二行被裁掉/压住相邻项）。与 ReminderDisplay.TextSummary 同口径。
    private static string OneLine(string s)
        => string.Join(" ", s.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries));

    public void Dispose()
    {
        // 只释放托盘图标。菜单/渲染器/字体是随进程存活的单例，故意不在此 Dispose——
        // 「退出」是从菜单项自身的 Click 里调 app.ExitApp()→本方法，此时该 ContextMenuStrip 仍在
        // 调用栈上派发点击；同步 Dispose 它会在点击返回后触发 ObjectDisposedException。GDI 句柄由进程结束回收。
        _icon.Visible = false;
        _icon.Dispose();
    }
}
