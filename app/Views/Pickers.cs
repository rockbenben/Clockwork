using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Clockwork.Core;
using Clockwork.I18n;
using Clockwork.Native;
// UseWindowsForms 的全局 using 会让这些控件类型与 WinForms 同名冲突，显式钉到 WPF。
using Button = System.Windows.Controls.Button;
using HorizontalAlignment = System.Windows.HorizontalAlignment;
using ListBox = System.Windows.Controls.ListBox;
using Orientation = System.Windows.Controls.Orientation;
using SelectionMode = System.Windows.Controls.SelectionMode;
using TextBox = System.Windows.Controls.TextBox;

namespace Clockwork.Views;

// 编辑器辅助选择器（旧版 WpfDialogs 的移植）：文件/文件夹浏览、进程选择（带搜索）、日期选择、按键捕获。
// 小对话框全部代码构建；控件外观走 App 资源里的主题隐式样式。
public static class Pickers
{
    public static string? BrowseFile(Window owner, bool allFiles = false, bool preserveShortcut = false)
    {
        var dlg = new Microsoft.Win32.OpenFileDialog { Filter = Strings.Get("Filter_Browse"), FilterIndex = allFiles ? 2 : 1, DereferenceLinks = !preserveShortcut };
        return dlg.ShowDialog(owner) == true ? dlg.FileName : null;
    }

    public static string? BrowseFolder(Window owner)
    {
        var dlg = new Microsoft.Win32.OpenFolderDialog();
        return dlg.ShowDialog(owner) == true ? dlg.FolderName : null;
    }

    internal static void ShowCommonPrograms(Button button, Action<string> select)
    {
        var menu = new ContextMenu { FlowDirection = button.FlowDirection };
        void Add(string name, string target) =>
            menu.Items.Add(ActionMenuView.Command($"{name} ({target})", () => select(target)));
        Add(Strings.Get("App_Notepad"), "notepad.exe");
        Add(Strings.Get("App_Calculator"), "calc.exe");
        Add(Strings.Get("App_FileExplorer"), "explorer.exe");
        Add(Strings.Get("App_TaskManager"), "taskmgr.exe");
        Add(Strings.Get("App_ControlPanel"), "control.exe");
        Add(Strings.Get("App_CommandPrompt"), "cmd.exe");
        Add("Windows Terminal", "wt.exe");
        Add("Windows PowerShell", LaunchTarget.PowerShellExe);
        Add("PowerShell 7", LaunchTarget.PwshExe);
        button.ContextMenu = menu;
        EditorUi.OpenMenuAt(button, menu, System.Windows.Controls.Primitives.PlacementMode.Bottom);
    }

    // ── 已安装的程序 ────────────────────────────────────────────────────
    //
    // 「选一个程序」这件事此前在**动作组编辑器里没有入口**：启动清单页有「从开始菜单批量加」，
    // 而步骤编辑器的「启动程序」目标框只有「浏览…」（一个要翻目录树的文件对话框）。
    // 于是用户要给一个程序定时，得先知道它的 exe 名、手打进去。
    //
    // 定时场景尤其吃亏：**到点时那个程序常常还没开**，所以「正在跑的进程」那一档也列不出它。

    /// <summary>一个程序条目：给人看的名字、能启动的目标、它跑起来时的进程名。</summary>
    // 进程名那一项是**为了让「已经在跑就把它叫到前面来」生效**：目标是 .lnk 时
    // LaunchTarget.TargetProcessName 推不出进程名（它对 .lnk 一律返回空串），
    // 而快捷方式常常带参数（工作目录、命令行参数），直接换成 exe 路径会把那些丢掉。
    // 所以目标仍留 .lnk，进程名单独记一份——供 StartProgramOperation 的启动后激活使用。
    public sealed record ProgramEntry(string Name, string Target)
    {
        /// <summary>这个程序跑起来时的进程名（不带 .exe）。解析不出来就是空串。</summary>
        // **现算现用**：开始菜单里几百个 .lnk，逐个走 COM 解析要几百毫秒，
        // 而这一步在 UI 线程上。只在用户真的挑了哪一条时才解析那一条。
        public string ProcessName() => Pickers.ShortcutProcessName(Target);
    }

    /// <summary>.lnk 指向的那个 exe 的名字（不带路径与扩展名）。解析不出来就返回空串。</summary>
    //
    // 用 WScript.Shell 的晚绑定读 TargetPath：Windows Script Host 每台 Windows 都有，
    // 而自己啃 .lnk 的二进制格式要几十行且脆（头、CLSID 列表、LinkInfo…，
    // 快捷方式里的字段一改就解析不出来）。解析不出来不是错：
    // 目标仍可以是那个 .lnk，只是「已在运行则激活」这一条用不上。
    //
    // **只对确实存在的文件调用**：CreateShortcut 对不存在的路径会**造一个新的快捷方式对象**，
    // 弄不好会在用户目录里留下一个空壳文件。
    public static string ShortcutProcessName(string lnkPath)
    {
        try
        {
            if (!File.Exists(lnkPath)) return "";
            var progId = Type.GetTypeFromProgID("WScript.Shell");
            if (progId == null) return "";
            dynamic shell = Activator.CreateInstance(progId)!;
            dynamic sc = shell.CreateShortcut(lnkPath);
            string target = (string)sc.TargetPath;
            return LaunchTarget.TargetProcessName(target);
        }
        catch { return ""; }
    }

    /// <summary>本机已安装的程序（开始菜单里的快捷方式 + AppsFolder 里的打包应用）。</summary>
    // 与 StartMenuEntries 同一份来源，只是多带一个「进程名」的取法（见 ProgramEntry）。
    //
    // **慢（约一秒多，见 ScanInstalledPrograms 的实测），只能在后台线程上调用。**
    public static List<ProgramEntry> ScanInstalledPrograms()
        => StartMenuEntries().Select(x => new ProgramEntry(x.Name, x.Path)).ToList();

    private static readonly object InstalledLock = new();
    private static List<ProgramEntry>? _installed;
    private static Task<List<ProgramEntry>>? _installedTask;

    /// <summary>缓存里的那份清单；还没扫完就是 null。</summary>
    public static IReadOnlyList<ProgramEntry>? InstalledProgramsCache
    {
        get { lock (InstalledLock) return _installed; }
    }

    /// <summary>确保后台有一份清单在扫。幂等：已经在扫/扫过了就不再扫。</summary>
    // 界面上的那次问**不等它**：等就是一秒的 UI 冻结，而一秒足以让 Windows 把本程序那个
    // 低级鼠标钩子静默卸掉（见 ScanInstalledPrograms 上面的实测）。
    public static void EnsureInstalledProgramsScanned()
    {
        lock (InstalledLock)
        {
            if (_installed != null || _installedTask != null) return;
            _installedTask = Task.Run(ScanInstalledPrograms);
            _installedTask.ContinueWith(t =>
            {
                lock (InstalledLock)
                {
                    if (t.Status == TaskStatus.RanToCompletion) _installed = t.Result;
                }
            }, TaskScheduler.Default);
        }
    }

    /// <summary>从已安装的程序里挑一个（单选）。取消 → null。</summary>
    //
    // **不等扫描**：开一扇窗摆上「正在扫描…」，扫完了自己填上。用户看到的是一句话，
    // 而不是一秒的卡住（那一卡会把鼠标钩子弄掉）。
    public static ProgramEntry? PickInstalledProgram(Window owner)
    {
        EnsureInstalledProgramsScanned();

        var dlg = NewDialog(owner, Strings.Get("Picker_ProgramTitle"), 520, 520);
        var root = new DockPanel { Margin = new Thickness(14) };
        var search = new TextBox { Height = 30, ToolTip = Strings.Get("Picker_Search") };
        DockPanel.SetDock(search, Dock.Top);
        var buttons = OkCancelRow(dlg, out var ok);
        DockPanel.SetDock(buttons, Dock.Bottom);
        var list = new ListBox();
        var listHost = WrapWithNoMatch(list, out var noMatch);
        System.Windows.Automation.AutomationProperties.SetName(search, Strings.Get("Picker_Search"));
        System.Windows.Automation.AutomationProperties.SetName(list, Strings.Get("Picker_ProgramTitle"));

        List<ProgramEntry> entries = new();
        bool loaded = false;
        ok.IsEnabled = false;

        void Fill()
        {
            var q = search.Text.Trim();
            var matches = entries
                .Where(x => q == "" || x.Name.Contains(q, StringComparison.CurrentCultureIgnoreCase))
                .ToList();
            list.ItemsSource = matches.Select(x => TextRow(x.Name, x)).ToList();
            noMatch.Visibility = matches.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        }

        // 扫描在后台跑；这扇窗每 120ms 看一眼缓存，扫完了自己填上。
        var poll = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(120) };
        poll.Tick += (_, _) =>
        {
            var cache = InstalledProgramsCache;
            if (cache == null)
            {
                // 扫完了但一份都没扫到：那是真的没有（比如开始菜单是空的），别再等了。
                if (!InstalledScanRunning()) { poll.Stop(); loaded = true; Fill(); }
                return;
            }
            poll.Stop();
            entries = cache.ToList();
            loaded = true;
            ok.IsEnabled = true;
            Fill();
        };
        poll.Start();

        search.TextChanged += (_, _) => { if (loaded) Fill(); };
        list.MouseDoubleClick += (_, _) => { if (list.SelectedItem != null) dlg.DialogResult = true; };
        ok.Click += (_, _) => { if (list.SelectedItem != null) dlg.DialogResult = true; };

        root.Children.Add(search); root.Children.Add(buttons); root.Children.Add(listHost);
        dlg.Content = root;
        // 扫描中：先摆一行「正在扫描…」，别让用户对着一个空列表以为没找到。
        list.ItemsSource = new[] { TextRow(Strings.Get("Picker_Scanning"), null) };
        search.Focus();
        if (dlg.ShowDialog() != true) { poll.Stop(); return null; }
        poll.Stop();
        return (list.SelectedItem as ListBoxItem)?.Tag as ProgramEntry;
    }

    /// <summary>后台那次扫描还在跑吗？</summary>
    private static bool InstalledScanRunning()
    {
        lock (InstalledLock) return _installedTask is { IsCompleted: false };
    }

    // 进程选择：列出所有带主窗口的进程（进程名 — 窗口标题），顶部搜索框实时过滤，双击或「确定」选中。
    // 返回裸进程名（窗口动作/发送文本按它找窗口）；取消 → null。
    /// <param name="withCurrentWindow">列表顶上多一条「当前窗口」。</param>
    //
    // 「当前窗口」在配置里是一个记号（*），而记号是**打不出来的东西**：不看说明就不知道要敲那一下。
    // 而这个字段旁边本来就有一个「选择…」按钮——把它放进那份清单，它就从「要背下来的写法」
    // 变成了「点得到的选项」，与旁边那几十个进程名同一种交互。说明仍然留着，给手填的人。
    public static string? PickProcess(Window owner, bool withCurrentWindow = false, bool includeHiddenApps = false)
    {
        var procs = new List<(string Name, string Title)>();
        foreach (var p in Process.GetProcesses())
        {
            try { if (p.MainWindowHandle != IntPtr.Zero) procs.Add((p.ProcessName, p.MainWindowTitle)); }
            catch { }
            finally { p.Dispose(); }
        }
        if (includeHiddenApps && !Win32.InTestHost)
        {
            var request = new ActionWindowRequest("appeared", "query", 0, "", "", "", true, 0)
                { ForKeyboardInput = true };
            using var probe = ActionWindowProbe.Create(request);
            var listed = procs.Select(p => p.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
            foreach (var window in probe.Check(() => false).Windows)
                if (window.ProcessName.Length > 0 && listed.Add(window.ProcessName))
                    procs.Add((window.ProcessName, window.Title));
        }
        procs = procs.OrderBy(x => x.Name, StringComparer.OrdinalIgnoreCase).ToList();

        var dlg = NewDialog(owner, Strings.Get("Picker_Process"), 460, 420);
        var root = new DockPanel { Margin = new Thickness(14) };
        var search = new TextBox { Height = 30, ToolTip = Strings.Get("Picker_Search") };
        DockPanel.SetDock(search, Dock.Top);
        var buttons = OkCancelRow(dlg, out var ok);
        DockPanel.SetDock(buttons, Dock.Bottom);
        var list = new ListBox();
        var listHost = WrapWithNoMatch(list, out var noMatch);
        // 两个控件都没有可见标签（搜索框只有 placeholder 式的 tooltip），读屏软件读到的就是「编辑，空白」——
        // 补上朗读名，名字直接借用它们各自的用途文案。
        System.Windows.Automation.AutomationProperties.SetName(search, Strings.Get("Picker_Search"));
        System.Windows.Automation.AutomationProperties.SetName(list, Strings.Get("Picker_Process"));

        void Fill()
        {
            var q = search.Text.Trim();
            var matches = procs
                .Where(x => q == "" || x.Name.Contains(q, StringComparison.OrdinalIgnoreCase) || x.Title.Contains(q, StringComparison.OrdinalIgnoreCase))
                .ToList();
            var rows = new List<ListBoxItem>();
            // 「当前窗口」不参与搜索过滤：它不是一个进程，搜进程名的人不该把它筛掉，
            // 而它排在最前，一眼就能看见。
            // 不带 `q == ""`：那正是上面那句话说不该做的事。曾经带着，于是一打字它就消失，
            // 而用户正是为了在长列表里缩范围才打字的——想起来要选「当前窗口」时得先把输入框清空。
            // 它只有一行、钉在最前，留着的代价比那一趟清空小。
            if (withCurrentWindow)
                rows.Add(TextRow(Strings.Get("Win_current"), Native.WindowManager.CurrentWindow));
            rows.AddRange(matches.Select(x => TextRow(x.Title == "" ? x.Name : $"{x.Name} — {x.Title}", x.Name)));
            list.ItemsSource = rows;
            // 提示只统计真正匹配的进程：固定的「当前窗口」行不算搜索结果。
            noMatch.Visibility = matches.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        }
        search.TextChanged += (_, _) => Fill();
        Fill();
        list.MouseDoubleClick += (_, _) => { if (list.SelectedItem != null) dlg.DialogResult = true; };
        ok.Click += (_, _) => { if (list.SelectedItem != null) dlg.DialogResult = true; };

        root.Children.Add(search); root.Children.Add(buttons); root.Children.Add(listHost);
        dlg.Content = root;
        search.Focus();
        return dlg.ShowDialog() == true ? (list.SelectedItem as ListBoxItem)?.Tag as string : null;
    }

    // 递归扫开始菜单的枚举选项。这一份是承重件，别退回 SearchOption.AllDirectories 那个重载：
    // 那个重载用的是「兼容」选项——IgnoreInaccessible=false、什么属性都不跳——而两处开始菜单根目录下
    // 都躺着一个拒绝访问的旧版本地化联结（简中系统上叫「程序」，指向 Programs）。撞上它整根抛
    // UnauthorizedAccessException，下面那句 catch 再把整个根丢掉，结果就是明明有三百多个快捷方式、
    // 选择器却报「一个都没找到」。这个 bug 上线过一次，就是这么来的。
    //
    // IgnoreInaccessible=true：读不了的子目录跳过去接着走，而不是掀桌子。
    // AttributesToSkip 显式写全（一旦设了这个属性，默认的 Hidden|System 就不再自动生效）：
    //   Hidden|System   —— 与用户在开始菜单里实际看得见的东西保持一致；
    //   ReparsePoint    —— 那个联结只是 Programs 的另一个名字，跟进去等于把整棵树数两遍。
    private static readonly EnumerationOptions StartMenuScan = new()
    {
        RecurseSubdirectories = true,
        IgnoreInaccessible = true,
        AttributesToSkip = FileAttributes.Hidden | FileAttributes.System | FileAttributes.ReparsePoint,
    };

    // 开始菜单里的程序（两处「程序」文件夹下的全部 .lnk，递归）。按显示名去重 + 排序。
    // 快捷方式本身就是启动目标（LaunchTarget 认 .lnk），不必解析它指向哪个 exe——
    // 解析反而更差：Store 应用、带参数的快捷方式解出来是一串没法直接跑的东西。
    public static List<(string Name, string Path)> StartMenuEntries()
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var list = new List<(string Name, string Path)>();
        foreach (var root in new[]
                 {
                     Environment.GetFolderPath(Environment.SpecialFolder.CommonStartMenu),
                     Environment.GetFolderPath(Environment.SpecialFolder.StartMenu),
                 })
        {
            if (string.IsNullOrEmpty(root) || !Directory.Exists(root)) continue;
            IEnumerable<string> files;
            // 兜底保留，但它不再是主力：真正要紧的是上面那份 EnumerationOptions。
            try { files = Directory.EnumerateFiles(root, "*.lnk", StartMenuScan).ToList(); }
            catch { continue; }
            foreach (var f in files)
            {
                var name = Path.GetFileNameWithoutExtension(f);
                if (name.Length == 0 || !seen.Add(name)) continue;   // 公用与个人菜单常有同名项，留先见到的（公用那份）
                list.Add((name, f));
            }
        }
        // .lnk 扫完再补 AppsFolder，顺序不能反：经典程序两边都有，而快捷方式带着参数、工作目录和图标，
        // 比一串 AUMID 完整得多。反过来的话，几百个经典程序会被 AUMID 版本先占住名字。
        foreach (var app in AppsFolderEntries())
            if (seen.Add(app.Name)) list.Add(app);
        return list.OrderBy(x => x.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
    }

    // 目标前缀：拼上 AUMID 就是一条能直接交给 ShellExecute 的启动目标（实测可用，引擎侧一行没改）。
    // 它不是路径也不是 URL：Path.IsPathRooted 认不出（冒号在第 6 位不是第 2 位），
    // LaunchTarget.TargetProcessName 也推导不出进程名——于是「已在运行则激活」自动空转，正是想要的。
    public const string AppsFolderPrefix = @"shell:AppsFolder\";

    // shell:AppsFolder 这个 shell 命名空间里躺着开始菜单能看到的全部条目，其中打包 / Store 应用
    // （便笺、画图、电脑管家这一类，本机 85 个）根本不以文件形式存在，只扫 .lnk 是永远扫不到的——
    // 用户既挑不着也没法手填，因为它们没有路径可填。
    // FolderItem.Path 给的就是 AUMID：打包应用形如 Family!AppId，经典程序是它注册的那串标识。
    //
    // 整段兜底：Shell COM 不可用（ProgID 未注册、受限令牌）时退化成只有 .lnk 的列表，
    // 而不是让整个选择器打不开——这正是上一版那个「一个都没找到」的教训。
    // 线程：本方法只从 UI 线程调用，WPF 的 UI 线程是 STA，Shell COM 要的就是它。
    private static List<(string Name, string Path)> AppsFolderEntries()
    {
        var list = new List<(string Name, string Path)>();
        try
        {
            var progId = Type.GetTypeFromProgID("Shell.Application");
            if (progId == null) return list;
            dynamic? shell = Activator.CreateInstance(progId);
            dynamic? folder = shell?.NameSpace("shell:AppsFolder");
            if (folder == null) return list;
            foreach (dynamic item in folder.Items())
            {
                string name, aumid;
                // 逐条兜底：个别条目取属性会抛（正在安装 / 已损坏的包），不该带走整份列表。
                try { name = item.Name as string ?? ""; aumid = item.Path as string ?? ""; }
                catch { continue; }
                if (name.Length == 0 || aumid.Length == 0) continue;
                // AppsFolder 里混着开始菜单的 .url 条目，它们的「AUMID」本身就是一条网址
                // （本机上有一条 shell:AppsFolder\http://docs.oracle.com/...）。给网址套前缀只会做出一个
                // 打不开的目标；而裸网址本来就是已支持的目标类型，直接用它严格更好。
                list.Add((name, aumid.Contains("://", StringComparison.Ordinal) ? aumid : AppsFolderPrefix + aumid));
            }
        }
        catch { }
        return list;
    }

    // 从开始菜单挑程序（可多选）。返回选中的条目；取消或一个没选 → null。
    // 这是「省去手动填路径」那一步的入口：右键属性复制目标那套流程，在这里变成勾几下。
    public static List<(string Name, string Path)>? PickStartMenuApps(Window owner)
    {
        var entries = StartMenuEntries();
        if (entries.Count == 0)
        {
            BrandDialog.Info(owner, "Clockwork", Strings.Get("Picker_StartMenuEmpty"));
            return null;
        }

        var dlg = NewDialog(owner, Strings.Get("Picker_StartMenu"), 520, 520);
        var root = new DockPanel { Margin = new Thickness(14) };
        var search = new TextBox { Height = 30, ToolTip = Strings.Get("Picker_SearchApp") };
        DockPanel.SetDock(search, Dock.Top);
        var hint = new TextBlock
        {
            Text = Strings.Get("Picker_MultiHint"), Margin = new Thickness(0, 8, 0, 0), TextWrapping = TextWrapping.Wrap,
            Foreground = (System.Windows.Media.Brush)System.Windows.Application.Current.Resources["BrushMuted"], FontSize = 12,
        };
        DockPanel.SetDock(hint, Dock.Top);
        var buttons = OkCancelRow(dlg, out var ok);
        DockPanel.SetDock(buttons, Dock.Bottom);
        var list = new ListBox { SelectionMode = SelectionMode.Extended };
        var listHost = WrapWithNoMatch(list, out var noMatch);
        System.Windows.Automation.AutomationProperties.SetName(search, Strings.Get("Picker_SearchApp"));
        System.Windows.Automation.AutomationProperties.SetName(list, Strings.Get("Picker_StartMenu"));

        void Fill()
        {
            var q = search.Text.Trim();
            var items = entries
                .Where(x => q == "" || x.Name.Contains(q, StringComparison.CurrentCultureIgnoreCase))
                .Select(x => TextRow(x.Name, x, x.Path))
                .ToList();
            list.ItemsSource = items;
            noMatch.Visibility = items.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        }
        search.TextChanged += (_, _) => Fill();
        Fill();
        // 双击 = 选这一个就走（单选是最常见的用法，不该逼人再去点确定）
        list.MouseDoubleClick += (_, _) => { if (list.SelectedItems.Count > 0) dlg.DialogResult = true; };
        ok.Click += (_, _) => { if (list.SelectedItems.Count > 0) dlg.DialogResult = true; };

        root.Children.Add(search); root.Children.Add(hint); root.Children.Add(buttons); root.Children.Add(listHost);
        dlg.Content = root;
        search.Focus();
        if (dlg.ShowDialog() != true) return null;
        // 遍历 Items 而不是 SelectedItems：后者按点选先后排，Ctrl 点出来的顺序会原样变成清单里的步骤顺序，
        // 而用户脑子里的顺序是他在列表上看到的那个。
        var picked = list.Items.Cast<ListBoxItem>()
            .Where(i => list.SelectedItems.Contains(i))
            .Select(i => ((string Name, string Path))i.Tag!)
            .ToList();
        return picked.Count > 0 ? picked : null;
    }

    // 日期选择（公历 yyyy-MM-dd）。current 可解析则定位到该日期；取消 → null。
    // 读写都过 DurationText（InvariantCulture）：Calendar 控件按系统区域显示（泰历/回历也照常用），
    // 但落进配置的字符串必须是公历——不然泰历区域下选出来的是 2569 年，那条提醒永远不到期。
    //
    // **高度由内容决定，不写死。** 日历本体要 253 DIP（实测），而原先写死的 340 窗高
    // 扣掉标题栏、边距和「确定/取消」那一行之后只剩 240 给它——差的那 13 DIP
    // 全部从最后一周的日期格上切掉了（末行下沿 241.3 > 日历下沿 240.7，肉眼就是
    // 底下那行日子缺了半个）。故这扇窗改成 SizeToContent="Height"：高度永远跟着日历走，
    // 任何 DPI、任何语言都不再切。
    //
    // **日历装在滚动区里、按钮留在外面。** 工作区不够高时（1366×768 @150% 只剩 464）
    // 窗口会被 WindowSizing 封顶；那时滚的是日历，而不是把日期格切掉——
    // 切掉的话用户看到的是「这个月没有 31 号」，而不是「往下滚还有」。
    public static string? PickDate(Window owner, string current)
    {
        var dlg = BuildDateDialog(owner, current);
        var cal = (Calendar)((Grid)dlg.Content).Children.OfType<ScrollViewer>().First().Content;
        return dlg.ShowDialog() == true && cal.SelectedDate is DateTime d ? Core.DurationText.FormatDate(d) : null;
    }

    // 日期选择窗的本体。**与 PickDate 分开是为了能测**：窗是要 ShowDialog 的模态，
    // 测不了；但「日历有没有被切掉」「标题字有没有被切」这两件事恰恰只在真窗里量得到。
    // 单测拿这扇窗（不显示）量高度，量的就是生产用的同一扇窗。
    public static Window BuildDateDialog(Window? owner, string current)
    {
        var dlg = NewDialogOf<DatePickerWindow>(owner, Strings.Get("Date_Pick"), 300, double.NaN, contentHeight: true);
        // 两行：上面那行是日历（可滚），下面那行是按钮（固定）。
        // **行序不能反**：窗口被工作区封顶时（1366×768 @150% 只剩 464），要缩的是日历那一行，
        // 按钮那一行必须留在原处——否则「确定」会被挤出可视区，用户连取消都点不着。
        var root = new Grid { Margin = new Thickness(14) };
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        var buttons = OkCancelRow(dlg, out var ok);
        var cal = new Calendar { HorizontalAlignment = HorizontalAlignment.Center };
        // **日历的月份名与星期名跟着「区域」走，不跟着「界面语言」走。**
        //
        // 实测（中文系统 + 界面切德语/俄语/阿拉伯语）：月份名仍是「2026年11月」，
        // 星期名仍是「一 二 三 四 五 六 日」，而同一扇窗里的「确定/取消」已是德语/阿拉伯语。
        // 原因：Calendar 控件取的是 FrameworkElement.Language，而它的默认值恒为 en-US；
        // 那句月份名又是走 CurrentCulture 生成的——本程序只改 CurrentUICulture
        // （见 Strings.ApplyCulture：界面语言与数值格式分家，数值/日期按系统区域）。
        // 于是月份名落在了「系统区域」上，与界面语言无关。
        //
        // 这里的月份名与星期名是**界面文案**（用户在读它们），该跟界面语言走，
        // 不该跟系统区域走。故显式把 Language 设成当前界面语言。
        // 用 Language 而不是改 CurrentCulture：后者会连带改掉全应用的数字格式，那是另一件事。
        try
        {
            cal.Language = System.Windows.Markup.XmlLanguage.GetLanguage(
                System.Globalization.CultureInfo.CurrentUICulture.Name);
        }
        catch { /* 语言名不成形就留在默认：月份名退回系统区域，其余照旧 */ }
        if (Core.DurationText.TryParseDate(current, out var cur)) { cal.SelectedDate = cur; cal.DisplayDate = cur; }
        else cal.SelectedDate = DateTime.Today;
        ok.Click += (_, _) => { if (cal.SelectedDate != null) dlg.DialogResult = true; };
        // 日历本体放进滚动区：窗口被封顶时它滚，而不是被切。
        // 水平方向不滚：日历是定宽的，横着滚只会露出半列日子。
        var scroll = new ScrollViewer
        {
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
        };
        scroll.Content = cal;
        Grid.SetRow(scroll, 0);
        Grid.SetRow(buttons, 1);
        root.Children.Add(scroll); root.Children.Add(buttons);
        dlg.Content = root;
        return dlg;
    }

    // 按键捕获：弹小窗提示「按下快捷键…」，按下即返回组合串（修饰键可选，裸 F5/Enter 也接受——发送按键不要求修饰键）。
    // Esc = 取消。accept：目的地的发送路径校验（SendInput 与 SendKeys 认的键集不同）——校验不过则忽略这次按键、
    // 继续等，避免存下执行层编码不了、运行时被当字面文本打进目标窗口的键名。
    public static string? CaptureKey(Window owner, Func<string, bool>? accept = null)
    {
        var dlg = NewDialog(owner, Strings.Get("Capture_Key"), 320, 130);
        dlg.Content = new TextBlock
        {
            Text = Strings.Get("Hotkey_PressPrompt"),
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, FontSize = 15,
        };
        string? combo = null;
        dlg.PreviewKeyDown += (_, e) =>
        {
            e.Handled = true;
            var key = e.Key == Key.System ? e.SystemKey : e.Key;
            if (HotkeyCapture.IsModifierKey(key)) return;                    // 只按了修饰键：等主键
            if (key == Key.Escape) { dlg.DialogResult = false; return; }    // Esc = 取消
            var tok = HotkeyCapture.KeyToken(key);
            if (tok == null) return;
            var parts = new List<string>();
            var mods = Keyboard.Modifiers;
            if (mods.HasFlag(ModifierKeys.Control)) parts.Add("Ctrl");
            if (mods.HasFlag(ModifierKeys.Alt)) parts.Add("Alt");
            if (mods.HasFlag(ModifierKeys.Shift)) parts.Add("Shift");
            if (mods.HasFlag(ModifierKeys.Windows)) parts.Add("Win");
            parts.Add(tok);
            var candidate = string.Join("+", parts);
            if (accept != null && !accept(candidate)) return;   // 该目的地发不了这个键：忽略，继续等
            combo = candidate;
            dlg.DialogResult = true;
        };
        // 录键期间挂起全部全局热键（急停 + 组）：e.Handled 拦不住 OS 级 WM_HOTKEY，
        // 不挂起的话，按到某组已绑的组合会当场把整组跑起来。
        var app = App.Instance;
        app?.SuspendHotkeys();
        try { return dlg.ShowDialog() == true ? combo : null; }
        finally { app?.ResumeHotkeys(); }
    }

    // 纯文本行的共同外壳：省略号截断、悬停显示全文，Tag 仍是调用方要的值。
    private static ListBoxItem TextRow(string text, object? tag, string? toolTip = null)
        => new()
        {
            Content = text,
            Tag = tag,
            ToolTip = toolTip ?? text,
            ContentTemplate = (DataTemplate)System.Windows.Application.Current.FindResource("ListTextEllipsis"),
        };

    // 两个搜索列表共用的空结果外壳：提示覆在列表上，不能做成列表项，
    // 否则会被空格/方向键选中，双击还会被当成一个结果加进去。
    private static Grid WrapWithNoMatch(ListBox list, out TextBlock noMatch)
    {
        list.Margin = new Thickness(0);
        noMatch = new TextBlock
        {
            Text = Strings.Get("Picker_NoMatch"), HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center, TextAlignment = TextAlignment.Center,
            TextWrapping = TextWrapping.Wrap, IsHitTestVisible = false, Visibility = Visibility.Collapsed,
            Foreground = (System.Windows.Media.Brush)System.Windows.Application.Current.Resources["BrushMuted"],
            FontSize = 12, MaxWidth = 360,
        };
        var host = new Grid { Margin = new Thickness(0, 8, 0, 8) };
        host.Children.Add(list);
        host.Children.Add(noMatch);
        return host;
    }

    // 一扇小对话框。height 传 double.NaN 表示「高度由内容决定」（SizeToContent=Height）。
    //
    // **为什么有些窗不给死高度**：日历那类控件要的高度是**算出来的**，不是人定的——
    // 日历要 253 DIP（实测），而「六周排满的月份」和「五周的月份」差一整行。
    // 写死一个数（原先是 340），差的那点就从日期格上切掉了：末行下沿 241.3、
    // 日历下沿 240.7，肉眼就是底下那行日子缺了半个。改成由内容决定之后，
    // 窗口高度永远等于内容高度，任何 DPI、任何语言的月份名都不会再切。
    private static Window NewDialog(Window? owner, string title, double w, double h, bool contentHeight = false)
        => NewDialogOf<Window>(owner, title, w, h, contentHeight);

    private static T NewDialogOf<T>(Window? owner, string title, double w, double h, bool contentHeight = false)
        where T : Window, new()
    {
        var dlg = new T
        {
            Title = title, Owner = owner, Width = w,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Background = (System.Windows.Media.Brush)System.Windows.Application.Current.Resources["BrushInk"],
            ShowInTaskbar = false, ResizeMode = ResizeMode.NoResize,
        };
        if (contentHeight)
        {
            dlg.Height = double.NaN;
            dlg.SizeToContent = SizeToContent.Height;
            // **兜底上限**：SizeToContent 的窗在探测不到显示器时会一路长出工作区。
            // WindowSizing.FitToWorkArea 成功时会用真实工作区覆盖它（见下），
            // 失败时这个值就是唯一的防线——按 1366×768 @150% 那一档取（工作区 464）。
            dlg.MaxHeight = 464;
        }
        else dlg.Height = h;
        DarkWindow.Apply(dlg);
        WindowSizing.FitToWorkArea(dlg);   // 小屏上这些定高小窗（最高 520）也别越界
        return dlg;
    }

    // 选日期那扇窗。**按自己的自然宽度拍**（INaturalWidthShot）：
    // 截图矩阵对每一扇窗都设 w.Width = 820/1040/1600，而这扇窗的 300 宽就是它要展示的东西——
    // 被拉宽之后拍到的是「一扇宽窗里居中一个小日历」，不是用户会看到的任何一个状态。
    // 只在明确的开发期排练中启用。
    private sealed class DatePickerWindow : Window, App.INaturalWidthShot { }

    private static StackPanel OkCancelRow(Window dlg, out Button ok)
    {
        // 尺寸走 DialogButton / DialogPrimaryButton（Theme.xaml 一处定义），与三个编辑器的页脚同高同宽
        var okBtn = new Button { Content = Strings.Get("Ed_Ok"), Margin = new Thickness(0, 0, 10, 0), Style = (Style)System.Windows.Application.Current.Resources["DialogPrimaryButton"] };
        var cancel = new Button { Content = Strings.Get("Ed_Cancel"), IsCancel = true, Style = (Style)System.Windows.Application.Current.Resources["DialogButton"] };
        ok = okBtn;
        return new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Children = { okBtn, cancel } };
    }
}
