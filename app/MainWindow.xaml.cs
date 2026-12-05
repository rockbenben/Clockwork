using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Clockwork.Core;
using Clockwork.Engine;
using Clockwork.I18n;
using Clockwork.Native;
using Clockwork.ViewModels;
using Microsoft.Win32;
using MouseButton = System.Windows.Input.MouseButton;

namespace Clockwork;

public partial class MainWindow : Window
{
    private void InitializeNavigation()
    {
        CommandBindings.Add(new CommandBinding(ApplicationCommands.Find, (_, _) =>
        {
            if (Tabs.SelectedItem == TabHotkeys)
            {
                _hotkeysPage?.FocusRuleSearch();
                return;
            }
            if (Tabs.SelectedItem == TabGestures)
            {
                _gesturePage?.FocusRuleSearch();
                return;
            }
            var search = Tabs.SelectedItem == TabActions ? ActionSearch : Tabs.SelectedItem == TabSystem ? SSearch : PSearch;
            search.Focus();
            search.SelectAll();
        }, (_, e) => e.CanExecute = Tabs.SelectedItem == TabActions || Tabs.SelectedItem == TabSystem
                                  || Tabs.SelectedItem == TabPorts || Tabs.SelectedItem == TabGestures || Tabs.SelectedItem == TabHotkeys));
        InputBindings.Add(new KeyBinding(ApplicationCommands.Find, Key.F, ModifierKeys.Control));
        Tabs.SelectionChanged += (_, e) => {
            if (!ReferenceEquals(e.Source, Tabs)) return;
            SyncNavigation();
            if (Tabs.SelectedItem == TabActions) RefreshChangedActions();
            else if (Tabs.SelectedItem == TabHotkeys) EnsureHotkeysPage(entering: true);
            else if (Tabs.SelectedItem == TabPanel) EnsurePanelPage();
            else if (Tabs.SelectedItem == TabGestures) EnsureGesturePage();
        };
        Loaded += (_, _) => { SyncNavigation(); RefreshActionPreview(); };
        SizeChanged += (_, _) => RefreshActionPreview();
        Closed += (_, _) => { _hotkeysPage?.Close(); _panelPage?.Close(); _gesturePage?.Close(); };
        SyncNavigation();
    }

    private void Search_PreviewKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key == Key.Escape && sender is System.Windows.Controls.TextBox { Text.Length: > 0 } search)
        {
            search.Clear();
            e.Handled = true;
        }
    }

    private void SyncNavigation()
    {
        var destinations = MainNavigation.MenuItems.Cast<object>().Concat(MainNavigation.FooterMenuItems.Cast<object>());
        foreach (var item in destinations.OfType<Wpf.Ui.Controls.NavigationViewItem>())
            item.IsActive = item.Tag is string name && name == (Tabs.SelectedItem as TabItem)?.Name;
    }

    private void MainNavigation_Loaded(object sender, RoutedEventArgs e)
    {
        // WPF UI animates the left pane from 40 DIP on load. This pane has no collapsed state.
        if (MainNavigation.Template.FindName("PaneGrid", MainNavigation) is FrameworkElement pane)
            pane.MinWidth = MainNavigation.OpenPaneLength;
    }

    private void MainDestination_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Wpf.Ui.Controls.NavigationViewItem item && item.Tag is string name && FindName(name) is TabItem tab)
            Tabs.SelectedItem = tab;
    }

    // 托盘「退出」置 true 后才真正关闭；否则关窗=隐到托盘。
    public bool AllowClose { get; set; }

    private readonly RootConfig? _config;
    private readonly Action? _save;
    private readonly Func<bool>? _trySaveSettings;
    private readonly ActionStartupListVm? _startup;
    private readonly ReminderListVm? _reminders;
    private readonly Func<ActionLibraryDocument>? _actionCatalog;
    private readonly Action<ActionLibraryDocument>? _saveCatalog;
    private readonly ActionListVm? _actionList;
    private bool _clearingActionSearch;
    private readonly Action<string?, ActionDefinition?>? _editAction;
    private readonly Action<string>? _runAction;
    private readonly Action? _editGestures;
    private readonly Action<string?>? _editStartup;
    private readonly Action? _addStartup;
    private readonly Action<ActionDefinition>? _addDirectStartup;
    private readonly SystemStartupVm? _system;
    private bool _systemLoaded;
    private readonly PortsVm? _ports;
    // 端口页的自动刷新。只在「停在本页 + 窗口可见」时跑：本程序常驻托盘，
    // 隐起来还轮询是纯浪费。扫一轮 3ms，所以 5 秒一次的成本约等于零。
    private System.Windows.Threading.DispatcherTimer? _portsTimer;
    // 「一次扫描还在飞」的闸（见 LoadPorts）。用 int 而不是 bool：它在后台线程上被放开，
    // 走 Interlocked 是为了让「读—改—写」这一步本身是原子的，不必再去想内存可见性。
    private int _portsScanning;

    // 设计器/兜底无参构造。
    public MainWindow()
    {
        InitializeComponent();
        InitializeNavigation();
        RefreshStopButton();   // 无配置也先摆正：默认隐藏，别让设计器/兜底路径漏出一颗常驻按钮
    }

    // isSkippedToday：查一条提醒今天是否被手动跳过。运行态住在 App 的字典里（按 id 做键），
    // 列表拿不到，故由 App 注入一个只读谓词——比把这个「只管今天」的临时状态搬进配置轻得多。
    public MainWindow(RootConfig config, Action save, Action<string, Reminder>? migrateReminderState = null,
                      Func<Reminder, bool>? isSkippedToday = null, Func<ActionLibraryDocument>? startupCatalog = null, Action<ActionLibraryDocument>? saveStartup = null,
                      Action<string?, ActionDefinition?>? editAction = null, Action<string>? runAction = null, Action? editGestures = null,
                      Action<string?>? editStartup = null, Action? addStartup = null, Action<ActionDefinition>? addDirectStartup = null,
                      Func<bool>? trySaveSettings = null)
    {
        InitializeComponent();
        InitializeNavigation();
        Native.DarkWindow.Apply(this);   // 深色标题栏 + 消除开窗白闪（本方法自己挂 SourceInitialized/ContentRendered）
        Views.WindowSizing.FitToWorkArea(this, fitWidth: true, initialSizeOnly: true);
        _config = config;
        _save = save;
        _trySaveSettings = trySaveSettings ?? (() => { save(); return true; });
        _actionCatalog = startupCatalog ?? (() => _emptyCatalog);
        _saveCatalog = saveStartup;
        _editGestures = editGestures;
        _editStartup = editStartup ?? (id => AppInstance?.OpenStartupActions(this, id));
        _addStartup = addStartup ?? (() => AppInstance?.OpenStartupActions(this, addEntry: true));
        _addDirectStartup = addDirectStartup ?? (action => AppInstance?.OpenStartupActions(this, directAction: action));

        _startup = new ActionStartupListVm(_actionCatalog, saveStartup ?? (_ => throw new InvalidOperationException(Strings.Get("Flow_OpUnavailable"))),
            message => Views.BrandDialog.Warn(this, Title, message));
        GridLaunch.ItemsSource = _startup.Rows;
        GridLaunch.SelectionChanged += (_, _) => { _startup.SelectedIndex = GridLaunch.SelectedIndex; LaunchRowOps.IsEnabled = LRun.IsEnabled = GridLaunch.SelectedIndex >= 0; };
        Views.DataGridReorder.Attach(GridLaunch, (from, to) => { _startup.MoveTo(from, to); SyncSelection(); });
        AttachRowContextMenu(GridLaunch); RefreshStartupActions();
        Activated += (_, _) => { if (_startup.HasChanges) RefreshStartupActions(); };

        _reminders = new ReminderListVm(config, save, migrateReminderState, isSkippedToday, _actionCatalog);
        GridRemind.ItemsSource = _reminders.Rows;
        GridRemind.SelectionChanged += (s, e) => { _reminders.SelectedIndex = GridRemind.SelectedIndex; ReminderRowOps.IsEnabled = GridRemind.SelectedIndex >= 0; };
        Views.DataGridReorder.Attach(GridRemind, (from, to) => { _reminders.MoveTo(from, to); SyncSel(GridRemind, _reminders); });
        AttachRowContextMenu(GridRemind);   // 右键先选中该行，见该方法的注释

        _editAction = editAction ?? ((id, seed) => AppInstance?.EditAction(this, id, seed));
        _runAction = runAction ?? (id => AppInstance?.RunMainAction(id));
        _actionList = new ActionListVm(_actionCatalog, saveStartup ?? (_ => throw new InvalidOperationException(Strings.Get("Flow_OpUnavailable"))),
            message => Views.BrandDialog.Warn(this, Title, message), () => config.Reminders);
        GridGroup.SelectionChanged += (_, _) => {
            _actionList.SelectedIndex = GridGroup.SelectedIndex;
            GroupRowOps.IsEnabled = GRun.IsEnabled = GridGroup.SelectedIndex >= 0;
            RefreshActionPreview();
        };
        _actionList.Changed = SyncActionList;
        Views.DataGridReorder.Attach(GridGroup, _actionList.MoveTo);
        AttachRowContextMenu(GridGroup); RefreshActions();
        Activated += (_, _) => RefreshChangedActions();

        _system = new SystemStartupVm(SystemStartupReader.SetItemEnabled, ReportSystemMsg, PromptRelaunchAdmin);
        GridSystem.ItemsSource = _system.Rows;
        // 「N / M 项」：与端口页同一形状。默认隐藏只读项，被藏了多少由这个数字直接回答——
        // 这句从前是页脚里的一句话（「系统 / 策略 / 一次性等只读项默认隐藏」），没人读，还占着一行。
        _system.Changed = () =>
        {
            SysCount.Text = Lf("System_Count", _system.Rows.Count, _system.TotalCount);
            // 与端口页同一条判据，判据本身在 ViewModel 里（SystemStartupVm.FilterHidesEverything）：
            // 筛到零行而机器上明明还有，就把答案叠在那片空白上，并指出两根杠杆（过滤词 / 只读项开关）。
            bool hidden = _system.FilterHidesEverything;
            SysEmptyHint.Visibility = hidden ? Visibility.Visible : Visibility.Collapsed;
            if (hidden) SysEmptyHint.Text = Lf("System_Empty", _system.TotalCount);
        };
        _system.Changed();

        var ports = new PortsVm { DevOnly = config.Settings.PortsDevOnly };
        _ports = ports;
        // 「N / M 个端口」：M 是全部在监听的端口，N 是当前档位筛出来的。挂在 Changed 上，
        // 刷新、搜索、切档位三条路径都会经过 ApplyFilter，不用在三个事件处理器里各写一遍。
        ports.Changed = () =>
        {
            PortsCount.Text = Lf("Ports_Count", ports.Rows.Count, ports.TotalCount);
            // 行筛到零而机器上明明还有端口——空面板 + 右下角一个「0 / 137」，得靠人对上那两个数；
            // 直接把答案叠在空的地方（出现条件与理由见 MainWindow.xaml 里 PortsEmptyHint 的注释）。
            // 判据本身在 PortsVm.FilterHidesEverything，与系统启动项页共用一条。
            bool hidden = ports.FilterHidesEverything;
            PortsEmptyHint.Visibility = hidden ? Visibility.Visible : Visibility.Collapsed;
            if (hidden) PortsEmptyHint.Text = Lf("Ports_Empty", ports.TotalCount);
        };
        ports.Changed();
        _portsTimer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(5) };
        _portsTimer.Tick += (_, _) => LoadPorts();
        IsVisibleChanged += (_, _) => SyncPortsTimer();   // 隐到托盘就停，重新显示再起
        DevOnlyPorts.IsChecked = config.Settings.PortsDevOnly;
        GridPorts.ItemsSource = _ports.Rows;
        // 系统启动项页首次选中时才扫描（枚举较慢）；端口页每次选中都重扫（数据易变、扫描很快）。
        Tabs.SelectionChanged += Tabs_SelectionChanged;

        // 设置页
        VersionText.Text = "v" + AppVersion();
        _loadingSettings = true;
        try
        {
            StartupDelayBox.Text = config.Settings.StartupDelaySeconds.ToString();
            StartMinChk.IsChecked = config.Settings.StartMinimized;
            RefreshLegacyBindings();
            WaitReadyChk.IsChecked = config.Settings.StartupWaitForReady;
            NotifyPlacementCombo.ItemsSource = ActionNotification.Choices("placement").Where(p => p.Key != "BottomCenter")
                .Select(p => new ComboBoxItem { Tag = p.Key, Content = Strings.Get(p.Label) }).ToArray();
            NotifyPlacementCombo.SelectedValue = ActionNotification.DefaultPlacement(config.Settings.ActionNotifyPlacement);
            NotifyDurationBox.Text = config.Settings.ActionNotifyDurationSeconds.ToString();
            CheckUpdatesChk.IsChecked = config.Settings.CheckUpdates;
            var language = Languages.Normalize(config.Settings.Language);
            foreach (var (native, code) in Languages.All)
                LangCombo.Items.Add(new ComboBoxItem { Content = native, Tag = code });
            LangCombo.SelectedValue = language;
            foreach (var theme in Themes.All)
                ThemeCombo.Items.Add(new ComboBoxItem { Content = Strings.Get("Theme_" + theme), Tag = theme });
            ThemeCombo.SelectedValue = Themes.Normalize(config.Settings.Theme);
            WireHotkeyBox();   // 急停键「点击即录键」（Attach 内会填入当前值）
        }
        finally { _loadingSettings = false; }
        // 急停按钮跟着运行状态走：订阅一次，窗口真正关闭（托盘退出）时摘掉——
        // 平时关窗只是隐到托盘，窗口对象还在，摘早了再打开就不会更新了。
        if (AppInstance is { } app)
        {
            app.RunStateChanged += RefreshStopButton;
            Closed += (_, _) => app.RunStateChanged -= RefreshStopButton;
        }
        RefreshStopButton();   // 建窗时可能已有东西在跑（开机清单先跑、用户随后才打开窗口）
    }

    private void Theme_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_config == null || _loadingSettings || ThemeCombo.SelectedValue is not string theme) return;
        var previous = _config.Settings.Theme;
        if (theme == Themes.Normalize(previous)) return;
        if (TryChangeSetting(previous, theme, value => _config.Settings.Theme = value)) App.ApplyTheme(theme);
        else ThemeCombo.SelectedValue = Themes.Normalize(previous);
    }

    private void Lang_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_config == null || _loadingSettings || LangCombo.SelectedValue is not string language) return;
        var previous = _config.Settings.Language;
        if (language == Languages.Normalize(previous)) return;
        if (TryChangeSetting(previous, language, value => _config.Settings.Language = value)) AppInstance?.RelaunchForLanguage();
        else LangCombo.SelectedValue = Languages.Normalize(previous);
    }

    private bool _loadingSettings;

    private bool TryChangeSetting<T>(T previous, T next, Action<T> set)
    {
        if (EqualityComparer<T>.Default.Equals(previous, next)) return true;
        set(next);
        if (_trySaveSettings!()) return true;
        set(previous);
        return false;
    }

    private void NumericSetting_KeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key != Key.Enter || Keyboard.Modifiers != ModifierKeys.None) return;
        Settings_Changed(sender, e);
        e.Handled = true;
    }

    private void Settings_Changed(object sender, RoutedEventArgs e)
    {
        if (_config == null || _loadingSettings) return;
        var settings = _config.Settings;
        if (sender == StartupDelayBox)
        {
            int value = int.TryParse(StartupDelayBox.Text, out var delay) && delay >= 0
                ? StepHelpers.ClampStartupDelay(delay) : settings.StartupDelaySeconds;
            TryChangeSetting(settings.StartupDelaySeconds, value, v => settings.StartupDelaySeconds = v);
            StartupDelayBox.Text = settings.StartupDelaySeconds.ToString();
        }
        else if (sender == NotifyDurationBox)
        {
            int value = int.TryParse(NotifyDurationBox.Text, out var duration) && duration is >= 0 and <= 30
                ? duration : settings.ActionNotifyDurationSeconds;
            TryChangeSetting(settings.ActionNotifyDurationSeconds, value, v => settings.ActionNotifyDurationSeconds = v);
            NotifyDurationBox.Text = settings.ActionNotifyDurationSeconds.ToString();
        }
        else if (sender == NotifyPlacementCombo && NotifyPlacementCombo.SelectedValue is string placement)
        {
            var previous = ActionNotification.DefaultPlacement(settings.ActionNotifyPlacement);
            if (placement != previous && !TryChangeSetting(settings.ActionNotifyPlacement, placement, v => settings.ActionNotifyPlacement = v))
                NotifyPlacementCombo.SelectedValue = previous;
        }
        else if (sender == StartMinChk)
        {
            TryChangeSetting(settings.StartMinimized, StartMinChk.IsChecked == true, v => settings.StartMinimized = v);
            StartMinChk.IsChecked = settings.StartMinimized;
        }
        else if (sender == WaitReadyChk)
        {
            TryChangeSetting(settings.StartupWaitForReady, WaitReadyChk.IsChecked == true, v => settings.StartupWaitForReady = v);
            WaitReadyChk.IsChecked = settings.StartupWaitForReady;
        }
    }

    // 急停键与一键直达键「点击即录键」——与组热键/发送键统一走 KeyCaptureBox（见 WireHotkeyBox，在构造末尾调用）。
    // 两个框都不做「和另一个撞了」的前置校验：撞了的那个注册失败时会点名 toast（见 RebindFunctionHotkey），
    // 而在这里再拦一道就得决定谁让谁——那是用户的事，不是表单该替他做的决定。
    private void WireHotkeyBox()
    {
        if (_config == null) return;
        Views.KeyCaptureBox.Attach(HotkeyBox, HotkeyCapture.KeyCaptureMode.Hotkey, null,
            () => _config.Settings.StopHotkey,
            // 保存→SaveConfig→按新配置重注册全部热键；急停按钮的提示里印着这个键，一并刷新
            combo => { _config.Settings.StopHotkey = combo; _save?.Invoke(); RefreshStopButton(); });
        // 一键直达刻意用 HotkeyBare：RunAny 式的裸 `（Oem3）也要能录——不带修饰键按下即开，
        // 代价是这个字符在全系统打不出来，急停、面板与组键使用带修饰键的录制模式（见 HotkeyCapture 枚举注释）。
        // 实测（探针，2026-09）：物理裸 ` 并不会被 RunAny 接走——真正让框录不到的是中文输入法，
        // 它把裸键改写成 WPF 的 ImeProcessed；KeyCaptureBox 已关 IME 并用 ResolveKey 解包真值。
        // allowTyping 退居纯兜底（奇怪钩子 / 远程桌面键事件变形时双击手输 Oem3）；
        // RegisterHotKey 裸键抢得赢 RunAny——注册后 WM_HOTKEY 实测归 Clockwork。
        Views.KeyCaptureBox.Attach(QuickOpenBox, HotkeyCapture.KeyCaptureMode.HotkeyBare,
            combo => KeyInput.ToHotkeyParams(combo) != null && !HotkeyCapture.IsReserved(combo),
            () => _config.Settings.QuickOpenHotkey,
            // 同面板键：保存即重注册，清空 = 不绑定（RebindFunctionHotkey 认空串）
            combo => { _config.Settings.QuickOpenHotkey = combo; _save?.Invoke(); },
            allowTyping: true);
    }

    // 标签条右端的急停按钮：只在真有东西在跑时存在。
    // 常驻一个永不变化的图标会被读成「正在运行」指示灯，而且按下去毫无变化，两头都在说谎；
    // 「出现＝真有东西在跑、消失＝真的停了」之后，它同时是状态也是控件。
    //
    // 这里刻意没有「已请求停止、正在收尾」的中间态：引擎里每一处不可打断的等待都很短且每轮都查急停
    // （等窗口 500ms 一轮、置前台发键 200+500ms、前台切换 120ms），那个中间态实际只活几毫秒到最多 0.7 秒，
    // 只会在一颗马上要消失的按钮上闪一下灰。「我收到了」的回执由气泡保证（每条急停路径都弹），不靠它。
    //
    // 提示与屏幕阅读器名共用一串：纯图形按钮没有可读文字，只给 ToolTip 等于对读屏用户什么都没给。
    private void RefreshStopButton()
    {
        StopAllBtn.Visibility = AppInstance?.IsRunning == true ? Visibility.Visible : Visibility.Collapsed;
        var hint = StopHint.Compose(Strings.Get("Tray_Stop"), _config?.Settings.StopHotkey);
        StopAllBtn.ToolTip = hint;
        System.Windows.Automation.AutomationProperties.SetName(StopAllBtn, hint);
    }

    // 鼠标点完不把焦点环留在急停按钮上：环是强调色，而强调色在本应用里读作「活动 / 正在跑」
    // （选中标签的刻度线、「运行这一步」都是它），一直亮在一颗红色急停按钮上会被误读成「还有东西在运行」。
    // 只对鼠标这么做：键盘激活(空格/回车)时保留焦点——那是用户自己 Tab 过来的位置，抹掉会让下一次 Tab 从头开始。
    private bool _stopClickedByMouse;

    private void StopAll_PreviewMouseDown(object sender, MouseButtonEventArgs e) => _stopClickedByMouse = true;

    // 三个急停入口（热键 / 托盘 / 本按钮）统一走 App.RequestStop，行为与提示一致。
    private void StopAll_Click(object sender, RoutedEventArgs e)
    {
        AppInstance?.RequestStop();
        if (_stopClickedByMouse) Keyboard.ClearFocus();
        _stopClickedByMouse = false;
    }

    // —— 关于 ——
    private static string Lf(string key, params object[] args) => Strings.Lf(key, args);

    // internal：App 的开机自检也要读同一个版本号，两处各写一份迟早会漂。
    internal static string AppVersion()
    {
        var v = typeof(App).Assembly.GetName().Version;
        return v == null ? "1.0.0" : $"{v.Major}.{v.Minor}.{v.Build}";
    }

    private static void OpenUrl(string url)
    {
        try { Process.Start(new ProcessStartInfo { FileName = url, UseShellExecute = true }); } catch { }
    }

    private void GitHub_Click(object sender, RoutedEventArgs e) => OpenUrl(UpdateChecker.RepoUrl);

    private async void CheckUpdate_Click(object sender, RoutedEventArgs e)
    {
        var old = CheckUpdateBtn.Content;
        CheckUpdateBtn.IsEnabled = false;
        CheckUpdateBtn.Content = Strings.Get("Update_Checking");
        var info = await UpdateChecker.RunAsync(AppVersion());
        CheckUpdateBtn.Content = old;
        CheckUpdateBtn.IsEnabled = true;

        switch (info.Status)
        {
            case UpdateStatus.Ready:
                Views.BrandDialog.Info(this, "Clockwork", Lf("Update_Ready", info.Latest, info.ExePath ?? ""));
                break;
            case UpdateStatus.SetupAvailable:
                if (Views.BrandDialog.Confirm(this, "Clockwork", Lf("Update_SetupAvailable", info.Latest),
                        yesLabel: Strings.Get("Update_OpenRelease")))
                    OpenUrl(info.Url ?? UpdateChecker.ReleasesUrl);
                break;
            case UpdateStatus.SetupUnavailable:
                Views.BrandDialog.Info(this, "Clockwork", Lf("Update_SetupUnavailable", info.Latest));
                break;
            case UpdateStatus.VerifyFailed:
                // 下载到的东西跟发布页公布的校验值对不上，已经丢弃了。这件事得说出来——
                // 静悄悄地什么都不做，读起来就是「没有新版本」。
                Views.BrandDialog.Warn(this, "Clockwork", Lf("Update_VerifyFailed"));
                break;
            case UpdateStatus.UpToDate:
                Views.BrandDialog.Info(this, "Clockwork", Lf("Update_Latest", "v" + info.Current));
                break;
            default:
                // 原因挑键、键出句子：机器数据（异常原文、文件名）作为参数进那一句里。
                var why = UpdateChecker.ReasonKey(info.Why);
                Views.BrandDialog.Warn(this, "Clockwork",
                    why == null ? Strings.Get("Update_Failed") : Lf(why, info.Detail ?? ""));
                break;
        }
    }

    // 开机检查更新的开关。勾上之后每次启动问一次 GitHub——这是本程序唯一会联网的行为，
    // 理由与默认为什么是关，见 AppSettings.CheckUpdates。
    private void CheckUpdates_Changed(object sender, RoutedEventArgs e)
    {
        if (_config == null || _loadingSettings) return;
        TryChangeSetting(_config.Settings.CheckUpdates, CheckUpdatesChk.IsChecked == true, v => _config.Settings.CheckUpdates = v);
        CheckUpdatesChk.IsChecked = _config.Settings.CheckUpdates;
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        if (!AllowClose)
        {
            e.Cancel = true;
            Hide();
        }
        base.OnClosing(e);
    }

    // —— 配置导入/导出 ——
    private void ExportConfig_Click(object sender, RoutedEventArgs e)
    {
        var app = AppInstance;
        if (app == null || string.IsNullOrEmpty(app.ConfigFilePath)) return;
        var dlg = new Microsoft.Win32.SaveFileDialog
        {
            Filter = Strings.Get("Config_Filter"),
            FileName = "clockwork.backup.json",
            InitialDirectory = Path.GetDirectoryName(app.ConfigFilePath),
        };
        if (dlg.ShowDialog(this) != true) return;
        try
        {
            app.ExportConfiguration(dlg.FileName);
            Views.BrandDialog.Info(this, "Clockwork", Lf("Config_Exported", dlg.FileName));
        }
        catch (Exception ex) { Views.BrandDialog.Warn(this, "Clockwork", Lf("Config_ExportFail", ex.Message)); }
    }

    private void ImportConfig_Click(object sender, RoutedEventArgs e)
    {
        var app = AppInstance;
        if (app == null || string.IsNullOrEmpty(app.ConfigFilePath)) return;
        if (!Views.BrandDialog.Confirm(this, Strings.Get("Confirm_Title"), Strings.Get("Config_ImportConfirm"), Views.ToastLevel.Warn,
                Strings.Get("Btn_ImportConfig"), Strings.Get("Ed_Cancel"))) return;
        var dlg = new Microsoft.Win32.OpenFileDialog
        {
            Filter = Strings.Get("Config_Filter"),
            InitialDirectory = Path.GetDirectoryName(app.ConfigFilePath),
        };
        if (dlg.ShowDialog(this) != true) return;
        try { app.ImportConfiguration(File.ReadAllText(dlg.FileName)); }
        catch (Exception ex)
        {
            Views.BrandDialog.Warn(this, "Clockwork", Lf("Config_ImportFail", ex.Message));
            if (ex is ConfigurationImportException { RollbackFailed: true }) app.Shutdown();
            return;
        }
        // Import freezes both saved models before entering a modal message loop: timer callbacks
        // and still-open editors must never overwrite the incoming files with their old snapshots.
        Views.BrandDialog.Info(this, "Clockwork", Strings.Get("Config_Imported"));
        app.RelaunchForLanguage();
    }

    // 右键菜单开之前，先把光标底下那一行选中。
    //
    // WPF 的 DataGrid 右键**不会**改变选中行（ListBox 同理），而菜单里的命令——上移/下移/复制/
    // 今天不再——全都按 SelectedIndex 走。不补这一步就会：选中第 1 行、右键第 3 行、点「复制」，
    // 复制的是第 1 行。用户看着高亮在别处、菜单从这一行弹出来，结果作用在另一条上，且毫无提示。
    // 这与侧栏按钮时代的语义差别正在于此：按钮明摆着作用于「选中项」，右键则天然指向「这一行」。
    //
    // 空白处右键：没有行可指，直接取消菜单——弹一个作用在别处的菜单比不弹更糟。
    private static void AttachRowContextMenu(System.Windows.Controls.DataGrid grid)
    {
        bool overRow = false;   // 上一次右键是不是落在某一行上（表头/空白处则为 false）
        grid.PreviewMouseRightButtonDown += (s, e) =>
        {
            var row = Views.DataGridReorder.RowFromHit(e.OriginalSource as DependencyObject);
            overRow = row != null;
            if (row != null) grid.SelectedItem = row.Item;
        };
        grid.ContextMenuOpening += (s, e) =>
        {
            // 键盘 Menu 键也会走到这里，但它不经过上面那个鼠标事件——用陈旧的 overRow 判断
            // 会把键盘那条路整个堵死。WPF 在键盘调起时把光标坐标置为 -1，据此分流：
            // 键盘按当前选中行走（那正是用户焦点所在），鼠标才要求确实点在某一行上。
            bool byKeyboard = e.CursorLeft < 0 && e.CursorTop < 0;
            if (grid.SelectedIndex < 0 || (!byKeyboard && !overRow)) e.Handled = true;
        };
    }

    // 变更(增/改/删/移)后把 VM 的选中回推到对应 DataGrid。三个列表页统一走它。
    private static void SyncSel(System.Windows.Controls.DataGrid grid, ListVmBase? vm) { if (vm != null) grid.SelectedIndex = vm.SelectedIndex; }
    private void SyncSelection() { if (_startup != null) GridLaunch.SelectedIndex = _startup.SelectedIndex; }

    // App 在「仅一次」触发完成后自动取消勾选提醒时调用：把模型层的 Enabled 变化刷回列表复选框。
    // 只发通知不触发存盘（Refresh 不走 Enabled setter）。
    public void RefreshReminderRows()
    {
        if (_reminders == null) return;
        foreach (var row in _reminders.Rows) row.Refresh();
    }

    private Views.ActionHotkeysWindow? _hotkeysPage;
    private ActionLibraryDocument? _hotkeysSnapshot;
    private Views.ActionPanelWindow? _panelPage;
    private ActionLibraryDocument? _panelSnapshot;
    private Views.ActionGesturesWindow? _gesturePage;
    private ActionLibraryDocument? _gestureSnapshot;
    private bool _savingEmbedded;

    private void EnsureHotkeysPage(bool entering = false)
    {
        var snapshot = CurrentCatalog;
        string folder = _config?.Settings.KeyboardAssistant?.ShortcutFolder ?? "";
        if (_hotkeysPage == null)
        {
            _hotkeysSnapshot = snapshot;
            _hotkeysPage = AppInstance?.CreateMainHotkeysPage(snapshot, folder)
                ?? new Views.ActionHotkeysWindow(snapshot, _ => null, legacyFolder: folder);
            HotkeysPageHost.Content = _hotkeysPage.DetachForMainHost(this, doc => SaveEmbeddedPage(doc, _hotkeysSnapshot!, ReloadHotkeysPage));
            WireDraftReload(_hotkeysPage.CancelButton, () => ReloadHotkeysPage(CurrentCatalog));
            return;
        }
        if (!ReferenceEquals(_hotkeysSnapshot, snapshot))
        {
            if (HasOpenEditor || _hotkeysPage.HasPendingEdits(_hotkeysSnapshot!))
            {
                SetDraftNotice(_hotkeysPage.DraftHint, _hotkeysPage.CancelButton, true);
                return;
            }
            ReloadHotkeysPage(snapshot, entering ? folder : null);
        }
        // Rescan a configured legacy folder on return without disturbing an unfinished rule.
        else if (entering && folder.Length > 0 && !_hotkeysPage.HasPendingEdits(snapshot))
            ReloadHotkeysPage(snapshot, folder);
    }

    private void ReloadHotkeysPage(ActionLibraryDocument current)
        => ReloadHotkeysPage(current, null);

    private void ReloadHotkeysPage(ActionLibraryDocument current, string? legacyFolder)
    {
        _hotkeysPage!.ReloadDocument(current, legacyFolder);
        _hotkeysSnapshot = current;
        SetDraftNotice(_hotkeysPage.DraftHint, _hotkeysPage.CancelButton, false);
    }

    private void EnsurePanelPage()
    {
        var snapshot = CurrentCatalog;
        if (_panelPage == null)
        {
            _panelSnapshot = snapshot;
            _panelPage = AppInstance?.CreateMainPanelPage()
                ?? new Views.ActionPanelWindow(snapshot, look: Views.PanelLook.FromSettings(_config?.Settings ?? new()));
            PanelPageHost.Content = _panelPage.DetachForMainHost(this, doc => SaveEmbeddedPage(doc, _panelSnapshot!, ReloadPanelPage));
            WireDraftReload(_panelPage.CancelButton, () => ReloadPanelPage(CurrentCatalog));
        }
        else if (!ReferenceEquals(_panelSnapshot, snapshot))
        {
            if (HasOpenEditor || _panelPage.HasDraftChanges(_panelSnapshot!))
                SetDraftNotice(_panelPage.DraftHint, _panelPage.CancelButton, true);
            else ReloadPanelPage(snapshot);
        }
    }

    private void ReloadPanelPage(ActionLibraryDocument current)
    {
        _panelPage!.ReloadDocument(current);
        _panelSnapshot = current;
        SetDraftNotice(_panelPage.DraftHint, _panelPage.CancelButton, false);
    }

    private void EnsureGesturePage()
    {
        var snapshot = CurrentCatalog;
        if (_gesturePage == null)
        {
            _gestureSnapshot = snapshot;
            _gesturePage = AppInstance?.CreateMainGesturePage()
                ?? new Views.ActionGesturesWindow(snapshot);
            GesturePageHost.Content = _gesturePage.DetachForMainHost(this, doc => SaveEmbeddedPage(doc, _gestureSnapshot!, ReloadGesturePage));
            WireDraftReload(_gesturePage.CancelButton, () => ReloadGesturePage(CurrentCatalog));
        }
        else if (!ReferenceEquals(_gestureSnapshot, snapshot))
        {
            if (HasOpenEditor || _gesturePage.HasDraftChanges(_gestureSnapshot!))
                SetDraftNotice(_gesturePage.DraftHint, _gesturePage.CancelButton, true);
            else ReloadGesturePage(snapshot);
        }
    }

    private void ReloadGesturePage(ActionLibraryDocument current)
    {
        _gesturePage!.ReloadDocument(current);
        _gestureSnapshot = current;
        SetDraftNotice(_gesturePage.DraftHint, _gesturePage.CancelButton, false);
    }

    private readonly ActionLibraryDocument _emptyCatalog = new();
    private ActionLibraryDocument CurrentCatalog => _actionCatalog?.Invoke() ?? _emptyCatalog;

    // An owned editor may still hold changes that have not returned to the page draft.
    private bool HasOpenEditor => OwnedWindows.Cast<Window>().Any(window => window.IsVisible);

    private void WireDraftReload(System.Windows.Controls.Button button, Action reload)
    {
        button.IsCancel = false;
        button.Content = Strings.Get("Script_Discard");
        button.Click += (_, _) =>
        {
            if (Views.BrandDialog.Confirm(this, Title, Strings.Get("Catalog_DraftStale"), Views.ToastLevel.Warn,
                Strings.Get("Script_Discard"), Strings.Get("Ed_Cancel"))) reload();
        };
    }

    private static void SetDraftNotice(TextBlock hint, System.Windows.Controls.Button discard, bool stale)
    {
        hint.Text = Strings.Get("Catalog_DraftStale");
        hint.Visibility = discard.Visibility = stale ? Visibility.Visible : Visibility.Collapsed;
    }

    private void SaveEmbeddedPage(ActionLibraryDocument document, ActionLibraryDocument original, Action<ActionLibraryDocument> reload)
    {
        var current = CurrentCatalog;
        if (!ReferenceEquals(original, current)) document = ActionLibrary.MergeDraft(original, document, current);
        if (_saveCatalog == null) throw new InvalidOperationException(Strings.Get("ActionLibrary_SaveFailed"));
        _savingEmbedded = true;
        try
        {
            if (!ReferenceEquals(current, CurrentCatalog)) throw new InvalidOperationException(Strings.Get("Flow_EntryChanged"));
            if (ActionLibrary.DraftMatches(document, current))
            {
                if (!ReferenceEquals(original, current)) reload(current);
                return;
            }
            _saveCatalog(document);
            reload(CurrentCatalog);
        }
        finally { _savingEmbedded = false; }
    }

    internal void ApplySavedPanelOrder(ActionLibraryDocument previous, ActionLibraryDocument current, ActionPanelMove move)
    {
        // The catalog changed only by this move. Replay it in open drafts so the reorder
        // neither discards pending edits nor gets overwritten when a draft is applied.
        if (_hotkeysPage != null && ReferenceEquals(_hotkeysSnapshot, previous)
            && ActionPanelLayout.MoveLocation(_hotkeysPage.Document, move))
            _hotkeysSnapshot = current;
        if (_panelPage != null && ReferenceEquals(_panelSnapshot, previous) && _panelPage.ApplySavedTileOrder(move))
            _panelSnapshot = current;
        if (_gesturePage != null && ReferenceEquals(_gestureSnapshot, previous)
            && ActionPanelLayout.MoveLocation(_gesturePage.Document, move))
            _gestureSnapshot = current;
    }

    internal void ShowPanelPage(string? groupId = null, string? locationId = null)
    {
        Tabs.SelectedItem = TabPanel;
        EnsurePanelPage();
        _panelPage?.FocusLocation(groupId, locationId);
    }

    internal void ShowGesturesPage()
    {
        Tabs.SelectedItem = TabGestures;
        EnsureGesturePage();
    }

    private void GestureManager_Click(object sender, RoutedEventArgs e)
    {
        if (_editGestures != null)
        {
            if (_config != null) _editGestures();
            SyncNavigation();
            return;
        }
        ShowGesturesPage();
    }

    private void PanelManager_Click(object sender, RoutedEventArgs e) => ShowPanelPage();
    public void RefreshStartupActions(string? selected = null)
    {
        _startup?.Refresh(selected); SyncSelection();
        bool hasActions = _actionCatalog?.Invoke().Actions.Count > 0;
        StartupEmptyHint.Text = Strings.Get(hasActions ? "Startup_Empty" : "Startup_EmptyNoActions");
        StartupEmptyAdd.Visibility = hasActions ? Visibility.Visible : Visibility.Collapsed;
    }

    public void RefreshActions(string? selected = null)
    {
        _actionList?.Refresh(selected);
        if (_savingEmbedded) return;
        if (Tabs.SelectedItem == TabHotkeys) EnsureHotkeysPage();
        else if (Tabs.SelectedItem == TabPanel) EnsurePanelPage();
        else if (Tabs.SelectedItem == TabGestures) EnsureGesturePage();
    }

    internal void SelectSavedAction(string id)
    {
        if (_actionList == null) return;
        RefreshActions(id);
        if (_actionList.Selected == null)
        {
            ResetActionFilters(ActionListView.All);
            RefreshActions(id);
        }
        if (GridGroup.SelectedItem is { } row) GridGroup.ScrollIntoView(row);
    }

    private void RefreshChangedActions()
    {
        if (_actionList is { HasChanges: true }) RefreshActions();
    }

    private void ActionFilter_Changed(object sender, RoutedEventArgs e)
    {
        if (_clearingActionSearch || _actionList == null || ActionEntries.SelectedItem is not ActionEntryFilter filter) return;
        if (ReferenceEquals(sender, ActionEntries) && filter == _actionList.EntryFilter) return;
        _actionList.Filter(ActionSearch.Text, filter);
    }

    private void ActionEntryShortcut_Click(object sender, RoutedEventArgs e)
    {
        if (sender is System.Windows.Controls.Button { Tag: ActionEntryFilter group })
        {
            ActionEntries.SelectedItem = group;
            ActionEntries.Focus();
        }
    }

    private void ActionOverview_Click(object sender, RoutedEventArgs e)
        => ResetActionFilters(ActionListView.Overview);

    private void ViewAllActions_Click(object sender, RoutedEventArgs e)
        => ResetActionFilters(ActionListView.All);

    private void ResetActionFilters(ActionListView view)
    {
        if (_actionList == null) return;
        // Clearing the search also raises TextChanged, before the new filter is applied.
        _clearingActionSearch = true;
        try { ActionSearch.Clear(); }
        finally { _clearingActionSearch = false; }
        _actionList.Filter("", _actionList.EntryFilters.Single(filter => filter.View == view));
        ActionSearch.Focus();
    }

    private void SyncActionList()
    {
        if (_actionList == null) return;
        if (ActionEntries.ItemsSource is not IEnumerable<ActionEntryFilter> options || !options.SequenceEqual(_actionList.EntryFilters))
            ActionEntries.ItemsSource = _actionList.EntryFilters;
        if (!Equals(ActionEntries.SelectedItem, _actionList.EntryFilter))
            ActionEntries.SelectedItem = _actionList.EntryFilter;
        int selectedIndex = _actionList.SelectedIndex;
        if (!ReferenceEquals(GridGroup.ItemsSource, _actionList.Rows))
            GridGroup.ItemsSource = _actionList.Rows;
        GridGroup.SelectedIndex = selectedIndex;
        GCombine.IsEnabled = _actionList.TotalCount >= 2;
        FlowCallActions.Tag = _actionList.FlowCallFilter;
        FlowCallActions.Content = Lf("ActionList_PanelCount", Strings.Get("ActionList_FlowCalls"), _actionList.FlowCallCount);
        FlowCallActions.Visibility = _actionList.ShowingOverview && _actionList.FlowCallCount > 0 ? Visibility.Visible : Visibility.Collapsed;
        var view = _actionList.EntryFilter?.View;
        ReturnToActionOverview.Visibility = view is ActionListView.All or ActionListView.Overview ? Visibility.Collapsed : Visibility.Visible;
        ActionOverviewSummary.Visibility = view == ActionListView.Overview ? Visibility.Visible : Visibility.Collapsed;
        ActionOverviewCount.Text = Lf("ActionList_OverviewCount", _actionList.Rows.Count, _actionList.TotalCount);
        ActionPanelGroupsExpander.Visibility = _actionList.ShowingOverview && _actionList.PanelActionCount > 0 ? Visibility.Visible : Visibility.Collapsed;
        ActionPanelGroupsExpander.Header = Lf("ActionList_PanelCount", Strings.Get("Settings_Panel"), _actionList.PanelActionCount);
        if (ActionPanelGroups.ItemsSource is not IEnumerable<ActionPanelGroupLink> groups || !groups.SequenceEqual(_actionList.PanelGroupLinks))
            ActionPanelGroups.ItemsSource = _actionList.PanelGroupLinks;
        ActionSearchEmpty.Visibility = _actionList.Rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        ActionSearchEmpty.Text = Strings.Get(_actionList.TotalCount == 0 ? "Builder_LibraryEmpty"
            : _actionList.ShowingOverview ? "ActionList_OverviewEmpty" : "ActionList_NoMatches");
        RefreshActionPreview();
    }

    private void RefreshActionPreview()
    {
        if (ActualWidth < 1060 || GridGroup.SelectedItems.Count != 1 || GridGroup.SelectedItem is not ActionRow row)
        {
            ActionPreviewCard.Visibility = Visibility.Collapsed;
            PreviewActionIcon.Content = null;
            PreviewStepsList.ItemsSource = null;
            return;
        }
        PreviewActionIcon.Content = Views.IconVisual.Make(row.Icon, 24,
            (System.Windows.Media.Brush)FindResource("BrushPaper"));
        PreviewActionName.Text = row.Name;
        PreviewActionKind.Text = row.KindLabel;
        PreviewActionDesc.Text = row.Description;
        PreviewActionDesc.Visibility = row.HasDescription ? Visibility.Visible : Visibility.Collapsed;
        PreviewInTrayChk.IsChecked = row.InTray;
        PreviewActionUsage.Text = row.Usage;
        PreviewUsageSection.Visibility = row.Usage.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        var steps = row.StepPreviewLines;
        PreviewStepsList.ItemsSource = steps;
        PreviewStepsSection.Visibility = row.IsWorkflow && steps.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        ActionPreviewCard.Visibility = Visibility.Visible;
    }

    private void PreviewInTray_Click(object sender, RoutedEventArgs e)
    {
        if (GridGroup.SelectedItem is ActionRow row)
            row.InTray = PreviewInTrayChk.IsChecked == true;
    }

    // 托盘「快速提醒」的增 / 删入口。必须经 VM：Models 就是 _config.Reminders 本身，Rows 是平行的另一份，
    // 绕过 VM 直接改配置会让两者错位，之后每一行都指向相邻那条提醒。两个方法内部都会存盘。
    // SyncSel 一个都不能省——本文件里每一个动列表的调用点都紧跟着它，因为 VM 的 SelectedIndex 变了
    // （Add 设成落点、RemoveWhere 做钳位）而 DataGrid 那边不会自己跟上：删掉高亮行之前的一条时，
    // WPF 保住 SelectedItem 把 grid 索引前移一位却不发 SelectionChanged，两边就此错开，
    // 之后按「删除」删掉的是另一条提醒。
    public void AddReminderRow(Reminder r) { _reminders?.Add(r); SyncSel(GridRemind, _reminders); RefreshChangedActions(); }
    public void RemoveReminderRow(Reminder r) { _reminders?.RemoveWhere(x => ReferenceEquals(x, r)); SyncSel(GridRemind, _reminders); RefreshChangedActions(); }
    public void RebuildReminderRows() { _reminders?.Resync(); SyncSel(GridRemind, _reminders); RefreshChangedActions(); }

    public ContextMenu BuildLaunchAddMenu()
    {
        var menu = new ContextMenu { FlowDirection = FlowDirection };
        void Add(string key, Action action) { var item = new MenuItem { Header = Strings.Get(key) }; item.Click += (_, _) => action(); menu.Items.Add(item); }
        var direct = new MenuItem { Header = Strings.Get("Startup_Direct") };
        var document = CurrentCatalog;
        Views.ActionCreationMenu.AddCalls(menu, document, AddDirectStartup);
        Views.ActionCreationMenu.Fill(direct, AddDirectStartup, document, includeTemplates: false);
        menu.Items.Add(direct);
        if (document.Actions.Count > 0) Add("Startup_Add", AddExistingStartup);
        Add("Menu_FromStartMenu", AddFromStartMenu);
        return menu;
    }
    private void LAdd_Click(object sender, RoutedEventArgs e) => Views.EditorUi.OpenMenuAt(LAdd, BuildLaunchAddMenu(), System.Windows.Controls.Primitives.PlacementMode.Bottom);
    private void LAddExisting_Click(object sender, RoutedEventArgs e) => AddExistingStartup();
    private void AddExistingStartup()
    {
        _addStartup?.Invoke();
        RefreshStartupActions();
    }
    private void AddFromStartMenu()
    {
        if (Views.Pickers.PickStartMenuApps(this) is not List<(string Name, string Path)> picked) return;
        AppInstance?.AddStartupPrograms(picked); RefreshStartupActions();
    }
    private void LAddDirect_Click(object sender, RoutedEventArgs e)
    {
        var menu = new ContextMenu { FlowDirection = FlowDirection };
        var document = CurrentCatalog;
        Views.ActionCreationMenu.AddCalls(menu, document, AddDirectStartup);
        menu.Items.Add(new Separator());
        Views.ActionCreationMenu.Fill(menu, AddDirectStartup, document, includeTemplates: false);
        Views.EditorUi.OpenMenuAt((FrameworkElement)sender, menu, System.Windows.Controls.Primitives.PlacementMode.Bottom);
    }
    private void AddDirectStartup(ActionDefinition action)
    {
        _addDirectStartup?.Invoke(action);
        RefreshStartupActions();
    }

    private void LEdit_Click(object sender, RoutedEventArgs e)
    {
        _editStartup?.Invoke(_startup?.Selected?.Entry.Id); RefreshStartupActions();
    }

    private void GridLaunch_DoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton == MouseButton.Left) EditStartupHit(e);
    }

    private void GridLaunch_KeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (IsRowEditKey(e)) EditStartupHit(e);
    }

    private void EditStartupHit(RoutedEventArgs e)
    {
        if (RowFromEditHit(e.OriginalSource) is not ActionStartupRow row) return;
        e.Handled = true;
        _editStartup?.Invoke(row.Entry.Id);
        RefreshStartupActions();
    }

    // Refresh recycled cells so each icon follows its action after filtering or reordering.
    private void ActionIcon_Loaded(object sender, RoutedEventArgs e) => RenderActionIcon(sender);
    private void ActionIcon_DataContextChanged(object sender, DependencyPropertyChangedEventArgs e) => RenderActionIcon(sender);

    private void RenderActionIcon(object sender)
    {
        if (sender is not ContentControl host) return;
        var action = host.DataContext switch { ActionStartupRow row => row.Action, ActionRow row => row.Action, _ => null };
        host.Content = action == null ? null : Views.IconVisual.Make(PanelIcon.Resolve(action), 18,
            (System.Windows.Media.Brush)FindResource("BrushPaper"));
    }

    // 删除统一先确认：口径（文案/红轨）在 BrandDialog.ConfirmDelete 一处维护。
    private bool ConfirmDelete(string label) => Views.BrandDialog.ConfirmDelete(this, label);

    private void LDel_Click(object sender, RoutedEventArgs e)
    {
        if (_startup?.Selected is not { } row || !ConfirmDelete(row.Action.Name)) return;
        _startup.Delete(); SyncSelection();
    }
    private void LUp_Click(object sender, RoutedEventArgs e) { _startup?.Move(-1); SyncSelection(); }
    private void LDown_Click(object sender, RoutedEventArgs e) { _startup?.Move(1); SyncSelection(); }
    private void LCopy_Click(object sender, RoutedEventArgs e) { _startup?.Duplicate(); SyncSelection(); }
    private void ManageActionHotkeys(object sender, RoutedEventArgs e) => Tabs.SelectedItem = TabHotkeys;
    private void RefreshLegacyBindings() => LegacyBindingsButton.Visibility =
        _config?.Settings.KeyboardAssistant?.HasLegacyBindings == true ? Visibility.Visible : Visibility.Collapsed;

    private void OpenKeyboardAssistant(object sender, RoutedEventArgs e)
    {
        if (_config == null) return;
        var dialog = new Views.KeyboardAssistantWindow(_config.Settings.KeyboardAssistant ?? new(), settings => {
            var previous = _config.Settings.KeyboardAssistant;
            _config.Settings.KeyboardAssistant = settings;
            if (_trySaveSettings?.Invoke() == true) return true;
            _config.Settings.KeyboardAssistant = previous;
            return false;
        }, legacy: sender == LegacyBindingsButton) { Owner = this };
        if (dialog.ShowDialog() == true) RefreshLegacyBindings();
    }

    private static App? AppInstance => App.Instance;
    private void LRun_Click(object sender, RoutedEventArgs e)
    {
        if (_startup?.Selected is { } row) AppInstance?.RunStartupEntry(row.Entry);
    }

    private void LRowRun_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: ActionStartupRow row })
        {
            GridLaunch.SelectedItem = row;
            AppInstance?.RunStartupEntry(row.Entry);
        }
    }

    private void LRowEdit_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: ActionStartupRow row })
        {
            GridLaunch.SelectedItem = row;
            _editStartup?.Invoke(row.Entry.Id);
            RefreshStartupActions();
        }
    }

    private void GRun_Click(object sender, RoutedEventArgs e)
    {
        if (_actionList?.Selected is { } row) _runAction?.Invoke(row.Action.Id);
    }

    private void GRowRun_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: ActionRow row })
        {
            GridGroup.SelectedItem = row;
            _runAction?.Invoke(row.Action.Id);
        }
    }

    private void GRowEdit_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: ActionRow row })
        {
            GridGroup.SelectedItem = row;
            EditActionRow(row);
        }
    }

    private void RAdd_Click(object sender, RoutedEventArgs e) => NewReminder();

    /// <summary>新建一条定时任务：拉起提醒编辑器，存了就进列表。</summary>
    //
    // 托盘里那条「新建定时任务…」也走这里（见 App.NewScheduledTask）：
    // 托盘此前**造不出任何东西**，只把主窗亮出来——而定时任务是本程序最大的一类活，
    // 用户从托盘点进来的那一刻，要的正是「现在就建一条」。
    public void NewReminder()
    {
        Tabs.SelectedItem = TabRemind;
        var r = Views.ReminderEditorWindow.Edit(this, null, currentActions: _actionCatalog);
        if (r != null) AddReminderRow(r);
    }

    /// <summary>切到「定时任务」那一页（托盘那条入口用；按名，不用魔数序号）。</summary>
    public void ShowReminderPage() => Tabs.SelectedItem = TabRemind;
    private void RScenario_Click(object sender, RoutedEventArgs e)
    {
        var scenario = Views.ScenarioWindow.Show(this, _actionCatalog);
        if (scenario == null) return;
        var (action, reminder) = ScenarioTemplates.Instantiate(scenario);
        if (scenario.ConfigureProgram && action.Content is ActionProgram program) {
            var document = ConfigStore.DeepClone(AppInstance?.ActionDocument ?? new()); document.Actions.Add(action);
            var editor = new Views.ActionProgramWindow(program, new(document, action.Id, CanEditPublicSubprograms: false)) { Owner = this };
            if (scenario.Key == "closeProgram") editor.ProgramTabs.SelectedIndex = 1;
            if (editor.ShowDialog() != true) return;
            action.Content = editor.Program;
        }
        var edited = Views.ReminderEditorWindow.Edit(this, reminder, currentActions: _actionCatalog);
        if (edited != null) AddReminderRow(edited);
    }

    private void REdit_Click(object sender, RoutedEventArgs e)
        => EditSelectedReminder();

    private void EditSelectedReminder()
    {
        var sel = _reminders?.SelectedReminder;
        if (sel == null) return;
        EditReminder(this, sel, canDelete: true);
    }

    internal void EditReferencedReminder(Window owner, string id, ActionReference? affected)
    {
        var reminder = _config?.Reminders.FirstOrDefault(r => r.Id == id)
            ?? throw new InvalidOperationException(Strings.Get("Flow_EntryChanged"));
        EditReminder(owner, reminder, canDelete: false, affected);
    }

    private void EditReminder(Window owner, Reminder sel, bool canDelete, ActionReference? affected = null)
    {
        var (edited, deleted) = Views.ReminderEditorWindow.EditWithDelete(owner, sel, canDelete: canDelete, currentActions: _actionCatalog, affected: affected);
        if (deleted) DeleteReminder(sel);
        else if (edited != null)
        {
            // A temporary task can disappear while the editor is open, changing the selected row.
            if (!SelectReminderInModel(sel))
            {
                Views.BrandDialog.Warn(owner, Title, Strings.Get("Flow_EntryChanged"));
                return;
            }
            _reminders!.ReplaceSelected(edited);
            SyncSel(GridRemind, _reminders);
            RefreshChangedActions();
        }
    }

    private void GridRemind_DoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton == MouseButton.Left) EditReminderHit(e);
    }

    private void GridRemind_KeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (IsRowEditKey(e)) EditReminderHit(e);
    }

    private void EditReminderHit(RoutedEventArgs e)
    {
        if (RowFromEditHit(e.OriginalSource) is not ReminderRowVm row) return;
        e.Handled = true;
        GridRemind.SelectedItem = row;
        EditSelectedReminder();
    }
    private void RPreview_Click(object sender, RoutedEventArgs e)
    {
        var sel = _reminders?.SelectedReminder;
        if (sel != null) AppInstance?.PreviewReminder(sel);
    }

    private void RRowPreview_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: ReminderRowVm row })
        {
            GridRemind.SelectedItem = row;
            var sel = _reminders?.SelectedReminder;
            if (sel != null) AppInstance?.PreviewReminder(sel);
        }
    }

    private void RRowEdit_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: ReminderRowVm row })
        {
            GridRemind.SelectedItem = row;
            EditSelectedReminder();
        }
    }
    // 「今天不再」：不改配置、只改当天的运行态，所以不需要确认框也不必存配置——
    // 误点的代价是少响一天，且明天自动恢复；而取消勾选那条路才是会被忘掉的那个。
    private void RSkip_Click(object sender, RoutedEventArgs e)
    {
        var sel = _reminders?.SelectedReminder;
        if (sel != null) AppInstance?.SkipReminderToday(sel);
    }
    private void RDel_Click(object sender, RoutedEventArgs e)
    {
        var sel = _reminders?.SelectedReminder;
        // 点名用列表里显示的那句话，不用 Message 原文：**静默运行动作的提醒没有正文**，
        // 传原文会得到「确定删除「」吗？」——点名点了个寂寞（同 BlankRowTests 那条规矩）。
        if (sel == null || !ConfirmDelete(_reminders!.Rows[_reminders.SelectedIndex].Text)) return;
        DeleteReminder(sel);
    }
    private void DeleteReminder(Reminder reminder)
    {
        if (!SelectReminderInModel(reminder)) return;
        _reminders!.DeleteSelected(); SyncSel(GridRemind, _reminders);
        RefreshChangedActions();
    }
    private bool SelectReminderInModel(Reminder reminder)
    {
        int index = _config?.Reminders.IndexOf(reminder) ?? -1;
        if (_reminders == null || index < 0) return false;
        _reminders.SelectedIndex = index;
        return true;
    }
    private void RUp_Click(object sender, RoutedEventArgs e) { _reminders?.MoveUp(); SyncSel(GridRemind, _reminders); }
    private void RDown_Click(object sender, RoutedEventArgs e) { _reminders?.MoveDown(); SyncSel(GridRemind, _reminders); }
    private void RCopy_Click(object sender, RoutedEventArgs e) { _reminders?.DuplicateSelected(); SyncSel(GridRemind, _reminders); }

    private void GAdd_Click(object sender, RoutedEventArgs e)
        => NewAction("Builder_New", new ActionProgram());

    private void NewAction(string label, ActionContent content)
        => NewAction(new() { Name = Strings.Get(label), Content = content });

    private void NewAction(ActionDefinition action)
    {
        _editAction?.Invoke(null, action);
        RefreshChangedActions();
        if (_startup is { HasChanges: true }) RefreshStartupActions();
    }

    private void GMore_Click(object sender, RoutedEventArgs e)
    {
        var menu = new ContextMenu();
        var document = CurrentCatalog;
        menu.FlowDirection = FlowDirection;
        Views.ActionCreationMenu.AddCalls(menu, document, NewAction);
        menu.Items.Add(new Separator());
        Views.ActionCreationMenu.Fill(menu, NewAction, document, includeTemplates: false);
        Views.EditorUi.OpenMenuAt((FrameworkElement)sender, menu, System.Windows.Controls.Primitives.PlacementMode.Bottom);
    }

    private void GTemplate_Click(object sender, RoutedEventArgs e)
    {
        AppInstance?.ManageActionTemplates(this);
        RefreshChangedActions();
        if (_startup is { HasChanges: true }) RefreshStartupActions();
    }
    private void GPublicSubprograms_Click(object sender, RoutedEventArgs e) => AppInstance?.ManagePublicSubprograms(this);
    private void GCombine_Click(object sender, RoutedEventArgs e)
    {
        if (_actionList == null || _actionList.TotalCount < 2) return;
        var selected = GridGroup.SelectedItems.Cast<ActionRow>().Select(row => row.Action.Id).ToArray();
        bool pickOrder = selected.Length < 2;
        if (pickOrder)
        {
            var picker = new Views.ActionCombineWindow(_actionList.AllRows, selected.FirstOrDefault()) { Owner = this };
            if (Views.EditorUi.ShowModal(picker, this) != true) return;
            selected = picker.OrderedIds;
        }
        if (_actionList.Compose(selected, useSelectionOrder: pickOrder) is not { } action) return;
        _editAction?.Invoke(null, action); RefreshActions();
    }
    private void GEdit_Click(object sender, RoutedEventArgs e)
    {
        if (_actionList?.Selected is { } row) EditActionRow(row);
    }
    private void EditActionRow(ActionRow row)
    {
        _editAction?.Invoke(row.Action.Id, null); RefreshActions(row.Action.Id);
    }
    private static object? RowFromEditHit(object? source)
    {
        if (source is not DependencyObject hit || Views.DataGridReorder.FindParent<System.Windows.Controls.CheckBox>(hit) != null) return null;
        return Views.DataGridReorder.RowFromHit(hit)?.Item;
    }
    private static bool IsRowEditKey(System.Windows.Input.KeyEventArgs e)
        => Keyboard.Modifiers == ModifierKeys.None && e.Key is Key.Enter or Key.F2;
    private void GridGroup_DoubleClick(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Left || RowFromEditHit(e.OriginalSource) is not ActionRow row) return;
        e.Handled = true;
        EditActionRow(row);
    }
    private void GridGroup_KeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (!IsRowEditKey(e) || RowFromEditHit(e.OriginalSource) is not ActionRow row) return;
        e.Handled = true;
        EditActionRow(row);
    }
    private void GUp_Click(object sender, RoutedEventArgs e) => _actionList?.Move(-1);
    private void GDown_Click(object sender, RoutedEventArgs e) => _actionList?.Move(1);
    private void GCopy_Click(object sender, RoutedEventArgs e) => _actionList?.Duplicate();

    private ActionRow? _actionCommandTarget;
    private void GridGroup_RightClick(object sender, MouseButtonEventArgs e)
        => _actionCommandTarget = Views.DataGridReorder.RowFromHit(e.OriginalSource as DependencyObject)?.Item as ActionRow;
    private void GridGroup_MenuOpening(object sender, System.Windows.Controls.ContextMenuEventArgs e)
    {
        var row = e.CursorLeft < 0 ? GridGroup.CurrentItem as ActionRow ?? GridGroup.SelectedItem as ActionRow : _actionCommandTarget;
        CopyRunCommandMenu.Tag = row;
        CopyRunCommandMenu.IsEnabled = row != null;
    }

    private void GCopyRunCommand_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not MenuItem { Tag: ActionRow row }) return;
        try
        {
            var command = RunRequest.FormatCommand(Environment.ProcessPath ?? "", row.Action.Id);
            new Engine.ActionClipboardWriter().Write(new("text", Text: command), () => false);
        }
        catch (Exception error) { Views.BrandDialog.Warn(this, Title, error.Message); }
    }

    private void GReferences_Click(object sender, RoutedEventArgs e)
    {
        if (_actionList?.Selected is { } row) ShowReferences(row.Action, blocked: false);
    }

    private void ShowReferences(ActionDefinition action, bool blocked)
    {
        var editors = _saveCatalog == null ? null : new Views.ActionReferenceEditors(() => CurrentCatalog, _saveCatalog,
            () => _config!.Reminders, combo => AppInstance?.HotkeyError(combo), staged: false);
        new Views.ActionReferencesWindow(action.Name, () => new ActionReferenceIndex(CurrentCatalog, _config!.Reminders).ForAction(action.Id),
            editors, blocked) { Owner = this, ShowActivated = ShowActivated }.ShowDialog();
        RefreshActions(action.Id);
    }
    private void GDel_Click(object sender, RoutedEventArgs e)
    {
        _actionList?.Delete((action, references) =>
        {
            if (references.Any(r => r.Confidence == ActionReferenceConfidence.Confirmed && !r.Indirect && r.SourceActionId != action.Id))
            {
                ShowReferences(action, blocked: true);
                return false;
            }
            return Views.BrandDialog.Confirm(this, Strings.Get("Confirm_Title"), Views.ActionReferencesWindow.DeletePrompt(action.Name, references));
        });
    }

    // —— 系统启动项页 ——
    private void Tabs_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (e.Source is not System.Windows.Controls.TabControl) return;
        // 按名比较，不再用魔数序号（插/删 tab 不失效）
        if (Tabs.SelectedItem == TabSystem && !_systemLoaded) LoadSystemAsync();
        else if (Tabs.SelectedItem == TabPorts) LoadPorts(showProgress: true);
        SyncPortsTimer();
    }

    private void SRefresh_Click(object sender, RoutedEventArgs e) => LoadSystemAsync();
    private void SSearch_TextChanged(object sender, TextChangedEventArgs e) { if (_system != null) _system.Search = SSearch.Text; }
    private void ShowReadOnly_Changed(object sender, RoutedEventArgs e) { if (_system != null) _system.ShowReadOnly = ShowReadOnly.IsChecked == true; }

    private void LoadSystemAsync()
    {
        if (_system == null || !SRefresh.IsEnabled) return;
        SRefresh.IsEnabled = false;
        SysEmptyHint.Visibility = Visibility.Collapsed;
        _systemLoaded = true;
        SysLoading.Visibility = Visibility.Visible;
        // 表与表头都留着：以前这里把整个 DataGrid 收起，扫描完再放回来——列头凭空长出，
        // 用户看到的是界面跳了一下，而它本来有地方站着那五个名字。
        // 计数一并清空：分母还没数完就先报「0 / 0 项」，那不是在报进度，是在撒谎。
        SysCount.Text = "";
        Task.Run(() => SystemStartupReader.GetItems()).ContinueWith(t =>
        {
            // SetItems 走 ApplyFilter → Changed，计数与零行提示在那儿按真实结果重算。
            if (t.IsCompletedSuccessfully) _system.SetItems(t.Result);
            else SysCount.Text = Lf("Scan_Failed", t.Exception?.GetBaseException().Message ?? "");
            SysLoading.Visibility = Visibility.Collapsed;
            SRefresh.IsEnabled = true;
        }, TaskScheduler.FromCurrentSynchronizationContext());
    }

    private void ReportSystemMsg(string msg)
        => Views.BrandDialog.Warn(this, "Clockwork", msg);

    // 系统项开关/接管遇 NeedsAdmin：询问「以管理员身份重开？」，一键提权（旧版 Show-NeedsAdminPrompt 的移植）。
    private void PromptRelaunchAdmin()
    {
        if (Views.BrandDialog.Confirm(this, Strings.Get("Confirm_Title"), Strings.Get("Confirm_RelaunchAdmin")))
            AppInstance?.RelaunchElevated();
    }

    // 菜单弹出前按选中行刷新可用态：只读项（策略/系统/一次性等）禁用「接管/删除」——
    // 此前点了静默无反应，看起来像功能坏了。行内代码守卫仍保留作兜底。
    private void GridSystem_MenuOpening(object sender, ContextMenuEventArgs e)
    {
        // 与另外三张表同一条规则：右键没落在某一行上就不弹菜单（键盘 Menu 键除外，
        // 它按当前选中行走，光标坐标为 -1 是 WPF 给出的区分方式）。
        // 不拦的话，选中一行后右键列表下方空白，菜单照弹并作用在那一行——「接管/删除」
        // 这两个操作作用错行的代价，比排序那几个大得多。
        bool byKeyboard = e.CursorLeft < 0 && e.CursorTop < 0;
        if (GridSystem.SelectedItem is not SystemStartupRowVm row || (!byKeyboard && !_sysRightClickOnRow))
        {
            e.Handled = true;
            return;
        }
        SysMenuTakeover.IsEnabled = row.CanEdit;
        SysMenuDelete.IsEnabled = row.CanEdit;
    }

    // 右键先选中光标下的行，使随后的上下文菜单作用于该行。
    // 命中点→行统一走 DataGridReorder.RowFromHit：这里原先手写的那圈遍历漏了「非 Visual 的
    // DependencyObject 要走逻辑树」那道分流，直接喂给 VisualTreeHelper.GetParent 会抛。
    private bool _sysRightClickOnRow;   // 上一次右键是否落在某一行上（见 GridSystem_MenuOpening）

    private void GridSystem_RightClick(object sender, MouseButtonEventArgs e)
    {
        var row = Views.DataGridReorder.RowFromHit(e.OriginalSource as DependencyObject);
        _sysRightClickOnRow = row != null;
        if (row != null) row.IsSelected = true;
    }

    // 接管先持久化托管步骤，禁用原项失败再撤回本次变更；提权提示排在补偿之后。
    private void SysTakeOver_Click(object sender, RoutedEventArgs e)
    {
        if (GridSystem.SelectedItem is not SystemStartupRowVm row || !row.CanEdit || AppInstance == null) return;
        var result = AppInstance.TakeOverStartup(row.Item, row.Enabled);
        if (result.TriggerId == null) {
            if (result.Error == "NeedsAdmin") PromptRelaunchAdmin();
            else if (result.Error.Length > 0) ReportSystemMsg(Lf("SysMsg_ToggleFail", row.Name, result.Error));
            return;
        }
        LoadSystemAsync(); Tabs.SelectedItem = TabLaunch; RefreshStartupActions(result.TriggerId);
    }

    // 「从系统中删除」：彻底移除注册表值/启动文件夹快捷方式/计划任务（区别于取消勾选=仅禁用）。
    // 专用确认文案强调不可撤销；NeedsAdmin 复用「以管理员身份重开？」一键提权。
    private void SysDelete_Click(object sender, RoutedEventArgs e)
    {
        if (GridSystem.SelectedItem is not SystemStartupRowVm row || _system == null) return;
        if (!row.CanEdit) return;   // 只读项(策略/系统/一次性等)不可删，与开关/接管同守卫
        // 启动文件夹项被接管后，导入的程序动作 Target 直指这个 .lnk（见 ActionStartupImport.Definition）；
        // 删除会连文件一起移除、该步骤随之失效 → 换专用文案把后果讲清，决定权交还用户。
        bool takenOver = row.Item.Type == "StartupFolder" && ActionRefersToFile(row.Item.LnkPath);
        if (!Views.BrandDialog.Confirm(this, Strings.Get("Confirm_Title"),
                Lf(takenOver ? "Confirm_DeleteSysItemTakenOver" : "Confirm_DeleteSysItem", row.Name), Views.ToastLevel.Warn,
                Strings.Get("Btn_Delete"), Strings.Get("Confirm_Keep"))) return;
        var res = SystemStartupReader.DeleteItem(row.Item);
        if (res == "Ok") _system.Remove(row.Item);
        else if (res == "NeedsAdmin") PromptRelaunchAdmin();
        else ReportSystemMsg(Lf("SysMsg_DeleteFail", row.Name, res));
    }

    // Include saved shared actions and private reminder bodies before deleting a startup shortcut.
    private bool ActionRefersToFile(string path)
    {
        if (_config == null || string.IsNullOrEmpty(path)) return false;
        return ActionFileReferences.Contains(_actionCatalog?.Invoke() ?? new(), path, _config.Reminders);
    }
    // —— 端口页 ——
    // 每次切进来都重扫，不像系统启动项页那样只扫一次：端口是分钟级变化的（终端里刚 Ctrl+C
    // 掉的服务留在列表里，点「用浏览器打开」就是一个打不开的页面），而 GetExtendedTcpTable 是毫秒级，
    // 不值得为它套一层异步 + loading 态。刷新按钮仍留着：人就停在这一页上起服务时用得着。
    // 仅当端口页处于前台且窗口可见时让 timer 跑。
    private void SyncPortsTimer()
    {
        if (_portsTimer == null) return;
        bool want = IsVisible && Tabs.SelectedItem == TabPorts;
        if (want && !_portsTimer.IsEnabled) _portsTimer.Start();
        else if (!want && _portsTimer.IsEnabled) _portsTimer.Stop();
    }

    // 扫端口整轮**实测** 3ms（本机），但**不能因此就同步跑在 UI 线程上**。
    //
    // 那 3ms 是本机 + 本地盘的数字，而这条路里有三样会随环境变慢的东西：
    //   · `Process.GetProcesses()`：本机 200 来个进程，逐个开句柄；
    //   · 逐 PID 读 PEB 拿命令行 / 工作目录；
    //   · `LooksLikeProject` 沿工作目录**往上 6 层 × 10 个标记**做文件系统探测
    //     （`Directory.Exists` / `File.Exists`）——工作目录落在网络盘、UNC 路径、
    //     或 OneDrive / Dropbox / 备份客户端挂钩的目录上时，**一次探测就能等满超时**。
    //     本仓库自己就住在 `D:\Backup\...\Documents\...` 这种典型会被同步客户端挂钩的位置。
    //
    // 而这条路上还挂着一个 **5 秒一拍**的定时器（见 _portsTimer）。UI 线程被卡过 5 秒
    // = DWM 在全屏笔迹窗上盖幽灵窗 = 整个桌面点不动（见 Core.UiStallWatch）。
    // 一次几毫秒的收益，不值得拿这个去赌；扫描放后台，结果回 UI 线程。
    //
    // `SetItems` 必须在 UI 线程上跑（它改的是 ObservableCollection，见 PortsVm）。
    private void LoadPorts(bool showProgress = false)
    {
        if (_ports == null) return;
        // 单飞：5 秒一拍的定时器、用户点刷新、杀进程后重扫三条路会叠在一起，
        // 而一次扫描慢的时候叠起来只会更慢（每个都再跑一遍 Process.GetProcesses + 文件探测）。
        if (System.Threading.Interlocked.Exchange(ref _portsScanning, 1) == 1) return;
        PRefresh.IsEnabled = false;
        if (showProgress) { PortsLoading.Visibility = Visibility.Visible; PortsEmptyHint.Visibility = Visibility.Collapsed; }
        Task.Run(PortReader.GetEntries).ContinueWith(t =>
        {
            var items = t.IsCompletedSuccessfully ? t.Result : null;
            string? error = t.Exception?.GetBaseException().Message;
            try
            {
                Dispatcher.BeginInvoke(() =>
                {
                    System.Threading.Interlocked.Exchange(ref _portsScanning, 0);
                    if (items != null) _ports?.SetItems(items);
                    else PortsCount.Text = Lf("Scan_Failed", error ?? "");
                    PortsLoading.Visibility = Visibility.Collapsed;
                    PRefresh.IsEnabled = true;
                });
            }
            // 调度器正在关闭（窗口都要没了）：把闸放开，别让它永久卡住这一页的刷新。
            catch { System.Threading.Interlocked.Exchange(ref _portsScanning, 0); }
        });
    }

    private void PRefresh_Click(object sender, RoutedEventArgs e) => LoadPorts(showProgress: true);
    private void PSearch_TextChanged(object sender, TextChangedEventArgs e) { if (_ports != null) _ports.Search = PSearch.Text; }
    // 两个复选框共用一个处理器：它们描述的是同一个三档视图，分开写两份就得在两边各维护一遍优先级。
    // 「显示全部」勾上时把「只看 dev」置灰：两者同时勾上是自相矛盾的说法，
    // 置灰把「后者不生效」直接摄在界面上，而不是让人对着两个对勾猜为什么没反应。
    private void PortsView_Changed(object sender, RoutedEventArgs e)
    {
        if (_ports == null) return;
        bool all = ShowAllPorts.IsChecked == true;
        bool dev = DevOnlyPorts.IsChecked == true;
        DevOnlyPorts.IsEnabled = !all;
        _ports.ShowAll = all;
        _ports.DevOnly = dev;
        // 只持久化 DevOnly。「显示全部」是一次性的「让我看看全貌」，下次开程序还默认勾着反而意外。
        if (_config != null && _config.Settings.PortsDevOnly != dev)
        {
            _config.Settings.PortsDevOnly = dev;
            _save?.Invoke();
        }
    }

    private void GridPorts_DoubleClick(object sender, MouseButtonEventArgs e) { if (Views.DataGridReorder.RowFromHit(e.OriginalSource as DependencyObject) != null) PortOpen_Click(sender, e); }

    private void PortOpen_Click(object sender, RoutedEventArgs e)
    {
        if (GridPorts.SelectedItem is PortRowVm row) OpenUrl(row.Url);
    }

    // 与另外四张表同一条规则：右键没落在某一行上就不弹菜单（键盘 Menu 键除外，
    // 它按当前选中行走，光标坐标为 -1 是 WPF 给出的区分方式）。
    // 「释放端口」作用错行的代价比排序那几个大得多，不能靠「上次选中的行」蒙。
    private bool _portRightClickOnRow;

    private void GridPorts_RightClick(object sender, MouseButtonEventArgs e)
    {
        var row = Views.DataGridReorder.RowFromHit(e.OriginalSource as DependencyObject);
        _portRightClickOnRow = row != null;
        if (row != null) row.IsSelected = true;
    }

    private void GridPorts_MenuOpening(object sender, ContextMenuEventArgs e)
    {
        bool byKeyboard = e.CursorLeft < 0 && e.CursorTop < 0;
        if (GridPorts.SelectedItem is not PortRowVm row || (!byKeyboard && !_portRightClickOnRow))
        {
            e.Handled = true;
            return;
        }
        // PID 0/4 是内核占位，杀必失败 → 灰掉而不是让人点了没反应（同系统启动项页的 CanEdit 门控）。
        PortMenuKill.IsEnabled = row.CanKill;
    }

    // 释放端口：破坏性且不可撤销（未保存的东西没了），故与「从系统中删除自启项」同级：
    // 走带警示色的确认框。一个端口可能被好几个进程同时占着，所以文案逐个点名，
    // 不能只说「释放端口」——这一下可能带走不止一个进程。
    private void PortKill_Click(object sender, RoutedEventArgs e)
    {
        if (GridPorts.SelectedItem is not PortRowVm row || !row.CanKill) return;
        // 释放端口杀的是进程，同进程的其余端口会一并没。不把它们列出来，
        // 就是把破坏半径藏起来：你以为在释放 3000，实际是停掉整个 dev server 加另外 7 个端口。
        var msg = Lf("Confirm_KillPort", row.PortText, row.OwnersText);
        if (row.SiblingPorts.Count > 0) msg += " " + Lf("Confirm_KillPortAlso", row.SiblingPortsText);
        // 这颗按钮印「释放端口」而不是「是」：这一句的后果是停掉一个进程，动词得替用户说准。
        if (!Views.BrandDialog.Confirm(this, Strings.Get("Confirm_Title"), msg, Views.ToastLevel.Warn,
                Strings.Get("Ports_Kill"), Strings.Get("Ed_Cancel"))) return;
        // **杀进程这一步也不能在 UI 线程上等。** FreePort 对**每个**占用者调 Kill，
        // 而 Kill 里是 `p.WaitForExit(2000)`——一个端口被三个进程占着，最坏就是 6 秒，
        // 正好越过幽灵化的 5 秒阈值（见 Core.UiStallWatch）。放后台，结果回 UI 线程再报。
        // item / portText 先取出来：回调回来时 row 可能已经被 LoadPorts 换掉了。
        var item = row.Item;
        var portText = row.PortText;
        Task.Run(() => PortReader.FreePort(item)).ContinueWith(t =>
        {
            string err;
            try { err = t.Result; } catch (Exception ex) { err = ex.GetBaseException().Message; }
            try
            {
                Dispatcher.BeginInvoke(() =>
                {
                    if (err != "") Views.BrandDialog.Warn(this, "Clockwork", Lf("Ports_KillFail", portText, err));
                    LoadPorts();   // 成败都重扫：成功要让那行消失，失败要让人看见它还在
                });
            }
            catch { }   // 调度器正在关闭：窗口都要没了，没人要这份结果
        });
    }
}

