using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Clockwork.Core;
using Clockwork.Engine;
using Clockwork.I18n;
using Clockwork.Native;
using Clockwork.Views;

namespace Clockwork;

// 开发期自查开关，常驻主干（探针类的量完就删，不进这里）：
//   --smoke        构造并布局每一个 XAML 窗口（并逐个选一遍它的每个 Tab）后退出。
//                  CW_SMOKE_WINDOWS 可按窗口名前缀筛选，避免局部验证时打开全屏轨迹层。
//                  XAML 是懒加载的，而 WPF 又只实例化当前选中页——写错的窗口/标签页不打开就不报错，
//                  能一路带到发版；这个开关在 CI 里替用户把每扇窗、每一页都开一遍。
//   --selftest     要一扇真窗、因而进不了 app.Tests 的那几条检查（模态弹框那条链：
//                  问句弹框，以及手动重跑整份清单之前那道确认），另验 App 的隔离完整备份会话。见 DevSelfTest.cs。
//   --trayshot <png>  把 WinForms 托盘菜单直接渲染为 PNG；--repair 同时渲染修复段。
//   --shots <目录>  离屏渲染成 PNG 逐张比对：每个窗口的每个 Tab × 3 档宽度 × 5 档工作区高度 × 6 种语言，
//                  外加一轮浅色主题——量级是**万张**（具体张数随窗口与页签增减，不写死在这里：
//                  写死的那个数每次加窗口都会过期，而过期的数比没有数更坏）。
//                  全量太慢时可用环境变量 CW_SHOT_LANGS /
//                  CW_SHOT_WINDOWS（逗号分隔，窗口按名前缀）只渲子集，复验单条发现用。
//                  这些轴都是被真实缺陷逃过之后一条条加上去的：只截首页 → 其余五页从未被渲染；
//                  宽度恒为 1040 → 窗口拖到最窄时的裁切从未被看见；只跑 zh/en/de/ar → 西语在某些串上比德语更长。
//                  「工作区高度」是模拟出来的可用高度，不等于窗口高度：最高那一档（1032）下窗口并不会真长到
//                  1032，它被窗口自带的 Height 封住（主窗口与动作组编辑器都是 720），实测就是这两个数。
//                  也就是说那一档测的是「工作区比窗口还宽裕」，而不是一个更高的窗口——想看更高窗口下的版面，
//                  得先改窗口的 Height，只加高工作区没用。
//                  这 6 种语言不等于「每条串的最长译文」——它们只是整体上最容易出事的一组。
//                  想验某一条具体文案的最坏情况，先按长度把 18 种语言排一遍，再临时把下面那个 langs
//                  数组换成排在前面的几种、跑一次、看完还原（这是探针，别留在主干里）。
//                  已这样验过一次：Ports_Count 最长的是土耳其语（46 字，中性 25 字），
//                  比矩阵里最长的德语还长 24%，实测 820 宽下仍单行放得下——计数在 Auto 列里，
//                  它先拿够宽度，被压缩的是旁边那个星号列的说明。法语（页脚最长）同样正常。
//                  注意三个盲区，前两个是**结构性**的——再多拍几千张也堵不上：
//                    · MaxHeight 是 harness 无条件设的，「窗口自己忘了运行时封顶」这类问题截图里永远正常。
//                      这一条已经不靠 review：app.Tests/Views/SizeToContentTests.cs 扫源码就能判，
//                      要求每个 SizeToContent 窗口既调了 FitToWorkArea、又在 <Window> 自己那个标签上
//                      留了 ≤392 的兜底 MaxHeight（=最紧那一档 464 减 72 边距；探测失败时生效的就是它，写大了等于没写）。
//                    · 条件性 UI 的显隐由**数据**决定，而矩阵只铺「窗口 × 语言 × 尺寸 × 主题」：
//                      只在某个下拉选到冷门那一档时才出现的字段行，可能一张图都没有。
//                      同样落成了测试：WrappingHintTests 要求 Wrap 的 TextBlock 在无限宽容器里
//                      必须自带 Width 或 MaxWidth，否则那句 Wrap 是空话。
//                    · 异步填充的列（如系统启动项页的扫描）拍到的是未完成态，那是时序不是缺陷。
// 这些开关都挂在单实例检查之前：托盘里正在用的实例照常工作，检查进程自己开自己关，互不打扰。
// 成败判定以 marker 文件为准，不靠退出码——PowerShell 读 GUI 进程 ExitCode 有已知读空坑，
// 且 marker 顺带证明真跑到了「所有窗口布局完、走到写文件」那一步。
public partial class App
{
    // 截图/冒烟用：本程序占着的功能键清单留空——这些变体只验版面，不验查重。

    /// <summary>实现它的窗口**按自己的自然宽度**渲染，不吃截图矩阵的宽度档。</summary>
    // 矩阵对每一扇窗都设 w.Width = ww，而那一类窗的自然宽度正是它要展示的东西：
    // 面板管理器是 SizeToContent，宽度由最宽的那一行决定，被拉到 1040 之后
    // 「窗被那一行撑开、卡片两侧一片黑」就再也看不见了——它正是这么漏出矩阵的。
    // 与 BeginRenameForShots / SelectSideTabForShots 同一类：只有截图进得去的状态，
    // 就得给它一条静态入口，不然它等于没被看过。
    internal interface INaturalWidthShot { }

    // 推迟到消息循环转起来（ApplicationIdle）再跑，而不是在 OnStartup 里当场跑：
    // OnStartup 阶段 Application.Run 的循环还没起转，Show() 只把建 HWND/Loaded 的活排进队列，
    // 窗口 hwnd=0、ActualWidth=0（实测 84/84 全零）；就地 Dispatcher.Invoke 泵到 Loaded 档也救不回来。
    // OnStartup 返回、循环起转之后，Show() 才是教科书上的同步语义。
    private void RunDevCheck(string[] args)
        => Dispatcher.BeginInvoke(
            () =>
            {
                if (args.Contains("--hookprobe")) RunHookProbe();
                else if (args.Contains("--trayshot")) ProbeTrayMenuShot(TrayShotPath(args), args);
                else if (args.Contains("--screenshots")) RunScreenshots(args);
                else if (args.Contains("--shots")) RunShots(args);
                else if (args.Contains("--selftest")) RunSelfTest();
                else if (args.Contains("--keysend")) { KeySendChecks.RunStandalone(); Shutdown(); }
                else RunSmoke();
            },
            System.Windows.Threading.DispatcherPriority.ApplicationIdle);


    // ── --hookprobe：低级鼠标钩子的隔离探针 ──    //
    // 装一个裸的 WH_MOUSE_LL，数 12 秒，把收到的事件数写进 %TEMP%\clockwork-hookprobe.txt 然后退出。
    // 裸钩子那一半不读配置、不看总开关、没有心跳没有自愈、不建轨迹窗——就一句 SetWindowsHookEx 加一个计数器。
    //
    // **但它不只装裸钩子。** 同一进程、同一 12 秒里还并排装一个真正的 MouseHook（见下面
    // 那段）——只有把两者摆在完全相同的条件下比，「是环境不通、还是我们这个类有问题」才分得开。
    // （这一句曾经写成「只有一句 SetWindowsHookEx」，而那是并排那一半加进来之前的事了。）
    //
    // 存在的理由：程序正常那条路上挂着太多环节，任一环出问题都表现为「按了没反应」，
    // 于是「钩子到底收不收得到事件」这个最底层的问题反而查不出来。剥到只剩一句系统调用之后，
    // 它就有了一个不掺杂本程序任何逻辑的答案：
    //   总数 > 0 → 这台机器、这个进程上下文里，钩子是通的；问题在程序里。
    //   总数 = 0 → 钩子压根收不到；问题在环境（权限、别的钩子不放行、安全软件），与程序无关。
    // 右键那一格单独数：只有它是 0 而移动不是 0，才说明右键被谁单独截走了。
    private void RunHookProbe()
    {
        string marker = Path.Combine(Path.GetTempPath(), "clockwork-hookprobe.txt");
        int all = 0, moves = 0, rdown = 0, rup = 0, mid = 0;
        // 吞掉按下之后，系统还认不认为右键按着？
        //
        // 真实的手势路径里，OnRightDown 一律返回 Swallow，钩子随即 return 1——那条消息就此被丢弃，
        // **不再进入系统的输入处理**。而紧接着每一次移动，代码都会用 GetAsyncKeyState(VK_RBUTTON)
        // 问一句「手还按着吗」，答「没有」就整笔作废。若吞掉按下会让那一问答「没按」，
        // 手势就永远在第一次移动时被自己掐死——而且外表一切正常。
        // 这两个计数器就是为这一问准备的：吞掉之后，随后的移动里它答「按着」多少次、「没按」多少次。
        int heldYes = 0, heldNo = 0;
        bool swallowed = false;
        IntPtr hook = IntPtr.Zero;
        Native.MouseHook.RawProc proc = (code, w, l) =>
        {
            if (code >= 0)
            {
                all++;
                int m = w.ToInt32();
                if (m == 0x0200)
                {
                    moves++;
                    if (swallowed) { if (Native.Win32.RightButtonDown()) heldYes++; else heldNo++; }
                }
                else if (m == 0x0204)
                {
                    rdown++;
                    // 照真实路径那样吞掉它，好让这一测与生产代码处在同一个状态里。
                    swallowed = true;
                    return (IntPtr)1;
                }
                else if (m == 0x0205) { rup++; swallowed = false; }
                else if (m is 0x0207 or 0x0208) mid++;
            }
            return Native.MouseHook.CallNext(hook, code, w, l);
        };
        hook = Native.MouseHook.InstallRaw(proc);

        // **同一进程、同一 12 秒里，再装一个真正的 MouseHook。**
        // 只有把两者摆在完全相同的条件下比，「是环境不通、还是我们这个类有问题」才分得开——
        // 分别跑两次、隔着几分钟、还夹着别的程序，那种比较什么都证明不了。
        //
        // **gesture 必须传 null。** 带上判定器的话，GestureGate.OnRightDown 一律返回 Swallow，
        // 而这个钩子装得比裸钩子晚、在链里排它前面——于是它把每一次右键按下都吃掉，
        // 裸计数器永远数到 0，探针就会「测出」一个根本不存在的「右键被上游截走」。
        // 这不是假设：这个探针最早的两版就是这么写的，据此得出的结论全是错的。
        // 传 null 之后它照旧记录收到过哪些消息（_beatRDown 写在 _gesture == null 那条早退之前），
        // 只是不再插手，裸计数器量到的才是这台机器上右键的真实去向。
        var real = new Native.MouseHook(350, () => { }, a => Dispatcher.BeginInvoke(a), gesture: null);
        bool realInstalled = real.Install();

        var timer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(12) };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            Native.MouseHook.UninstallRaw(hook);
            var realBeat = real.EverBeat;
            var realRight = real.EverRightBeat;
            // 摘钩之前先把这一格抄下来（Dispose 不改它，但「摘钩前抄账」是本文件的既有规矩，
            // 见 GestureCoordinator.HealMouseHookIfDead 的注释：摘掉之后就再也问不到了）。
            var realUpstream = real.UpstreamMaxMs;
            var realCallbackMax = real.CallbackMaxMs;
            var realChainMax = real.ChainMaxMs;
            var realReplayMax = real.ReplayMaxMs;
            real.Dispose();
            var elevated = Native.Win32.IsElevated();
            var text =
                $"裸钩子={(hook == IntPtr.Zero ? "装不上" : "装上了")}  提权={elevated}\r\n" +
                $"12 秒里收到：总数={all}  移动={moves}  右键按下={rdown}  右键抬起={rup}  中键={mid}\r\n" +
                $"MouseHook 类：装上={realInstalled}  收到过输入={realBeat}  收到过右键={realRight}\r\n" +
                // 上游延迟：事件生成 → 我们回调收到，中间隔了多久的峰值。低级钩子按安装顺序串成链，
                // 排在我们前面的（Logi Options+ / PowerToys / 热键助手）拖多久，这一格就报多久。
                // 它是「光标能动但点不动」唯一能自证的量：光标位置不走钩子链，按钮事件必须走完链。
                $"上游延迟峰值={realUpstream}ms\r\n" +
                // 与上一格成对，但回答的是**相反**的问题：上面是别人堵了我们多久，这一格是我们自己
                // 离被摘还有多远（LowLevelHooksTimeout 是回调的预算，本机实测 300ms）。
                // 光看上游延迟分不出「链被堵」和「我们自己把钩子搞死」——而这两种病修法相反。
                $"回调耗时峰值={realCallbackMax}ms（预算 300ms，接近它就是在被摘的边缘）\r\n" +
                // 回调那段时间再劈两半，否则上面那一格只说「我们花了多久」，说不清是谁占的：
                // 链（CallNextHookEx，别人的钩子）与注入（我们自己的 SendInput）。
                // 链（CallNextHookEx，别人的钩子）单独一格：它大 = 链堵了，只能让路 / 抢链首。
                // 我们自己的注入从前挂在旁边（`我们的注入=`）；2026-10-06 把补发整体上移到补发线程
                // 之后，回调里只剩拖拽救援那一处同步注入，所以这里报的是**补发线程**的峰值——
                // 它与回调耗时不再是同一条账（见 MouseHook.ReplayMaxMs / ReplayQueued / ReplayDropped）。
                $"　其中 链={realChainMax}ms  补发线程注入峰值={realReplayMax}ms "
                + $"（排队 {real.ReplayQueued} 次，投不进去 {real.ReplayDropped} 次）\r\n" +
                // 同一刻在跑的那些「会装低级鼠标钩子」的程序（见 Core.HookSuspects）。
                // 上游延迟那一格说明链**有没有**被堵，这一格说明当时**谁在场**——
                // 两格合起来才是一句完整的话；只有前一格，结论停在「有人堵，但不知道去关谁」。
                // 名字里带「候选」是承重的：它证明的是在场，不是作案（理由写在 HookSuspects 里）。
                $"钩子链候选（此刻在跑）={HookSuspects.Describe(HookSuspects.RunningProcessNames())}\r\n" +
                $"吞掉按下后 GetAsyncKeyState 说右键：按着={heldYes} 次  没按={heldNo} 次\r\n" +
                (heldNo > 0 && heldYes == 0
                    ? "结论：**吞掉按下之后系统就不认为右键按着了**。手势路径每次移动都拿这一问当判据，"
                      + "答「没按」就整笔作废 —— 第一次移动就把自己掐死，一个采样点都攒不下。这就是手势没反应的原因。\r\n"
                    : all == 0
                    ? "结论：连裸钩子都收不到 —— 环境问题（权限 / 别的钩子不放行 / 安全软件），与本程序无关。\r\n"
                    : !realBeat
                        ? "结论：裸钩子收得到而 MouseHook 类收不到 —— 问题在我们这个类里。\r\n"
                        : rdown == 0
                            ? "结论：两者都收得到移动。右键那一格为 0；若这 12 秒里确实按过右键，说明右键在到达钩子链之前被截走了。\r\n"
                            : "结论：两者都通，连右键一起。那么「手势没反应」的原因在钩子之上（判定、匹配、或执行那一段）。\r\n");
            try { File.WriteAllText(marker, text); } catch { }
            Shutdown();
        };
        timer.Start();
        // 提示写在前面：探针要人动鼠标才有数据，而它只跑 12 秒。
        try { File.WriteAllText(marker, "正在采集…请在 12 秒内移动鼠标、并按几次右键。\r\n"); } catch { }
    }

    // 每个 XAML 窗口一个工厂。构造参数给最小样例对象——够 InitializeComponent + 布局走完就行，
    // 不读用户配置（RootConfig.Default() 是全新对象，save 是 no-op，冒烟进程绝不碰真数据）。
    // 当前语言下、键名以这些前缀开头的最长一条文案（已填好占位符）。
    // 截图要测的是「最坏情况下版面碎不碎」，那就得把最坏情况喂进去。
    private static string LongestOf(params string[] prefixes)
    {
        var rm = new System.Resources.ResourceManager("Clockwork.Resources.Strings", typeof(Strings).Assembly);
        var set = rm.GetResourceSet(System.Globalization.CultureInfo.CurrentUICulture, true, true);
        string best = "";
        if (set != null)
            foreach (System.Collections.DictionaryEntry e in set)
                if (e.Key is string k && e.Value is string v && prefixes.Any(k.StartsWith) && v.Length > best.Length)
                    best = v;
        // 占位符填上真实长度的样本值，否则 {0} 只算三个字符，测不出实际宽度。
        var args = new object[] { "logioptionsplus_agent", 30844, 58000, @"C:\Program Files\Some Vendor\App\launcher.exe" };
        try { return string.Format(best, args); } catch { return best; }
    }

    // 「运行程序」步骤的自动取图标：与真实路径走同一条解析（Core.PanelIcon），
    // 所以截图验的是生产代码本身，不是 harness 里另写的一份近似逻辑。
    private static PanelIconSpec AutoIcon(string target) => PanelIcon.Resolve(null, "app", target);

    // 焦点探针的地基：把键盘焦点放到某个元素上，并确认它**真的落上了**。
    // 少了这句断言，「聚焦图和不聚焦图一模一样」就有两种读法——控件没画焦点框，
    // 或者根本没聚焦成功。前者是要修的 bug，后者是探针自己坏了。
    private static void FocusOrThrow(System.Windows.IInputElement element, string what)
    {
        System.Windows.Input.Keyboard.Focus(element);
        if (!ReferenceEquals(System.Windows.Input.Keyboard.FocusedElement, element))
            throw new InvalidOperationException($"focus probe: keyboard focus never reached the {what}");
    }

    // ── 焦点可见性的成对判据（--smoke 跑，所以 CI 每次构建都过一遍）──────────────
    //
    // 强调色环是**纯样式属性**：谁重做一次 CheckBox 模板、把那个 ring 元素改个名，环就静默消失，
    // 而唯一受害者是键盘用户——他看不见焦点在哪，只能靠 Tab 数格子。截图矩阵里的焦点探针只产出
    // 给人看的 PNG，而 CI 不跑 --shots，所以「补了环」这件事原本没有任何东西在守。
    //
    // 判据是**同一扇窗的成对像素差**：一次什么都不做，一次把键盘焦点放到目标控件上，两次的位图
    // 必须差出一片。基线用的是截图矩阵里已有的同名变体——两边都由 AllXamlWindows() 造，
    // 所以「探针和基线长得一样」不是这张表维护的巧合，而是同一个构造函数的结果。
    //
    // 名字写死在这儿：改了探针名而没改这张表，这里会直接抛，而不是静默少测一类控件。
    private static readonly (string Focused, string Baseline, string Control)[] FocusPairs =
    {
        ("FocusProbeChk", "GestureManager", "CheckBox"),
        ("FocusProbeCombo", "GestureManager", "ComboBox"),
        ("FocusProbeTab", "GestureManager", "TabItem"),
        ("FocusProbeList", "GestureManager", "ListBoxItem"),
        ("FocusProbeCell", "MainWindow", "DataGridCell"),
    };

    // 阈值来自同窗成对渲染的像素差：统一用 32 像素区分可见焦点与无变化，
    // 而环坏掉的那一轮实测是**整 0**（不是「小一点」，是一模一样）。线就画在 0 与 128 之间，
    // 取 32：离抗锯齿抖动的量级足够远，又离最小的真环足够近。
    private const int FocusChangedPixelsMin = 32;

    private void CheckFocusRings()
    {
        var byName = AllXamlWindows().ToDictionary(v => v.Name, v => v.Make);
        // 一次跑完七类再报：第一条就抛的话，改一类要重跑一遍全矩阵才知道下一类坏没坏。
        var bad = new List<string>();
        foreach (var (focused, baseline, control) in FocusPairs)
        {
            if (!byName.TryGetValue(focused, out var makeFocused) || !byName.TryGetValue(baseline, out var makePlain))
            {
                bad.Add($"{control}：判据找不到变体 {focused} 或 {baseline}（改名请把这张表一起改，别让它静默少测一类控件）");
                continue;
            }
            var plain = RenderForDiff(makePlain);
            var hot = RenderForDiff(makeFocused);
            if (plain.W != hot.W || plain.H != hot.H)
            {
                bad.Add($"{control}：聚焦把窗口从 {plain.W}x{plain.H} 撑成 {hot.W}x{hot.H}，" +
                        "像素差对不齐——探针必须只动焦点，别动选中/展开（那会换掉整块内容）");
                continue;
            }
            int changed = CountDifferentPixels(plain.Pixels, hot.Pixels);
            if (changed < FocusChangedPixelsMin)
                bad.Add($"{control}：聚焦与不聚焦只差 {changed} 像素（下限 {FocusChangedPixelsMin}）——键盘用户看不见焦点在哪儿");
        }
        if (bad.Count > 0)
            throw new InvalidOperationException("焦点可见性判据失败：\n  " + string.Join("\n  ", bad));
    }

    private (int W, int H, byte[] Pixels) RenderForDiff(Func<Window> make)
    {
        var w = make();
        try
        {
            Park(w);
            w.Show();
            PumpToLoaded();
            w.UpdateLayout();
            int pw = (int)Math.Ceiling(w.ActualWidth), ph = (int)Math.Ceiling(w.ActualHeight);
            var rtb = new RenderTargetBitmap(pw, ph, 96, 96, PixelFormats.Pbgra32);
            rtb.Render(w);
            var px = new byte[pw * ph * 4];
            rtb.CopyPixels(px, pw * 4, 0);
            return (pw, ph, px);
        }
        finally { try { w.Close(); } catch { } }
    }

    // 逐字节比不成立：Pbgra32 里预乘的 alpha 会让「同一个不透明像素」在两次渲染间字节不同。
    // 比 RGB 三通道，且要求差得出来（>8/255）才算变——抗锯齿的轻微抖动不该被算成焦点环。
    private static int CountDifferentPixels(byte[] a, byte[] b)
    {
        int changed = 0;
        for (int i = 0; i + 3 < a.Length && i + 3 < b.Length; i += 4)
            if (Math.Abs(a[i] - b[i]) > 8 || Math.Abs(a[i + 1] - b[i + 1]) > 8 || Math.Abs(a[i + 2] - b[i + 2]) > 8)
                changed++;
        return changed;
    }

    private static (string Name, Func<Window> Make)[] AllXamlWindows()
    {
        // **先把本进程的窗口幽灵化关掉，再谈笔迹窗。**
        //
        // 这张表里有一项（GestureTrail）造的是 GestureTrailWindow——**铺满整块屏、置顶**的
        // 透明覆盖窗，而它在这条路上会真的 Show() 到**活桌面**上（见 Views/GestureTrailWindow.cs
        // 的 ShowGated）。
        //
        // 幽灵化是进程级的单向开关：UI 线程一旦卡过 5 秒（HungWindowTimeout），DWM 就会在那个
        // 窗口的位置上盖一块**点得中**、且不继承 WS_EX_TRANSPARENT 的幽灵窗——于是整个桌面点不
        // 动，唯一的解法是杀掉 dwm.exe（见 Win32.DisableWindowGhosting 那段，以及用户报的原话
        // 「偶尔手势操作会造成无法点击，关闭桌面窗口管理器才正常」）。
        //
        // 生产路径早就防住了：Views/GestureTrailHost.cs 在建覆盖窗**之前**
        // 就翻了开关。**但开发期这条路不走 ApplyMouseHook**——App.OnStartup 见到
        // --smoke/--shots/--selftest 就 return 了，StartEngines 根本没跑。于是这里幽灵化是开着的，
        // 而它偏偏是唯一一条会把全屏覆盖窗摆到用户面前的路。
        //
        // 代价：进程级、单向、一次性（本进程从此不再有「未响应」外壳可拖可关）。对一个跑完就退的
        // 开发期进程来说等于没有代价——而省下的是「整个桌面点不动」。
        Native.Win32.DisableWindowGhosting();


        var windows = new (string Name, Func<Window> Make)[]
        {
            ("MainWindow", () =>
            {
                var cfg = RootConfig.Default();
                // Use the language selected for this smoke or screenshot run.
                cfg.Settings.Language = Languages.Normalize(System.Globalization.CultureInfo.CurrentUICulture.Name);
                return StartupMainSample(cfg);
            }),
            ("MainWindowActionIcons", () =>
            {
                var config = new RootConfig();
                config.Settings.Language = Languages.Normalize(System.Globalization.CultureInfo.CurrentUICulture.Name);
                var document = ActionIconSample();
                return new MainWindow(config, () => { }, startupCatalog: () => document) { AllowClose = true };
            }),
            ("MainWindowFirstRun", () =>
            {
                var config = RootConfig.Default();
                config.Settings.Language = Languages.Normalize(System.Globalization.CultureInfo.CurrentUICulture.Name);
                var document = new ActionLibraryDocument();
                return new MainWindow(config, () => { }, startupCatalog: () => document) { AllowClose = true };
            }),
            ("MainWindowStartupEmpty", () =>
            {
                var config = new RootConfig();
                config.Settings.Language = Languages.Normalize(System.Globalization.CultureInfo.CurrentUICulture.Name);
                var document = StartupActionSample();
                document.StartupTriggers.Clear();
                return new MainWindow(config, () => { }, startupCatalog: () => document) { AllowClose = true };
            }),
            // 端口页的空态叠行只在「筛到零行」那一刻出现，而机器上有没有端口拍不到第二次机会——
            // 拿一个永远搜不出结果的词填进搜索，任何一轮真机扫描落回后都是零行、分母不为零，
            // 提示这条路每轮矩阵都实实在在被拍到，而不是随端口有无闪断。
            ("MainWindowPortsHidden", () =>
            {
                var cfg = RootConfig.Default();
                cfg.Settings.Language = Languages.Normalize(System.Globalization.CultureInfo.CurrentUICulture.Name);
                var w = StartupMainSample(cfg);
                w.Tabs.SelectedItem = w.TabPorts;
                w.PSearch.Text = "zzz-no-such-port";
                return w;
            }),








            // 「选日期」那扇窗。**它是代码建出来的（Pickers.PickDate），矩阵里原本没有它**——
            // 于是它切了多少、标题的字被切了多少，整套截图矩阵一次都没见过：
            // 切掉的那半行日子差 0.67 DIP，截图里几乎看不出来（实测末行下沿 241.3、
            // 日历下沿 240.7）。加上这一项，它才进了「每月被拍一遍」的范围。
            // 用 BuildDateDialog 而不是 PickDate：后者是模态的，矩阵要的是一扇能摆出来拍的窗。
            ("DatePicker", () => Pickers.BuildDateDialog(null!, "2026-11-01")),
            // 画手势时屏幕上那条笔迹。它是**唯一一扇没有任何常规界面**的窗口——
            // 透明、点不着、只有一条线——所以更需要被画出来一次：它的三条硬约束
            //（不抢前台、点得穿、不在钩子里画）都不会以「长得不对」的形式暴露，
            // 但「线画歪了 / 缩放算错了 / 根本没显示」会，而那只有渲染看得见。
            ("GestureTrail", () =>
            {
                var w = new GestureTrailWindow();
                foreach (var (x, y) in new[] { (300, 200), (420, 200), (540, 200), (540, 320), (540, 440) })
                    w.Point(x, y);
                return w;
            }),
            // HUD 两句：动作名小字与未匹配药丸。样式 accent 左条只在真窗里出现，
            // 不走一次渲染就没人见过它和笔迹是不是同一套语言。
            ("GestureTrailHint", () =>
            {
                var w = new GestureTrailWindow();
                w.ApplyLook("normal", "classic", false);
                var hit = new GestureMatch("Copy");
                foreach (var (x, y) in new[] { (300, 200), (330, 190), (360, 200), (390, 220), (420, 260) })
                    w.Point(x, y, armed: x == 420, hit: x == 420 ? hit : null);
                return w;
            }),
            ("GestureTrailNote", () =>
            {
                var w = new GestureTrailWindow();
                w.ApplyLook("normal", "classic", false);
                foreach (var (x, y) in new[] { (300, 200), (330, 190), (360, 200), (390, 220), (420, 260) })
                    w.Point(x, y);
                w.Note("↑↓", 60000);
                return w;
            }),
            // **五种笔迹样式并排**：这是「用户能挑什么」的那份目录的画出来的样子。
            // 单独给一格是因为——同一条线换个画法，五种摆在一起才比得出高低；
            // 而「比得出高低」这件事，截图是唯一说得清的判据（代码里只有层数与倍数，
            // 好不好看它不知道）。
            // 每种都画两遍：浅底上（描边那一层有没有起作用）与深底上（辉光那一层好不好看）。
            ("GestureTrailStyles", () =>
            {
                var w = new System.Windows.Window
                {
                    Width = 900,
                    Height = 300,
                    Background = System.Windows.Media.Brushes.Black,
                    WindowStartupLocation = System.Windows.WindowStartupLocation.Manual,
                };
                var row = new System.Windows.Controls.StackPanel
                {
                    Orientation = System.Windows.Controls.Orientation.Horizontal,
                };
                foreach (var style in GestureTrailStyles.All)
                {
                    foreach (bool light in new[] { true, false })
                    {
                        var box = new System.Windows.Controls.Border
                        {
                            Width = 88,
                            Height = 132,
                            Margin = new System.Windows.Thickness(2),
                            Background = light
                                ? (System.Windows.Media.Brush)new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(0xF3, 0xEE, 0xE1))
                                : (System.Windows.Media.Brush)new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(0x1C, 0x1E, 0x22)),
                            ClipToBounds = true,
                        };
                        var renderer = new GestureTrailRenderer(
                            style, GestureTrailWidths.Resolve("normal"),
                            new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(0x75, 0x9C, 0xD7)),
                            new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(0xE6, 0xEF, 0xFF)),
                            fade: false);
                        for (int i = 0; i <= 40; i++)
                        {
                            double t = i / 40.0;
                            renderer.Add(new System.Windows.Point(10 + t * 68, 100 - System.Math.Sin(t * System.Math.PI) * 70));
                        }
                        box.Child = renderer.Surface;
                        row.Children.Add(box);
                    }
                }
                w.Content = row;
                return w;
            }),
            // 手势设置那扇窗：灵敏度、笔迹的样子、尾迹淡出、动作名、名单。
            // 它是手势管理器里那颗「手势设置…」按钮打开的那一扇——新界面从不出现在
            // 截图矩阵里，就等于没人见过它长什么样。
            ("GestureSettings", () => new GestureSettingsWindow(RootConfig.Default(), () => { })),






























            // ── 交互态 ──
            // 到这一轮为止，所有截图拍的都是**静止态**：没有选中行、没有焦点、没有悬停。
            // 而配色一换，最先坏掉的恰恰是这些——实测就在这一轮抓到了：主按钮的悬停色
            // 原来借的是「亮一档的黄铜」，那个键改名成警告色之后，鼠标一移上去按钮变成琥珀黄。
            // 悬停/按下拿不到（IsMouseOver 是只读的，没法在离屏窗口上造出来），
            // 但**选中**和**键盘焦点**是能设的，那就把这两样拍下来。
            // 「一列全勾上」是真实用户最常见的状态（谁会把启动项全关掉），
            // 可样例数据是未勾选的，于是**勾选态从来没被截图覆盖过**——
            // 用户在自己的配置里看到那一列强调色方块，而我一次都没见过。
            ("MainWindowChecked", () =>
            {
                var cfg = RootConfig.Default();
                cfg.Settings.Language = Languages.Normalize(System.Globalization.CultureInfo.CurrentUICulture.Name);
                foreach (var r in cfg.Reminders) r.Enabled = true;
                // 设置页的开关也一并打开：勾选态在这里才有文字标签作伴，
                // 和列表里的裸勾选框是两种读法，都得看得见。
                cfg.Settings.StartMinimized = true;
                cfg.Settings.StartupWaitForReady = true;
                return StartupMainSample(cfg);
            }),
            // Capture the lower part of Settings after the form scrolls to the end.
            ("MainWindowSettingsBottom", () =>
            {
                var cfg = RootConfig.Default();
                cfg.Settings.Language = Languages.Normalize(System.Globalization.CultureInfo.CurrentUICulture.Name);
                var w = StartupMainSample(cfg);
                w.Loaded += (_, _) =>
                {
                    w.Tabs.SelectedIndex = w.Tabs.Items.Count - 1;   // 设置是最后一页
                    w.Dispatcher.BeginInvoke(new System.Action(() =>
                    {
                        w.SettingsScroll.UpdateLayout();
                        w.SettingsScroll.ScrollToEnd();
                    }), System.Windows.Threading.DispatcherPriority.Loaded);
                };
                return w;
            }),
                        ("MainWindowPicked", () =>
            {
                var cfg = RootConfig.Default();
                cfg.Settings.Language = Languages.Normalize(System.Globalization.CultureInfo.CurrentUICulture.Name);
                var w = StartupMainSample(cfg);
                // Loaded 而不是构造里：行是 Show 之后才具现的，构造时选不中。
                w.Loaded += (_, _) =>
                {
                    if (w.GridLaunch.Items.Count > 0) w.GridLaunch.SelectedIndex = 0;
                    if (w.GridGroup.Items.Count > 0) w.GridGroup.SelectedIndex = 0;
                    w.GridLaunch.Focus();
                };
                return w;
            }),

            // ── 焦点探针（取证用）：把键盘焦点分别放到 CheckBox / ComboBox / TabItem /
            // ListBoxItem / DataGridCell 上，与不聚焦的同窗口变体做像素差。差不出来＝键盘用户
            // 看不见焦点在哪儿。每个探针都要求焦点**确实落到了**目标上（FocusOrThrow）——
            // 否则「没变化」可能只是没聚焦，这条负证据就不成立。
            ("FocusProbeChk", () =>
            {
                var w = new ActionGesturesWindow(GestureActionSample(), GestureShotHost(new()));
                w.Loaded += (_, _) => FocusOrThrow((System.Windows.Controls.CheckBox)w.FindName("BlockBox"), "CheckBox");
                return w;
            }),
            ("FocusProbeCombo", () =>
            {
                var w = new ActionGesturesWindow(GestureActionSample(), GestureShotHost(new()));
                w.Loaded += (_, _) => FocusOrThrow((System.Windows.Controls.ComboBox)w.FindName("ScenePicker"), "ComboBox");
                return w;
            }),
            ("FocusProbeTab", () =>
            {
                var w = new ActionGesturesWindow(GestureActionSample(), GestureShotHost(new()));
                w.Loaded += (_, _) =>
                {
                    var tabs = (System.Windows.Controls.TabControl)w.FindName("Tabs");
                    if (tabs.SelectedItem is System.Windows.Controls.TabItem item) FocusOrThrow(item, "TabItem");
                };
                return w;
            }),
            ("FocusProbeList", () =>
            {
                var cfg = RootConfig.Default();
                cfg.Settings.Language = Languages.Normalize(System.Globalization.CultureInfo.CurrentUICulture.Name);
                var w = new ActionGesturesWindow(GestureActionSample(), GestureShotHost(cfg));
                w.Loaded += (_, _) =>
                {
                    // 只给焦点、不做选中：选中会让右栏换成该条目的编辑器，窗口高度变了，
                    // 像素差就没法和不聚焦的基线对齐了。
                    if (((System.Windows.Controls.ListBox)w.FindName("RuleList")).ItemContainerGenerator.ContainerFromIndex(0) is System.Windows.Controls.ListBoxItem lbi)
                        FocusOrThrow(lbi, "ListBoxItem");
                };
                return w;
            }),
            ("FocusProbeCell", () =>
            {
                var cfg = RootConfig.Default();
                cfg.Settings.Language = Languages.Normalize(System.Globalization.CultureInfo.CurrentUICulture.Name);
                var w = StartupMainSample(cfg);
                w.Loaded += (_, _) =>
                {
                    w.GridLaunch.Focus();
                    if (w.GridLaunch.Items.Count == 0) return;
                    var row = w.GridLaunch.ItemContainerGenerator.ContainerFromIndex(0) as System.Windows.Controls.DataGridRow;
                    var cell = row == null ? null : w.GridLaunch.Columns[1].GetCellContent(row)?.Parent as System.Windows.Controls.DataGridCell;
                    if (cell != null) FocusOrThrow(cell, "DataGridCell");
                };
                return w;
            }),
            ("ReminderEditor", () => new ReminderEditorWindow(new Reminder())),
            ("ReminderPrivateProgram", () => ReminderPrivateSample(ScenarioTemplates.Instantiate(ScenarioTemplates.All().Single(s => s.Key == "closeProgram")).Reminder)),
            ("ReminderPrivateLaunch", () => ReminderPrivateSample(ScenarioTemplates.Instantiate(ScenarioTemplates.All().Single(s => s.Key == "runCommand")).Reminder)),
            ("ReminderPrivateUrl", () => ReminderPrivateSample(new() { Message = Strings.Get("Scn_OpenSite"), LibraryAction = new() { Snapshot = new() { Name = Strings.Get("Scn_OpenSite"), Content = new UrlOperation { Url = "https://example.com" } }, RequireConfirmation = true } })),
            ("ReminderPrivateScript", () => ReminderPrivateSample(new() { Message = Strings.Get("Script_Title"), LibraryAction = new() { Snapshot = new() { Name = Strings.Get("Script_Title"), Content = new ScriptOperation { Source = ActionScriptWindow.InitialSource } } } })),
            ("ReminderLibrary", () => ReminderLibrarySample()),
            ("ReminderLibraryConfirmation", () => ReminderLibrarySample(confirm: true)),
            // 新增提醒的起手值：一小时后的“仅一次”，周期行显示 OnceRow 而不是 DaysRow。
            ("ReminderEditorNew", () => new ReminderEditorWindow(null)),
            ("ReminderFirstTaskChoices", () =>
            {
                var window = new ReminderEditorWindow(null, actions: new());
                window.ActLibrary.IsChecked = true;
                return window;
            }),
            ("ReminderFirstTaskSteps", () =>
            {
                var window = new ReminderEditorWindow(null, actions: new());
                window.ActLibrary.IsChecked = true;
                window.NewUrlButton.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
                window.SnapshotUrlBox.Text = "https://example.com/";
                window.AppendProgramStep.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
                return window;
            }),
            ("ReminderNewActionChoice", () =>
            {
                var window = new ReminderEditorWindow(null, actions: ActionIconSample());
                window.ActLibrary.IsChecked = true;
                return window;
            }),
            ("ReminderFirstTaskArguments", () =>
            {
                var window = new ReminderEditorWindow(null, actions: new());
                window.ActLibrary.IsChecked = true;
                window.NewProgramButton.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
                window.SnapshotLaunchEditor.TargetBox.Text = "notepad.exe";
                window.SnapshotLaunchEditor.ArgumentsBox.Text = "\"meeting notes.txt\"";
                window.AppendUrlStep.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
                return window;
            }),
            ("ReminderTaskPicker", () =>
            {
                var catalog = ActionIconSample();
                return ActionCombineWindow.ForTask(catalog, catalog.Actions.Take(2).Select(action => action.Id));
            }),
            ("ReminderFirstTaskFileWait", () =>
            {
                var window = new ReminderEditorWindow(null, actions: new());
                window.ActLibrary.IsChecked = true;
                window.NewFileButton.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
                window.SnapshotLaunchEditor.TargetBox.Text = @"Work\Agenda.pdf";
                window.AppendWaitStep.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
                return window;
            }),
            // 展开「高级」的提醒编辑器：催促（HH:mm，…）/循环（HH:mm，…）/每 N 天锚点
            // (yyyy-MM-dd；…) 三条带日期的提示全藏在折叠的 Expander 里，收起态的矩阵从未渲染过它们。
            ("ReminderEditorAdv", () =>
            {
                var w = new ReminderEditorWindow(
                    new Reminder { RecurType = "everyNDays", RepeatMinutes = 10, IntervalMinutes = 30 });
                w.Loaded += (_, _) => w.AdvExp.IsExpanded = true;
                return w;
            }),
            // 「登录时机」这一档只有 Trigger=startup 才出现，而默认 Reminder 是 time——
            // 也就是说那个下拉在此之前一张图都没有。它的三个条目刚从「Before N:00」
            // 改成本地语言的「仅指定小时前」（最长的法语 32 字），没有这一变体就没人知道
            // 它装不装得下。
            ("ReminderEditorLogin", () => new ReminderEditorWindow(
                new Reminder { Trigger = "startup", StartupHourMode = "before", StartupWithinMinutes = 30 })),
            // 静默动作引用与私有快照使用同一个任务编辑器。
            ("ReminderEditorDelayed", () =>
            {
                var sample = ReminderActionSample();
                sample.Reminder.Trigger = "unlock";
                sample.Reminder.DelaySeconds = 10;
                sample.Reminder.RandomDelaySeconds = 5;
                var editor = new ReminderEditorWindow(sample.Reminder, actions: sample.Document);
                editor.SizeChanged += (_, _) => editor.TriggerDelayOptions.BringIntoView();
                return editor;
            }),
            ("ReminderEditorSilent", () => {
                var action = ActionTemplates.BuiltIn("typeLines");
                return new ReminderEditorWindow(new() { Message = action.Name, LibraryAction = new() { ActionId = action.Id } },
                    actions: new() { Actions = [action] });
            }),
            // 「到期日期」勾上的那一态：合并后的「周期 + 时刻」一行、到期框与选择按钮、
            // 以及下面那句说明——这三样在其余任何一档里都是收着的，不新增一就永远没有图。
            // 阿拉伯语与德语的长译文正是压在这一行上（勾选框 + 110 的日期框 + 按钮）。
            // 正文取本地化键而不是写死中文：写死的话德语、阿拉伯语那两张里那一格看着像漏译。
            ("ReminderEditorUntil", () => new ReminderEditorWindow(
                new Reminder { Trigger = "time", Time = "09:00", RecurType = "daily",
                               Days = new(), Message = Strings.Get("Smp_RemWater"), UntilDate = "2026-12-31" })),

            ("BuilderEmpty", () => new ActionProgramWindow(new())),
            ("BuilderFlow", () => new ActionProgramWindow(ActionModules.SearchSelection())),
            ("BuilderAdvanced", () =>
            {
                var editor = new ActionProgramWindow(ActionModules.SearchSelection());
                editor.AdvancedParameters = true;
                return editor;
            }),
            ("StepParameters", () =>
            {
                var editor = new ActionProgramWindow(ActionModules.SearchSelection());
                var dialog = editor.CreateStepParameterEditor();
                dialog.Closed += (_, _) => editor.Close();
                return dialog;
            }),
            ("BuilderCommon", () =>
            {
                var url = ActionModules.Create("sys:openUrl");
                url.Inputs["url"].Value = "https://example.com/";
                var editor = new ActionProgramWindow(new() { Steps = [url, ActionModules.Create("sys:delay")] });
                ((System.Windows.Controls.ComboBox)editor.FindName("ModuleCategories")).SelectedValue = "common";
                return editor;
            }),
            ("ActionEditorBuiltin", () =>
            {
                var definition = new ActionDefinition { Name = Strings.Get("Kind_app"), Content = new BuiltinActionCall { Key = "launch", LiteralLaunchFields = true } };
                return new ActionLibraryWindow(new ActionLibraryDocument { Actions = [definition] }, (_, _) => { }, _ => { }, _ => null, definition.Id);
            }),
            ("ActionEditorWorkflow", () =>
            {
                var library = new ActionLibrary(Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".json"));
                library.Save(new() { Actions = [new() { Name = Strings.Get("Flow_AddSearch"),
                    Content = ActionModules.SearchSelection() }] });
                return new ActionLibraryWindow(library, _ => { }, _ => null);
            }),
            ("ActionHotkeySteps", () => new HotkeyStepsWindow(new() { Content = new OpenFileOperation { Target = @"C:\Work\Notes.txt" } })),
            ("ActionHotkeys", () => new ActionHotkeysWindow(HotkeyActionSample(), _ => null)),
            ("ActionHotkeyPicker", () => new ActionHotkeyPickerWindow("F1+1")),
            ("ActionHotkeysFailed", () => new ActionHotkeysWindow(HotkeyActionSample(), _ => null, () => new Dictionary<ActionHotkeyChord, bool> {
                [ActionHotkeyChord.Parse("Ctrl+Alt+F9")!.Value] = true, [ActionHotkeyChord.Parse("Ctrl+Alt+F8")!.Value] = false })),
            ("ActionHotkeyChoice", () => new ActionHotkeyChoiceWindow(ActionHotkeyRouter.Resolve(HotkeyActionSample(), "notepad").Single().Value)),
            ("ActionEditorMenu", () =>
            {
                var library = new ActionLibrary(Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".json"));
                library.Save(new() { Actions = [MetadataSample(new() { Name = Strings.Get("Flow_AddSearch"), Content = ActionModules.SearchSelection(),
                    MenuDefinition = "//// menu\n[fa:Light_Cog:#1296db]Modes\n  Search|search\n  Home|home" })] });
                return new ActionLibraryWindow(library, _ => { }, _ => null);
            }),
            ("ActionScriptDebugCode", () => ScriptDebugSample(0)),
            ("ActionScriptDebugOptions", () => ScriptDebugSample(0, options: true)),
            ("ActionScriptDebugVariables", () => ScriptDebugSample(1)),
            ("ActionScriptDebugStack", () => ScriptDebugSample(2)),
            ("ActionScriptDebugBlocked", () => ScriptDebugSample(0, true)),
            ("ActionScriptEditor", () =>
            {
                var action = MetadataSample(new() { Name = Strings.Get("Script_Title"), Content = new ScriptOperation { Source = ActionScriptWindow.InitialSource + "\n\n[ActionMenu(\"Tools/Inspect\", Description=\"Inspect the action\", Icon=\"fa:Solid_Circle\")]\nvoid Inspect() { qk.Log(qk.Context.Trigger); }" } });
                var editor = new ActionScriptWindow(action, new() { Actions = [action] });
                editor.Loaded += (_, _) => ((System.Windows.Controls.ComboBox)editor.FindName("EntryPicker")).SelectedIndex = 1;
                return editor;
            }),
            ("ActionScriptEditorSearch", () =>
            {
                var action = MetadataSample(new() { Name = Strings.Get("Script_Title"), Content = new ScriptOperation { Source = ActionScriptWindow.InitialSource + "\n\nstring Preview(string value)\n{\n    return value.Trim();\n}" } });
                var editor = new ActionScriptWindow(action, new() { Actions = [action] });
                editor.Loaded += (_, _) => {
                    System.Windows.Input.ApplicationCommands.Replace.Execute(null, editor);
                    ((System.Windows.Controls.TextBox)editor.FindName("FindBox")).Text = "Trim";
                    ((System.Windows.Controls.TextBox)editor.FindName("ReplacementBox")).Text = "TrimEnd";
                };
                return editor;
            }),
            ("ActionScriptEditorFolded", () =>
            {
                var action = MetadataSample(new() { Name = Strings.Get("Script_Title"), Content = new ScriptOperation { Source = ActionScriptWindow.InitialSource + "\n\nstring Preview(string value)\n{\n    return value.Trim();\n}" } });
                var editor = new ActionScriptWindow(action, new() { Actions = [action] });
                editor.Loaded += (_, _) => {
                    var source = (ICSharpCode.AvalonEdit.TextEditor)editor.FindName("SourceBox");
                    source.TextArea.LeftMargins.OfType<ICSharpCode.AvalonEdit.Folding.FoldingMargin>().Single().FoldingManager.AllFoldings.Last().IsFolded = true;
                };
                return editor;
            }),
            ("ActionScriptEditorCompletion", () =>
            {
                const string source = "void Main()\n{\n    qk.\n}";
                var action = MetadataSample(new() { Name = Strings.Get("Script_Title"), Content = new ScriptOperation { Source = source } });
                var editor = new ActionScriptWindow(action, new() { Actions = [action] });
                editor.Loaded += (_, _) => {
                    ((ICSharpCode.AvalonEdit.TextEditor)editor.FindName("SourceBox")).CaretOffset = source.IndexOf("qk.", StringComparison.Ordinal) + 3;
                    ((System.Windows.Controls.Button)editor.FindName("CompleteButton")).RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
                };
                return editor;
            }),
            ("ActionScriptEditorSignature", () =>
            {
                const string source = "void Main()\n{\n    qk.Log(\"preview\");\n}";
                var action = MetadataSample(new() { Name = Strings.Get("Script_Title"), Content = new ScriptOperation { Source = source } });
                var editor = new ActionScriptWindow(action, new() { Actions = [action] });
                editor.Loaded += (_, _) => {
                    ((ICSharpCode.AvalonEdit.TextEditor)editor.FindName("SourceBox")).CaretOffset = source.IndexOf("Log(", StringComparison.Ordinal) + 4;
                    ((System.Windows.Input.RoutedCommand)editor.InputBindings.OfType<System.Windows.Input.KeyBinding>().Single(binding => binding.Key == System.Windows.Input.Key.Space && binding.Modifiers == (System.Windows.Input.ModifierKeys.Control | System.Windows.Input.ModifierKeys.Shift)).Command).Execute(null, editor);
                };
                return editor;
            }),
            ("ActionScriptEditorNotes", () =>
            {
                var action = MetadataSample(new() { Name = Strings.Get("Script_Title"), Content = new ScriptOperation { Source = ActionScriptWindow.InitialSource } });
                var editor = new ActionScriptWindow(action, new() { Actions = [action] });
                editor.Loaded += (_, _) => ((System.Windows.Controls.TabControl)editor.FindName("Tabs")).SelectedIndex = 3;
                return editor;
            }),
            ("ActionScriptParameters", () => new ActionScriptParametersWindow(new(ActionScriptCompiler.Analyze(
                "void Main([ActionParameter(\"Text\", MultiLine=true)] string text, [ActionParameter(\"Mode\", Options=\"Upper|upper\\nLower|lower\")] string mode=\"upper\", int? count=null, bool enabled=true, string[] names=null, DateTimeOffset when=default, TimeSpan duration=default) {}"), null))),
            ("ActionLaunchProgram", () => LaunchActionEditor(new StartProgramOperation { Target = @"C:\Program Files\Example\tool.exe", Arguments = "\"a b\" --preview", WorkingDirectory = @"C:\Example\work" })),
            ("ActionLaunchFile", () => LaunchActionEditor(new OpenFileOperation { Target = @"C:\Example\report.txt" })),
            ("ActionLaunchFolder", () => LaunchActionEditor(new OpenFolderOperation { Target = @"C:\Example\work" })),
            ("ActionInputScript", () => {
                var step = ActionModules.Create(ActionInputScript.Key); step.Inputs["data"].Value = "// input sequence\ninput:hello world, 中文🙂\ndelay:200\nhotkey:Ctrl+A";
                var window = new ActionProgramWindow(new() { Steps = [step] });
                window.Loaded += (_, _) => ((System.Windows.Controls.TreeViewItem)((System.Windows.Controls.TreeView)window.FindName("StepTree")).Items[0]).IsSelected = true;
                return window;
            }),
            ("ActionOutputPaste", () => OutputTextEditor("paste")),
            ("ActionOutputInput", () => OutputTextEditor("input")),
            ("ActionSendKeys", SendKeysEditor),
            ("ActionKeyInput", () => KeyInputEditor(false)),
            ("ActionKeyInputList", () => KeyInputEditor(true)),
            ("ActionKeyOperationState", () => KeyOperationEditor("get_key_state")),
            ("ActionKeyOperationDown", () => KeyOperationEditor("key_down")),
            ("ActionKeyOperationVirtual", () => KeyOperationEditor("key_keydown_v1")),
            ("ActionMouseRead", () => MouseEditor("getMouseCurrentPosition")),
            ("ActionMouseMove", () => MouseEditor("moveToXy")),
            ("ActionMouseButton", () => MouseEditor("up")),
            ("ActionMouseScroll", () => MouseEditor("scroll")),
            ("ActionMouseWindow", () => MouseEditor("moveToWinXy")),
            ("ActionMouseModifier", () => MouseEditor("ctrlUp")),
            ("AppointmentSnapshotLaunch", () => {
                var source = new ActionDefinition { Name = Strings.Get("Kind_app"), Content = new StartProgramOperation { Target = @"C:\Example\tool.exe", Arguments = "--preview" } };
                var document = new ActionLibraryDocument { Actions = [source] };
                var task = ActionAppointment.Prepare(new(source, "", DateTime.Now.AddHours(1), true), document, DateTime.Now);
                var editor = new ReminderEditorWindow(task, actions: document);
                editor.Loaded += (_, _) => ((ActionLaunchEditor)editor.FindName("SnapshotLaunchEditor")).DirectoryBox.BringIntoView();
                return editor;
            }),
            ("ActionStartup", () => new ActionStartupWindow(StartupActionSample(), directAction: new()
            {
                Name = "explorer.exe", Content = new StartProgramOperation { Target = @"C:\Windows\explorer.exe" },
            })),
            ("ActionStartupConditions", () =>
            {
                var document = StartupActionSample();
                var entry = document.StartupTriggers[0];
                entry.TimeRule = new() { Days = [1, 3, 5], After = new(9, 0), Before = new(10, 0) };
                var editor = new ActionStartupWindow(document, entry.Id);
                editor.SizeChanged += (_, _) => editor.BeforeBox.BringIntoView();
                return editor;
            }),
            ("ActionPanel", () => PanelActionEditor(0, editing: false)),
            ("ActionPanelEditing", () => PanelActionEditor(0)),
            ("ActionPanelScenes", () => PanelActionEditor(1)),
            ("ActionPanelPreferences", () =>
            {
                var settings = RootConfig.Default().Settings;
                var window = new ActionPanelWindow(ActionIconSample(), look: PanelLook.FromSettings(settings),
                    panelSettings: settings, savePanelSettings: () => { });
                window.PreferencesTab.IsSelected = true;
                return window;
            }),
            ("ActionGestures", () =>
            {
                var editor = new ActionGesturesWindow(GestureActionSample());
                editor.Loaded += (_, _) => ((System.Windows.Controls.ListBox)editor.FindName("RuleList")).SelectedIndex = 1;
                return editor;
            }),
            ("ActionProgram", () => new ActionProgramWindow(ActionModules.SearchSelection())),
            ("TableVariables", () => {
                var window=new ActionProgramWindow(new(){Variables=[new(){Name="table",Type=ActionValueType.Table,TableColumns=[new(){Name="name"}]}]});
                window.Loaded+=(_,_)=>{((System.Windows.Controls.TabControl)window.FindName("ProgramTabs")).SelectedIndex=1;((System.Windows.Controls.DataGrid)window.FindName("VariablesGrid")).SelectedIndex=0;};return window;
            }),
            ("ActionStateVariables", () => {
                var window = new ActionProgramWindow(new() { Variables = [
                    new() { Name = "counter", Type = ActionValueType.Integer, DefaultValue = "5", IsState = true },
                    new() { Name = "settings", Type = ActionValueType.Dictionary, DefaultValue = "json:{\"enabled\":true}", IsState = true },
                    new() { Name = "temporary", Type = ActionValueType.Text } ] });
                window.Loaded += (_, _) => ((System.Windows.Controls.TabControl)window.FindName("ProgramTabs")).SelectedIndex = 1;
                return window;
            }),
            ("ActionSpecifiedVariables", () => SpecifiedVariableEditor(false)),
            ("ActionSpecifiedMissing", () => SpecifiedVariableEditor(true)),
            ("ActionExpressionHint", () => {
                var window = new ActionProgramWindow(new() { Variables = [new() { Name = "token", Type = ActionValueType.Any, CSharpType = "Newtonsoft.Json.Linq.JToken" }, new() { Name = "text", Type = ActionValueType.Text }] });
                window.Loaded += (_, _) => { ((System.Windows.Controls.TabControl)window.FindName("ProgramTabs")).SelectedIndex = 1; ((System.Windows.Controls.DataGrid)window.FindName("VariablesGrid")).SelectedIndex = 0; };
                return window;
            }),
            ("ActionExpressionHintInput", () => {
                var dialog = new BrandDialog(Strings.Get("Flow_CSharpType"), Strings.Get("Flow_CSharpTypeHintPrompt"), true, ToastLevel.Info);
                dialog.YesBtn.Content = Strings.Get("Ed_Ok"); dialog.NoBtn.Content = Strings.Get("Ed_Cancel"); dialog.AnswerBox.Visibility = Visibility.Visible;
                dialog.AnswerBox.Text = "Newtonsoft.Json.Linq.JToken"; dialog.AnswerBox.FlowDirection = System.Windows.FlowDirection.LeftToRight; return dialog;
            }),
            ("ActionExpressionMembers", () => ExpressionCandidates(false)),
            ("ActionExpressionVariables", () => ExpressionCandidates(true)),
            ("ActionVariableText", () => new ActionVariableWindow(new() { Name = "selectedText", DefaultValue = "hello" })),
            ("ActionVariableSpecified", () => new ActionVariableWindow(new() { Name = "counter", Type = ActionValueType.Specified, CSharpType = "int", DefaultValue = "$= 5", IsInput = true, IsOutput = true }, true)),
            ("ActionVariableAny", () => new ActionVariableWindow(new() { Name = "token", Type = ActionValueType.Any, CSharpType = "Newtonsoft.Json.Linq.JToken" })),
            ("ActionVariableTable", () => new ActionVariableWindow(new() { Name = "table", Type = ActionValueType.Table, TableColumns = [new() { Name = "id", Type = ActionValueType.Integer }, new() { Name = "name" }] })),
            ("ActionVariableReadonly", () => new ActionVariableWindow(new() { Name = "token", Type = ActionValueType.Any, CSharpType = "Newtonsoft.Json.Linq.JToken" }, true, true)),
            ("ActionVariableColumnsReadonly", () => new ActionTableColumnsWindow([new() { Name = "id", Type = ActionValueType.Integer }, new() { Name = "name" }], true)),
            ("ActionVariableLong", () => new ActionVariableWindow(new() { Name = "longDefault", Type = ActionValueType.Specified, CSharpType = "List<string>", DefaultValue = "$= new List<string> {\n" + string.Join(",\n", Enumerable.Repeat("    \"a long value for scrolling\"", 40)) + "\n}" }, true)),
            ("ActionVariableProgram", () => new ActionProgramWindow(ActionModules.SearchSelection())),
            ("ActionSpecifiedInput", () => {
                var dialog = new BrandDialog(Strings.Get("Flow_CSharpType"), Strings.Get("Flow_CSharpTypePrompt"), true, ToastLevel.Info);
                dialog.YesBtn.Content = Strings.Get("Ed_Ok"); dialog.NoBtn.Content = Strings.Get("Ed_Cancel");
                dialog.AnswerBox.Text = "System.Collections.Generic.Dictionary<string, List<int>>";
                dialog.AnswerBox.FlowDirection = System.Windows.FlowDirection.LeftToRight; dialog.AnswerBox.Visibility = Visibility.Visible;
                return dialog;
            }),
            ("TableColumns", () => new ActionTableColumnsWindow([
                new(){Name="id",Type=ActionValueType.Integer,Unique=true,AutoIncrement=true,AllowNull=false},
                new(){Name="name",Caption="Display name",MaxLength=100},
                new(){Name="price",Type=ActionValueType.Number},new(){Name="total",Type=ActionValueType.Number,Expression="price * 2"},
                new(){Name="active",Type=ActionValueType.Boolean},new(){Name="date",Type=ActionValueType.DateTime}
            ])),
            ("ActionProgramSelectedHtml", () => SelectedTextEditor(false)),
            ("ActionProgramSelectedUia", () => SelectedTextEditor(true)),
            ("ActionProgramFilesGet", () => SelectedFilesEditor(false)),
            ("ActionProgramFilesSet", () => SelectedFilesEditor(true)),
            ("ActionProgramExplorerGet", () => ExplorerPathEditor(false)),
            ("ActionProgramExplorerSet", () => ExplorerPathEditor(true)),
            ("ActionMessageStandard", () => MessageBoxSample(false)),
            ("ActionMessageCustom", () => MessageBoxSample(true)),
            ("ActionMessageLong", () => MessageBoxSample(true, true)),
            ("ActionProgramMessageStandard", () => MessageBoxEditor(false)),
            ("ActionProgramMessageCustom", () => MessageBoxEditor(true)),
            ("UserInputText", () => UserInputSample("text")),
            ("UserInputMultiline", () => UserInputSample("multiline")),
            ("UserInputNumber", () => UserInputSample("number")),
            ("UserInputDate", () => UserInputSample("date_time")),
            ("UserInputLong", () => UserInputSample("multiline", true)),
            ("UserInputRequired", () => UserInputSample("text", false, true)),
            ("UserInputTools", () => UserInputToolsSample()),
            ("ActionToolId", () => ActionToolSample("SelectActionId")),
            ("ActionToolName", () => ActionToolSample("SelectActionName")),
            ("BrowserUrlEditor", () => {
                var step=ActionModules.Create(ActionBrowserUrl.Key);step.Outputs=new(){["isSuccess"]="ok",["output"]="url"};
                var window=new ActionProgramWindow(new(){Variables=[new(){Name="ok",Type=ActionValueType.Boolean},new(){Name="url"}],Steps=[step]});
                window.Loaded+=(_,_)=>((System.Windows.Controls.TreeViewItem)((System.Windows.Controls.TreeView)window.FindName("StepTree")).Items[0]).IsSelected=true;
                return window;
            }),
            ("AudioListEditor", () => AudioEditorSample("GetOutputDeviceList")),
            ("MonitorListEditor", () => MonitorEditorSample("listMonitors", "all")),
            ("ProcessCheckEditor", () => ProcessEditorSample(false)),
            ("ProcessActiveEditor", () => ProcessEditorSample(true)),
            ("ProcessRunEditor", () => RunEditorSample()),
            ("ProcessRunPasswordEditor", () => RunEditorSample(password: true)),
            ("SystemOperationEditor", () => SystemEditorSample()),
            ("SystemOperationConfirmation", () => ActionSystemConfirmation.Create("shutdown")),
            ("SmartOpenEditor", () => SmartOpenEditorSample()),
            ("MonitorTargetEditor", () => MonitorEditorSample("getMonitor", "specified")),
            ("MonitorBrightnessEditor", () => MonitorEditorSample("set", "specified")),
            ("MonitorOsdSingle", () => MonitorOsdSample(false)),
            ("MonitorOsdMultiple", () => MonitorOsdSample(true)),
            ("SoundLocalEditor", () => SoundEditorSample("LOCAL")),
            ("SoundFileEditor", () => SoundEditorSample("EXTERN")),
            ("SoundSpeechEditor", () => SoundEditorSample("TTS")),
            ("AudioDeviceEditor", () => AudioEditorSample("GetInputDefaultDevice")),
            ("AudioMuteEditor", () => AudioEditorSample("SetDeviceMute")),
            ("AudioVolumeEditor", () => AudioEditorSample("SetDeviceVolume")),
            ("ActionSiteMapEditor", () => {
                var step=ActionModules.Create(ActionSiteMap.Key);step.Inputs["url"].Value="https://example.com/posts/topic.html";step.Outputs=new(){["isSuccess"]="ok",["path"]="path"};
                var window=new ActionProgramWindow(new(){Variables=[new(){Name="ok",Type=ActionValueType.Boolean},new(){Name="path"}],Steps=[step]},new(EditSiteMap:_=>{}));
                window.Loaded+=(_,_)=>((System.Windows.Controls.TreeViewItem)((System.Windows.Controls.TreeView)window.FindName("StepTree")).Items[0]).IsSelected=true;
                return window;
            }),
            ("UserSelectSingle", () => UserSelectSample("single")),
            ("UserSelectMulti", () => UserSelectSample("multi")),
            ("UserSelectFiltered", () => UserSelectSample("multi", filtered:true)),
            ("UserSelectLong", () => UserSelectSample("multi", longContent:true)),
            ("UserSelectNoFocus", () => UserSelectSample("single", noKeyboard:true)),
            ("UserSelectEditor", () => {
                var step=ActionModules.Create(ActionSelect.Key);step.Inputs["items"].Value="Alpha|a\nBeta|b";
                var window=new ActionProgramWindow(new(){Steps=[step]});
                window.Loaded+=(_,_)=>((System.Windows.Controls.TreeViewItem)((System.Windows.Controls.TreeView)window.FindName("StepTree")).Items[0]).IsSelected=true;
                return window;
            }),
            ("ActionNotifyInfo", () => NotificationSample("Info")),
            ("ActionNotifyError", () => NotificationSample("Error")),
            ("ActionNotifyCompact", () => NotificationSample("Success", compact: true)),
            ("ActionNotifyButtons", () => NotificationSample("Warning", buttons: true)),
            ("ActionNotifyReplay", () => new ActionNotificationWindow(new("Success", Strings.Get("Flow_NotifyDefaultsTip"), Strings.Get("Flow_Notify"), "TopRight", 0, -1,
                true, "count:sample", ActionNotification.Click("", Strings.Get("Flow_NotifyDefaultsTip"))), _ => { }, 0, new DateTime(2026,11,12,9,42,0), 3)),
            ("ActionNotifyEditor", () => new ActionProgramWindow(new ActionProgram { Steps = [ActionModules.Create(ActionNotification.Key)] })),
            ("MainWindowActionNotify", () => {
                var config = RootConfig.Default();
                config.Settings.Language = Languages.Normalize(System.Globalization.CultureInfo.CurrentUICulture.Name);
                var window = StartupMainSample(config); window.AllowClose = true;
                void RevealNotificationDuration() => ((System.Windows.Controls.TextBox)window.FindName("NotifyDurationBox")).BringIntoView();
                window.SizeChanged += (_, _) => RevealNotificationDuration();
                window.Loaded += (_, _) => {
                    window.Tabs.SelectedIndex = window.Tabs.Items.Count - 1;
                    window.Dispatcher.BeginInvoke(RevealNotificationDuration, System.Windows.Threading.DispatcherPriority.Loaded);
                };
                return window;
            }),
            ("ActionProgramInputText", () => UserInputEditor("text")),
            ("ActionProgramInputMultiline", () => UserInputEditor("multiline")),
            ("ActionProgramInputNumber", () => UserInputEditor("number")),
            ("ActionProgramInputDate", () => UserInputEditor("date_time")),
            ("ActionStepGroup", () => new ActionProgramWindow(StepGroupSample())),
            ("ActionStepGroupParallel", () => new ActionProgramWindow(StepGroupSample(true))),
            ("ActionStepGroupWaitAny", () => new ActionProgramWindow(StepGroupSample(true, true))),
            ("ActionStepGroupWaitAnyCancel", () => new ActionProgramWindow(StepGroupSample(true, true, true))),
            ("ActionTrace", () => TraceSample(false)),
            ("ActionTraceValues", () => TraceSample(true)),
            ("ActionTraceCall", CallTraceSample),
            ("ActionTraceScript", () =>
            {
                var action = new ActionDefinition { Name = "Main", Content = new ScriptOperation { Source = "object Main()\n{\n return (new int[0])[1];\n}" } };
                var result = new ActionRuntime().Run(action, new() { OpenUrl = _ => { } });
                return new ActionTraceWindow(action.Name, result.Trace!);
            }),
            ("ActionDebugIdle", () => DebugSample(false)),
            ("ActionDebugPaused", () => DebugSample(true)),
            ("ActionDebugParallel", () => DebugSample(true, true)),
            ("ActionEachSerial", () => new ActionProgramWindow(EachSample("0"))),
            ("ActionEachParallel", () => new ActionProgramWindow(EachSample("1", true))),
            ("ActionEachWaitAny", () => new ActionProgramWindow(EachSample("1", true, true))),
            ("ActionEachProgress", () => new ActionWaitWindowView(EachProgressOptions(Strings.Get("Flow_EachProgressTitle")), () => false, () => { }, placeWindow: false)),
            ("ActionAppointment", () =>
            {
                var sample = AppointmentActionSample();
                var editor = new ActionProgramWindow((ActionProgram)sample.Caller.Content, new(sample.Document, sample.Caller.Id));
                editor.Loaded += (_, _) => ((System.Windows.Controls.TreeViewItem)((System.Windows.Controls.TreeView)editor.FindName("StepTree")).Items[0]).IsSelected = true;
                return editor;
            }),
            ("ActionAppointmentTiming", () =>
            {
                var sample = AppointmentActionSample();
                var step = ((ActionProgram)sample.Caller.Content).Steps[0]; step.Inputs["mode"].Value = "at";
                step.Inputs["at"].Value = DateTime.Now.AddHours(1).ToString("yyyy-MM-dd HH:mm:ss");
                var editor = new ActionProgramWindow((ActionProgram)sample.Caller.Content, new(sample.Document, sample.Caller.Id));
                void Reveal() => ((System.Windows.Controls.StackPanel)editor.FindName("ParameterPanel")).Children
                    .OfType<System.Windows.Controls.TextBox>().FirstOrDefault(box => Equals(box.Tag, "freezeDefinition"))?.BringIntoView();
                editor.Loaded += (_, _) => { ((System.Windows.Controls.TreeViewItem)((System.Windows.Controls.TreeView)editor.FindName("StepTree")).Items[0]).IsSelected = true; Reveal(); };
                editor.SizeChanged += (_, _) => Reveal();
                return editor;
            }),
            ("AppointmentSnapshot", () =>
            {
                var sample = ReminderActionSample();
                var task = ActionAppointment.Prepare(new(sample.Document.Actions[0], "a&b", DateTime.Now.AddHours(1), true), sample.Document, DateTime.Now);
                var editor = new ReminderEditorWindow(task, actions: sample.Document);
                editor.SizeChanged += (_, _) => ((FrameworkElement)editor.FindName("LibraryActionRow")).BringIntoView();
                return editor;
            }),
            ("AppointmentSnapshotUrl", () =>
            {
                var source = new ActionDefinition { Name = Strings.Get("Ed_Url"), Content = new UrlOperation { Url = "https://example.com" } };
                var document = new ActionLibraryDocument { Actions = [source] };
                var task = ActionAppointment.Prepare(new(source, "", DateTime.Now.AddHours(1), true), document, DateTime.Now);
                var editor = new ReminderEditorWindow(task, actions: document);
                editor.SizeChanged += (_, _) => ((FrameworkElement)editor.FindName("SnapshotEditor")).BringIntoView();
                return editor;
            }),
            ("ActionScheduledSteps", () =>
            {
                var sample = InlineAppointmentSample();
                var editor = new ActionProgramWindow((ActionProgram)sample.Action.Content);
                editor.Loaded += (_, _) => ((System.Windows.Controls.TreeViewItem)((System.Windows.Controls.TreeView)editor.FindName("StepTree")).Items[1]).IsSelected = true;
                return editor;
            }),
            ("ActionAppointmentRule", () =>
            {
                var sample = AppointmentActionSample(); var step = ((ActionProgram)sample.Caller.Content).Steps[0];
                step.Inputs["mode"].Value = "rule"; step.Timing = new() { RecurType = "monthly", MonthlyDay = 31, Time = "10:30", IntervalMinutes = 20 };
                var editor = new ActionProgramWindow((ActionProgram)sample.Caller.Content, new(sample.Document, sample.Caller.Id));
                editor.Loaded += (_, _) => ((System.Windows.Controls.TreeViewItem)((System.Windows.Controls.TreeView)editor.FindName("StepTree")).Items[0]).IsSelected = true;
                return editor;
            }),
            ("ActionTimingOnly", () => ActionAppointmentTimingEditor.Create(new() { RecurType = "monthly", MonthlyDay = 31, Time = "10:30", IntervalMinutes = 20 }, true)),
            ("ActionTimingEvent", () => ActionAppointmentTimingEditor.Create(new() { Trigger = "lowBattery", BatteryPercent = 30, Days = [1, 2, 3, 4, 5] }, false)),
            ("ActionTextRegex", () => TextModuleEditor(0, "2", "match5")),
            ("ActionTextReplace", () => TextModuleEditor(2, "1", "batchReplaceData")),
            ("ActionTextSplit", () => TextModuleEditor(3, "1", "multiSeparator")),
            ("ActionStringEncoding", () => StringProcessEditor(0, "srcEncoding")),
            ("ActionStringSubstring", () => StringProcessEditor(1, "length")),
            ("ActionStringPadding", () => StringProcessEditor(2, "paddingChar")),
            ("ActionTypedCounter", () => TypedTextEditor(0, "cnChar")),
            ("ActionTypedFormat", () => TypedTextEditor(1, "p4")),
            ("ActionComputeNormal", () => ComputeModuleEditor(false)),
            ("ActionComputeEnhanced", () => ComputeModuleEditor(true)),
            ("ActionStateRead", () => StateStorageEditor("readGlobalState")),
            ("ActionStateWrite", () => StateStorageEditor("saveActionState")),
            ("ActionStateBadge", () => StateStorageEditor("UpdateActionBadge")),
            ("ActionStateOverlay", () => StateStorageEditor("UpdateOverlyIcon")),
            ("ActionStateMenu", () => StateStorageEditor("UpdateContextMenu")),
            ("ActionData", () => ActionDataSample(false, false)),
            ("ActionDataEmpty", () => ActionDataSample(true, false)),
            ("ActionDataLong", () => ActionDataSample(false, true)),
            ("ActionJsonPaths", () => JsonModuleEditor("p4")),
            ("ActionJsonOutputs", () => JsonModuleEditor("rootToken")),
            ("ActionDictionarySet", () => DictionaryEditor(0, "ignoreCase")),
            ("ActionDictionaryQuery", () => DictionaryEditor(1, "value")),
            ("ActionAssignInput", () => AssignmentEditor(0, "input")),
            ("ActionAssignOutputs", () => AssignmentEditor(2, "output")),
            ("ActionWaitWindow", () => new ActionWaitWindowView(new(
                new(Strings.Get("Flow_WaitWindow"), string.Join("\n", Enumerable.Repeat(LongestOf("Flow_"), 12)), "[fa:Solid_Heart:#99AAFF]" + Strings.Get("Ed_Ok"), "-10/100",
                    "[fa:Brands_Github:#AABBCC]" + Strings.Get("Ed_Cancel") + "|cancel\n[fa:Light_Pen:#99AAFF]" + Strings.Get("Flow_WaitStopClose") + "|edit"),
                "BottomRight", 16, 12, false, 0, "NotActivatable", "# Help"), () => false, () => { }, placeWindow: false)),
            ("ActionWaitShow", () => WaitEditor("show", "help")),
            ("ActionWaitCheck", () => WaitEditor("check", "selectedOperation")),
            ("ActionClipboardWait", () => WaitEditor("clipboard", "isSuccess")),
            ("ActionClipboardWriteHtml", () => ClipboardWriteEditor("html", "text")),
            ("ActionClipboardWriteImage", () => ClipboardWriteEditor("image", "fastMode")),
            ("ActionClipboardWriteAuto", () => ClipboardWriteEditor("auto", "input")),
            ("ActionClipboardWriteHistory", () => ClipboardWriteEditor("clearHistory", "stopIfFail")),
            ("ActionClipboardImageInputs", () => ClipboardImageEditor("stopIfFail")),
            ("ActionClipboardImageOutputs", () => ClipboardImageEditor("elapsedMs")),
            ("ActionKeyboardInputs", () => KeyboardEditor(false, "waitingKeys")),
            ("ActionKeyboardOutputs", () => KeyboardEditor(false, "holdTimeMs")),
            ("ActionKeyboardAllUp", () => KeyboardEditor(true, "operation")),
            ("ActionWindowQuery", () => NativeWindowEditor("query", "titleContains", input: true)),
            ("ActionWindowHandle", () => NativeWindowEditor("handle", "hWnd", input: true)),
            ("ActionWindowOutputs", () => NativeWindowEditor("query", "message")),
            ("ActionWindowEdgeInput", () => WindowOperationEditor("edgeAutoHide", "edgeAutoHideDelayMs")),
            ("ActionWindowEdgeOutput", () => WindowOperationEditor("edgeAutoHide", "isEdgeAutoHideEnabled")),
            ("ActionWindowSimilarClose", () => WindowOperationEditor("closeSimilar", "permissionDeniedCount")),
            ("ActionWindowSimilarSwitch", () => WindowOperationEditor("switchSimilar", "switchSimilarDirection")),
            ("ActionWindowOperationMove", () => WindowOperationEditor("move_ex", "area")),
            ("ActionWindowOperationAlpha", () => WindowOperationEditor("set_trans", "alpha")),
            ("ActionWindowOperationTop", () => WindowOperationEditor("toggleTopMost", "isTopmost")),
            ("ActionWindowInfoFind", () => WindowInformationEditor("findWindow", "procIdOrName", input: true)),
            ("ActionWindowInfoSingle", () => WindowInformationEditor("fromHwnd", "borderColor")),
            ("ActionWindowInfoChildren", () => WindowInformationEditor("child_windows", "childWindowDetails")),
            ("ActionWindowPicker", () => new ActionWindowPicker(() => false)),
            ("ActionKeyboardPrompt", () => new ActionKeyboardPrompt(new("waitKeyDown", new HashSet<int>(), 0, 0, true, false, false,
                string.Join("\n", Enumerable.Repeat(Strings.Get("Flow_KeyHint"), 12)), "Segoe UI, Arial", "TopCenter", true), place: false)),
            ("ActionClipboardCustom", () => ClipboardEditor("Custom", "encoding")),
            ("ActionClipboardHtml", () => ClipboardEditor("Html", "elapsedMs")),
            ("AppointmentCapturedInputs", () =>
            {
                var sample = InlineAppointmentSample(); var program = (ActionProgram)sample.Action.Content;
                var request = ActionAppointment.Steps(program, [], sample.Block,
                    new Dictionary<string, object> { ["selectedText"] = "a&b", ["encodedText"] = "a%26b", ["selected"] = true },
                    ["selectedText", "encodedText", "selected"], "", DateTime.Now.AddHours(1));
                var task = ActionAppointment.Prepare(request, new(), DateTime.Now);
                var editor = new ReminderEditorWindow(task, actions: new());
                editor.SizeChanged += (_, _) => ((FrameworkElement)editor.FindName("CapturedInputsRow")).BringIntoView();
                return editor;
            }),
            ("ActionParameterSelection", () =>
            {
                var program = ActionModules.SearchSelection(); program.Steps[0].Inputs["useActionParam"].Value = "true";
                var editor = new ActionProgramWindow(program);
                editor.Loaded += (_, _) => ((System.Windows.Controls.TreeViewItem)((System.Windows.Controls.TreeView)editor.FindName("StepTree")).Items[0]).IsSelected = true;
                return editor;
            }),
            ("ActionProgramCall", () => new ActionProgramWindow(SubprogramSample())),
            ("ActionProgramPublic", () =>
            {
                var document = PublicSubprogramSample();
                return new ActionProgramWindow((ActionProgram)document.Actions[0].Content, new(document, document.Actions[0].Id));
            }),
            ("PublicSubprograms", () => new PublicSubprogramsWindow(PublicSubprogramSample())),
            ("PublicSubprogramsImpact", () =>
            {
                var editor = new PublicSubprogramsWindow(PublicSubprogramSample());
                editor.Document.PublicSubprograms[0].Variables.First(v => v.IsInput).DefaultValue = "4";
                editor.RefreshInterfaceChanges();
                return editor;
            }),
            ("ActionReferences", () =>
            {
                var document = PublicSubprogramSample(); var shared = document.PublicSubprograms[0];
                return new ActionReferencesWindow(shared.Name, new ActionReferenceIndex(document).ForSubprogram(shared.Id, ActionSubprogramScope.Public), blocked: true);
            }),
            ("PublicSubprogramCallRepair", () =>
            {
                var document = PublicSubprogramSample();
                var shared = document.PublicSubprograms[0];
                shared.Variables.First(v => v.IsInput).Name = "amount";
                var references = new ActionReferenceIndex(document).ForSubprogram(shared.Id, ActionSubprogramScope.Public);
                return new ActionReferencesWindow(shared.Name, () => references, null, callRepairs: new(document));
            }),
            ("ActionReferencesSettings", () =>
            {
                var source = ActionTemplates.BuiltIn("search");
                var program = (ActionProgram)source.Content;
                var variable = program.Variables.First(v => !string.IsNullOrEmpty(v.SettingLabel));
                var key = "custom." + Guid.NewGuid().ToString("N");
                ActionTemplateCall Link() => new() { Key = key, Parameters = new() { [variable.BindingKey] = variable.DefaultValue } };
                var doc = new ActionLibraryDocument { Templates = [new() { Key = key, Definition = source }],
                    HotkeyTriggers = [new() { Hotkey = "Ctrl+Alt+F9", Snapshot = new() { Name = source.Name, Content = Link() } }],
                    PanelLocations = [new() { Label = source.Name, Template = Link() }] };
                var after = new ActionDefinition { Name = source.Name, Content = new ActionProgram() };
                return new ActionReferencesWindow(source.Name, () => ActionTemplates.RemovedSettingReferences(key, source, after, doc, []),
                    new ActionReferenceEditors(() => doc, edited => doc = edited, () => [], _ => null, staged: true), settings: true);
            }),
            ("ActionProgramRunAction", () =>
            {
                var document = ActionCallSample();
                return new ActionProgramWindow((ActionProgram)document.Actions[0].Content, new(document, document.Actions[0].Id));
            }),
            ("ActionProgramMenu", () =>
            {
                var document = ActionCallSample(); var program = (ActionProgram)document.Actions[0].Content;
                program.Steps[0].Inputs["type"].Value = "ShowActionContextMenu";
                program.Steps[0].Inputs["onlyCustomMenu"].Value = "$= true";
                return new ActionProgramWindow(program, new(document, document.Actions[0].Id));
            }),
            ("ActionSubprogram", () =>
            {
                var program = SubprogramSample();
                var sub = program.Subprograms.Single();
                return new ActionProgramWindow(new() { Variables = sub.Variables, Steps = sub.Steps },
                    new(SubprogramId: sub.Id, Scope: ActionSubprogramScope.Local, LocalDefinitions: program.Subprograms));
            }),
            ("ActionProgramLoop", () =>
            {
                var program = ActionModules.SearchSelection();
                var repeat = ActionModules.Create("sys:repeat");
                repeat.Inputs["count"].Value = "3";
                repeat.Then.AddRange(program.Steps);
                program.Steps = [repeat];
                return new ActionProgramWindow(program);
            }),



            // 「定时」那一行里那一条**是场景模板带进来**的那一档：它走 Seed 那条路
            // （还没落库、也没有原 id 可认），而不是 GetBound（盘上已有的那些）。
            ("ScenarioActionReminder", () => new ReminderEditorWindow(ScenarioTemplates.Instantiate(ScenarioTemplates.All().First(s => s.Key == "runCommand")).Reminder)),
            // 站点映射表：一条真站点（含端口的域名、两条改写规则）。空表只拍得到空态提示，
            // 而这一扇窗真正难排版的是右栏——四个字段加一张规则表，德语俄语下一列有多高。
            ("SiteMapEditor", () => new Views.SiteMapEditorWindow(new List<SiteEntry>
            {
                new SiteEntry
                {
                    Name = "LearnData",
                    Hosts = new() { "newzone.top", "www.newzone.top", "localhost:8080" },
                    SourceRoot = @"D:\Backup\Projects\LearnData\src",
                    IndexFile = "README.md",
                    PathRules = new()
                    {
                        new SitePathRule { Match = "^posts/", Replace = "_posts/" },
                        // 停用一条才拍得到那个复选框的两种状态——空表与「全勾着」都只有一种。
                        new SitePathRule { Match = "^blog\\.html$", Replace = "blog.md", Enabled = false },
                    },
                },
            })),
            ("TemplateManager", () => new Views.TemplateManagerWindow(new() {
                Templates = [new() { Key = "siteSource", Definition = ActionTemplates.BuiltIn("siteSource") }] })),
            ("TemplateManagerPersonal", () =>
            {
                var preset = new ActionTemplateOverride { Key = "custom." + Guid.NewGuid().ToString("N"),
                    Definition = new() { Name = Strings.Get("Ed_WorkDir"), Content = new BuiltinActionCall { Key = "launch", LiteralLaunchFields = true } } };
                var editor = new TemplateManagerWindow(new() { Templates = [preset] }, preset.Key);
                editor.PersonalOnly.IsChecked = true;
                return editor;
            }),
            ("KeyboardAssistant", () => new Views.KeyboardAssistantWindow(new(), _ => true)),
            ("KeyboardAssistantLegacy", () => new Views.KeyboardAssistantWindow(new() { CapsLayer = true, WeChatShortcut = true }, _ => true, legacy: true)),
            ("ActionTemplateEditor", () => new Views.ActionTemplateEditorWindow(MetadataSample(ActionTemplates.BuiltIn("focus")), new())),
            ("ActionTemplateBody", () => new ActionProgramWindow((ActionProgram)ActionTemplates.BuiltIn("typeLines").Content)),
            // 场景模板的选择窗：每个场景带一句说明与默认时间的角标。
            // 这一扇窗整扇是新加的——**新加的窗不进矩阵就没人看过它的排版**，
            // 而这一扇要装下的恰恰是长短差别最大的东西（说明那句在德语俄语下会长出一行）。
            ("ScenarioWindow", () => new Views.ScenarioWindow(HotkeyActionSample)),
            ("WindowKeysTemplate", () => new Views.ActionTemplateEditorWindow(ActionTemplates.BuiltIn("windowKeys"), new())),
            ("LaunchOrSwitchTemplate", () => new Views.ActionTemplateEditorWindow(ActionTemplates.BuiltIn("launchOrSwitch"), new())),
            ("QuickSearchTemplate", () => new Views.ActionTemplateEditorWindow(ActionTemplates.BuiltIn("search"), new())),
            ("ActionCombineWindow", () =>
            {
                var rows = ActionIconSample().Actions.Select(action => new ViewModels.ActionRow(action, false, _ => { })).ToList();
                return new ActionCombineWindow(rows, rows.First().Action.Id);
            }),
            ("ScenarioSearch", () =>
            {
                var w = new Views.ScenarioWindow();
                ((System.Windows.Controls.TextBox)w.FindName("SearchBox")).Text = Strings.Get("Scn_CloseProgram");
                return w;
            }),
            ("ScenarioSearchNone", () =>
            {
                var w = new Views.ScenarioWindow();
                ((System.Windows.Controls.TextBox)w.FindName("SearchBox")).Text = "no-such-action-12345";
                return w;
            }),
            ("ReminderScenarioClose", () => new ReminderEditorWindow(ScenarioTemplates.Instantiate(ScenarioTemplates.All().First(s => s.Key == "closeProgram")).Reminder)),
            ("ReminderScenarioOpen", () => new ReminderEditorWindow(ScenarioTemplates.Instantiate(ScenarioTemplates.All().First(s => s.Key == "openProgram")).Reminder)),
            ("ReminderScenarioSite", () => new ReminderEditorWindow(ScenarioTemplates.Instantiate(ScenarioTemplates.All().First(s => s.Key == "openSite")).Reminder)),









            ("ReminderEditorPanelAfter", () =>
            {
                var (_, reminder) = ScenarioTemplates.Instantiate(ScenarioTemplates.All().First(s => s.Key == "shutdown"));
                return new ReminderEditorWindow(reminder, relative: true);
            }),
            ("ReminderEditorPanelAt", () =>
            {
                var reminder = ReminderEditorWindow.NewReminderSeed();
                reminder.LibraryAction = new() { Snapshot = ActionTemplates.BuiltIn("away") };
                reminder.Message = reminder.LibraryAction.Snapshot.Name;
                return new ReminderEditorWindow(reminder);
            }),
            ("ReminderEditorPower", () =>
            {
                var (_, reminder) = ScenarioTemplates.Instantiate(ScenarioTemplates.All().First(s => s.Key == "shutdown"));
                return new ReminderEditorWindow(reminder);
            }),
            ("GestureManager", () => new ActionGesturesWindow(GestureActionSample(), GestureShotHost(new()))),
            ("GestureManagerEmpty", () => new ActionGesturesWindow(new(), GestureShotHost(new()))),
            ("GestureManagerShapes", () => {
                var window = new ActionGesturesWindow(GestureActionSample(), GestureShotHost(new()));
                window.Loaded += (_, _) => ((System.Windows.Controls.TabControl)window.FindName("Tabs")).SelectedIndex = 1;
                return window;
            }),
            // 图标选择器：这个窗口本身就是内置图标库的验收图。挑错的 MDL2 码位不会报错，
            // 只会画成一个空心方框——只有把库整个铺出来渲染一次，才看得见有没有坏的。
            ("IconPicker", () => new IconPickerWindow("")),
            // 喂真实的最长文案，不再喂 "smoke"：这三个窗口的尺寸完全由文案长度决定，
            // 喂一个五字占位串等于根本没测它们——带三个变量的确认文案在窄窗口下什么样，
            // 一直是空白。长度按当前语言现算，不维护人工清单（哪一条最长逐语言不同）。
            ("ReminderPopup", () => new ReminderPopupWindow(LongestOf("Msg_", "Reminder_", "Confirm_"), confirm: true, autoDismissSeconds: 0)),
            ("Toast", () => new NotificationToast("Clockwork", LongestOf("SysMsg_", "Warn_", "Err_"), ToastLevel.Info, durationMs: 0)),
            ("BrandDialog", () => new BrandDialog(null, LongestOf("Confirm_"), confirm: true, ToastLevel.Info)),
            // 删除确认那一档：按钮印的是动词而不是「是 / 否」，而动词比「是」长，
            // 两颗按钮加宽之后这张卡在最窄一档还站不站得住，只有画出来才知道。
            ("BrandDialogDelete", () => new BrandDialog(Strings.Get("Confirm_Title"),
                Strings.Lf("Confirm_DeleteItem", LongestOf("Kind_")), true, ToastLevel.Warn,
                Strings.Get("Btn_Delete"), Strings.Get("Confirm_Keep"))),
            ("BrandDialogImport", () => new BrandDialog(Strings.Get("Confirm_Title"),
                Strings.Get("Config_ImportConfirm"), true, ToastLevel.Warn,
                Strings.Get("Btn_ImportConfig"), Strings.Get("Ed_Cancel"))),
            ("BrandDialogImportRecovery", () => new BrandDialog("Clockwork",
                Strings.Lf("Config_ImportFail", Strings.Get("Config_ImportRecovery")), false, ToastLevel.Warn)),
            // 问句形态的同一张卡：多一个输入框 / 多一个列表。两者都只由 Ask / Pick 这两个
            // 静态入口到达（它们自己就跑模态），harness 到不了那条路，所以在这儿把那两行直接摆出来。
            // 要验的是**这张卡长高之后还站得住**：眉标 + 一段可能很长的问句 + 答案 + 两个按钮，
            // 在 464 那一档和阿拉伯语下最容易挤。
            ("BrandDialogAsk", () =>
            {
                var d = new BrandDialog(Strings.Get("Ask_Title"), LongestOf("Ed_"), true, ToastLevel.Info);
                d.YesBtn.Content = Strings.Get("Ed_Ok");
                d.NoBtn.Content = Strings.Get("Ed_Cancel");
                d.AnswerBox.Text = LongestOf("Kind_");
                d.AnswerBox.Visibility = System.Windows.Visibility.Visible;
                return d;
            }),
            ("BrandDialogPick", () =>
            {
                var d = new BrandDialog(Strings.Get("Ask_Title"), LongestOf("Ed_"), true, ToastLevel.Info);
                d.YesBtn.Content = Strings.Get("Ed_Ok");
                d.NoBtn.Content = Strings.Get("Ed_Cancel");
                foreach (var o in new[] { LongestOf("Kind_"), LongestOf("Sys_"), LongestOf("Win_") }) d.AnswerList.Items.Add(o);
                d.AnswerList.SelectedIndex = 0;
                d.AnswerList.Visibility = System.Windows.Visibility.Visible;
                return d;
            }),
            // 快捷面板：格子宽度是写死的，而标签是用户的组名或托盘文案——最长的那条译文
            // （土耳其语「Çalışan Eylemleri Durdur」之类）在 116 宽的格子里换不换得下，
            // 只有把真实最长文案喂进去才看得见。三个格子够撑出一整行，跨行的排布也就一并测到了。
            // 两片都要喂：分隔线与「自带操作」那一片只有在 ops 非空时才画得出来，
            // 只传上面一片的话，截图里永远看不到面板真正的样子。
            // 首页喂满 6 格（跨两行，验列宽与行距），其中一格停用（验压暗）；夹板窄条 4 条正好一行。
            // 给三页：只有多页时翻页刻度、页名才画得出来，单页拍出来看不到签名件。
            // 图标逐个换不同的 kind：挑错的 MDL2 码位不会报错，只会渲染成空心方框——
            // 这几张截图是唯一能发现它的地方。
            ("QuickPanelActionIcons", () => new QuickPanelWindow(Services.ActionPanelBuilder.Build(ActionIconSample, null, 0,
                _ => true, (_, _) => { }, _ => { }, _ => { }, _ => { }, new Dictionary<string, PanelUsageStore.TileUsage>()),
                look: new PanelLook(Columns: 5, TopRows: 2, BottomRows: 0))),
            ("QuickPanel", () => new QuickPanelWindow(SamplePages(), SampleOps(), null, SampleWaist())),
            ("QuickPanelScopes", () =>
            {
                var sample = SamplePages();
                var all = sample.SelectMany(page => page.Tiles).ToArray();
                var pages = new[] { new PanelTilePage(Strings.Get("Flow_GestureGlobal"), all.Take(12).ToArray(), IsGlobal: true),
                    sample[0] with { Tiles = all.Skip(12).Take(16).ToArray() } }.Concat(sample.Skip(1)).ToArray();
                return new QuickPanelWindow(pages, SampleOps(), chromeOps: SampleWaist());
            }),
            // ── 面板的可配置外观 ──
            // 尺寸档位、只显示图标、列数、单条带都是设置页里点得到的状态，可它们从来没被渲染过。
            // 只拍默认那一档，等于把「用户改了设置之后长什么样」整块留白：
            // 紧凑档文字会不会挤成一团、只显示图标时格子是不是收成方的、8 列下面板有多宽、
            // 下带设 0 时上面那个坑会不会孤零零——每一条都只有画出来才知道。
            // 内容与默认那张完全一样，所以两张摆在一起，差别只剩外观本身。
            ("QuickPanelCompact", () => new QuickPanelWindow(SamplePages(), SampleOps(), chromeOps: SampleWaist(), look: new PanelLook(Columns: 4, TileSize: "compact"))),
            ("QuickPanelBadges", () => new QuickPanelWindow(SampleBadgePages(), SampleOps(), chromeOps: SampleWaist())),
            ("QuickPanelBadgesCompact", () => new QuickPanelWindow(SampleBadgePages(), SampleOps(), chromeOps: SampleWaist(), look: new PanelLook(TileSize: "compact"))),
            ("QuickPanelBadgesIconOnly", () => new QuickPanelWindow(SampleBadgePages(), SampleOps(), chromeOps: SampleWaist(), look: new PanelLook(IconOnly: true))),
            ("QuickPanelRoomy", () => new QuickPanelWindow(SamplePages(), SampleOps(), chromeOps: SampleWaist(), look: new PanelLook(Columns: 4, TileSize: "roomy"))),
            ("QuickPanelIconOnly", () => new QuickPanelWindow(SamplePages(), SampleOps(), chromeOps: SampleWaist(), look: new PanelLook(Columns: 4, TileSize: "normal", IconOnly: true))),
            ("QuickPanelCol3", () => new QuickPanelWindow(SamplePages(), SampleOps(), chromeOps: SampleWaist(), look: new PanelLook(Columns: 3, TopRows: 2, BottomRows: 3))),
            ("QuickPanelCol8", () => new QuickPanelWindow(SamplePages(), SampleOps(), chromeOps: SampleWaist(), look: new PanelLook(Columns: 8, TopRows: 1, BottomRows: 2))),
            // 单条带：下带设 0，退回一整块方格阵。上面那个坑得独自撑住场面。
            ("QuickPanelOneBand", () => new QuickPanelWindow(SamplePages(), SampleOps(), chromeOps: SampleWaist(), look: new PanelLook(Columns: 4, TopRows: 7, BottomRows: 0))),
            // 关掉自带操作那一排：夹板下沿少了一片，凹坑会不会贴着边。
            ("QuickPanelNoOps", () => new QuickPanelWindow(SamplePages(), null, chromeOps: SampleWaist(), look: new PanelLook(Columns: 4, ShowOps: false))),
            // ── 两条导航栏 ──
            // 它们**空着就不画**，所以默认那几张里一条也看不见——不单列变体的话，
            // 这个功能画得对不对永远没人看得到。这里喂一份真有分类、也真有多页的样例：
            // 上面是范围页签，下面是当前分组选择器。
            ("QuickPanelRails", () => new QuickPanelWindow(RailPages(), SampleOps(), chromeOps: SampleWaist())),
            // 单范围的布局只需要分组选择器。
            ("QuickPanelGroupSelector", () => new QuickPanelWindow(
                RailPages().Select(p => p with { Tab = "" }).ToList(), SampleOps(), chromeOps: SampleWaist())),
            // 有三行固定磁贴和很多分组时，单磁贴分组仍只占一行。
            ("QuickPanelManyGroups", () =>
            {
                var pins = SamplePages().SelectMany(page => page.Tiles).Take(12).ToArray();
                var pages = new[] { new PanelTilePage(Strings.Get("Panel_Global"), pins, IsGlobal: true) }
                    .Concat(LongRailPages()).ToArray();
                return new QuickPanelWindow(pages, SampleOps(), chromeOps: SampleWaist());
            }),
            // 隐藏两个导航控件时，仍可用翻页按钮。
            ("QuickPanelRailsOff", () => new QuickPanelWindow(RailPages(), SampleOps(), chromeOps: SampleWaist(),
                look: new PanelLook(LeftTabs: false, TopTabs: false))),
            // 动作多到装不下一屏时表圈右端才长出放大镜（见 BuildChrome 的阈值）。
            // 样例那 17 格过不了阈值，所以搜索这一角在截图里一直是空的——喂一份大的。
            ("QuickPanelSearchable", () => new QuickPanelWindow(BigPages(), SampleOps(), chromeOps: SampleWaist())),
            // 一页装不下一屏：格子往下排、在坑里滚，而不是被切成第二页。
            // 「切页」这件事被去掉之后，这一屏就是它唯一的验法。
            ("QuickPanelOverflow", () => new QuickPanelWindow(OverflowPages(), SampleOps(), chromeOps: SampleWaist())),
            // 搜索态本身：输入框 + 计数占满整幅宽度（它有自己的一条凹槽），结果铺进凹坑。
            // 没有任何静态入口能到达这个状态，只能让它自己进去一次。
            ("QuickPanelSearching", () =>
            {
                var w = new QuickPanelWindow(BigPages(), SampleOps(), chromeOps: SampleWaist());
                w.StartSearch();
                return w;
            }),
            // 打了字、有结果：空查询只能验版面，验不到匹配与排序对不对。
            // 种子取自真实标签的头一个字，所以六种语言下都必然命中——
            // 写死一个「搜」之类的词，在英语下会拍出一张空结果，验不到想验的东西。
            ("QuickPanelSearchHit", () =>
            {
                var pages = BigPages();
                var w = new QuickPanelWindow(pages, SampleOps(), chromeOps: SampleWaist());
                var seed = pages[0].Tiles[0].Label;
                w.StartSearch(seed.Length > 0 ? seed[..1] : "");
                return w;
            }),
            // 打了字、没结果。空状态是最该给方向的一屏，而它也只有真搜一次才到得了。
            ("QuickPanelSearchMiss", () =>
            {
                var w = new QuickPanelWindow(BigPages(), SampleOps(), chromeOps: SampleWaist());
                w.StartSearch("zzzz");
                return w;
            }),
            // 空面板：一页都没有。空状态是最该给方向的一屏，而它一次都没拍过。
            ("QuickPanelEmpty", () => new QuickPanelWindow(System.Array.Empty<PanelTilePage>(), SampleOps(), null, SampleWaist())),
            // 手动重跑整份启动清单之前的那道确认框：它把「这一次会做哪几件事」摊开，
            // 而这一屏此前一次都没被渲染过——题干在十八种语言下长度差得很远，
            // 摊开的清单又有长有短、还带一条「另有 N 项」，只有画出来才看得见
            // 它会不会把那张卡撑破、按钮会不会掉出卡外。
            ("BrandDialogRerun", () =>
            {
                var actions = new[] { "PicGo", "QQ", "TIM", "Terminal", "Browser", "Notes", @"C:\Program Files\WindowsApps\Microsoft.WindowsTerminal_8wekyb3d8bbwe\wt.exe" }
                    .Select(name => new ActionDefinition { Name = name, Content = new UrlOperation { Url = "https://example.com" } }).ToList();
                var document = new ActionLibraryDocument { Actions = actions, StartupTriggers = actions.Select(action => new ActionStartupTrigger { ActionId = action.Id, Enabled = true }).ToList() };
                var (total, lines, more) = LaunchPreview.Build(new ActionStartupPlan(document).Names);

                return new Views.BrandDialog(Strings.Get("Confirm_Title"), LaunchPreview.Message(lines, more),
                    true, Views.ToastLevel.Warn, Strings.Get("Tray_Rerun"), Strings.Get("Ed_Cancel"));
            }),
        };
        // Parameter fixtures must render the dialog now that the workbench no longer embeds the form.
        return windows.Select(entry => (entry.Name, (Func<Window>)(() =>
        {
            var window = entry.Make();
            if (window is ActionProgramWindow editor && !entry.Name.StartsWith("Builder", StringComparison.Ordinal)
                && entry.Name != "ActionProgram" && editor.ProgramTabs.SelectedIndex == 0 && editor.Program.Steps.Count > 0)
            {
                var dialog = editor.CreateStepParameterEditor();
                dialog.Closed += (_, _) => editor.Close();
                return dialog;
            }
            return window;
        }))).ToArray();

    }

    // 样例页与自带操作。抽成方法而不是字段：每个档位要一份新的实例
    // （WPF 元素只能有一个父级，同一批 PanelTile 记录倒是可以共享，但页记录里带着回调，
    //  各档位共用一份也无妨——真正的原因是字段初始化时 Strings 还没定语言）。
    private static (IReadOnlyList<PanelTilePage> Pages, IReadOnlyList<PanelTile> Ops) PanelSample()
    {
        var pages = new[]
        {
                    // 长页用来验证滚动、图标与标题在各档密度下的表现。
                    new PanelTilePage(Strings.Get("Tab_Group"), new[]
                    {
                        new PanelTile(LongestOf("Tray_"), PanelGlyph.Group, () => { }),
                        new PanelTile(LongestOf("Panel_"), PanelGlyph.ForKind("app"), () => { }),
                        new PanelTile(LongestOf("Kind_"), PanelGlyph.ForKind("keys"), () => { }),
                        new PanelTile(LongestOf("Sys_"), PanelGlyph.ForKind("system"), () => { }),
                        new PanelTile(LongestOf("Vol_"), PanelGlyph.ForKind("volume"), () => { }),
                        new PanelTile(LongestOf("Tab_"), PanelGlyph.ForKind("window"), () => { }, false),
                        new PanelTile(Strings.Get("Kind_mouse"), PanelGlyph.ForKind("mouse"), () => { }),
                        new PanelTile(Strings.Get("Kind_text"), PanelGlyph.ForKind("text"), () => { }),
                        new PanelTile(Strings.Get("Kind_delay"), PanelGlyph.ForKind("delay"), () => { }),
                        // 真实程序图标：面板好不好看几乎全押在这上面，而「取图标」这条路只有
                        // 渲染出来才验得到——码位挑错只是画成方框，图标取不到则是整格退回线描，
                        // 两种都不会报错。挑 System32 下必然存在的几个，任何 Windows 上都拍得出。
                        new PanelTile("notepad", AutoIcon(@"C:\Windows\System32\notepad.exe"), () => { }),
                        new PanelTile("explorer", AutoIcon(@"C:\Windows\explorer.exe"), () => { }),
                        new PanelTile("mspaint", AutoIcon(@"C:\Windows\System32\mspaint.exe"), () => { }),
                        new PanelTile("cmd", AutoIcon(@"C:\Windows\System32\cmd.exe"), () => { }),
                        // 指向一个不存在的文件：必须优雅退回线描，而不是空一格。
                        new PanelTile("missing", AutoIcon(@"C:\nope\gone.exe"), () => { }),
                        // 补齐剩下六个类型的字形：这张合影就是 PanelGlyph 的逐格验收图，
                        // 漏一个类型，它挑错码位时就只有用户先看得见。
                        new PanelTile(Strings.Get("Kind_url"), PanelGlyph.ForKind("url"), () => { }),
                        new PanelTile(Strings.Get("Kind_path"), PanelGlyph.ForKind("path"), () => { }),
                        new PanelTile(Strings.Get("Kind_copySelection"), PanelGlyph.ForKind("copySelection"), () => { }),
                        new PanelTile(Strings.Get("Kind_waitClipboard"), PanelGlyph.ForKind("waitClipboard"), () => { }),
                        new PanelTile(Strings.Get("Kind_prompt"), PanelGlyph.ForKind("prompt"), () => { }),
                        new PanelTile(Strings.Get("Kind_choice"), PanelGlyph.ForKind("choice"), () => { }),
                    }, OnAdd: () => { }),
                    // 带 OnAdd：这一页能加东西，面板表圈右端那颗「+」才会亮。
                    // **没有虚位格了**——它曾经在格子阵末尾占一格位置，一页装满就变成多出来的
                    // 第 29 格（那一段经过见 PanelCoordinator.BuildPanelOps）。
                    new PanelTilePage(Strings.Get("Tab_Launch"), new[]
                    {
                        new PanelTile(LongestOf("Win_"), PanelGlyph.ForKind("mouse"), () => { }),
                        // 一枚品牌轮廓混在线描格子里：这张合影就是「彩色品牌图标和线描字形
                        // 并排站时齐不齐」的验收图（回退字形挂在第三个参数上，认不出名字时画它）。
                        new PanelTile("WeChat", new PanelIconSpec(PanelIconKind.Brand, "wechat", PanelGlyph.ForKind("app")), () => { }),
                    }),
                    new PanelTilePage(Strings.Get("Tab_Reminder"), new[]
                    {
                        new PanelTile(LongestOf("Adv_"), PanelGlyph.ForKind("message"), () => { }),
                    }),
        };
        var ops = new[]
        {
                    new PanelTile(Strings.Get("Tray_Rerun"), TrayGlyph.Rerun, () => { }),
                    new PanelTile(Strings.Get("Tray_Stop"), TrayGlyph.Stop, () => { }),
                    new PanelTile(Strings.Get("Tray_DndMenu"), TrayGlyph.Dnd, () => { }),
                    new PanelTile(Strings.Get("Tray_Show"), TrayGlyph.Window, () => { }),
        };
        return (pages, ops);
    }

    private static IReadOnlyList<PanelTilePage> SamplePages() => PanelSample().Pages;

    private static IReadOnlyList<PanelTilePage> SampleBadgePages()
    {
        string[] labels = ["7", new string('W', 32), "就绪", "متاح", "ON", "12"];
        return SamplePages().Select(page => page with { Tiles = page.Tiles.Select((tile, index) => {
            var state = new ActionButtonState(); state.SetBadge(new(labels[index % labels.Length], index % 2 == 0 ? "#9f1239" : null, index % 2 == 0 ? "#fff" : null));
            state.SetOverlay(ActionOverlay.Parse((index % 3) switch { 0 => "fa:Solid_Circle:#22c55e", 1 => "fa:Regular_Circle:#f59e0b", _ => "fa:Brands_Github" }, "overlay status"));
            return tile with { ButtonState = state };
        }).ToArray() }).ToArray();
    }

    private static IReadOnlyList<PanelTile> SampleOps() => PanelSample().Ops;

    // 一份「两条栏都有东西」的样例：两页挑到顶部、四页留在左边。
    // 页名取真实文案键，好让页签上的截断与最长语言一并拍到。
    // 分两类：上边那条分类栏得有两格才画得出来，而左栏画的是**当前这一类**里的页——
    // 全归一类的话，这两条栏各自的取舍都拍不到。
    private static IReadOnlyList<PanelTilePage> RailPages()
    {
        (string Title, string Side)[] spec =
        {
            ("Tab_Launch", "Tab_ActionLibrary"), ("Tab_ActionLibrary", "Tab_ActionLibrary"),
            ("Tab_Reminder", ""), ("Tab_Settings", ""), ("Tab_System", ""), ("Tab_Ports", ""),
        };
        var pages = new List<PanelTilePage>();
        foreach (var (title, side) in spec)
        {
            var tiles = new List<PanelTile>();
            for (int i = 0; i < 6; i++)
                tiles.Add(new PanelTile(Strings.Get("Sys_showDesktop"), PanelIcon.Resolve(null, "system"), () => { }));
            pages.Add(new PanelTilePage(Strings.Get(title), tiles, null, side.Length == 0 ? "" : Strings.Get(side)));
        }
        return pages;
    }

    // 多个通用分组共用一个菜单，当前分组只有一颗磁贴。
    private static IReadOnlyList<PanelTilePage> LongRailPages()
    {
        string[] keys = { "Tab_Launch", "Tab_ActionLibrary", "Tab_Reminder", "Tab_Settings", "Tab_System", "Tab_Ports",
                          "Sec_System", "Sec_Interact", "Sec_Text", "Sec_Logic",
                          "Panel_Global", "Panel_Uncategorized", "Kind_app", "Kind_keys" };
        return keys.Select((k, index) => new PanelTilePage(
            Strings.Get(k),
            Enumerable.Range(0, index == 0 ? 1 : 12).Select(_ => new PanelTile(Strings.Get("Sys_showDesktop"),
                PanelIcon.Resolve(null, "system"), () => { })).ToList(),
            null, "")).ToList();
    }

    // 一份「动作多到要搜索」的样例：四页各 24 格，共 96。
    // 96 既过了「装不装搜索」的阈值（一屏 28），也超过搜索结果的上限（两屏 56）——
    // 于是截断时那个「56/96」的读数也拍得到。48 那一版永远拍不到截断。
    // 标签取各前缀里最长的那条，好让搜索结果里的换行/省略号也一并拍到。
    private static IReadOnlyList<PanelTilePage> BigPages()
    {
        string[] prefixes = { "Sys_", "Vol_", "Win_", "Kind_", "Tray_", "Panel_" };
        string[] kinds = { "app", "url", "text", "window", "keys", "volume" };
        var pages = new List<PanelTilePage>();
        for (int p = 0; p < 4; p++)
        {
            var tiles = new List<PanelTile>();
            for (int i = 0; i < 24; i++)
                tiles.Add(new PanelTile(LongestOf(prefixes[(p * 24 + i) % prefixes.Length]),
                                        PanelGlyph.ForKind(kinds[(p * 24 + i) % kinds.Length]),
                                        () => { }));
            pages.Add(new PanelTilePage(LongestOf("Tab_"), tiles));
        }
        return pages;
    }

    // 一页装不下一屏的样例：40 格（默认版面一屏 28 格）。
    // 面板不再按容量把它切成两屏——格子排在下面、在坑里往下滚，
    // 而可见高度仍是设置里那个「每屏行数」（默认 7 行 = 上带 3 + 下带 4）。这一张是那件事唯一能验的图：
    // 切页的旧行为下这里该是「第 2 页」，现在该是同一页的第 4 行往下还有东西。
    private static IReadOnlyList<PanelTilePage> OverflowPages()
    {
        var tiles = new List<PanelTile>();
        for (int i = 0; i < 40; i++)
            tiles.Add(new PanelTile(LongestOf("Sys_", "Kind_"), PanelGlyph.ForKind("system"), () => { }));
        return new[] { new PanelTilePage(LongestOf("Tab_"), tiles, () => { }) };
    }

    // 表圈右端那几颗。截图里必须喂上，否则「找东西 / 管东西」那一角永远是空的。
    // 与 PanelCoordinator.BuildPanelWaistOps 一一对应。少喂一个的话，表圈右端在截图里就少一颗，
    // 而那正是要验的地方——它和「Esc 关闭」挤在同一行，多一颗少一颗的排布只有渲染看得见。
    private static IReadOnlyList<PanelTile> SampleWaist() => new[]
    {
        new PanelTile(Strings.Get("Gesture_Manager"), char.ConvertFromUtf32(0xE962), () => { }),
        // fillsEmptyPanel 要跟 PanelCoordinator.BuildPanelWaistOps 一致：空面板那颗行动按钮的显隐与文字全看它，
        // 这儿漏了标记，QuickPanelEmpty 那张图就会画出一块没有按钮的空面板——一张说谎的截图。
        new PanelTile(Strings.Get("Panel_Manager"), char.ConvertFromUtf32(0xE8A9), () => { }, fillsEmptyPanel: true),
    };

    // 挪出屏幕再显示：不居中、不抢焦点、不进任务栏视野。
    private static void Park(Window w)
    {
        w.WindowStartupLocation = WindowStartupLocation.Manual;
        w.Left = -32000; w.Top = -32000;
        w.ShowActivated = false;
    }

    // 把队列泵到 Loaded 档：Show() 排进队列的 Loaded 级收尾活（模板实例化等）当场做完再量尺寸。
    // 截图文件名里的 Tab 标识。只留英数：标题本身是翻译过的，中文/阿语下会落成空串，
    // 此时靠前面的序号区分；英德下则能直接从文件名看出是哪一页。
    private static string TabSlug(TabControl tabs)
    {
        string header = (tabs.SelectedItem as System.Windows.Controls.TabItem)?.Header as string ?? "";
        var keep = new string(header.Where(ch => ch < 128 && (char.IsLetterOrDigit(ch))).ToArray());
        return keep.Length == 0 ? "" : "-" + keep;
    }

    private void PumpToLoaded()
        => Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.Loaded);

    // 比 PumpToLoaded 再低两档。DataGrid 的列宽分配（Pixel / Star 实际取值）发生在
    // Loaded 之后的异步一轮里：只泵到 Loaded 就截图，每一列都停在自己的 MinWidth 上
    // （220px 的列量出来是 20，星号列也是 20），拍出一张看上去版式崩了的假图。
    // 初始选中的那个 Tab 在 Show 期间已经 settle，所以这个坑在只截首页的年代从未暴露。
    private void PumpToIdle()
        => Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ContextIdle);

    private async void RunSmoke()
    {
        string marker = Path.Combine(Path.GetTempPath(), "clockwork-smoke.txt");
        try
        {
            Strings.ApplyCulture(null);
            var keep = (Environment.GetEnvironmentVariable("CW_SMOKE_WINDOWS") ?? "")
                .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            var windows = AllXamlWindows();
            if (keep.Length > 0)
            {
                windows = windows.Where(w => keep.Any(k => w.Name.StartsWith(k, StringComparison.OrdinalIgnoreCase))).ToArray();
                if (windows.Length == 0) throw new InvalidOperationException("CW_SMOKE_WINDOWS matched no windows");
            }
            foreach (var (name, make) in windows)
            {
                var w = make();
                Park(w);
                w.Show();
                PumpToLoaded();
                w.UpdateLayout();
                // 不只「没抛」：窗口必须真的布局出来了。不查这个的话，smoke 在「Show 静默没生效」
                // 的环境里照样绿灯（上面 PumpToLoaded 注释里的 84/84 全零正是这么漏掉的）。
                if (w.ActualWidth <= 0 || w.ActualHeight <= 0)
                    throw new InvalidOperationException($"{name}: laid out to zero size");
                VisitAllTabs(w);
                w.Close();
            }
            if (windows.Any(window => window.Name == "GestureTrail")) await CheckGestureTrailHostAsync();
            CheckActionMenusFit();
            CheckActionExpressions();
            CheckFocusRings();
            File.WriteAllText(marker, "OK");
            Shutdown(0);
        }
        catch (Exception ex)
        {
            try { File.WriteAllText(marker, ex.ToString()); } catch { }
            Shutdown(1);
        }
    }

    private static async Task CheckGestureTrailHostAsync()
    {
        var errors = new System.Collections.Concurrent.ConcurrentQueue<string>();
        using var trail = new GestureTrailHost(errors.Enqueue);
        // Initialize the real overlay dispatcher and render both the
        // polyline and ribbon paths against the application's resources.
        foreach (string style in new[] { "neon", GestureTrailStyles.DefaultId })
        {
            trail.ApplyLook("thin", style, false, true);
            trail.Point(120, 150, false, null);
            trail.Point(200, 190, true, new GestureMatch("Smoke gesture"));
            long deadline = Environment.TickCount64 + 5000;
            while (!trail.TakeWasVisible())
            {
                if (errors.TryPeek(out var error)) throw new InvalidOperationException(error);
                if (Environment.TickCount64 >= deadline) throw new TimeoutException($"GestureTrailHost: {style} did not show");
                await Task.Delay(20);
            }
            trail.Finish();
            trail.Note("→");
            while (trail.IsBusy)
            {
                if (errors.TryPeek(out var error)) throw new InvalidOperationException(error);
                if (Environment.TickCount64 >= deadline) throw new TimeoutException($"GestureTrailHost: {style} did not hide");
                await Task.Delay(20);
            }
            if (errors.TryPeek(out var failure)) throw new InvalidOperationException(failure);
            trail.TakeWasVisible();
        }
    }

    private static ActionDefinition MetadataSample(ActionDefinition action)
    {
        action.Description = "$= {literal}\n" + string.Join(" · ", Enumerable.Repeat(Strings.Get("Ed_Note"), 30));
        action.RunOptions.SingleInstance = true; action.RunOptions.IgnoreGlobalStop = true;
        return action;
    }

    private static ActionProgram SubprogramSample()
    {
        var body = ActionModules.SearchSelection();
        body.Variables[0].IsInput = body.Variables[0].IsOutput = true;
        body.Variables[2].IsOutput = true;
        var sub = new ActionSubprogram { Name = Strings.Get("Flow_AddSearch"), Variables = body.Variables, Steps = body.Steps };
        var call = ActionModules.Create("sys:subprogram"); call.SubprogramId = sub.Id;
        call.Outputs["output:selectedText"] = "selectedText";
        return new() { Variables = [new() { Name = "selectedText" }], Subprograms = [sub], Steps = [call] };
    }

    private static ActionLibraryDocument StartupActionSample()
    {
        var action = new ActionDefinition { Name = Strings.Get("Flow_AddSearch"), Content = ActionModules.SearchSelection() };
        ((ActionProgram)action.Content).Steps[0].Inputs["useActionParam"].Value = "true";
        return new() { Actions = [action], StartupTriggers = [new() { ActionId = action.Id, Enabled = true, InputParameter = "a&b" },
            new() { ActionId = action.Id, Enabled = false, DelayMs = 500 }] };
    }

    private static (ActionLibraryDocument Document, ActionDefinition Caller) AppointmentActionSample()
    {
        var sample = ReminderActionSample();
        var schedule = ActionModules.Create(ActionAppointment.Module);
        schedule.Inputs["actionId"].Value = sample.Document.Actions[0].Id;
        schedule.Inputs["inputParam"].Value = "a&b";
        schedule.Inputs["freezeDefinition"].Value = "true";
        var caller = new ActionDefinition { Name = Strings.Get("Flow_ScheduleAction"), Content = new ActionProgram { Steps = [schedule] } };
        sample.Document.Actions.Add(caller);
        return (sample.Document, caller);
    }

    private static (ActionLibraryDocument Document, Reminder Reminder) ReminderActionSample(bool confirm = false)
    {
        var program = ActionModules.SearchSelection(); program.Steps[0].Inputs["useActionParam"].Value = "true";
        var action = new ActionDefinition { Name = Strings.Get("Flow_AddSearch"), Content = program };
        return (new() { Actions = [action] }, new() { Message = action.Name,
            LibraryAction = new() { ActionId = action.Id, InputParameter = "a&b", RequireConfirmation = confirm } });
    }

    private static Window ReminderPrivateSample(Reminder reminder)
    {
        var editor = new ReminderEditorWindow(reminder);
        editor.SizeChanged += (_, _) => ((FrameworkElement)editor.FindName("SnapshotEditor")).BringIntoView();
        return editor;
    }

    private static Window ReminderLibrarySample(bool confirm = false)
    {
        var sample = ReminderActionSample(confirm);
        var editor = new ReminderEditorWindow(sample.Reminder, actions: sample.Document);
        editor.SizeChanged += (_, _) => ((FrameworkElement)editor.FindName("LibraryActionRow")).BringIntoView();
        return editor;
    }

    private static GestureEditorHost GestureShotHost(RootConfig configuration) => new(configuration, () => { }, () => GestureWatchState.Off, () => { });

    private static ActionLibraryDocument GestureActionSample()
    {
        var home = new ActionDefinition { Name = Strings.Get("Ed_Url"), Content = new UrlOperation { Url = "https://www.google.com" } };
        var program = ActionModules.SearchSelection(); program.Steps[0].Inputs["useActionParam"].Value = "true";
        var search = new ActionDefinition { Name = Strings.Get("Flow_AddSearch"), Content = program };
        var editor = new ActionScene { Name = "notepad", Process = "notepad" }; var blocked = new ActionScene { Name = "code", Process = "code" };
        var shape = new ActionGestureShape { Path = "UD" };
        return new() { Actions = [search], Scenes = [editor, blocked], GestureShapes = [shape], GestureRules =
            [new() { ShapeId = shape.Id, Snapshot = home }, new() { ShapeId = shape.Id, SceneId = editor.Id, ActionId = search.Id, InputParameter = "a&b", DelayMs = 50 },
             new() { ShapeId = shape.Id, SceneId = blocked.Id, Blocked = true }] };
    }

    private static ActionLibraryDocument ActionCallSample()
    {
        var returned = ActionModules.Create("sys:stop"); returned.Inputs["return"].Value = "$= {quicker_in_param}.UrlEncode()";
        var target = new ActionDefinition { Name = Strings.Get("Flow_ActionParameter"), Content = new ActionProgram { Steps = [returned] } };
        var call = ActionModules.Create("sys:runAction"); call.Inputs["actionId"].Value = target.Id;
        call.Inputs["inputParam"].Value = "a&b"; call.Outputs["output"] = "query";
        var open = ActionModules.Create("sys:openUrl"); open.Inputs["url"].Value = "$$https://example.com/?q={query}";
        var source = new ActionDefinition { Name = Strings.Get("Flow_StartAction"), Content = new ActionProgram
            { Variables = [new() { Name = "query" }], Steps = [call, open] } };
        return new() { Actions = [source, target] };
    }

    private static ActionLibraryDocument PublicSubprogramSample()
    {
        var program = SubprogramSample(); var shared = program.Subprograms.Single();
        var definitions = new List<ActionSubprogram>();
        ActionSubprogramTransfers.PromoteToPublic(program, shared, definitions);
        var actor = new ActionDefinition { Name = Strings.Get("Flow_AddSearch"), Content = program };
        var dynamic = ActionModules.Create("sys:runAction"); dynamic.Inputs["actionId"].Value = "$= {quicker_in_param}";
        var possible = new ActionDefinition { Name = Strings.Get("Flow_RunAction"), Content = new ActionProgram { Steps = [dynamic] } };
        return new() { Actions = [actor, possible], PublicSubprograms = definitions };
    }

    private static ActionProgramWindow WaitEditor(string mode, string reveal)
    {
        var step = ActionModules.Create(mode == "clipboard" ? ActionClipboardWait.Key : ActionWaitWindow.Key);
        if (mode != "clipboard") step.Inputs["mode"].Value = mode;
        var editor = new ActionProgramWindow(new() { Variables = [new() { Name = "selected" }, new() { Name = "closed", Type = ActionValueType.Boolean }], Steps = [step] });
        void Reveal() => ((System.Windows.Controls.StackPanel)editor.FindName("ParameterPanel")).Children.OfType<FrameworkElement>()
            .LastOrDefault(child => Equals(child.Tag, reveal))?.BringIntoView();
        editor.Loaded += (_, _) => { ((System.Windows.Controls.TreeViewItem)((System.Windows.Controls.TreeView)editor.FindName("StepTree")).Items[0]).IsSelected = true; Reveal(); };
        editor.SizeChanged += (_, _) => Reveal(); return editor;
    }

    private static ActionProgram ClipboardWriteSample(string type)
    {
        var step = ActionModules.Create(ActionClipboardWrite.Key); step.Inputs["type"].Value = type; step.Inputs["imageVar"].Variable = "image";
        step.Inputs["input"].Variable = "text"; step.Inputs["text"].Value = "中文🙂"; step.Inputs["html"].Value = "<b>中文🙂</b>"; step.Outputs["isSuccess"] = "ok";
        return new() { Variables = [new() { Name = "image", Type = ActionValueType.Image }, new() { Name = "text", DefaultValue = "raw <b>text</b>" },
            new() { Name = "ok", Type = ActionValueType.Boolean }], Steps = [step] };
    }
    private static ActionProgramWindow ClipboardWriteEditor(string type, string reveal)
    {
        var editor = new ActionProgramWindow(ClipboardWriteSample(type));
        void Reveal() => ((System.Windows.Controls.StackPanel)editor.FindName("ParameterPanel")).Children.OfType<FrameworkElement>()
            .LastOrDefault(child => Equals(child.Tag, reveal))?.BringIntoView();
        editor.Loaded += (_, _) => { ((System.Windows.Controls.TreeViewItem)((System.Windows.Controls.TreeView)editor.FindName("StepTree")).Items[0]).IsSelected = true; Reveal(); };
        editor.SizeChanged += (_, _) => Reveal(); return editor;
    }

    private static ActionProgram WindowOperationSample(string mode)
    {
        var step = ActionModules.Create(ActionWindowOperations.Key); step.Inputs["type"].Value = mode;
        step.Outputs["isSuccess"] = "ok"; if (mode == "toggleTopMost") step.Outputs["isTopmost"] = "top";
        if (mode == "edgeAutoHide") step.Outputs["isEdgeAutoHideEnabled"] = "edge";
        foreach (var port in ActionWindowOperations.Module.Outputs.Where(p => p.Type == ActionValueType.Integer && ActionWindowOperations.Uses(mode, p.Key, true))) step.Outputs[port.Key] = "o_" + port.Key;
        return new() { Variables = [new() { Name = "ok", Type = ActionValueType.Boolean }, new() { Name = "top", Type = ActionValueType.Boolean }, new() { Name = "edge", Type = ActionValueType.Boolean },
            ..ActionWindowOperations.Module.Outputs.Where(p => p.Type == ActionValueType.Integer).Select(p => new ActionVariable { Name = "o_" + p.Key, Type = p.Type })], Steps = [step] };
    }
    private static ActionProgramWindow WindowOperationEditor(string mode, string reveal)
    {
        var editor = new ActionProgramWindow(WindowOperationSample(mode));
        void Reveal() => ((System.Windows.Controls.StackPanel)editor.FindName("ParameterPanel")).Children.OfType<FrameworkElement>().LastOrDefault(e => Equals(e.Tag, reveal))?.BringIntoView();
        editor.Loaded += (_, _) => { ((System.Windows.Controls.TreeViewItem)((System.Windows.Controls.TreeView)editor.FindName("StepTree")).Items[0]).IsSelected = true; Reveal(); };
        editor.SizeChanged += (_, _) => Reveal(); return editor;
    }
    private sealed class ProbeWindowOperations : IActionWindowOperations
    {
        internal readonly List<string> Calls = [];
        internal bool DenyClose;
        public ActionModuleResult Execute(ActionWindowOperationCommand command, Func<bool> cancelled)
        {
            Calls.Add(command.Type);
            if (command.Type == "edgeAutoHide") {
                var session = new ProbeEdgeSession(); var options = command.EdgeOptions ?? throw new InvalidOperationException("missing edge options");
                var controller = new WindowEdgeController(session, options);
                session.State = session.State with { Bounds = new(0, 100, 200, 300), Frame = new(0, 100, 200, 300) };
                controller.Tick(0); controller.Tick(1); controller.Tick(options.DelayMs + 1); controller.Tick(options.DelayMs + 2);
                if (!controller.Hidden) throw new InvalidOperationException("edge hide probe");
                session.State = session.State with { Cursor = new(1, 150) }; controller.Tick(options.DelayMs + 3); controller.Tick(options.DelayMs + 4);
                if (controller.Hidden) throw new InvalidOperationException("edge reveal probe");
                controller.Stop(); controller.Tick(options.DelayMs + 5); controller.Tick(options.DelayMs + 6);
                if (!controller.Done || session.State.Bounds.Left != 0 || session.State.Topmost) throw new InvalidOperationException("edge restore probe");
                return ActionWindowEdge.Result(true, true);
            }
            if (ActionWindowOperations.IsSimilar(command.Type)) return WindowSimilarOperations.Execute(command with { Handle = 10 }, new ProbeSimilarSource(), new ProbeSimilarNative(DenyClose), cancelled);
            if (command.Type == "move_ex" && ActionWindowOperations.AreaRect(command.Area, new(0, 0, 1000, 1000)) != new ActionWindowRect(250, 250, 750, 750)) throw new InvalidOperationException("enhanced move coordinates");
            if (command.Type == "set_trans" && ActionWindowOperations.Alpha(command.Alpha, 255) != 128) throw new InvalidOperationException("opacity conversion");
            var outputs = new Dictionary<string, object>();
            if (command.Type == "toggleTopMost") outputs["isTopmost"] = true;
            return new(true, outputs);
        }
    }

    private sealed class ProbeEdgeSession : IWindowEdgeSession
    {
        internal WindowEdgeSnapshot State = new(new(100, 100, 300, 300), new(100, 100, 300, 300), new(1, new(0, 0, 1000, 800), new(0, 0, 1000, 760))) { Cursor = new(500, 400) };
        public WindowEdgeSnapshot? Read(ActionWindowRect? hint) => State;
        public void Remember(ActionWindowRect shown, bool hidden) { }
        public void Move(ActionWindowRect bounds, WindowEdgeSnapshot snapshot, ActionWindowRect? clip) => State = State with { Bounds = bounds, Frame = bounds, NormalBounds = bounds };
        public void Visual(bool docked, ActionWindowBorder color) => State = State with { Topmost = docked };
        public bool Restored(WindowEdgeSnapshot state) => !state.Topmost;
        public void Release(bool restored) { }
    }

    private sealed class ProbeSimilarSource : IWindowSimilarSource
    {
        private static WindowSimilarSnapshot Snapshot(long handle) => new(handle, 1, 1, @"C:\probe.exe", "Frame", "", "", true, handle == 20, handle == 20);
        public WindowSimilarTarget Acquire(long handle) => new(Snapshot(handle), () => Snapshot(handle));
        public IReadOnlyList<WindowSimilarTarget> Capture(WindowSimilarTarget reference, Func<bool> cancelled) => [Acquire(30), Acquire(10), Acquire(20)];
    }
    private sealed class ProbeSimilarNative(bool deny) : IWindowOperationNative
    {
        public IWindowWaitNative Identity => throw new InvalidOperationException("pure similar probe");
        public long Foreground() => 10;
        public ActionWindowRect Bounds(long h) => throw new InvalidOperationException(); public ActionWindowRect WorkArea(long h) => throw new InvalidOperationException();
        public bool Topmost(long h) => false; public bool Maximized(long h) => false; public bool Minimized(long h) => h == 20; public byte Alpha(long h) => 255;
        public void Move(long h, ActionWindowRect r) => throw new InvalidOperationException(); public void Top(long h, bool on) => throw new InvalidOperationException(); public void Bottom(long h) => throw new InvalidOperationException();
        public void Show(long h, int command) { if (command == 3 && h != 20) throw new InvalidOperationException("restore maximized probe"); }
        public bool Activate(long h, Func<bool> current) => current();
        public void Close(long h) { if (deny && h == 20) throw new UnauthorizedAccessException("pure permission denial"); }
        public void Kill(long h, Action check) => throw new InvalidOperationException(); public void Transparency(long h, byte alpha, Action check) => throw new InvalidOperationException(); public void Border(long h, ActionWindowBorder color, Action check) => throw new InvalidOperationException();
    }

    private static ActionProgram WindowInformationSample(string mode)
    {
        var step = ActionModules.Create(ActionWindowInformation.Key); step.Inputs["which"].Value = mode;
        if (mode == "findWindow") { step.Inputs["procIdOrName"].Value = "app.exe"; step.Inputs["windowName"].Value = "Main"; }
        foreach (var p in ActionWindowInformation.Module.Outputs.Where(p => ActionWindowInformation.Uses(mode, p.Key, true))) step.Outputs[p.Key] = "i_" + p.Key;
        return new() { Variables = ActionWindowInformation.Module.Outputs.Select(p => new ActionVariable { Name = "i_" + p.Key, Type = p.Type }).ToList(), Steps = [step] };
    }
    private static ActionProgramWindow WindowInformationEditor(string mode, string reveal, bool input = false)
    {
        var editor = new ActionProgramWindow(WindowInformationSample(mode));
        void Reveal() => ((System.Windows.Controls.StackPanel)editor.FindName("ParameterPanel")).Children.OfType<FrameworkElement>()
            .LastOrDefault(child => Equals(child.Tag, reveal) && (!input || child is System.Windows.Controls.TextBox))?.BringIntoView();
        editor.Loaded += (_, _) => { ((System.Windows.Controls.TreeViewItem)((System.Windows.Controls.TreeView)editor.FindName("StepTree")).Items[0]).IsSelected = true; Reveal(); };
        editor.SizeChanged += (_, _) => Reveal(); return editor;
    }
    private sealed class ProbeWindowInformation : IActionWindowInformationSource
    {
        public long Foreground() => 1;
        public long Pointed() => 3;
        public long Ancestor(long handle, bool owner = false) => 1;
        public long FindTopCandidate(string className) => 1;
        public long FindChildCandidate(long parent, long after, string className) => after == 0 ? 2 : 0;
        public IReadOnlyList<long> TopWindows(Func<bool> cancelled) => [1];
        public IReadOnlyList<long> Children(long parent, Func<bool> cancelled) => parent == 1 ? [2, 3] : parent == 2 ? [3] : [];
        public ActionWindowNode? Read(long handle) => handle is >= 1 and <= 3 ? new(handle, handle == 1 ? "Main" : "Child", handle == 1 ? "Frame" : "Control", 42, "App", "C:\\App.exe", handle == 1 ? 0 : handle == 2 ? 1 : 2, true) : null;
        public ActionWindowAppearance Appearance(long handle, bool includeInvisibleBorder) => new(new(-200, -100, 200, 300), false, 1, 255, "");
    }
    private static ActionProgram NativeWindowSample(string target = "query")
    {
        var step = ActionModules.Create(ActionWindowWait.Key); step.Inputs["targetType"].Value = target; step.Inputs["hWnd"].Value = "$= 42L";
        step.Inputs["titleContains"].Value = "Doc"; step.Inputs["processName"].Value = "app.exe"; step.Inputs["className"].Value = "Frame";
        step.Inputs["timeoutSeconds"].Value = "$= 0.2"; step.Inputs["stopIfFail"].Value = "false";
        foreach (var p in ActionWindowWait.Module.Outputs) step.Outputs[p.Key] = "w_" + p.Key;
        var branch = ActionModules.Create("sys:if"); branch.Inputs["condition"].Value = "$= {w_isSuccess} && {w_hWnd} > 0 && {w_outcome} == \"matched\"";
        var url = ActionModules.Create("sys:openUrl"); url.Inputs["url"].Value = "https://example.com/"; branch.Then.Add(url);
        return new() { Variables = ActionWindowWait.Module.Outputs.Select(p => new ActionVariable { Name = "w_" + p.Key, Type = p.Type }).ToList(), Steps = [step, branch] };
    }
    private static ActionProgramWindow NativeWindowEditor(string target, string reveal, bool input = false)
    {
        var editor = new ActionProgramWindow(NativeWindowSample(target));
        void Reveal() => ((System.Windows.Controls.StackPanel)editor.FindName("ParameterPanel")).Children.OfType<FrameworkElement>()
            .LastOrDefault(child => Equals(child.Tag, reveal) && (!input || child is System.Windows.Controls.TextBox))?.BringIntoView();
        editor.Loaded += (_, _) => { ((System.Windows.Controls.TreeViewItem)((System.Windows.Controls.TreeView)editor.FindName("StepTree")).Items[0]).IsSelected = true; Reveal(); };
        editor.SizeChanged += (_, _) => Reveal(); return editor;
    }
    private sealed class ProbeNativeWindow(Func<ActionWindowScan> scan) : IActionWindowProbe
    {
        public bool Disposed { get; private set; }
        public ActionWindowScan Check(Func<bool> cancelled) => scan();
        public void Dispose() => Disposed = true;
    }
    private static ActionProgram KeyboardSample(bool allUp = false)
    {
        var step = ActionModules.Create(ActionKeyboardWait.Key); step.Inputs["waitingKeys"].Value = "A,LButton,wheel";
        step.Inputs["modifierKeys"].Value = "ctrl"; step.Inputs["maxWaitSeconds"].Value = "$= 0.2";
        step.Inputs["waitKeyUp"].Value = "true"; step.Inputs["stopIfFail"].Value = "false";
        step.Outputs = new() { ["isSuccess"] = "ok" };
        if (allUp) step.Inputs["operation"].Value = "waitAllKeyUp";
        else { step.Outputs["keyCode"] = "key"; step.Outputs["keyValue"] = "value"; step.Outputs["holdTimeMs"] = "hold"; }
        var branch = ActionModules.Create("sys:if"); branch.Inputs["condition"].Variable = "ok";
        var url = ActionModules.Create("sys:openUrl"); url.Inputs["url"].Value = "https://example.com/"; branch.Then.Add(url);
        return new() { Variables = [new() { Name = "ok", Type = ActionValueType.Boolean }, new() { Name = "key" },
            new() { Name = "value", Type = ActionValueType.Integer }, new() { Name = "hold", Type = ActionValueType.Integer }], Steps = [step, branch] };
    }
    private static ActionProgramWindow KeyboardEditor(bool allUp, string reveal)
    {
        var editor = new ActionProgramWindow(KeyboardSample(allUp));
        void Reveal() => ((System.Windows.Controls.StackPanel)editor.FindName("ParameterPanel")).Children.OfType<FrameworkElement>()
            .LastOrDefault(child => Equals(child.Tag, reveal))?.BringIntoView();
        editor.Loaded += (_, _) => { ((System.Windows.Controls.TreeViewItem)((System.Windows.Controls.TreeView)editor.FindName("StepTree")).Items[0]).IsSelected = true; Reveal(); };
        editor.SizeChanged += (_, _) => Reveal(); return editor;
    }
    private sealed class ProbeKeyboardSource(Action<ActionKeyboardState> emit) : IActionKeyboardSource
    {
        public bool Disposed { get; private set; }
        public Exception? Error => null;
        public void Start(ActionKeyboardState state) { state.Seed([162]); emit(state); }
        public void Dispose() => Disposed = true;
    }
    private static ActionProgram ClipboardImageSample()
    {
        var read = ActionModules.Create(ActionClipboardImage.Key); read.Inputs["stopIfFail"].Value = "false";
        read.Outputs = new() { ["output"] = "image", ["elapsedMs"] = "age", ["isSuccess"] = "ok" };
        var branch = ActionModules.Create("sys:if"); branch.Inputs["condition"].Variable = "ok";
        var write = ActionModules.Create(ActionClipboardWrite.Key); write.Inputs["type"].Value = "image"; write.Inputs["imageVar"].Variable = "image"; branch.Then.Add(write);
        return new() { Variables = [new() { Name = "image", Type = ActionValueType.Image }, new() { Name = "age", Type = ActionValueType.Integer }, new() { Name = "ok", Type = ActionValueType.Boolean }], Steps = [read, branch] };
    }
    private static ActionProgramWindow ClipboardImageEditor(string reveal)
    {
        var editor = new ActionProgramWindow(ClipboardImageSample());
        void Reveal() => ((System.Windows.Controls.StackPanel)editor.FindName("ParameterPanel")).Children.OfType<FrameworkElement>()
            .LastOrDefault(child => Equals(child.Tag, reveal))?.BringIntoView();
        editor.Loaded += (_, _) => { ((System.Windows.Controls.TreeViewItem)((System.Windows.Controls.TreeView)editor.FindName("StepTree")).Items[0]).IsSelected = true; Reveal(); };
        editor.SizeChanged += (_, _) => Reveal(); return editor;
    }

    private static ActionProgram ClipboardSample(string format)
    {
        var read = ActionModules.Create(ActionClipboardText.Key); read.Inputs["format"].Value = format; read.Inputs["customFormat"].Value = "Example.Text";
        read.Inputs["waitMs"].Value = "0"; read.Outputs = new() { ["isSuccess"] = "ok", ["output"] = "text", ["url"] = "url", ["elapsedMs"] = "age" };
        if (format == "Html") { read.Outputs["cleanHtml"] = "fragment"; read.Outputs["htmlDoc"] = "doc"; }
        var stop = ActionModules.Create("sys:stop"); stop.Inputs["return"].Value = format == "Html" ? "$= {fragment} + \":\" + {url} + \":\" + {age}" : "$= {text} + \":\" + {age}";
        return new() { Variables = [new() { Name = "ok", Type = ActionValueType.Boolean }, new() { Name = "text" }, new() { Name = "fragment" }, new() { Name = "doc" },
            new() { Name = "url" }, new() { Name = "age", Type = ActionValueType.Integer }], Steps = [read, stop] };
    }
    private static ActionProgramWindow ClipboardEditor(string format, string reveal)
    {
        var editor = new ActionProgramWindow(ClipboardSample(format));
        void Reveal() => ((System.Windows.Controls.StackPanel)editor.FindName("ParameterPanel")).Children.OfType<FrameworkElement>()
            .LastOrDefault(child => Equals(child.Tag, reveal))?.BringIntoView();
        editor.Loaded += (_, _) => { ((System.Windows.Controls.TreeViewItem)((System.Windows.Controls.TreeView)editor.FindName("StepTree")).Items[0]).IsSelected = true; Reveal(); };
        editor.SizeChanged += (_, _) => Reveal(); return editor;
    }

    private static ActionProgram AssignmentSample()
    {
        ActionProgramStep Assign(string source, string target, bool variable = false)
        {
            var step = ActionModules.Create(ActionAssignment.Key);
            step.Inputs["input"] = variable ? new() { Variable = source } : new() { Value = source };
            if (target.Length > 0) step.Outputs["output"] = target;
            return step;
        }
        var mutate = ActionModules.Create(ActionDataModules.DictionaryKey); mutate.Inputs["dict"].Variable = "copy";
        mutate.Inputs["key"].Value = "a"; mutate.Inputs["value"].Value = "changed";
        var stop = ActionModules.Create("sys:stop");
        stop.Inputs["return"].Value = "$= (string){original}[\"a\"] + \":\" + (string){copy}[\"a\"] + \":\" + {originalItems}[0] + \":\" + {text}.Replace(\"\\r\\n\", \"|\")";
        return new() { Variables = [new() { Name = "originalItems", Type = ActionValueType.List, DefaultValue = "one\ntwo\nthree" },
            new() { Name = "itemsCopy", Type = ActionValueType.List }, new() { Name = "original", Type = ActionValueType.Dictionary, DefaultValue = "a:old" },
            new() { Name = "copy", Type = ActionValueType.Dictionary }, new() { Name = "text" }],
            Steps = [Assign("originalItems", "itemsCopy", true), Assign("$= ((List<object>){itemsCopy}).Remove(\"one\")", ""),
                Assign("original", "copy", true), mutate, Assign("itemsCopy", "text", true), stop] };
    }

    private static ActionProgramWindow AssignmentEditor(int selected, string reveal)
    {
        var program = AssignmentSample();
        if (selected == 0) program.Steps[0].Inputs["input"] = new() { Value = "one\ntwo\nthree" };
        var editor = new ActionProgramWindow(program);
        void Reveal() => ((System.Windows.Controls.StackPanel)editor.FindName("ParameterPanel")).Children.OfType<FrameworkElement>()
            .LastOrDefault(child => Equals(child.Tag, reveal))?.BringIntoView();
        editor.Loaded += (_, _) => { ((System.Windows.Controls.TreeViewItem)((System.Windows.Controls.TreeView)editor.FindName("StepTree")).Items[selected]).IsSelected = true; Reveal(); };
        editor.SizeChanged += (_, _) => Reveal();
        return editor;
    }

    private static ActionProgram DictionarySample()
    {
        var set = ActionModules.Create(ActionDataModules.DictionaryKey); set.Inputs["dict"].Variable = "dict";
        set.Inputs["key"].Value = "count"; set.Inputs["value"].Value = "$= 42L";
        var query = ActionModules.Create(ActionDataModules.DictionaryKey); query.Inputs["type"].Value = "dictToQueryString";
        query.Inputs["dict"].Variable = "dict"; query.Outputs = new() { ["value"] = "query", ["isSuccess"] = "ok" };
        var stop = ActionModules.Create("sys:stop"); stop.Inputs["return"].Value = "$= {query} + \":\" + (long){dict}[\"count\"] + \":\" + {ok}";
        return new() { Variables = [new() { Name = "dict", Type = ActionValueType.Dictionary, DefaultValue = "q:a+b" },
            new() { Name = "query" }, new() { Name = "ok", Type = ActionValueType.Boolean }], Steps = [set, query, stop] };
    }

    private static ActionProgramWindow DictionaryEditor(int selected, string reveal)
    {
        var editor = new ActionProgramWindow(DictionarySample());
        void Reveal() => ((System.Windows.Controls.StackPanel)editor.FindName("ParameterPanel")).Children.OfType<FrameworkElement>()
            .LastOrDefault(child => Equals(child.Tag, reveal))?.BringIntoView();
        editor.Loaded += (_, _) => { ((System.Windows.Controls.TreeViewItem)((System.Windows.Controls.TreeView)editor.FindName("StepTree")).Items[selected]).IsSelected = true; Reveal(); };
        editor.SizeChanged += (_, _) => Reveal();
        return editor;
    }

    private static ActionProgram JsonModuleSample()
    {
        var extract = ActionModules.Create(ActionJsonExtract.Key); extract.Inputs["data"].Variable = "json";
        string[] paths = ["items", "date", "['Dot.Name']", "list:items[*]", "big"];
        for (int i = 0; i < paths.Length; i++) extract.Inputs["p" + i].Value = paths[i];
        extract.Outputs = new() { ["isSuccess"] = "ok", ["v0"] = "items", ["v1"] = "date", ["v2"] = "name", ["v3"] = "copy", ["v4"] = "big", ["rootToken"] = "raw" };
        var stop = ActionModules.Create("sys:stop");
        stop.Inputs["return"].Value = "$= string.Join(\",\", {items}) + \":\" + {date}.Year + \":\" + (string)((JObject){raw})[\"Dot.Name\"]"
            + " + \":\" + ((System.Numerics.BigInteger){big} + 1).ToString() + \":\" + (long)JsonConvert.DeserializeObject<JObject>(\"{\\\"n\\\":7}\")[\"n\"]";
        return new() { Variables = [new() { Name = "json", DefaultValue = "{\"items\":[\"a\",\"b\"],\"date\":\"2031-02-03T04:05:06Z\",\"Dot.Name\":\"dotted\",\"big\":9223372036854775808}" },
            new() { Name = "items", Type = ActionValueType.List }, new() { Name = "date", Type = ActionValueType.DateTime }, new() { Name = "name" },
            new() { Name = "copy", Type = ActionValueType.List }, new() { Name = "big", Type = ActionValueType.Any }, new() { Name = "raw", Type = ActionValueType.Any },
            new() { Name = "ok", Type = ActionValueType.Boolean }], Steps = [extract, stop] };
    }

    private static ActionProgramWindow JsonModuleEditor(string reveal)
    {
        var editor = new ActionProgramWindow(JsonModuleSample());
        void Reveal() => ((System.Windows.Controls.StackPanel)editor.FindName("ParameterPanel")).Children.OfType<FrameworkElement>()
            .LastOrDefault(child => Equals(child.Tag, reveal))?.BringIntoView();
        editor.Loaded += (_, _) => { ((System.Windows.Controls.TreeViewItem)((System.Windows.Controls.TreeView)editor.FindName("StepTree")).Items[0]).IsSelected = true; Reveal(); };
        editor.SizeChanged += (_, _) => Reveal();
        return editor;
    }

    private static ActionProgram TypedTextSample()
    {
        var count = ActionModules.Create("sys:textCounter"); count.Inputs["content"].Variable = "input";
        count.Outputs = new() { ["line"] = "lines", ["char"] = "chars", ["visableChar"] = "visible", ["cnChar"] = "han" };
        var format = ActionModules.Create("sys:formatString"); format.Inputs["formatString"].Value = "{0:D}/{1:D}/{2:D}/{3:D}/{4:yyyy-MM-dd}";
        var names = new[] { "lines", "chars", "visible", "han", "date" };
        for (int i = 0; i < names.Length; i++) format.Inputs["p" + i].Variable = names[i];
        format.Outputs["output"] = "report";
        var stop = ActionModules.Create("sys:stop"); stop.Inputs["return"].Value = "$= {report} + \"/\" + ({large} + 1).ToString()";
        return new() { Variables = [new() { Name = "input", DefaultValue = "中文\nabc" }, new() { Name = "date", Type = ActionValueType.DateTime, DefaultValue = "2031-02-03" },
            new() { Name = "lines", Type = ActionValueType.Integer }, new() { Name = "chars", Type = ActionValueType.Integer },
            new() { Name = "visible", Type = ActionValueType.Integer }, new() { Name = "han", Type = ActionValueType.Integer }, new() { Name = "report" },
            new() { Name = "large", Type = ActionValueType.Integer, DefaultValue = "9007199254740993" }], Steps = [count, format, stop] };
    }

    private static ActionProgramWindow TypedTextEditor(int selected, string reveal)
    {
        var editor = new ActionProgramWindow(TypedTextSample());
        void Reveal() => ((System.Windows.Controls.StackPanel)editor.FindName("ParameterPanel")).Children.OfType<FrameworkElement>()
            .LastOrDefault(child => Equals(child.Tag, reveal))?.BringIntoView();
        editor.Loaded += (_, _) => { ((System.Windows.Controls.TreeViewItem)((System.Windows.Controls.TreeView)editor.FindName("StepTree")).Items[selected]).IsSelected = true; Reveal(); };
        editor.SizeChanged += (_, _) => Reveal();
        return editor;
    }

    private static ActionProgram StringProcessSample()
    {
        ActionProgramStep Step(string method)
        {
            var step = ActionModules.Create(ActionStringProcess.Key); step.Inputs["method"].Value = method;
            step.Inputs["data"].Variable = "text"; step.Outputs["output"] = "text"; return step;
        }
        var decode = Step("urlDecode"); decode.Inputs["srcEncoding"].Value = "gbk";
        var part = Step("substring"); part.Inputs["start"].Value = "$= 1";
        var pad = Step("padLeft"); pad.Inputs["totalWidth"].Value = "$= {width}"; pad.Inputs["paddingChar"].Value = "*";
        var stop = ActionModules.Create("sys:stop"); stop.Inputs["return"].Variable = "text";
        return new() { Variables = [new() { Name = "text", DefaultValue = "%D6%D0%CE%C4" },
            new() { Name = "width", Type = ActionValueType.Number, DefaultValue = "$= 2 + 2" }], Steps = [decode, part, pad, stop] };
    }

    private static ActionProgramWindow StringProcessEditor(int selected, string reveal)
    {
        var editor = new ActionProgramWindow(StringProcessSample());
        void Reveal() => ((System.Windows.Controls.StackPanel)editor.FindName("ParameterPanel")).Children.OfType<FrameworkElement>()
            .LastOrDefault(child => Equals(child.Tag, reveal))?.BringIntoView();
        editor.Loaded += (_, _) => { ((System.Windows.Controls.TreeViewItem)((System.Windows.Controls.TreeView)editor.FindName("StepTree")).Items[selected]).IsSelected = true; Reveal(); };
        editor.SizeChanged += (_, _) => Reveal();
        return editor;
    }

    private static ActionProgram TextModuleSample(string mode = "1")
    {
        var regex = ActionModules.Create("sys:regexExtract"); regex.Inputs["getGroup"].Value = mode; regex.Inputs["data"].Variable = "text";
        regex.Inputs["pattern"].Value = "([a-z])(\\d)"; regex.Outputs = new() { ["matches"] = "list", [mode == "1" ? "matchObj" : "matchesCollection"] = "raw" };
        var join = ActionModules.Create("sys:joinList"); join.Inputs["list"].Variable = "list"; join.Outputs["output"] = "text";
        var replace = ActionModules.Create("sys:strReplace"); replace.Inputs["input"].Variable = "text"; replace.Inputs["old"].Value = ","; replace.Inputs["new"].Value = "|"; replace.Outputs["output"] = "text";
        var split = ActionModules.Create("sys:splitString"); split.Inputs["data"].Variable = "text"; split.Inputs["separator"].Value = "|"; split.Outputs["output"] = "list";
        var stop = ActionModules.Create("sys:stop"); stop.Inputs["return"].Value = mode == "1"
            ? "$= ((System.Text.RegularExpressions.Match){raw}).Groups[2].Value + \":\" + string.Join(\",\", {list})"
            : "$= ((System.Text.RegularExpressions.MatchCollection){raw}).Count.ToString() + \":\" + string.Join(\",\", {list})";
        return new() { Variables = [new() { Name = "text", DefaultValue = "a1 b2" }, new() { Name = "list", Type = ActionValueType.List },
            new() { Name = "raw", Type = ActionValueType.Any }], Steps = [regex, join, replace, split, stop] };
    }

    private static ActionProgramWindow TextModuleEditor(int selected, string mode, string reveal)
    {
        var program = TextModuleSample(mode);
        if (selected == 2) { program.Steps[2].Inputs["type"].Value = "batch"; program.Steps[2].Inputs["batchReplaceData"].Value = ",|||\n1|one"; }
        var editor = new ActionProgramWindow(program);
        void Reveal() => ((System.Windows.Controls.StackPanel)editor.FindName("ParameterPanel")).Children.OfType<FrameworkElement>()
            .FirstOrDefault(child => Equals(child.Tag, reveal))?.BringIntoView();
        editor.Loaded += (_, _) => { ((System.Windows.Controls.TreeViewItem)((System.Windows.Controls.TreeView)editor.FindName("StepTree")).Items[selected]).IsSelected = true; Reveal(); };
        editor.SizeChanged += (_, _) => Reveal();
        return editor;
    }

    private static (ActionDefinition Action, ActionProgramStep Block) InlineAppointmentSample()
    {
        var program = ActionModules.SearchSelection(); var block = ActionModules.Create(ActionAppointment.StepsModule);
        block.Inputs["capture"].Value = "[\"selectedText\",\"encodedText\",\"selected\"]";
        block.Then.Add(program.Steps[1]); program.Steps[1] = block;
        return (new() { Name = Strings.Get("Flow_ScheduleSteps"), Content = program }, block);
    }

    private static ActionLibraryDocument HotkeyActionSample()
    {
        var document = PanelActionSample(); var scene = document.Scenes[0]; var action = document.Actions[0];
        document.HotkeyTriggers.Clear();
        document.HotkeyTriggers.AddRange([new() { ActionId = action.Id, Hotkey = "Ctrl+Alt+F9", InputParameter = "global" },
            new() { ActionId = action.Id, Hotkey = "Ctrl+Alt+F9", SceneId = scene.Id, InputParameter = "search" },
            new() { ActionId = action.Id, Hotkey = "Ctrl+Alt+F9", SceneId = scene.Id, InputParameter = "home" }]);
        return document;
    }

    private static ActionLibraryDocument PanelActionSample()
    {
        var document = StartupActionSample();
        var scene = new ActionScene { Name = Strings.Get("Flow_GestureScenes"), Process = "notepad" };
        var global = new ActionPanelGroup { Name = Strings.Get("Flow_DefaultPanelGroup") };
        var local = new ActionPanelGroup { Name = Strings.Get("Flow_PanelGroups"), SceneId = scene.Id };
        document.Scenes.Add(scene); document.PanelGroups.AddRange([global, local]);
        document.PanelLocations.AddRange([new() { ActionId = document.Actions[0].Id, GroupId = global.Id, InputParameter = "a&b" },
            new() { ActionId = document.Actions[0].Id, GroupId = local.Id, Label = Strings.Get("Flow_ActionParameter"), InputParameter = "local" }]);
        return document;
    }

    private static ActionPanelWindow PanelActionEditor(int tab, bool editing = true)
    {
        var document = PanelActionSample(); var usage = new Dictionary<string, PanelUsageStore.TileUsage>();
        document.PanelGroups[0].Name = "Tools";
        PanelUsageStore.RecordClick(usage, ActionPanelLayout.UsageKey(document.PanelLocations[0].Id), DateTimeOffset.Now.ToUnixTimeMilliseconds());
        var direct = new ActionPanelLocation { GroupId = document.PanelGroups[0].Id, DirectLaunch = new()
        {
            Name = "explorer.exe", Operation = new() { Target = @"C:\Windows\explorer.exe" }, AfterDelayMs = 200,
        } };
        document.PanelLocations.Add(direct);
        document.PanelLocations.AddRange(document.Actions.Skip(1).Take(3).Select(action =>
            new ActionPanelLocation { GroupId = direct.GroupId, ActionId = action.Id }));
        var common = new ActionPanelGroup { Name = Strings.Get("Panel_Common") };
        document.PanelGroups.Add(common);
        document.PanelLocations.AddRange(document.Actions.Take(4).Select(action =>
            new ActionPanelLocation { GroupId = common.Id, ActionId = action.Id }));
        var editor = new ActionPanelWindow(document, usage, usage.Clear, groupId: direct.GroupId, locationId: editing ? direct.Id : null);
        editor.Loaded += (_, _) => ((System.Windows.Controls.TabControl)editor.FindName("Tabs")).SelectedIndex = tab;
        return editor;
    }

    private static ActionProgram OutputTextSample(string method)
    {
        var step = ActionModules.Create(ActionOutputText.Key); step.Inputs["method"].Value = method;
        step.Inputs["content"].Value = "Clockwork 中文 🙂\n+ ^ % { }"; step.Outputs["isSuccess"] = "ok";
        step.Inputs["hideInHistory"].Value = "true"; step.Inputs["appendReturn"].Value = "true";
        return new() { Variables = [new() { Name = "ok", Type = ActionValueType.Boolean }], Steps = [step] };
    }
    private static ActionProgram SendKeysSample()
    {
        var step = ActionModules.Create(ActionSendKeys.Key); step.Inputs["keys"].Value = "^(kc){LEFT 2}{+}中文";
        return new() { Steps = [step] };
    }
    private static ActionProgram KeyInputSample()
    {
        var step = ActionModules.Create(ActionKeyInput.Key); step.Inputs["keys"].Value = new ActionKeyboardChord([0xa3, 0x5b], [0x48]).Serialize(); step.Inputs["repeat"].Value = "2"; step.Inputs["holdMs"].Value = "50";
        return new() { Steps = [step] };
    }
    private static ActionProgram StepGroupSample(bool parallel = false, bool waitAny = false, bool cancelRemaining = false)
    {
        var group = ActionModules.Create(ActionStepGroup.Key); group.Inputs["skipErr"].Value = "true"; group.Inputs["skipWhenDebugging"].Value = "true";
        group.Inputs["useMultiThread"].Value = parallel.ToString();
        group.Inputs["waitAny"].Value = waitAny.ToString(); group.Inputs["cancelRemainingOnWaitAny"].Value = cancelRemaining.ToString();
        group.Outputs["isSuccess"] = "ok"; group.Outputs["errorMessage"] = "error";
        var stop = ActionModules.Create("sys:stop"); stop.Inputs["isError"].Value = "true"; stop.Inputs["return"].Value = "group failure"; group.Then.Add(stop);
        var after = ActionModules.Create("sys:openUrl"); after.Inputs["url"].Value = "https://example.com/after-group";
        if (parallel) { var sibling = ActionModules.Create("sys:openUrl"); sibling.Inputs["url"].Value = "https://example.com/sibling"; group.Then.Add(sibling); }
        return new() { Variables = [new() { Name = "ok", Type = ActionValueType.Boolean }, new() { Name = "error" }], Steps = [group, after] };
    }
    private static void CheckWaitAnyLifetime()
    {
        using var entered = new ManualResetEventSlim(); using var release = new ManualResetEventSlim();
        var group = ActionModules.Create(ActionStepGroup.Key);
        group.Inputs["useMultiThread"].Value = "true"; group.Inputs["waitAny"].Value = "true"; group.Inputs["cancelRemainingOnWaitAny"].Value = "true";
        var send = ActionModules.Create(ActionSendKeys.Key); send.Inputs["keys"].Value = "a";
        var winner = ActionModules.Create("sys:openUrl"); winner.Inputs["url"].Value = "https://example.com/winner"; group.Then.AddRange([send, winner]);
        var runtime = new ActionRuntime(); ActionFlowResult result; int observed = 0;
        try
        {
            result = runtime.Run(new() { Name = "WaitAny probe", Content = new ActionProgram { Steps = [group] } }, new() {
                OpenUrl = _ => { if (!entered.Wait(TimeSpan.FromSeconds(15))) throw new InvalidOperationException("branch admission"); },
                SendKeys = (_, canceled) => {
                    entered.Set(); if (!SpinWait.SpinUntil(canceled, TimeSpan.FromSeconds(15))) throw new InvalidOperationException("branch cancellation");
                    Interlocked.Exchange(ref observed, 1); if (!release.Wait(TimeSpan.FromSeconds(15))) throw new InvalidOperationException("branch cleanup");
                },
            });
            if (!result.Completed || result.BackgroundCompletion == null || result.BackgroundCompletion.IsCompleted || !runtime.IsRunning)
                throw new InvalidOperationException("WaitAny linear completion");
        }
        finally { release.Set(); }
        var final = result.BackgroundCompletion!.WaitAsync(TimeSpan.FromSeconds(15)).GetAwaiter().GetResult();
        if (!final.Completed || final.Cancelled || runtime.IsRunning || Volatile.Read(ref observed) != 1 || final.BackgroundCompletion != null)
            throw new InvalidOperationException("WaitAny lifetime completion");
    }
    private static ActionWaitOptions EachProgressOptions(string title) => new(new(title, "", "", "1/2", ""), "BottomRight", 16, 12, false, 0, "NotActivatable", "");
    private sealed class ProbeScriptDebugDesktop : IActionScriptDebugDesktop
    {
        internal bool CanRestore = true;
        public void CaptureTarget() { }
        public bool RestoreTarget(bool required) => CanRestore;
        public void ShowEditor(Window window) { }
        public void Dispose() { }
    }
    private static ActionScriptWindow ScriptDebugSample(int tab, bool blocked = false, bool options = false)
    {
        const string arithmetic = "int Main()\n{\n int value = 2;\n return Add(value);\n}\nint Add(int value)\n{\n return value + 1;\n}";
        var action = new ActionDefinition { Name = Strings.Get("Script_Title"), Content = new ScriptOperation { Source = blocked ? "string Main()\n{\n string value = \"selected\";\n return qk.Selection.GetText();\n}" : arithmetic, TimeoutSeconds = 0 } };
        var desktop = new ProbeScriptDebugDesktop { CanRestore = !blocked }; ActionScriptDebugSession? debug = null;
        Task<ActionFlowResult> Run(ActionDefinition value, ActionLibraryDocument document, ActionScriptRunOptions options)
        {
            debug = options.Debug;
            return new ActionRuntime().RunAsync(value, new() { OpenUrl = _ => { }, IsCancelled = options.IsCancelled, ScriptDebug = options.Debug,
                BeforeScriptForeground = options.BeforeForeground, ReadScriptSelectionText = (_, _, _, _) => "selected" }, document);
        }
        var editor = new ActionScriptWindow(action, new() { Actions = [action] }, Run, desktop);
        void Click(string name) => ((System.Windows.Controls.Button)editor.FindName(name)).RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
        var source = (ICSharpCode.AvalonEdit.TextEditor)editor.FindName("SourceBox"); source.TextArea.Caret.Line = 4;
        if (options)
        {
            editor.SetSourceBreakpointOptions(3, new("$= false"));
            editor.SetSourceBreakpointOptions(4, new("$= {value} == 2"));
            editor.SetSourceBreakpointOptions(8, new(LogMessage: "helper"));
        }
        else Click("BreakpointButton");
        Click("DebugButton");
        void Wait(Func<bool> ready)
        {
            var frame = new System.Windows.Threading.DispatcherFrame(); var deadline = Environment.TickCount64 + 12000;
            var timer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(10) };
            timer.Tick += (_, _) => { if (ready() || Environment.TickCount64 >= deadline) frame.Continue = false; };
            timer.Start(); try { System.Windows.Threading.Dispatcher.PushFrame(frame); } finally { timer.Stop(); }
            if (!ready()) { Click("StopButton"); throw new InvalidOperationException("source debug sample did not reach its state"); }
        }
        Wait(() => debug?.State.Pause != null && ((System.Windows.Controls.DataGrid)editor.FindName("DebugVariables")).Items.Count > 0);
        if (blocked) { Click("StepIntoButton"); Wait(() => ((System.Windows.Controls.Button)editor.FindName("RetryForegroundButton")).Visibility == Visibility.Visible); }
        else if (tab == 2)
        {
            var id = debug!.State.Pause!.Id; Click("StepIntoButton");
            Wait(() => debug.State.Pause is { } next && next.Id != id && ((System.Windows.Controls.ListBox)editor.FindName("DebugStack")).Items.Count == 2);
        }
        if (tab > 0) ((TabControl)editor.FindName("Tabs")).SelectedItem = editor.FindName(tab == 1 ? "DebugVariablesTab" : "DebugStackTab");
        return editor;
    }
    private static ActionProgramWindow DebugSample(bool paused, bool parallel = false)
    {
        var program = ActionModules.SearchSelection();
        if (parallel)
        {
            var group = ActionModules.Create(ActionStepGroup.Key); group.Inputs["useMultiThread"].Value = "true";
            var child = ActionModules.Create("sys:openUrl"); child.Inputs["url"].Value = "https://example.com"; group.Then.Add(child);
            program.Steps.Insert(0, group);
        }
        ActionDebugSession? session = null;
        Task<ActionFlowResult> Run(ActionDefinition action, ActionLibraryDocument document, ActionDebugSession debug, ActionTraceSession trace)
        { session = debug; return new ActionRuntime().RunAsync(action, new() { Debug = debug, Trace = trace, OpenUrl = _ => { }, ReadSelectedText = (_, _) => new(true, "sample") }, document); }
        var window = new ActionProgramWindow(program, new(DebugRunner: Run));
        ((TabControl)window.FindName("ProgramTabs")).SelectedItem = window.FindName("DebugTab");
        if (paused)
        {
            ((System.Windows.Controls.Button)window.FindName("DebugStartButton")).RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
            bool WaitPause(Func<bool> ready) => SpinWait.SpinUntil(ready, TimeSpan.FromSeconds(5));
            if (!WaitPause(() => session?.State.Pause != null)) { session?.Stop(); window.Close(); throw new InvalidOperationException("debug sample first pause"); }
            if (parallel)
            {
                var first = session!.State.Pause!.FrameId; session.Resume(ActionDebugCommand.Into);
                if (!WaitPause(() => session.State.Pause is { } next && next.FrameId != first)) { session.Stop(); window.Close(); throw new InvalidOperationException("debug sample parallel return"); }
            }
            window.WindowState = WindowState.Normal; window.RefreshDebug();
        }
        return window;
    }

    private static ActionTraceWindow CallTraceSample()
    {
        var document = ActionCallSample(); var caller = document.Actions[0];
        ((ActionProgram)caller.Content).Steps[0].Inputs["debug"].Value = "true";
        ActionTraceReport? report = null;
        var result = new ActionRuntime().Run(caller, new() { OpenUrl = _ => { }, ReportTrace = value => report = value }, document);
        if (!result.Completed || report == null) throw new InvalidOperationException("called trace sample");
        return new ActionTraceWindow(report.ActionName, report.Trace, report.InvocationId);
    }

    private static ActionTraceWindow TraceSample(bool values)
    {
        var action = new ActionDefinition { Name = Strings.Get("Flow_AddSearch"), Content = ActionModules.SearchSelection() };
        var trace = new ActionTraceSession(values);
        new ActionRuntime().Run(action, new() { Trace = trace, OpenUrl = _ => { }, ReadSelectedText = (_, _) => new(true, "Clockwork trace sample") });
        return new ActionTraceWindow(action.Name, trace);
    }

    private static ActionProgram EachSample(string mode, bool local = false, bool any = false)
    {
        var each = ActionModules.Create(ActionEach.Key); each.Inputs["input"].Value = "[\"alpha\",\"beta\"]"; each.Inputs["useMultiThread"].Value = mode;
        each.Inputs["threadDelay"].Value = "0"; each.Inputs["useLocalContext"].Value = local.ToString(); each.Inputs["waitAny"].Value = any.ToString();
        if (mode == "0") each.Inputs["progressBarTitle"].Value = Strings.Get("Flow_EachProgressTitle");
        each.Outputs["item"] = "item"; each.Outputs["count"] = "index"; each.Outputs["isSuccess"] = "ok";
        var assign = ActionModules.Create(ActionAssignment.Key); assign.Inputs["input"].Value = "child"; assign.Outputs["output"] = "text";
        var inside = ActionModules.Create("sys:openUrl"); inside.Inputs["url"].Value = "$$https://example.com/{item}/{text}"; each.Then.AddRange([assign, inside]);
        var after = ActionModules.Create("sys:openUrl"); after.Inputs["url"].Value = "$$https://example.com/after/{text}";
        return new() { Variables = [new() { Name = "item", Type = ActionValueType.Any }, new() { Name = "index", Type = ActionValueType.Integer }, new() { Name = "ok", Type = ActionValueType.Boolean }, new() { Name = "text", DefaultValue = "parent" }], Steps = [each, after] };
    }
    private sealed class ProbeEachProgress : IActionWaitWindow
    {
        public int Updates, Disposals;
        public bool IsClosed { get; private set; } = true;
        public string SelectedOperation => "";
        public void Show(ActionWaitOptions options) { if (options.StopActionIfClose || options.Appearance.ButtonText.Length != 0) throw new InvalidOperationException("progress presentation"); IsClosed = false; }
        public void Update(ActionWaitAppearance appearance) { ActionWaitWindow.ProgressValue(appearance.Progress); Updates++; }
        public void Close() => IsClosed = true;
        public void Dispose() { Disposals++; Close(); }
    }
    private static void CheckEachContexts()
    {
        foreach (var (mode, local) in new[] { ("0", false), ("1", false), ("1", true) })
        {
            var progress = new ProbeEachProgress(); var calls = new System.Collections.Concurrent.ConcurrentQueue<string>();
            var result = new ActionRuntime().Run(new() { Name = "Each context probe", Content = EachSample(mode, local) }, new() { OpenUrl = calls.Enqueue, CreateWaitWindow = (_, _) => progress });
            if (result.BackgroundCompletion != null) result = result.BackgroundCompletion.WaitAsync(TimeSpan.FromSeconds(15)).GetAwaiter().GetResult();
            if (!result.Completed || calls.Count != 3 || !Equals(result.Variables["text"], local ? "parent" : "child") || !Equals(result.Variables["index"], 1L)
                || !calls.Last().EndsWith("/after/" + (local ? "parent" : "child"), StringComparison.Ordinal)) throw new InvalidOperationException("Each context/continuation");
            if (mode == "0" && (progress.Updates != 2 || progress.Disposals != 1)) throw new InvalidOperationException("Each serial progress lifetime");
            if (mode == "1" && !result.Events.Any(item => item.Concurrent && item.SuppressDebug && item.LoopPath.Count == 1)) throw new InvalidOperationException("Each iteration trace");
        }
    }
    private static ActionProgram MouseSample(string mode)
    {
        var step = ActionModules.Create(ActionMouse.Key); step.Inputs["type"].Value = mode;
        step.Inputs["x"].Value = "-100"; step.Inputs["y"].Value = "20"; step.Inputs["xy"].Value = "$$50%,{half}"; step.Inputs["xyForWin"].Value = "$$50%,{half}";
        step.Inputs["extAction"].Value = "leftDbClick"; step.Inputs["restoreMousePos"].Value = "true";
        foreach (var port in ActionMouse.Module.Outputs.Where(p => ActionMouse.Uses(mode, p.Key, true))) step.Outputs[port.Key] = port.Key;
        return new() { Variables = ActionMouse.Module.Outputs.Select(p => new ActionVariable { Name = p.Key, Type = p.Type })
            .Concat([new ActionVariable { Name = "half", DefaultValue = "50%" }]).ToList(), Steps = [step] };
    }
    private static ActionProgramWindow MouseEditor(string mode)
    {
        var editor = new ActionProgramWindow(MouseSample(mode));
        editor.Loaded += (_, _) => ((System.Windows.Controls.TreeViewItem)((System.Windows.Controls.TreeView)editor.FindName("StepTree")).Items[0]).IsSelected = true;
        return editor;
    }
    private sealed class ProbeMouse : IActionMouse
    {
        internal ActionMousePoint Position = new(300, 400);
        public ActionMouseSnapshot Current() => new(Position, "IBeam");
        public ActionMousePoint PrimarySize() => new(1920, 1080);
        public void Move(ActionMousePoint position) => Position = position;
        public void Click(string button, int count) { if (button != "left" || count is not (1 or 2)) throw new InvalidOperationException("mouse click probe"); }
        public void Button(string button, bool down) { if (button != "left") throw new InvalidOperationException("mouse button probe"); }
        public void Scroll(long horizontal, long vertical) { if (horizontal != -100 || vertical != 20) throw new InvalidOperationException("mouse scroll probe"); }
        public ActionWindowRect Window(long handle) => new(-1000, 100, -200, 700);
        public void Modifier(ushort key, bool down) { if (key is not (0x10 or 0x11)) throw new InvalidOperationException("mouse modifier probe"); }
    }
    private static ActionProgram KeyOperationSample(string mode)
    {
        var step = ActionModules.Create(ActionKeyOperation.Key); step.Inputs["type"].Value = mode; step.Inputs["key"].Value = mode == "get_key_state" ? "CapsLock" : "RControlKey";
        if (mode == "get_key_state") { step.Outputs["isDown"] = "down"; step.Outputs["isToggled"] = "locked"; }
        var program = new ActionProgram { Variables = [new() { Name = "down", Type = ActionValueType.Boolean }, new() { Name = "locked", Type = ActionValueType.Boolean }], Steps = [step] };
        if (mode == "key_down") { var release = ActionModules.Create(ActionKeyOperation.Key); release.Inputs["type"].Value = "key_up"; release.Inputs["key"].Value = "RControlKey"; program.Steps.Add(release); }
        return program;
    }
    private static ActionProgramWindow KeyOperationEditor(string mode)
    {
        var editor = new ActionProgramWindow(KeyOperationSample(mode));
        editor.Loaded += (_, _) => ((System.Windows.Controls.TreeViewItem)((System.Windows.Controls.TreeView)editor.FindName("StepTree")).Items[0]).IsSelected = true;
        return editor;
    }
    private sealed class ProbeKeyOperations : IActionKeyOperations
    {
        internal readonly List<string> Calls = [];
        public ActionKeyState State(ushort key, bool actual) { Calls.Add("state"); if (key != 0x14 || actual) throw new InvalidOperationException("key state request"); return new(true, true); }
        public void SetKey(ushort key, bool down) { if (key != 0xa3) throw new InvalidOperationException("key request"); Calls.Add(down ? "down" : "up"); }
        public void SetVirtual(bool down, long keepMs) { if (keepMs != (down ? 1000 : 0)) throw new InvalidOperationException("virtual key request"); Calls.Add(down ? "v1-down" : "v1-up"); }
    }
    private static ActionProgramWindow KeyInputEditor(bool expanded)
    {
        var editor = new ActionProgramWindow(KeyInputSample());
        editor.Loaded += (_, _) => {
            ((System.Windows.Controls.TreeViewItem)((System.Windows.Controls.TreeView)editor.FindName("StepTree")).Items[0]).IsSelected = true;
            if (expanded) {
                var key = ((System.Windows.Controls.Panel)editor.FindName("ParameterPanel")).Children.OfType<ActionKeyChordEditor>().Single();
                ((System.Windows.Controls.Panel)key.Children[1]).Children.OfType<System.Windows.Controls.Button>().Single(b => Equals(b.Tag, "pick")).RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
            }
        };
        return editor;
    }
    private sealed class ProbeKeyInput : IActionKeyInputSession
    {
        internal int Strokes; internal bool Disposed;
        public void Stroke(ActionKeyboardChord chord, long holdMs, Func<int, bool> wait) { if (chord.Keys.Single() != 0x48 || holdMs != 50) throw new InvalidOperationException("recorded key request"); Strokes++; }
        public void Dispose() => Disposed = true;
    }
    private static ActionProgramWindow SendKeysEditor()
    {
        var editor = new ActionProgramWindow(SendKeysSample());
        editor.Loaded += (_, _) => ((System.Windows.Controls.TreeViewItem)((System.Windows.Controls.TreeView)editor.FindName("StepTree")).Items[0]).IsSelected = true;
        return editor;
    }
    private static ActionProgramWindow OutputTextEditor(string method)
    {
        var editor = new ActionProgramWindow(OutputTextSample(method));
        editor.Loaded += (_, _) => ((System.Windows.Controls.TreeViewItem)((System.Windows.Controls.TreeView)editor.FindName("StepTree")).Items[0]).IsSelected = true;
        return editor;
    }
    private sealed class ProbeTextOutput : IActionTextOutputSession
    {
        internal int Pastes, Scalars, Returns; internal bool Disposed;
        private sealed class Lease : IDisposable { public void Dispose() { } }
        public IDisposable EnterPaste() => new Lease();
        public void Prepare() { }
        public void CheckTarget() { }
        public void ClipboardReady() { }
        public void Paste() => Pastes++;
        public void Text(string scalar) => Scalars++;
        public void Return() => Returns++;
        public void Dispose() => Disposed = true;
    }
    private static ActionLibraryWindow LaunchActionEditor(LaunchOperation operation)
    {
        var library = new ActionLibrary(Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".json"));
        library.Save(new() { Actions = [new() { Name = Strings.Get(operation is StartProgramOperation ? "Kind_app" : operation is OpenFileOperation ? "Action_OpenFile" : "Action_OpenFolder"), Content = operation }] });
        return new(library, _ => { }, _ => null);
    }

    private static ActionProgram ExplorerPathSample(bool set)
    {
        var step = ActionModules.Create(ActionExplorerPath.Key); step.Inputs["operation"].Value = set ? "setPath" : "getPath";
        step.Inputs["path"].Value = "$= @\"C:\\Tools\"";
        step.Outputs = new() { ["isSuccess"] = "ok", ["output"] = "current", ["allPathList"] = "all", ["lastPath"] = "last" };
        return new() { Variables = [new() { Name = "ok", Type = ActionValueType.Boolean }, new() { Name = "current" }, new() { Name = "all", Type = ActionValueType.List }, new() { Name = "last" }], Steps = [step] };
    }
    private static ActionUserInputWindow UserInputSample(string type, bool longPrompt = false, bool required = false)
    {
        var culture = System.Globalization.CultureInfo.ReadOnly((System.Globalization.CultureInfo)System.Globalization.CultureInfo.CurrentCulture.Clone());
        string prompt = Strings.Get("Flow_InputSeed");
        if (longPrompt) prompt = string.Join('\n', Enumerable.Repeat(prompt, 100));
        string value = required ? "" : type == "date_time" ? "2026-11-12 09:10:11" : type == "number" ? 1234.5.ToString(culture)
            : type == "multiline" ? string.Join('\n', Enumerable.Repeat(Strings.Get("Flow_InputSeed"), longPrompt ? 80 : 4)) : Strings.Get("Flow_InputSeed");
        var request = new ActionUserInputRequest(type, prompt, value, "", "", "", required, "CenterScreen", false, false, false,
            "", 14, "NO_CONTROL", "# " + Strings.Get("Flow_WaitHelp"), false, Strings.Get("Flow_UserInput"), culture);
        var window = new ActionUserInputWindow(request, () => false, placeWindow: false);
        if (required) window.Loaded += (_, _) => ((System.Windows.Controls.Button)window.FindName("AcceptButton")).RaiseEvent(new System.Windows.RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
        return window;
    }
    private static ActionSelectWindow UserSelectSample(string type,bool filtered=false,bool longContent=false,bool noKeyboard=false)
    {
        var items=ActionSelect.Items(string.Join('\n',Enumerable.Range(0,longContent?100:14).Select(i=>$"[fa:Solid_Gear]{Strings.Get("Flow_SelectItems")} {i}|value-{i}")));
        string operations="[=][fa:Solid_Pen]!"+Strings.Get("Btn_Edit")+"|edit";
        operations+="\n[=]"+Strings.Get("Btn_Run")+"|run\n"+Strings.Get("Btn_Edit")+"|inspect";
        if(longContent)operations=string.Join('\n',Enumerable.Range(0,32).Select(i=>$"[=]!{Strings.Get("Btn_Edit")} {i}|edit-{i}"));
        var request=new ActionSelectRequest(type,Strings.Get("Flow_SelectSeed"),longContent?string.Join('\n',Enumerable.Repeat(Strings.Get("Flow_SelectQuick"),100)):Strings.Get("Flow_SelectFilterAuto"),
            items,new[]{0,2}.Take(type=="single"?1:2).ToArray(),"CenterScreen","","0",0,noKeyboard,false,"auto","","NO_CONTROL",false,false,true,false,
            ActionSelect.Operations(operations),longContent?36:14,"",16,"# "+Strings.Get("Flow_WaitHelp"));
        var window=new ActionSelectWindow(request,()=>false,placeWindow:false);
        if(filtered)window.SetFilter("!2");return window;
    }
    private static ActionNotificationWindow NotificationSample(string type, bool compact = false, bool buttons = false)
    {
        string message = buttons ? string.Join("\n", Enumerable.Repeat(Strings.Get("Flow_NotifyDefaultsTip"), 20)) : Strings.Get("Flow_NotifyDefaultsTip");
        string click = buttons ? "@buttons\n" + Strings.Get("Flow_NotifyClick") + "|operation=none\n" + Strings.Get("Flow_NotifyClose") + "|operation=none" : "";
        return new(new(type, message, compact ? "" : Strings.Get("Flow_Notify"), "FixedBottomCenter", 0, -1, true, "", ActionNotification.Click(click, message)), _ => { }, 0);
    }
    private static ActionUserInputWindow UserInputToolsSample()
    {
        var culture = System.Globalization.CultureInfo.ReadOnly((System.Globalization.CultureInfo)System.Globalization.CultureInfo.CurrentCulture.Clone());
        var request = new ActionUserInputRequest("multiline", Strings.Get("Flow_InputTools"), @"C:\Example\file.txt", "EditInCodeWindow,SelectSingleFile,SelectMultiFile,SelectSingleFolder,SelectSavePath,SelectActionId,SelectActionName,ExtraSelectMenu",
            "ttmode:selected\ntexttool:[fa:Solid_Gear]" + Strings.Get("Flow_Subprogram") + "|Fill", "", false, "CenterScreen", false, false, false, "", 14, "NO_CONTROL", "", false, Strings.Get("Flow_UserInput"), culture);
        var window = new ActionUserInputWindow(request, () => false, placeWindow: false);
        window.Loaded += (_, _) => ((System.Windows.Controls.WrapPanel)window.FindName("ToolBar")).Visibility = Visibility.Visible;
        return window;
    }
    private static ActionSelectWindow ActionToolSample(string tool)
    {
        var document=new ActionLibraryDocument{Actions=Enumerable.Range(1,14).Select(i=>new ActionDefinition{
            Id="00000000-0000-0000-0000-"+i.ToString("D12",System.Globalization.CultureInfo.InvariantCulture),
            Name=string.Join(" · ",Enumerable.Repeat(Strings.Get("Flow_UserInput"),4))+" | {literal}"}).ToList()};
        return new(ActionTextToolPicker.ActionRequest(tool,ActionTextTools.ActionItems(document)),()=>false,placeWindow:false);
    }
    private static ActionProgramWindow UserInputEditor(string type)
    {
        var step = ActionModules.Create(ActionUserInput.Key); step.Inputs["type"].Value = type;
        var editor = new ActionProgramWindow(new() { Steps = [step] });
        editor.Loaded += (_, _) => ((System.Windows.Controls.TreeViewItem)((System.Windows.Controls.TreeView)editor.FindName("StepTree")).Items[0]).IsSelected = true;
        return editor;
    }
    private static ActionMessageBoxWindow MessageBoxSample(bool custom, bool many = false)
    {
        var buttons = custom ? ActionMessageBox.ParseButtons("[fa:Regular_Check:#4caf50]Yes(_Y)(Continue)|Yes\n[fa:Regular_Times:#dc3545]No(_N)|No\n[fa:Light_Undo:#444444]Cancel(_C)|Cancel") : ActionMessageBox.StandardButtons("OKCancel");
        if (many) buttons = Enumerable.Range(0, 64).Select(i => new ActionMessageButton(Strings.Get("Ed_Ok") + " " + i, i.ToString())).ToArray();
        string message = custom ? "MD:# " + Strings.Get("Flow_MsgBox") + "\n\n**Markdown** · !important!\n\n| A | B |\n| --- | --- |\n| 1 | 2 |\n\n```csharp\nif (!ready) return;\n```" : Strings.Get("Flow_Message");
        if (many) message += "\n\n" + string.Join('\n', Enumerable.Repeat(Strings.Get("Flow_Message"), 120));
        return new(new(custom ? "custom" : "default", message, Strings.Get("Flow_MsgBox"), "Information", buttons, custom ? "Yes" : "OK", false, custom ? "" : "Cancel"));
    }
    private static ActionProgramWindow MessageBoxEditor(bool custom)
    {
        var step = ActionModules.Create(ActionMessageBox.Key); step.Inputs["operation"].Value = custom ? "custom" : "default";
        var editor = new ActionProgramWindow(new() { Steps = [step] });
        editor.Loaded += (_, _) => ((System.Windows.Controls.TreeViewItem)((System.Windows.Controls.TreeView)editor.FindName("StepTree")).Items[0]).IsSelected = true;
        return editor;
    }
    private static ActionProgramWindow ExplorerPathEditor(bool set)
    {
        var editor = new ActionProgramWindow(ExplorerPathSample(set));
        editor.Loaded += (_, _) => ((System.Windows.Controls.TreeViewItem)((System.Windows.Controls.TreeView)editor.FindName("StepTree")).Items[0]).IsSelected = true;
        return editor;
    }
    private static ActionProgram SelectedFilesSample(bool set)
    {
        var step = ActionModules.Create(ActionSelectedFiles.Key); step.Inputs["operation"].Value = set ? "setSelection" : "getSelection";
        step.Inputs["pathList"].Value = "filename.txt\nregex:exe$\npinyin:llq"; step.Inputs["winHandle"].Value = "$= 42L";
        step.Outputs = new() { ["isSuccess"] = "ok", ["files"] = "files", ["firstFile"] = "first", ["fileNames"] = "names", ["firstFileName"] = "name", ["fileCount"] = "count" };
        return new() { Variables = [new() { Name = "ok", Type = ActionValueType.Boolean }, new() { Name = "files", Type = ActionValueType.List },
            new() { Name = "first" }, new() { Name = "names", Type = ActionValueType.List }, new() { Name = "name" }, new() { Name = "count", Type = ActionValueType.Integer }], Steps = [step] };
    }
    private static ActionProgramWindow SelectedFilesEditor(bool set)
    {
        var editor = new ActionProgramWindow(SelectedFilesSample(set));
        editor.Loaded += (_, _) => ((System.Windows.Controls.TreeViewItem)((System.Windows.Controls.TreeView)editor.FindName("StepTree")).Items[0]).IsSelected = true;
        return editor;
    }
    private static ActionProgram SelectedTextSample(bool withoutClipboard)
    {
        var step = ActionModules.Create(ActionSelectedText.Key);
        step.Inputs["format"].Value = withoutClipboard ? "UnicodeText" : "Html";
        step.Inputs["tryNoClipboard"].Value = withoutClipboard.ToString();
        step.Inputs["waitMs"].Value = withoutClipboard ? "$= long.Parse(\"unused\")" : "$= 250L";
        step.Outputs = new() { ["output"] = "text", ["cleanHtml"] = "html", ["outputEncoded"] = "encoded", ["url"] = "url", ["isSuccess"] = "ok" };
        return new() { Variables = [new() { Name = "text" }, new() { Name = "html" }, new() { Name = "encoded" }, new() { Name = "url" }, new() { Name = "ok", Type = ActionValueType.Boolean }], Steps = [step] };
    }
    private static ActionProgramWindow SelectedTextEditor(bool withoutClipboard)
    {
        var editor = new ActionProgramWindow(SelectedTextSample(withoutClipboard));
        editor.Loaded += (_, _) => ((System.Windows.Controls.TreeViewItem)((System.Windows.Controls.TreeView)editor.FindName("StepTree")).Items[0]).IsSelected = true;
        return editor;
    }
    private sealed class ProbeSelectionClipboard : Engine.ISelectionTextClipboard
    {
        internal Engine.SelectionClipboardIdentity Identity = new(10, new nint(1), 77);
        internal bool Restored;
        public Engine.SelectionClipboardSnapshot Capture(Func<bool> cancelled) => new(10, [new(13, "", System.Text.Encoding.Unicode.GetBytes("before\0"))]);
        public Engine.SelectionClipboardIdentity Current(Func<bool> cancelled) { if (cancelled()) throw new OperationCanceledException(); return Identity; }
        public Engine.SelectionClipboardRead Read(string format, Func<bool> cancelled) => new(Identity, new(System.Text.Encoding.Unicode.GetBytes(" selected \0")));
        public bool Restore(Engine.SelectionClipboardSnapshot snapshot, Engine.SelectionClipboardIdentity expected, Func<bool> cancelled)
        {
            if (cancelled()) throw new OperationCanceledException();
            if (snapshot.Sequence != 10 || snapshot.Payloads.Count != 1) throw new InvalidOperationException("selection snapshot");
            return Restored = Identity == expected;
        }
    }
    private sealed class ProbeSelectionInput(ProbeSelectionClipboard clipboard, Action? copied = null) : Engine.ISelectionCopySession
    {
        public uint Process => 77;
        public void Copy(Action beforeCopy) { beforeCopy(); clipboard.Identity = new(11, new nint(2), 77); copied?.Invoke(); }
        public void Dispose() { }
    }
    private static void CheckActionNotificationReplay()
    {
        var at = new DateTime(2026,11,12,9,42,0); int clicks = 0;
        using var center = new ActionNotificationCenter(false, () => new(0,0,1600,1600), () => at);
        var errors = new List<Exception>();
        var diagnostics = new Services.AppDiagnostics(() => "unused", errors.Add);
        diagnostics.ReplayActionNotification = snapshot => center.Replay(snapshot, (_, _) => clicks++);
        var request = new ActionNotificationRequest("Success", "first\nsecond", "Title", "BottomCenter", 1, 0, true,
            "count:history", ActionNotification.Click("", "first\nsecond"));
        var window = center.Show(request, "TopRight", 7, (_, _) => clicks++)!;
        center.Show(request, "TopLeft", 7, (_, _) => clicks++);
        var entry = window.Snapshot().Entry(); diagnostics.AddNotificationTrace(entry); window.Close();
        diagnostics.ReplayNotification(entry);
        var replay = center.Windows.Single();
        if (clicks != 0 || replay.Count != 2 || replay.IssuedAt != at || replay.DurationMilliseconds != 7000
            || replay.ResolvedPlacement != "TopRight" || diagnostics.RecentNotifications.Count != 1 || errors.Count != 0)
            throw new InvalidOperationException("notification replay contract");
    }
    private static void CheckActionSelect()
    {
        var select=ActionModules.Create(ActionSelect.Key);select.Inputs["items"]=new(){Variable="choices"};select.Inputs["defaultValue"].Value="$= \"https://example.com/second\"";
        select.Inputs["stopIfCancel"].Value="false";select.Outputs["isSuccess"]="ok";select.Outputs["textValue"]="value";
        var open=ActionModules.Create("sys:openUrl");open.Inputs["url"]=new(){Variable="value"};
        var branch=ActionModules.Create("sys:if");branch.Inputs["condition"]=new(){Variable="ok"};branch.Then=[open];
        var body=new ActionProgram{Variables=[new(){Name="choices",Type=ActionValueType.Dictionary,DefaultValue="{\"First\":\"https://example.com/first\",\"Second\":\"https://example.com/second\"}"},new(){Name="ok",Type=ActionValueType.Boolean},new(){Name="value"}],Steps=[select,branch]};
        var urls=new List<string>();
        var result=ActionFlowRunner.Run(body,new(){OpenUrl=urls.Add,ReadSelection=(request,_)=>{
            if(request.Defaults.Single()!=1||request.Items[1].Full!="Second")throw new InvalidOperationException("selection typed binding");
            return new(true,[1]);
        }});
        if(!result.Completed||urls.SingleOrDefault()!="https://example.com/second")throw new InvalidOperationException("selection flow: "+result.Failure?.Error);
        var items=ActionSelect.Items("Alpha|a\nBeta|b\nGamma|g");
        var request=new ActionSelectRequest("multi","Select","",items,[0],"CenterScreen","","0",0,false,false,"auto","","NO_CONTROL",false,false,true,false,[],12,"",16,"");
        var window=new ActionSelectWindow(request,()=>false,placeWindow:false){ShowActivated=false,Left=-10000,Top=-10000};
        try{
            window.Show();window.SetFilter("Gamma");window.ChooseVisible(0);window.Confirm();
            var output=ActionSelect.Outputs(request,window.Reply);
            if(!window.Reply.Accepted||!((IReadOnlyList<object>)output["selectedIndexList"]).SequenceEqual(new object[]{0L,2L})
                ||!((IReadOnlyList<object>)output["multiSelected"]).SequenceEqual(new object[]{"a","g"}))throw new InvalidOperationException("selection filtered receipt");
        }finally{if(window.IsVisible)window.Close();}
    }
    private static ActionLibraryDocument ActionIconSample()
    {
        (string Label, ActionContent Content)[] types = [
            ("Builtin_Title", new BuiltinActionCall { Key = "keys" }), ("TplMgr_Title", new ActionTemplateCall { Key = "search" }),
            ("Kind_app", new StartProgramOperation()), ("Action_OpenFile", new OpenFileOperation()),
            ("Action_OpenFolder", new OpenFolderOperation()), ("Kind_url", new UrlOperation()),
            ("Kind_keys", new KeysOperation()), ("Flow_WindowOperations", new WindowOperation()),
            ("Flow_Audio", new VolumeOperation()), ("Kind_system", new SystemOperation()),
            ("Script_Title", new ScriptOperation()), ("Flow_Title", new ActionProgram())
        ];
        var actions = types.Select(type => new ActionDefinition { Name = Strings.Get(type.Label), Content = type.Content }).ToList();
        return new ActionLibraryDocument {
            Actions = actions,
            StartupTriggers = actions.Select(action => new ActionStartupTrigger { ActionId = action.Id, Enabled = true }).ToList(),
            PanelLocations = actions.Select(action => new ActionPanelLocation { ActionId = action.Id }).ToList(),
            TrayActions = actions.Select(action => action.Id).ToList()
        };
    }

    private static MainWindow StartupMainSample(RootConfig config)
    {
        var program = new ActionDefinition { Name = "explorer.exe", Content = new StartProgramOperation { Target = @"C:\Windows\explorer.exe" } };
        var url = new ActionDefinition { Name = "example.com", Content = new UrlOperation { Url = "https://example.com" } };
        var composite = ActionTemplates.BuiltIn("search");
        var window = new ActionDefinition { Name = "Notepad", Content = new WindowOperation { Process = "notepad" } };
        var keys = new ActionDefinition { Name = "Win+6", Content = new KeysOperation { Combo = "Win+6" } };
        var document = new ActionLibraryDocument { Actions = [url, composite, window, keys], TrayActions = [url.Id, composite.Id],
            StartupTriggers = [new() { Snapshot = program, Enabled = true }, new() { ActionId = url.Id, DelayMs = 2000 },
                new() { ActionId = window.Id, Enabled = true, AfterDelayMs = 750 },
                new() { ActionId = keys.Id, Enabled = true, DelayMs = 1500, AfterDelayMs = 2000 }] };
        return new MainWindow(config, () => { }, startupCatalog: () => document, saveStartup: draft => document = draft) { AllowClose = true };
    }
    private static Window SmartOpenEditorSample()
    {
        var step = ActionModules.Create(ActionSmartOpen.Key); step.Inputs["text"].Value = "$= {selected}.Trim()";
        step.Outputs = ActionSmartOpen.Module.Outputs.ToDictionary(port => port.Key, port => port.Key);
        var variables = ActionSmartOpen.Module.Outputs.Select(port => new ActionVariable { Name = port.Key, Type = port.Type }).ToList(); variables.Add(new() { Name = "selected", DefaultValue = "example.com/docs" });
        var window = new ActionProgramWindow(new() { Variables = variables, Steps = [step] });
        window.Loaded += (_, _) => ((System.Windows.Controls.TreeViewItem)((System.Windows.Controls.TreeView)window.FindName("StepTree")).Items[0]).IsSelected = true; return window;
    }
    private static void CheckActionStartup()
    {
        var action = new ActionDefinition { Name = "frozen startup", Content = new UrlOperation { Url = "https://example.com/startup" } };
        var document = new ActionLibraryDocument { Actions = [action], StartupTriggers = [new() { ActionId = action.Id, Enabled = true, DelayMs = 7 }] };
        var plan = new ActionStartupPlan(document); action.Name = "edited"; document.StartupTriggers.Clear();
        var waits = new List<int>(); var urls = new List<string>();
        var result = plan.RunAsync((entry, definition, snapshot, budget) => Task.FromResult(new ActionRuntime().Run(definition, new() { OpenUrl = urls.Add }, snapshot)),
            ms => { waits.Add(ms); return Task.FromResult(true); }, () => false, boot: new(1, true), ready: () => Task.FromResult(new ReadyResult(true, 10, true, true))).GetAwaiter().GetResult();
        if (result.Summary.Total != 1 || result.Summary.Fail != 0 || result.BootNote == null || plan.Names.Single() != "frozen startup"
            || !waits.SequenceEqual(new[] { 1000, 7 }) || urls.SingleOrDefault() != "https://example.com/startup") throw new InvalidOperationException("startup snapshot / boot gates / action flow");
    }
    private static void CheckActionSmartOpen()
    {
        var read = ActionModules.Create(ActionSelectedText.Key); read.Outputs["output"] = "selected";
        var step = ActionModules.Create(ActionSmartOpen.Key); step.Inputs["text"] = new() { Variable = "selected" }; step.Outputs["kind"] = "kind"; step.Outputs["target"] = "target";
        var branch = ActionModules.Create("sys:if"); branch.Inputs["condition"].Value = "$= {kind} == \"url\" && {target} == \"https://example.com/docs\"";
        branch.Then = [ActionModules.Create("sys:openUrl")]; branch.Then[0].Inputs["url"].Value = "https://example.com/smart-open-receipt";
        var urls = new List<string>(); int launches = 0;
        var result = ActionFlowRunner.Run(new ActionProgram { Variables = new[] { "selected", "kind", "target" }.Select(name => new ActionVariable { Name = name }).ToList(), Steps = [read, step, branch] },
            new() { OpenUrl = urls.Add, ReadSelectedText = (_, _) => new(true, "example.com/docs"), SmartOpen = (request, _) => { if (request.Target.Kind != QuickOpenKind.Url || request.Target.Target != "https://example.com/docs") throw new InvalidOperationException("smart open target"); launches++; } });
        if (!result.Completed || launches != 1 || urls.SingleOrDefault() != "https://example.com/smart-open-receipt") throw new InvalidOperationException("selected text / smart open / If flow: " + result.Failure?.Error);
        var quick = new ActionDefinition { Name = "quick open probe", Content = ActionModules.SmartOpenSelection() };
        launches = 0;
        result = new ActionRuntime().Run(quick, new() { OpenUrl = _ => throw new InvalidOperationException("wrong quick open backend"),
            Invocation = new(ActionEntrySource.Hotkey), ReadSelectedText = (_, _) => new(true, "example.com/quick"),
            SmartOpen = (request, _) => { if (request.Target.Target != "https://example.com/quick") throw new InvalidOperationException("quick open target"); launches++; } });
        if (!result.Completed || launches != 1 || result.Events.Count != 2) throw new InvalidOperationException("quick open canonical pipeline: " + result.Failure?.Error);
    }
    private static Window SystemEditorSample()
    {
        var step = ActionModules.Create(ActionSystem.Key); step.Inputs["operation"].Value = "shutdown";
        step.Outputs = ActionSystem.Module.Outputs.ToDictionary(port => port.Key, port => port.Key);
        var window = new ActionProgramWindow(new() { Variables = ActionSystem.Module.Outputs.Select(port => new ActionVariable { Name = port.Key, Type = port.Type }).ToList(), Steps = [step] });
        window.Loaded += (_, _) => ((System.Windows.Controls.TreeViewItem)((System.Windows.Controls.TreeView)window.FindName("StepTree")).Items[0]).IsSelected = true; return window;
    }
    private sealed class SmokeSystemOperations : IActionSystemOperations
    {
        public int Calls, Disposals;
        public long RecycleItems() => 1;
        public void Execute(string operation) { if (operation != "emptyRecycleBin") throw new InvalidOperationException("unexpected system operation"); Calls++; }
        public void Dispose() => Disposals++;
    }
    private static void CheckActionSystem()
    {
        var step = ActionModules.Create(ActionSystem.Key); step.Inputs["operation"].Value = "$= \"emptyRecycleBin\"";
        step.Outputs = ActionSystem.Module.Outputs.ToDictionary(port => port.Key, port => port.Key);
        var branch = ActionModules.Create("sys:if"); branch.Inputs["condition"].Value = "$= {isSuccess} && {attempted} && {errMessage} == \"\""; branch.Then = [ActionModules.Create("sys:openUrl")];
        branch.Then[0].Inputs["url"].Value = "https://example.com/system-receipt"; var urls = new List<string>(); var source = new SmokeSystemOperations();
        var result = ActionFlowRunner.Run(new ActionProgram { Variables = ActionSystem.Module.Outputs.Select(port => new ActionVariable { Name = port.Key, Type = port.Type }).ToList(), Steps = [step, branch] },
            new() { OpenUrl = urls.Add, CreateSystemOperations = _ => source, ConfirmSystemOperation = (_, _) => true });
        if (!result.Completed || source.Calls != 1 || source.Disposals != 1 || urls.SingleOrDefault() != "https://example.com/system-receipt") throw new InvalidOperationException("system confirmation / receipt flow: " + result.Failure?.Error);
    }
    private static Window RunEditorSample(bool password = false)
    {
        var step = ActionModules.Create(ActionRun.Key); step.Inputs["path"].Value = @"C:\Smoke\sample.exe"; step.Inputs["arg"].Value = "$= \"--mode sample\"";
        step.Outputs["stdoutOnly"] = "output"; step.Outputs["exitCode"] = "code";
        if (password) { step.Inputs["username"].Value = "example"; step.Inputs["password"].Value = "example-only"; }
        var window = new ActionProgramWindow(new() { Variables = [new() { Name = "output" }, new() { Name = "code", Type = ActionValueType.Integer }], Steps = [step] });
        window.Loaded += (_, _) => {
            ((System.Windows.Controls.TreeViewItem)((System.Windows.Controls.TreeView)window.FindName("StepTree")).Items[0]).IsSelected = true;
            if (password) ((System.Windows.Controls.StackPanel)window.FindName("ParameterPanel")).Children.OfType<System.Windows.Controls.PasswordBox>().Single().BringIntoView();
        };
        if (password) window.SizeChanged += (_, _) => {
            if (window.IsLoaded) window.Dispatcher.BeginInvoke(() => ((System.Windows.Controls.StackPanel)window.FindName("ParameterPanel")).Children.OfType<System.Windows.Controls.PasswordBox>().FirstOrDefault()?.BringIntoView(), System.Windows.Threading.DispatcherPriority.Loaded);
        };
        return window;
    }
    private sealed class SmokeRunProcess : IActionRunProcess
    {
        public int Id => 17; public bool HasExited => true; public int ExitCode => 7;
        public bool WaitInputIdle(int milliseconds) => true;
        public ActionProcessMainWindow MainWindow() => new(0, "");
        public TextReader? Stdout { get; } = new StringReader("answer"); public TextReader? Stderr { get; } = new StringReader("warning");
        public void Dispose() { Stdout?.Dispose(); Stderr?.Dispose(); }
    }
    private static void CheckActionRun()
    {
        var run = ActionModules.Create(ActionRun.Key); run.Inputs["path"].Value = @"C:\Smoke\sample.exe"; run.Inputs["setWorkingDir"].Value = "0"; run.Inputs["outputEncoding"].Value = "utf8";
        run.Outputs["stdoutOnly"] = "output"; run.Outputs["exitCode"] = "code";
        var branch = ActionModules.Create("sys:if"); branch.Inputs["condition"].Value = "$= {code} == 7L && {output} == \"answer\"";
        var open = ActionModules.Create("sys:openUrl"); open.Inputs["url"].Value = "https://example.com/run-output"; branch.Then = [open];
        var runner = new ActionProcessRunner(Path.Combine(AppContext.BaseDirectory, "Clockwork.exe"), _ => new SmokeRunProcess()); var urls = new List<string>();
        var result = ActionFlowRunner.Run(new ActionProgram { Variables = [new() { Name = "output" }, new() { Name = "code", Type = ActionValueType.Integer }], Steps = [run, branch] }, new() { OpenUrl = urls.Add, RunProcess = runner.Run });
        if (!result.Completed || urls.SingleOrDefault() != "https://example.com/run-output") throw new InvalidOperationException("run capture / exit-code flow: " + result.Failure?.Error);
    }
    private static Window ProcessEditorSample(bool active)
    {
        var module = active ? ActionProcessInformation.ActiveModule : ActionProcessInformation.CheckModule; var step = ActionModules.Create(module.Key);
        if (!active) step.Inputs["process"].Value = "$= \"sample\"";
        step.Outputs = module.Outputs.ToDictionary(port => port.Key, port => port.Key);
        var window = new ActionProgramWindow(new() { Variables = module.Outputs.Select(port => new ActionVariable { Name = port.Key, Type = port.Type }).ToList(), Steps = [step] });
        window.Loaded += (_, _) => ((System.Windows.Controls.TreeViewItem)((System.Windows.Controls.TreeView)window.FindName("StepTree")).Items[0]).IsSelected = true; return window;
    }
    private sealed class SmokeProcessSource : IActionProcessSource
    {
        public IReadOnlyList<int> Find(ActionProcessQuery query) => query.Pid is { } pid ? pid == 17 ? [17] : [] : [17, 9];
        public int? ForegroundPid() => 17;
        public IActionProcessLease Open(int pid, string expectedName) => new SmokeProcessLease(pid);
        public void Dispose() { }
    }
    private sealed class SmokeProcessLease(int pid) : IActionProcessLease
    {
        public int Id => pid;
        public string ReadPath() => @"C:\Smoke\sample.exe";
        public DateTime ReadStartTime() => new(2026, 1, 2, 3, 4, 5, DateTimeKind.Local);
        public ActionProcessMainWindow ReadMainWindow() => new(0, "");
        public void Dispose() { }
    }
    private static void CheckActionProcesses()
    {
        var check = ActionModules.Create(ActionProcessInformation.CheckKey); check.Inputs["process"].Value = "sample.exe"; check.Outputs["pidList"] = "ids";
        var each = ActionModules.Create(ActionEach.Key); each.Inputs["input"] = new() { Variable = "ids" }; each.Outputs["item"] = "id";
        var child = ActionModules.Create(ActionProcessInformation.CheckKey); child.Inputs["process"].Value = "$= {id}.ToString()"; child.Outputs["isExists"] = "found";
        var branch = ActionModules.Create("sys:if"); branch.Inputs["condition"] = new() { Variable = "found" };
        var yes = ActionModules.Create("sys:openUrl"); yes.Inputs["url"].Value = "https://example.com/running";
        var no = ActionModules.Create("sys:openUrl"); no.Inputs["url"].Value = "https://example.com/missing"; branch.Then = [yes]; branch.Else = [no]; each.Then = [child, branch];
        var body = new ActionProgram { Variables = [new() { Name = "ids", Type = ActionValueType.List }, new() { Name = "id", Type = ActionValueType.Integer }, new() { Name = "found", Type = ActionValueType.Boolean }], Steps = [check, each] };
        var urls = new List<string>(); var result = ActionFlowRunner.Run(body, new() { OpenUrl = urls.Add, CreateProcessSource = _ => new SmokeProcessSource() });
        if (!result.Completed || !urls.SequenceEqual(new[] { "https://example.com/running", "https://example.com/missing" })) throw new InvalidOperationException("process list / dynamic PID flow: " + result.Failure?.Error);
        var active = ActionProcessInformation.Execute(true, null, () => new SmokeProcessSource(), () => false);
        if (!active.Success || !Equals(active.Outputs["pid"], 17L) || !Equals(active.Outputs["procName"], "sample")) throw new InvalidOperationException("foreground process information");
    }
    private static Window MonitorEditorSample(string operation, string target)
    {
        var step=ActionModules.Create(ActionMonitor.Key);step.Inputs["operation"].Value=operation;step.Inputs["target"].Value=target;step.Inputs["screenId"].Value="screen-example";
        step.Outputs["results"]="results";step.Outputs["isSuccess"]="ok";
        var window=new ActionProgramWindow(new(){Variables=[new(){Name="results",Type=ActionValueType.Table},new(){Name="ok",Type=ActionValueType.Boolean}],Steps=[step]},new(PickMonitor:_=>"screen-example"));
        window.Loaded+=(_,_)=>((System.Windows.Controls.TreeViewItem)((System.Windows.Controls.TreeView)window.FindName("StepTree")).Items[0]).IsSelected=true;return window;
    }
    private static Window MonitorOsdSample(bool multiple)
    {
        var device = new SmokeMonitorSource().Devices[0];
        ActionMonitorOsdItem[] items = multiple ? [new(device, 45, ""), new(device with { Id = "other", Name = new string('W', 160) }, null, Strings.Get("Flow_MonitorFailed"))] : [new(device, 45, "")];
        return new ActionMonitorOsdWindow(new(items, device), (_, value, _) => value, placeWindow: false, clock: () => 0);
    }
    private sealed class SmokeMonitorBrightness : IActionMonitorBrightness
    {
        public double Read() => 40;
        public double Set(double percentage) => Math.Round(percentage / 5) * 5;
        public void Dispose() { }
    }
    private sealed class SmokeMonitorSource : IActionMonitorSource
    {
        internal bool AllowBrightness;
        public IReadOnlyList<ActionMonitorDevice> Devices { get; }=[new("screen-example","Example","DISPLAY1",true,-1920,0,1920,1080,-1920,0,1920,1040,null,null)];
        public string? MouseLogicalName=>"DISPLAY1";
        public IActionMonitorBrightness Open(ActionMonitorDevice device)=>AllowBrightness ? new SmokeMonitorBrightness() : throw new InvalidOperationException("monitor listing must not read hardware brightness");
        public void Dispose() { }
    }
    private static void CheckActionMonitors()
    {
        var list=ActionModules.Create(ActionMonitor.Key);list.Outputs["results"]="results";
        var each=ActionModules.Create(ActionEach.Key);each.Inputs["input"].Value="$= {results}.Rows";each.Outputs["item"]="row";
        var open=ActionModules.Create("sys:openUrl");open.Inputs["url"].Value="$= \"https://example.com/\" + {row}[\"screenId\"]";each.Then=[open];
        var body=new ActionProgram{Variables=[new(){Name="results",Type=ActionValueType.Table},new(){Name="row",Type=ActionValueType.Dictionary}],Steps=[list,each]};
        var urls=new List<string>();var result=ActionFlowRunner.Run(body,new(){OpenUrl=urls.Add,CreateMonitorSource=_=>new SmokeMonitorSource()});
        if(!result.Completed||urls.SingleOrDefault()!="https://example.com/screen-example")throw new InvalidOperationException("monitor table flow: "+result.Failure?.Error);
        using var table=(System.Data.DataTable)result.Variables["results"];
        if(!Equals(table.Rows[0]["x"],-1920)||table.Rows[0]["dpiX"]!=DBNull.Value)throw new InvalidOperationException("monitor physical coordinates and unknown values");
        ActionMonitorOsdRequest? osd = null;
        var brightness = ActionMonitor.Execute(new("set", "primary", "", 53, 5, true), () => new SmokeMonitorSource { AllowBrightness = true }, () => false, request => osd = request);
        using var levels = (System.Data.DataTable)brightness.Outputs["results"];
        if (!brightness.Success || osd?.Items.Single().Brightness != 55) throw new InvalidOperationException("monitor OSD actual readback");
        double later = ActionMonitorOsd.Write("screen-example", 79, () => new SmokeMonitorSource { AllowBrightness = true }, () => false);
        if (later != 80 || !Equals(levels.Rows[0]["brightness"], 55d) || !Equals(brightness.Outputs["brightness"], 55d)) throw new InvalidOperationException("monitor OSD output isolation");
    }
    private static Window SoundEditorSample(string type)
    {
        var step=ActionModules.Create(ActionSound.Key);step.Inputs["type"].Value=type;step.Inputs["uri"].Value=@"C:\Sounds\notification.mp3";step.Inputs["text"].Value="Clockwork";step.Outputs["isSuccess"]="ok";
        var window=new ActionProgramWindow(new(){Variables=[new(){Name="ok",Type=ActionValueType.Boolean}],Steps=[step]});
        window.Loaded+=(_,_)=>((System.Windows.Controls.TreeViewItem)((System.Windows.Controls.TreeView)window.FindName("StepTree")).Items[0]).IsSelected=true;
        return window;
    }
    private static void CheckActionSound()
    {
        foreach(string type in ActionSound.Types)
        {
            var step=ActionModules.Create(ActionSound.Key);step.Inputs["type"].Value=type;step.Inputs["uri"].Value="sample.mp3";step.Inputs["text"].Value="Clockwork";
            step.Inputs["volumeGain"].Value=type=="TTS"?"$= int.Parse(\"unused\")":"$= .5";step.Outputs["isSuccess"]="ok";
            var body=new ActionProgram{Variables=[new(){Name="ok",Type=ActionValueType.Boolean}],Steps=[step]};
            var result=ActionFlowRunner.Run(body,new(){OpenUrl=_=>{},PlaySound=(request,_)=>{
                if(request.Type!=type||request.Gain!=(type=="TTS"?1:.5))throw new InvalidOperationException("sound input");return Task.CompletedTask;
            }});
            if(!result.Completed||!Equals(result.Variables["ok"],true))throw new InvalidOperationException("sound flow: "+result.Failure?.Error);
        }
        var samples=ActionSoundNative.Samples(new("LOCAL","info",0,false),out var source);
        if(source!=null)throw new InvalidOperationException("local sound should not open an external source");
        var buffer=new float[128];if(samples.Read(buffer)==0||buffer.Any(value=>value!=0))throw new InvalidOperationException("software sound gain");
    }
    private static Window AudioEditorSample(string operation)
    {
        var step=ActionModules.Create(ActionAudio.Key);step.Inputs["operation"].Value=operation;
        step.Outputs["isSuccess"]="ok";
        var window=new ActionProgramWindow(new(){Variables=[new(){Name="ok",Type=ActionValueType.Boolean}],Steps=[step]});
        window.Loaded+=(_,_)=>((System.Windows.Controls.TreeViewItem)((System.Windows.Controls.TreeView)window.FindName("StepTree")).Items[0]).IsSelected=true;
        return window;
    }
    private static void CheckActionAudio()
    {
        var list=ActionModules.Create(ActionAudio.Key);list.Outputs["deviceList"]="devices";
        var select=ActionModules.Create(ActionSelect.Key);select.Inputs["items"]=new(){Variable="devices"};select.Outputs["textValue"]="id";
        var mute=ActionModules.Create(ActionAudio.Key);mute.Inputs["operation"].Value="SetDeviceMute";mute.Inputs["id"]=new(){Variable="id"};mute.Inputs["mute"].Value="toggle";
        var body=new ActionProgram{Variables=[new(){Name="devices",Type=ActionValueType.List},new(){Name="id"}],Steps=[list,select,mute]};
        int calls=0;var result=ActionFlowRunner.Run(body,new(){OpenUrl=_=>{},AudioControl=(request,_)=>{
            if(++calls==1)return new(true,[new("device","Speakers","Active")]);
            if(request.Id!="device"||request.Mute!="toggle")throw new InvalidOperationException("audio binding");return new(true,[]);
        },ReadSelection=(request,_)=>{if(request.Items.Single().Value!="device")throw new InvalidOperationException("audio list");return new(true,[0]);}});
        if(!result.Completed||calls!=2)throw new InvalidOperationException("audio flow: "+result.Failure?.Error);
        using var license=typeof(App).Assembly.GetManifestResourceStream("Clockwork.NAudio.License.txt");
        if(license==null||!new StreamReader(license).ReadToEnd().Contains("Mark Heath"))throw new InvalidOperationException("audio license");
        var frame=new Dictionary<string,object>();
        if(!Equals(ActionExpression.Evaluate("$= typeof(NAudio.CoreAudioApi.MMDevice).Name + typeof(NAudio.Wave.WaveFormat).Name",frame),"MMDeviceWaveFormat"))
            throw new InvalidOperationException("audio SDK metadata");
    }
    private static void CheckActionTables()
    {
        var seed=ActionModules.Create(ActionAssignment.Key);seed.Inputs["input"].Value="$= {table}.Rows.Add(new object[] { \"first\", 2d }).Table.Rows.Count";
        var each=ActionModules.Create(ActionEach.Key);each.Inputs["input"].Value="$= {table}.Rows";each.Outputs["item"]="row";
        var open=ActionModules.Create("sys:openUrl");open.Inputs["url"].Value="$= \"https://example.com/\" + {row}[\"name\"]";each.Then=[open];
        var body=new ActionProgram{Variables=[new(){Name="table",Type=ActionValueType.Table,TableColumns=[new(){Name="name"},new(){Name="price",Type=ActionValueType.Number}]},new(){Name="row",Type=ActionValueType.Dictionary}],Steps=[seed,each]};
        var urls=new List<string>();var result=ActionFlowRunner.Run(body,new(){OpenUrl=urls.Add});
        if(!result.Completed||urls.SingleOrDefault()!="https://example.com/first")throw new InvalidOperationException("table row flow: "+result.Failure?.Error);
        using var table=(System.Data.DataTable)result.Variables["table"];
        var frame=new Dictionary<string,object>{["table"]=table};
        if(!Equals(ActionExpression.Evaluate("$= {table}.Rows[0].Field<double>(\"price\")",frame),2d))throw new InvalidOperationException("table metadata");
        try { ActionCapturedValues.Freeze(table,ActionValueType.Table); }
        catch(System.IO.InvalidDataException) { return; }
        throw new InvalidOperationException("table state must remain explicit JSON");
    }
    private static void CheckActionScripts()
    {
        CheckActionMonitors();
        CheckActionProcesses();
        CheckActionRun();
        CheckActionSystem();
        CheckActionSmartOpen();
        CheckActionStartup();
        CheckActionTables();
        CheckActionSound();
        CheckActionAudio();
        var mappingRoot=Path.Combine(Path.GetTempPath(),"cw-source-probe-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(mappingRoot);
        string sourcePath=Path.Combine(mappingRoot,"topic.md");File.WriteAllText(sourcePath,"source");
        foreach(string mode in new[]{"open","reveal","none"})
        {
            var read=ActionModules.Create(ActionBrowserUrl.Key);read.Outputs["output"]="url";
            var map=ActionModules.Create(ActionSiteMap.Key);map.Inputs["url"]=new(){Variable="url"};map.Inputs["mode"].Value=mode;map.Outputs=new(){["isSuccess"]="ok",["path"]="path"};
            var body=new ActionProgram{Variables=[new(){Name="url"},new(){Name="ok",Type=ActionValueType.Boolean},new(){Name="path"}],Steps=[read,map]};
            int opens=0;var site=new SiteEntry{Name="Example",Hosts=["example.com"],SourceRoot=mappingRoot};
            var sourceRun=ActionFlowRunner.Run(body,new(){OpenUrl=_=>{},ReadBrowserUrl=_=>new(true,"https://example.com/topic.html"),MapSiteSource=(request,cancel)=>
                Engine.ActionSiteMapHost.Execute(request,[site],(operation,path,_)=>{if(operation!=mode||path!=sourcePath)throw new InvalidOperationException("source opener");opens++;},cancel)});
            if(!sourceRun.Completed||!Equals(sourceRun.Variables["ok"],true)||!Equals(sourceRun.Variables["path"],sourcePath)||opens!=(mode=="none"?0:1))
                throw new InvalidOperationException("source mapping flow: "+sourceRun.Failure?.Error);
        }
        foreach(bool success in new[]{true,false})
        {
            var read=ActionModules.Create(ActionBrowserUrl.Key);read.Inputs["stopIfFail"].Value="$= false";read.Outputs=new(){["isSuccess"]="ok",["output"]="url"};
            var open=ActionModules.Create("sys:openUrl");open.Inputs["url"]=new(){Variable="url"};
            var branch=ActionModules.Create("sys:if");branch.Inputs["condition"]=new(){Variable="ok"};branch.Then=[open];
            var body=new ActionProgram{Variables=[new(){Name="ok",Type=ActionValueType.Boolean},new(){Name="url",DefaultValue="old"}],Steps=[read,branch]};
            var urls=new List<string>();var browserRun=ActionFlowRunner.Run(body,new(){OpenUrl=urls.Add,ReadBrowserUrl=_=>new(success,"https://example.com/current")});
            if(!browserRun.Completed||!Equals(browserRun.Variables["ok"],success)||!Equals(browserRun.Variables["url"],success?"https://example.com/current":"")
                ||urls.Count!=(success?1:0))throw new InvalidOperationException("browser URL flow: "+browserRun.Failure?.Error);
        }
        CheckActionSelect();
        var notificationStep = ActionModules.Create(ActionNotification.Key);
        notificationStep.Inputs["type"].Value = "$= \"Success\""; notificationStep.Inputs["title"].Value = "-";
        notificationStep.Inputs["msg"].Value = "$= \"first\\r\\nsecond\""; notificationStep.Inputs["maxLines"].Value = "1";
        notificationStep.Inputs["durationSeconds"].Value = "1"; notificationStep.Inputs["clickAction"].Value = "@buttons\nCopy|operation=copy&data=a%26b\nClose|operation=none";
        bool notified = false;
        var notificationRun = ActionFlowRunner.Run(new ActionProgram { Steps = [notificationStep] }, new() { OpenUrl = _ => { }, ShowNotification = (request, cancelled) => {
            if (cancelled() || request.Type != "Success" || request.Title.Length != 0 || ActionNotification.VisibleMessage(request.Message, request.MaxLines) != "first"
                || ActionNotification.Milliseconds(request, 0) != 1000 || request.Click.Buttons[0].Command.Data != "a&b") throw new InvalidOperationException("notification contract");
            notified = true;
        } });
        if (!notificationRun.Completed || !notified) throw new InvalidOperationException("notification flow: " + notificationRun.Failure?.Error);
        CheckActionNotificationReplay();
        var textTools = ActionTextTools.Parse("SelectSingleFile,SelectMultiFile,SelectSingleFolder,SelectSavePath,EditInCodeWindow,ExtraSelectMenu", "ttmode:selected");
        if (textTools.Tools.Count != 6 || ActionTextTools.Apply(new("SelectSingleFile", "a😀b", 1, 2), "file", textTools) != "afileb")
            throw new InvalidOperationException("text tool contract");
        var toolStep = ActionModules.Create(ActionUserInput.Key); toolStep.Inputs["texttools"].Value = "$= \"SelectSingleFile\"";
        toolStep.Inputs["extraSettings"].Value = "$= \"ttmode:selected\"";
        toolStep.Outputs["textValue"] = "value";
        var toolBody = new ActionProgram { Variables = [new() { Name = "value" }], Steps = [toolStep] };
        var toolRun = ActionFlowRunner.Run(toolBody, new() { OpenUrl = _ => { }, ReadUserInput = (request, _) => {
            var options = ActionTextTools.Parse(request.TextTools, request.ExtraSettings);
            return new(true, ActionTextTools.Apply(new("SelectSingleFile", "abc", 1, 1), "file", options));
        } });
        if (!toolRun.Completed || toolRun.Variables["value"] is not "afilec") throw new InvalidOperationException("text tool flow: " + toolRun.Failure?.Error);
        var customAssign = ActionModules.Create(ActionAssignment.Key); customAssign.Inputs["input"].Value = "$= {text} + {selected} + {count}.ToString()";
        customAssign.Outputs["output"] = "output";
        toolBody.Subprograms = [new() { Name = "Fill", Variables = [new() { Name = "text", IsInput = true }, new() { Name = "selected", IsInput = true },
            new() { Name = "count", Type = ActionValueType.Integer, IsInput = true }, new() { Name = "output", IsOutput = true }], Steps = [customAssign] }];
        toolStep.Inputs["texttools"].Value = "Custom"; toolStep.Inputs["extraSettings"].Value = "texttool:Fill|operation=sp&spname=Fill&count=3";
        var customRun = ActionFlowRunner.Run(toolBody, new() { OpenUrl = _ => { }, ReadUserInput = (request, _) => {
            var reply = request.RunTool!(new(ActionTextTools.Parse(request.TextTools, request.ExtraSettings).Tools.Single(), "a", "b", new object()), () => false);
            if (reply.Failure != null) throw new InvalidOperationException(reply.Failure.Error);
            return new(true, reply.Output!);
        } });
        if (!customRun.Completed || customRun.Variables["value"] is not "ab3") throw new InvalidOperationException("custom text tool flow: " + customRun.Failure?.Error);
        foreach (string inputType in ActionUserInput.Types)
        {
            var inputStep = ActionModules.Create(ActionUserInput.Key); inputStep.Inputs["type"].Value = inputType;
            inputStep.Inputs["defaultValue"].Value = inputType == "number" ? "$= 12.5d" : inputType == "date_time" ? "$= new DateTime(2026, 11, 12, 9, 10, 11)" : "probe";
            inputStep.Outputs = new() { ["isSuccess"] = "ok", ["textValue"] = "text", ["numberValue"] = "number", ["datetimeValue"] = "date", ["isEmpty"] = "empty" };
            var inputBody = new ActionProgram { Variables = [new() { Name = "ok", Type = ActionValueType.Boolean }, new() { Name = "text" },
                new() { Name = "number", Type = ActionValueType.Number }, new() { Name = "date", Type = ActionValueType.DateTime }, new() { Name = "empty", Type = ActionValueType.Boolean }], Steps = [inputStep] };
            var inputResult = ActionFlowRunner.Run(inputBody, new() { OpenUrl = _ => { }, ReadUserInput = (request, cancelled) => {
                if (cancelled() || request.Type != inputType || !request.Culture.IsReadOnly || ActionUserInput.Validate(request, request.DefaultValue) != null)
                    throw new InvalidOperationException("user input request");
                return new(true, request.DefaultValue);
            } });
            if (!inputResult.Completed || inputResult.Variables["ok"] is not true || inputResult.Variables["empty"] is not false
                || inputType == "number" && inputResult.Variables["number"] is not 12.5d
                || inputType == "date_time" && inputResult.Variables["date"] is not DateTime { Year: 2026, Month: 11, Day: 12, Hour: 9 })
                throw new InvalidOperationException("user input flow: " + inputResult.Failure?.Error);
            var afterInput = ActionModules.Create("sys:openUrl"); afterInput.Inputs["url"].Value = "https://example.com"; inputBody.Steps.Add(afterInput);
            inputResult = ActionFlowRunner.Run(inputBody, new() { OpenUrl = _ => throw new InvalidOperationException("input cancellation must stop"), ReadUserInput = (_, _) => new(false) });
            if (!inputResult.Completed || !inputResult.ForceStopped || inputResult.Cancelled || inputResult.Variables["ok"] is not false)
                throw new InvalidOperationException("user input cancelled flow: " + inputResult.Failure?.Error);
        }
        foreach (bool set in new[] { false, true })
        {
            var paths = ActionFlowRunner.Run(ExplorerPathSample(set), new() { OpenUrl = _ => { }, ExplorerPath = (request, cancelled) => {
                if (cancelled() || request.Operation != (set ? "setPath" : "getPath") || set && request.Path != @"C:\Tools") throw new InvalidOperationException("Explorer path request");
                return new(true, @"C:\current", [@"C:\current", @"D:\other"], @"D:\last");
            } });
            if (!paths.Completed || paths.Variables["ok"] is not true || !set && paths.Variables["last"] is not @"D:\last")
                throw new InvalidOperationException("Explorer path module: " + paths.Failure?.Error);
        }
        string? folder = null;
        var scriptPath = new ActionRuntime().Run(new() { Name = "script Explorer path", Content = new ScriptOperation { Source = "string Main() { qk.Files.SetExplorerPath(@\"C:\\next\"); return qk.Files.GetExplorerPath(); }" } }, new() {
            OpenUrl = _ => { }, ExplorerPath = (request, _) => { if (request.Operation == "setPath") folder = request.Path; return new(true, folder ?? "", [], ""); },
        });
        if (!scriptPath.Completed || scriptPath.ReturnValue is not @"C:\next") throw new InvalidOperationException("script Explorer paths: " + scriptPath.Failure?.Error);
        var history = new ExplorerPathHistory(); history.Begin(2); history.Observe(2, @"C:\latest"); history.Observe(1, @"C:\older");
        if (history.LastPath != @"C:\latest") throw new InvalidOperationException("Explorer path ordering");
        foreach (bool set in new[] { false, true })
        {
            var files = ActionFlowRunner.Run(SelectedFilesSample(set), new() { OpenUrl = _ => { }, SelectFiles = (request, cancelled) => {
                if (set)
                {
                    var match = ActionSelectedFiles.Rules(request.PathList);
                    if (request.WindowHandle != 42 || !match(@"C:\浏览器.txt") || match(@"C:\other.bin")) throw new InvalidOperationException("file selection rules");
                    return new(true, [], 2);
                }
                return Engine.ActionFileSelection.Read(request, () => [@"C:\a10.txt", @"C:\a2.txt"], () => throw new InvalidOperationException("unexpected file copy"),
                    _ => new(false, 0, default, default, default), Engine.ActionFileSelection.NaturalCompare, cancelled);
            } });
            if (!files.Completed || files.Variables["count"] is not 2L || files.Variables["ok"] is not true || !set && files.Variables["first"] is not @"C:\a2.txt")
                throw new InvalidOperationException("file selection module: " + files.Failure?.Error);
        }
        var scriptFiles = new ActionRuntime().Run(new() { Name = "script files", Content = new ScriptOperation { Source = "string Main() => qk.Selection.GetFiles()[0];" } }, new() {
            OpenUrl = _ => { }, SelectFiles = (_, _) => new(true, [@"C:\selected.txt"]),
        });
        if (!scriptFiles.Completed || scriptFiles.ReturnValue is not @"C:\selected.txt") throw new InvalidOperationException("script file selection: " + scriptFiles.Failure?.Error);
        string html = "Version:1.0\r\nSourceURL:https://source.test/\r\n<html><!--StartFragment--><b>中</b><!--EndFragment--></html>";
        var compositeSelection = ActionFlowRunner.Run(SelectedTextSample(false), new() { OpenUrl = _ => { }, ReadSelectedText = (request, cancelled) => {
            if (request != new ActionSelectedTextRequest(250, "Html", false) || cancelled()) throw new InvalidOperationException("selection request");
            return Engine.ActionSelectionReader.Decode("Html", new(System.Text.Encoding.UTF8.GetBytes(html + '\0')));
        } });
        if (!compositeSelection.Completed || compositeSelection.Variables["text"] is not string raw || raw != html
            || compositeSelection.Variables["html"] is not "<b>中</b>" || compositeSelection.Variables["url"] is not "https://source.test/"
            || compositeSelection.Variables["encoded"] is not string encoded || encoded != Uri.EscapeDataString(html) || compositeSelection.Variables["ok"] is not true)
            throw new InvalidOperationException("composite HTML selection: " + compositeSelection.Failure?.Error);
        var uiaSelection = ActionFlowRunner.Run(SelectedTextSample(true), new() { OpenUrl = _ => { }, ReadSelectedText = (request, cancelled) => {
            if (request != new ActionSelectedTextRequest(0, "UnicodeText", true) || cancelled()) throw new InvalidOperationException("UIA selection request");
            return new(true, "selected");
        } });
        if (!uiaSelection.Completed || uiaSelection.Variables["text"] is not "selected" || uiaSelection.Variables["ok"] is not true)
            throw new InvalidOperationException("composite UIA selection: " + uiaSelection.Failure?.Error);
        var selectedClipboard = new ProbeSelectionClipboard();
        var selectionProbe = new ActionRuntime().Run(new() { Name = "script selection", Content = new ScriptOperation { Source = "string Main() => qk.Selection.GetText()?.Trim();" } }, new() {
            OpenUrl = _ => { }, ReadScriptSelectionText = (request, cancelled, cleanup, warn) => Engine.ActionSelectionText.Run(request,
                new ProbeSelectionInput(selectedClipboard), selectedClipboard, cancelled, cleanup, warn, () => 0, _ => true),
        });
        if (!selectionProbe.Completed || selectionProbe.ReturnValue is not "selected" || !selectedClipboard.Restored) throw new InvalidOperationException("script selection restoration: " + selectionProbe.Failure?.Error);
        bool selectionStopped = false; selectedClipboard = new();
        var stoppedSelection = new ActionRuntime().Run(new() { Name = "stopped selection", Content = new ScriptOperation { Source = "string Main() => qk.Selection.GetText();" } }, new() {
            OpenUrl = _ => { }, IsCancelled = () => selectionStopped, ReadScriptSelectionText = (request, cancelled, cleanup, warn) => Engine.ActionSelectionText.Run(request,
                new ProbeSelectionInput(selectedClipboard, () => selectionStopped = true), selectedClipboard, cancelled, cleanup, warn, () => 0, _ => true),
        });
        if (!stoppedSelection.Cancelled || !selectedClipboard.Restored || stoppedSelection.Events.Single().CleanupFailed) throw new InvalidOperationException("script selection stopped restoration");
        int contextCopies = 0;
        var contextHost = new ActionFlowHost { OpenUrl = _ => { }, Invocation = new(ActionEntrySource.Panel) {
            MouseOrigin = new(-1920, 300), ScriptOrigin = new(ActiveWindow: new(123, "captured window", "probe", () => true), MouseDpi: 144, ReadImage: () => {
                contextCopies++; var image = BitmapSource.Create(1, 1, 96, 96, PixelFormats.Bgra32, null, new byte[] { 1, 2, 3, 255 }, 4); image.Freeze(); return image;
            }) } };
        var contextProbe = new ActionRuntime().Run(new() { Name = "script context", Content = new ScriptOperation { Source =
            "object Main() => new {qk.Context.Mouse,qk.Context.MouseDpi,Title=qk.Context.ActiveWindow.Title,Same=qk.Context.Image==qk.Context.Image};" } }, contextHost);
        if (!contextProbe.Completed || contextCopies != 1 || contextProbe.ReturnValue is not string contextJson || !contextJson.Contains("captured window"))
            throw new InvalidOperationException("script context snapshot: " + contextProbe.Failure?.Error);
        contextCopies = 0;
        contextProbe = new ActionRuntime().Run(new() { Name = "script context output", Content = new ScriptOperation { Source = "object Main() => qk.Context;" } }, contextHost);
        if (!contextProbe.Completed || contextCopies != 0 || contextProbe.ReturnValue is not string outputJson || !outputJson.Contains("\"activeWindow\":null") || !outputJson.Contains("\"image\":null"))
            throw new InvalidOperationException("script context handle output: " + contextProbe.Failure?.Error);
        var clipboardWrites = new List<ActionClipboardWriteRequest>();
        var clipboardProbe = new ActionRuntime().Run(new() { Name = "script clipboard", Content = new ScriptOperation { Source =
            "string Main() { var text=qk.Clipboard.GetText(); qk.Clipboard.SetText(text.Trim(), true); return qk.Clipboard.GetHtml(); }" } }, new() {
            OpenUrl = _ => { }, ReadClipboard = (request, _) => new(request.Format == "Html" ? System.Text.Encoding.UTF8.GetBytes("<b>result</b>\0") : System.Text.Encoding.Unicode.GetBytes("  probe  \0")),
            WriteClipboard = (request, _) => clipboardWrites.Add(request),
        });
        if (!clipboardProbe.Completed || clipboardProbe.ReturnValue is not "<b>result</b>" || clipboardWrites.Count != 1
            || clipboardWrites[0].Text != "probe" || !clipboardWrites[0].HideInHistory) throw new InvalidOperationException("script clipboard bridge: " + clipboardProbe.Failure?.Error);
        clipboardWrites.Clear();
        var filesProbe = new ActionRuntime().Run(new() { Name = "script clipboard files", Content = new ScriptOperation { Source =
            "int Main() { var files=qk.Clipboard.GetFiles(); qk.Clipboard.SetFiles(Array.Empty<string>(), true); return files.Length; }" } }, new() {
            OpenUrl = _ => { }, ReadClipboard = (request, _) => request.Format == "FileDrop"
                ? new(ActionClipboardFiles.Encode([@"C:\probe\file.txt"], () => { })) : throw new InvalidOperationException("file format"),
            WriteClipboard = (request, _) => clipboardWrites.Add(request),
        });
        if (!filesProbe.Completed || filesProbe.ReturnValue is not 1 || clipboardWrites.Count != 1 || !clipboardWrites[0].Cut
            || clipboardWrites[0].Files?.Count != 0) throw new InvalidOperationException("script clipboard files bridge: " + filesProbe.Failure?.Error);
        var action = new ActionDefinition { Name = "script probe", Content = new ScriptOperation { Source =
            "object Main(string quicker_in_param = \"\") { qk.Log(\"probe\"); return new { Input = qk.Context.Input, Raw = quicker_in_param, Client = typeof(HttpClient).Name }; }" } };
        var runtime = new ActionRuntime();
        var result = runtime.Run(action, new() { OpenUrl = _ => { } }, inputParameter: "literal| $= raw");
        if (!result.Completed || result.ReturnValue is not string text || !text.Contains("HttpClient") || !text.Contains("literal| $= raw") || result.ScriptLogs.Count != 1)
            throw new InvalidOperationException("script metadata/input/output: " + result.Failure?.Error);
        var absent = runtime.Run(action, new() { OpenUrl = _ => { } });
        if (!absent.Completed || absent.ReturnValue is not string empty || !empty.Contains("\"input\":null")) throw new InvalidOperationException("script absent input");
        var stopped = runtime.Run(new() { Name = "script cleanup", Content = new ScriptOperation { Source =
            "void Main() { try { qk.Wait(100); } catch(Exception) { qk.Log(\"caught\"); } finally { qk.Log(\"cleanup\"); } }" } },
            new() { OpenUrl = _ => { }, Wait = _ => false });
        if (!stopped.Cancelled || stopped.ScriptLogs.Count != 1 || stopped.ScriptLogs[0].Message != "cleanup") throw new InvalidOperationException("script stop cleanup");
    }

    private static Window ExpressionCandidates(bool variables)
    {
        var field = new System.Windows.Controls.TextBox { Text = variables ? "$= {zw" : "$= {token}.", FlowDirection = System.Windows.FlowDirection.LeftToRight, Margin = new Thickness(0, 0, 0, 8) };
        var panel = new System.Windows.Controls.StackPanel { Margin = new Thickness(16), Children = { field } };
        var window = new Window { Title = Strings.Get("Flow_CSharpType"), Width = 640, Height = 320, MaxHeight = 480, Content = panel };
        window.SetResourceReference(Window.BackgroundProperty, "BrushInk"); window.SetResourceReference(Window.ForegroundProperty, "BrushPaper");
        var assistance = ActionExpressionCompletion.Attach(field, () => [new() { Name = "token", Type = ActionValueType.Any, CSharpType = "Newtonsoft.Json.Linq.JToken" }, new() { Name = "中文变量", Type = ActionValueType.Text }]);
        window.Loaded += (_, _) => {
            field.UpdateLayout(); field.Select(field.Text.Length, 0); assistance.Show();
            var presentation = assistance.Popup.Child; assistance.Popup.IsOpen = false; assistance.Popup.Child = null;
            // Render the actual candidate content; an offscreen window shot cannot include a separate popup HWND.
            if (presentation != null) panel.Children.Add(presentation);
        };
        return window;
    }

    private static ActionProgramWindow SpecifiedVariableEditor(bool missing)
    {
        var window = new ActionProgramWindow(new() { Variables = missing
            ? [new() { Name = "value", Type = ActionValueType.Specified, CSharpType = "Unavailable.Package.Widget" }]
            : [new() { Name = "counter", Type = ActionValueType.Specified, CSharpType = "int", DefaultValue = "$= 5" },
               new() { Name = "items", Type = ActionValueType.Specified, CSharpType = "List<string>", DefaultValue = "$= new List<string> { \"one\", \"two\" }" },
               new() { Name = "optional", Type = ActionValueType.Specified, CSharpType = "int?" }] });
        window.Loaded += (_, _) => { ((System.Windows.Controls.TabControl)window.FindName("ProgramTabs")).SelectedIndex = 1;
            ((System.Windows.Controls.DataGrid)window.FindName("VariablesGrid")).SelectedIndex = 0; };
        return window;
    }

    private static ActionDataWindow ActionDataSample(bool empty, bool longText)
    {
        string directory = Path.Combine(Path.GetTempPath(), "cw-action-data-shot-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(directory);
        var values = new ActionStateValues(); values.Load(Path.Combine(directory, ActionStateValues.FileName));
        if (!empty)
        {
            values.Set("sample", "$var:counter", "6"); values.Set("sample", "folder", "D:\\Documents");
            values.Set("sample", "settings", "{\"enabled\":true,\"label\":\"中文\"}");
            if (longText) values.Set("sample", "long", string.Join("\n", Enumerable.Repeat("中文 · state data · $=raw · state", 200)));
        }
        values.Set(null, "private-global", "not displayed"); values.Flush();
        var window = new ActionDataWindow(longText ? string.Join(" · ", Enumerable.Repeat("Action data", 40)) : Strings.Get("Action_Data"), "sample", values, _ => { });
        window.Closed += (_, _) => { values.Retire(); foreach (string file in Directory.GetFiles(directory)) File.Delete(file); Directory.Delete(directory); };
        return window;
    }

    private static ActionProgramWindow StateStorageEditor(string operation)
    {
        var step = ActionModules.Create(ActionStateStorage.Key); step.Inputs["type"].Value = operation; step.Inputs["key"].Value = "counter";
        step.Inputs["value"].Value = "$={n}+1"; step.Inputs["defaultValue"].Value = "0"; step.Inputs["inputIfEmpty"].Value = "true";
        step.Inputs["prompt"].Value = Strings.Get("Flow_StateAskEmpty"); step.Inputs["badgeText"].Value = "7"; step.Inputs["badgeColor"].Value = "#EE0000";
        step.Inputs["badgeTextColor"].Value = "#FFFFFF"; step.Inputs["overlayIcon"].Value = "fa:Solid_Circle:#00AA00"; step.Inputs["actionContextMenu"].Value = "Run|raw";
        step.Outputs = new() { ["isSuccess"] = "ok", ["value"] = "value", ["isEmpty"] = "empty" };
        var editor = new ActionProgramWindow(new() { Variables = [new() { Name = "n", Type = ActionValueType.Integer, DefaultValue = "7" },
            new() { Name = "value", Type = ActionValueType.Any }, new() { Name = "ok", Type = ActionValueType.Boolean }, new() { Name = "empty", Type = ActionValueType.Boolean }], Steps = [step] });
        editor.Loaded += (_, _) => ((System.Windows.Controls.TreeViewItem)((System.Windows.Controls.TreeView)editor.FindName("StepTree")).Items[0]).IsSelected = true;
        return editor;
    }

    private static ActionProgramWindow ComputeModuleEditor(bool enhanced)
    {
        var step = ActionModules.Create(ActionCompute.Key);
        step.Inputs["expression"].Value = enhanced ? "Math.Pow({n}, 2)" : "50 * 2 * Sqrt(40)";
        step.Inputs["evalVar"].Value = enhanced ? "true" : "false";
        step.Outputs = new() { ["isSuccess"] = "ok", ["output"] = "value" };
        var editor = new ActionProgramWindow(new() { Variables = [new() { Name = "n", Type = ActionValueType.Integer, DefaultValue = "3" },
            new() { Name = "value", Type = ActionValueType.Any }, new() { Name = "ok", Type = ActionValueType.Boolean }], Steps = [step] });
        editor.Loaded += (_, _) => ((System.Windows.Controls.TreeViewItem)((System.Windows.Controls.TreeView)editor.FindName("StepTree")).Items[0]).IsSelected = true;
        return editor;
    }

    private static void CheckActionCompute()
    {
        foreach (bool enhanced in new[] { false, true })
        {
            var step = ActionModules.Create(ActionCompute.Key);
            step.Inputs["expression"].Value = enhanced ? "Math.Pow({n}, 2)" : "Abs(-1) + Max(1,2)";
            step.Inputs["evalVar"].Value = enhanced ? "true" : "false";
            step.Outputs = new() { ["isSuccess"] = "ok", ["output"] = "value" };
            var program = new ActionProgram { Variables = [new() { Name = "n", Type = ActionValueType.Integer, DefaultValue = "3" },
                new() { Name = "value", Type = ActionValueType.Any }, new() { Name = "ok", Type = ActionValueType.Boolean }], Steps = [step] };
            var result = new ActionRuntime().Run(new() { Name = "compute probe", Content = program }, new() { OpenUrl = _ => throw new InvalidOperationException("pure compute probe") });
            if (!result.Completed || !Equals(result.Variables["ok"], true)
                || Convert.ToDouble(result.Variables["value"], System.Globalization.CultureInfo.InvariantCulture) != (enhanced ? 9 : 3))
                throw new InvalidOperationException("compute pipeline: " + result.Failure?.Error);
        }
        using var license = typeof(ActionCompute).Assembly.GetManifestResourceStream("Clockwork.NCalc.License.txt");
        if (license == null || !new StreamReader(license).ReadToEnd().Contains("BSD 3-Clause")) throw new InvalidOperationException("compute license missing");
    }

    private static void CheckActionOutputBinding()
    {
        var step = ActionModules.Create(ActionCompute.Key);
        step.Inputs["expression"].Value = "'bad'";
        step.Outputs = new() { ["isSuccess"] = "ok", ["output"] = "number" };
        var program = new ActionProgram { Variables = [new() { Name = "number", Type = ActionValueType.Integer, DefaultValue = "5" },
            new() { Name = "ok", Type = ActionValueType.Boolean }], Steps = [step] };
        var result = ActionFlowRunner.Run(program, new() { OpenUrl = _ => throw new InvalidOperationException("pure binding probe") });
        var error = result.Failure?.ExpressionError;
        if (result.Completed || error is not { Stage: ActionExpressionStage.Conversion, IsOutput: true, Field: "output", ReceiverVariable: "number" }
            || error.StepId != step.Id || !Equals(result.Variables["number"], 5L) || !Equals(result.Variables["ok"], false))
            throw new InvalidOperationException("output binding diagnostic: " + result.Failure?.Error);
    }

    private static void CheckActionParameterShortcuts()
    {
        var input = new System.Windows.Controls.TextBox { Text = "{missing}" };
        string? copied = null;
        ActionParameterShortcuts.Attach(input, true, text => copied = text, error => throw new InvalidOperationException("copy probe", error));
        var mode = (System.Windows.Input.RoutedCommand)input.InputBindings.OfType<System.Windows.Input.KeyBinding>()
            .Single(binding => binding.Key == System.Windows.Input.Key.F1).Command;
        foreach (var expected in new[] { "$${missing}", "$={missing}", "{missing}" })
        {
            mode.Execute(null, input);
            if (input.Text != expected) throw new InvalidOperationException("parameter prefix cycle");
        }
        input.Select(1, 2);
        var copy = (System.Windows.Input.RoutedCommand)input.InputBindings.OfType<System.Windows.Input.KeyBinding>()
            .Single(binding => binding.Key == System.Windows.Input.Key.C).Command;
        copy.Execute(null, input);
        if (copied != "{missing}") throw new InvalidOperationException("complete parameter copy");
    }

    private static void CheckActionVariableRename()
    {
        var compute = ActionModules.Create(ActionCompute.Key);
        compute.Inputs["expression"].Value = "{n} + 1"; compute.Inputs["evalVar"].Value = "true"; compute.Outputs["output"] = "value";
        var open = ActionModules.Create("sys:openUrl"); open.Inputs["url"].Value = "$$https://example.invalid/{n}";
        var program = new ActionProgram { Variables = [new() { Name = "n", Type = ActionValueType.Integer, DefaultValue = "2" },
            new() { Name = "copy", Type = ActionValueType.Integer, DefaultValue = "$= {n} + 1" },
            new() { Name = "value", Type = ActionValueType.Integer }], Steps = [compute, open] };
        ActionVariableEditing.Rename(program, program.Variables[0], "数量");
        string? opened = null;
        var result = ActionFlowRunner.Run(program, new() { OpenUrl = url => opened = url });
        if (!result.Completed || !Equals(result.Variables["copy"], 3L) || !Equals(result.Variables["value"], 3L) || opened != "https://example.invalid/2")
            throw new InvalidOperationException("variable rename pipeline: " + result.Failure?.Error);
    }

    private static void CheckActionExpressions()
    {
        CheckActionVariableRename();
        CheckActionParameterShortcuts();
        CheckActionCompute();
        CheckActionOutputBinding();
        CheckActionScripts();
        CheckWaitAnyLifetime();
        CheckEachContexts();
        var debugProbe = new ActionDebugSession(); int pauseCount = 0;
        debugProbe.Changed += () => { if (debugProbe.State.Status == ActionDebugStatus.Paused) { pauseCount++; debugProbe.Resume(ActionDebugCommand.Into); } };
        var debugged = new ActionRuntime().Run(new() { Name = "debug-probe", Content = ActionModules.SearchSelection() },
            new() { Debug = debugProbe, OpenUrl = _ => { }, ReadSelectedText = (_, _) => new(true, "debug probe") });
        if (!debugged.Completed || pauseCount < 3 || debugProbe.State.Status != ActionDebugStatus.Completed) throw new InvalidOperationException("debug pipeline probe");
        var traceSample = new ActionDefinition { Name = "trace-probe", Content = ActionModules.SearchSelection() };
        foreach (bool values in new[] { false, true })
        {
            var trace = new ActionTraceSession(values);
            var traced = new ActionRuntime().Run(traceSample, new() { Trace = trace, OpenUrl = _ => { }, ReadSelectedText = (_, _) => new(true, "probe secret") });
            var records = trace.Snapshot();
            if (!traced.Completed || records.Count(r => r.Kind == ActionTraceKind.ActionEnded) != 1
                || records.Any(r => !values && (r.Value?.Preview != null || r.Source != null))
                || values && !records.Any(r => r.Value?.Preview == "probe secret")) throw new InvalidOperationException("trace contract");
        }
        var mouseOrigin = new ActionInvocation(ActionEntrySource.Panel, "origin-probe") { MouseOrigin = new(-1200, 240) };
        if (!ReferenceEquals(mouseOrigin, ActionOriginCapture.ForHost(mouseOrigin, () => throw new InvalidOperationException("origin must not be resampled")))) throw new InvalidOperationException("origin snapshot");
        var originResult = new ActionRuntime().Run(new() { Name = "origin", Content = new UrlOperation { Url = "https://example.com" } }, new() { Invocation = mouseOrigin, OpenUrl = _ => { } });
        if (!originResult.Completed || originResult.Invocation?.MouseOrigin != mouseOrigin.MouseOrigin) throw new InvalidOperationException("origin propagation");
        string originSlot = Path.Combine(Path.GetTempPath(), "cw-origin-probe-" + Guid.NewGuid().ToString("N") + ".json");
        try {
            var request = new ActionRunRequest { Identifier = "origin", MouseOrigin = mouseOrigin.MouseOrigin };
            if (!RunRequest.Write(request, originSlot, () => { }, TimeSpan.Zero) || RunRequest.Take(originSlot) != request) throw new InvalidOperationException("origin transport");
        } finally { File.Delete(originSlot); }
        foreach (bool parallel in new[] { false, true })
        {
            int groupOpened = 0;
            var groupProbe = new ActionRuntime().Run(new() { Name = "group", Content = StepGroupSample(parallel) }, new() { OpenUrl = _ => Interlocked.Increment(ref groupOpened) });
            if (!groupProbe.Completed || groupProbe.Stopped || groupOpened != (parallel ? 2 : 1) || !Equals(groupProbe.Variables["ok"], false)
                || !Equals(groupProbe.Variables["error"], "group failure") || !groupProbe.Events.Any(item => !item.Success && item.SuppressDebug && item.GroupPath.Count == 1)
                || groupProbe.Events[^2].Concurrent != parallel) throw new InvalidOperationException("step group boundary");
        }
        foreach (string mode in ActionMouse.Modes) {
            var api = new ProbeMouse();
            var mouse = new ActionRuntime().Run(new() { Name = "mouse", Content = MouseSample(mode) }, new() {
                Invocation = new() { MouseOrigin = new(-100, 20) }, OpenUrl = _ => throw new InvalidOperationException("mouse probe must stay pure"), CreateMouse = _ => api });
            if (!mouse.Completed || mode == "getMouseOriginPosition" && !Equals(mouse.Variables["mouseLocation"], "-100,20")
                || mode == "getMouseCurrentPosition" && !Equals(mouse.Variables["cursorType"], "IBeam")
                || mode == "restore" && api.Position != new ActionMousePoint(-100, 20)
                || (mode is "move" or "moveTo" or "moveToXy" || ActionMouse.WindowMode(mode)) && api.Position != new ActionMousePoint(300, 400)) throw new InvalidOperationException("mouse pipeline");
        }
        foreach (string mode in ActionKeyOperation.Modes) {
            var probe = new ProbeKeyOperations(); var keyControl = new ActionRuntime().Run(new() { Name = "key control", Content = KeyOperationSample(mode) }, new() {
                OpenUrl = _ => throw new InvalidOperationException("key control probe must stay pure"), CreateKeyOperations = _ => probe });
            if (!keyControl.Completed || probe.Calls.Count != (mode == "key_down" ? 2 : 1)
                || mode == "get_key_state" && (!Equals(keyControl.Variables["down"], true) || !Equals(keyControl.Variables["locked"], true))) throw new InvalidOperationException("key control pipeline");
        }
        var keyInputProbe = new ProbeKeyInput();
        var keyInputResult = new ActionRuntime().Run(new() { Name = "recorded keys", Content = KeyInputSample() }, new() {
            OpenUrl = _ => throw new InvalidOperationException("recorded keys probe must stay pure"), CreateKeyInput = _ => keyInputProbe, Wait = _ => true });
        if (!keyInputResult.Completed || keyInputProbe.Strokes != 2 || !keyInputProbe.Disposed) throw new InvalidOperationException("recorded keys pipeline");
        string? sent = null;
        var keyResult = new ActionRuntime().Run(new() { Name = "send keys", Content = SendKeysSample() }, new() {
            OpenUrl = _ => throw new InvalidOperationException("SendKeys probe must stay pure"), SendKeys = (keys, _) => sent = keys });
        if (!keyResult.Completed || sent != "^(kc){LEFT 2}{+}中文") throw new InvalidOperationException("SendKeys pipeline");
        foreach (string method in new[] { "paste", "input" }) {
            var probe = new ProbeTextOutput(); int writes = 0;
            var outputResult = new ActionRuntime().Run(new() { Name = "text output", Content = OutputTextSample(method) }, new() {
                OpenUrl = _ => throw new InvalidOperationException("output probe must stay pure"), CreateTextOutput = _ => probe,
                WriteClipboard = (r, _) => { if (r.Type != "text" || !r.HideInHistory) throw new InvalidOperationException("clipboard output request"); writes++; }, Wait = _ => true });
            if (!outputResult.Completed || !Equals(outputResult.Variables["ok"], true) || !probe.Disposed || probe.Returns != 1
                || (method == "paste" ? writes != 1 || probe.Pastes != 1 : writes != 0 || probe.Scalars == 0)) throw new InvalidOperationException("text output pipeline");
        }
        foreach (var operation in new LaunchOperation[] { new StartProgramOperation { Target = "tool.exe", Arguments = "--preview" },
            new OpenFileOperation { Target = "report.txt" }, new OpenFolderOperation { Target = "work" } }) {
            ActionLaunchRequest? captured = null;
            var launch = new ActionRuntime().Run(new() { Name = "launch", Content = operation }, new() {
                OpenUrl = _ => throw new InvalidOperationException("launch probe must not use a URL"), Launch = (request, _) => captured = request });
            if (!launch.Completed || captured?.Target != operation.Target) throw new InvalidOperationException("simple launch flow");
        }
        // Run in the published exe too: compiler references must work without loose framework DLLs.
        var frame = new Dictionary<string, object> { ["value"] = 2d };
        const string source = "$= {value} * 2";
        if (!Equals(ActionExpression.Evaluate(source, frame), 4d)) throw new InvalidOperationException("expression result");
        frame["value"] = 3d;
        if (!Equals(ActionExpression.Evaluate(source, frame), 6d)) throw new InvalidOperationException("expression cache");
        var program = ActionModules.SearchSelection();
        program.Variables.Add(new() { Name = "computed", Type = ActionValueType.Number, DefaultValue = "$= 1 + 2" });
        program.Steps[1].Inputs["condition"] = new() { Value = "$= {computed} == 3 && {selected}" };
        var opened = new List<string>();
        var result = ActionFlowRunner.Run(program, new() { OpenUrl = opened.Add, ReadSelectedText = (_, _) => new(false, "") });
        if (!result.Completed || opened.Single() != "https://www.google.com") throw new InvalidOperationException("expression pipeline");
        var sub = new ActionSubprogram { Name = "smoke", Variables = program.Variables, Steps = program.Steps };
        var call = ActionModules.Create("sys:subprogram"); call.SubprogramId = sub.Id;
        opened.Clear();
        result = ActionFlowRunner.Run(new ActionProgram { Subprograms = [sub], Steps = [call] },
            new() { OpenUrl = opened.Add, ReadSelectedText = (_, _) => new(false, "") });
        if (!result.Completed || opened.Single() != "https://www.google.com") throw new InvalidOperationException("subprogram pipeline");
        var document = ActionCallSample(); opened.Clear();
        result = new ActionRuntime().Run(document.Actions[0], new() { OpenUrl = opened.Add }, document);
        if (!result.Completed || opened.Single() != "https://example.com/?q=a%26b") throw new InvalidOperationException("action call pipeline");
        ((ActionProgram)document.Actions[0].Content).Steps[0].Inputs["debug"].Value = "$= true";
        ActionTraceReport? calledTrace = null;
        result = new ActionRuntime().Run(document.Actions[0], new() { OpenUrl = _ => { }, ReportTrace = report => calledTrace = report }, document);
        if (!result.Completed || calledTrace?.ActionId != document.Actions[1].Id
            || !calledTrace.Trace.Snapshot().Any(r => r.Value?.Preview == "a%26b")
            || calledTrace.Trace.Snapshot().Any(r => r.ActionId == document.Actions[0].Id && r.Value?.Preview != null)) throw new InvalidOperationException("called debug scope");
        document = PublicSubprogramSample(); opened.Clear();
        result = new ActionRuntime().Run(document.Actions[0], new() { OpenUrl = opened.Add, ReadSelectedText = (_, _) => new(false, "") }, document);
        if (!result.Completed || opened.Single() != "https://www.google.com") throw new InvalidOperationException("public subprogram pipeline");
        var external = RunRequest.ParseActionArgs(["--debug-action=smoke entry", "--action-param=  $= {raw}  "])!;
        var stop = ActionModules.Create("sys:stop"); stop.Inputs["return"].Value = "$= {quicker_in_param}";
        var echo = new ActionDefinition { Name = external.Identifier, Content = new ActionProgram { Steps = [stop] } };
        document = new() { Actions = [echo] };
        result = new ActionRuntime().Run(ActionRuntime.Resolve(document, external.Identifier),
            new() { OpenUrl = _ => { }, Invocation = new(ActionEntrySource.CommandLine, Interactive: false) { RecordParameters = external.Debug } }, document, external.InputParameter);
        if (!result.Completed || !Equals(result.ReturnValue, external.InputParameter) || result.Invocation?.Source != ActionEntrySource.CommandLine)
            throw new InvalidOperationException("external action pipeline");
        program = ActionModules.SearchSelection(); program.Steps[0].Inputs["useActionParam"].Value = "true";
        opened.Clear();
        result = new ActionRuntime().Run(new() { Name = "parameter search", Content = program },
            new() { OpenUrl = opened.Add, ReadSelectedText = (_, _) => throw new InvalidOperationException("unexpected clipboard read") }, inputParameter: "a&b");
        if (!result.Completed || opened.Single() != "https://www.google.com/search?q=a%26b")
            throw new InvalidOperationException("parameter selection pipeline");
        opened.Clear();
        var startup = new Engine.ActionStartupPlan(StartupActionSample()).RunAsync((entry, action, catalog, budget) =>
            new ActionRuntime().RunAsync(action, new() { OpenUrl = opened.Add,
                Invocation = new(ActionEntrySource.Startup, entry.Id, Interactive: false) }, catalog, entry.InputParameter, budget: budget),
            _ => throw new InvalidOperationException("unexpected startup wait"), () => false).GetAwaiter().GetResult();
        if (startup.Summary.Total != 1 || startup.Summary.Fail != 0 || opened.Single() != "https://www.google.com/search?q=a%26b")
            throw new InvalidOperationException("startup action pipeline");
        opened.Clear();
        var gestures = new ActionGestureRouter(GestureActionSample()); var selected = gestures.Resolve("UD", "notepad.exe")!;
        result = new ActionRuntime().Run(selected.Action!, new() { OpenUrl = opened.Add,
            ReadSelectedText = (_, _) => throw new InvalidOperationException("gesture parameter must bypass clipboard"),
            Invocation = new(ActionEntrySource.Gesture, selected.Rule.Id) }, selected.Document, selected.Rule.InputParameter);
        if (!result.Completed || opened.Single() != "https://www.google.com/search?q=a%26b" || gestures.Resolve("UD", "code")?.Rule.Blocked != true)
            throw new InvalidOperationException("gesture action pipeline");
        opened.Clear();
        var reminderSample = ReminderActionSample(); var reminderPlan = new ActionReminderPlan(reminderSample.Reminder, reminderSample.Document);
        result = new ActionRuntime().Run(reminderPlan.Action, new() { OpenUrl = opened.Add,
            ReadSelectedText = (_, _) => throw new InvalidOperationException("schedule parameter must bypass clipboard"),
            Invocation = new(ActionEntrySource.Schedule, reminderPlan.ReminderId, Interactive: false) },
            reminderPlan.Document, reminderPlan.Reference.InputParameter);
        if (!result.Completed || opened.Single() != "https://www.google.com/search?q=a%26b")
            throw new InvalidOperationException("reminder action pipeline");
        var appointmentSample = AppointmentActionSample(); Reminder? created = null;
        result = new ActionRuntime().Run(appointmentSample.Caller, new() { OpenUrl = _ => throw new InvalidOperationException("appointment ran before due"),
            ScheduleAction = (request, _) => { created = ActionAppointment.Prepare(request, appointmentSample.Document, DateTime.Now); return created.Id; } }, appointmentSample.Document);
        if (!result.Completed || created?.LibraryAction?.Snapshot == null) throw new InvalidOperationException("appointment creation pipeline");
        var duePlan = new ActionReminderPlan(ConfigStore.DeepClone(created), new()); opened.Clear();
        result = new ActionRuntime().Run(duePlan.Action, new() { OpenUrl = opened.Add,
            ReadSelectedText = (_, _) => throw new InvalidOperationException("appointment input must bypass clipboard") }, duePlan.Document, duePlan.Reference.InputParameter);
        if (!result.Completed || opened.Single() != "https://www.google.com/search?q=a%26b") throw new InvalidOperationException("appointment due pipeline");
        document = PanelActionSample(); opened.Clear();
        var panelUsage = new Dictionary<string, PanelUsageStore.TileUsage>();
        var pages = Services.ActionPanelBuilder.Build(() => document, "NOTEPAD.EXE", 42,
            key => PanelUsageStore.RecordClick(panelUsage, key, 1000), (selection, target) =>
            {
                if (target != 42) throw new InvalidOperationException("panel target");
                var outcome = new ActionRuntime().Run(selection.Action, new() { OpenUrl = opened.Add,
                    ReadSelectedText = (_, _) => throw new InvalidOperationException("panel parameter must bypass clipboard"),
                    Invocation = new(ActionEntrySource.Panel, selection.Location.Id) }, selection.Document, selection.Location.InputParameter);
                if (!outcome.Completed) throw new InvalidOperationException("panel invocation");
            }, _ => { }, _ => { }, _ => { }, panelUsage);
        foreach (var tile in pages.SelectMany(page => page.Tiles)) tile.Run();
        if (!opened.SequenceEqual(["https://www.google.com/search?q=local", "https://www.google.com/search?q=a%26b"]) || panelUsage.Count != 2)
            throw new InvalidOperationException("panel scene and position pipeline");
        document.PanelLocations.RemoveAt(0); pages[1].Tiles[0].Run();
        if (opened.Count != 2) throw new InvalidOperationException("removed panel position");
        var inline = InlineAppointmentSample(); Reminder? inlineTask = null;
        result = new ActionRuntime().Run(inline.Action, new() { OpenUrl = _ => throw new InvalidOperationException("inline body ran before due"),
            ReadSelectedText = (_, _) => new(true, "a&b"), ScheduleAction = (request, _) =>
            { inlineTask = ActionAppointment.Prepare(request, new(), DateTime.Now); return inlineTask.Id; } });
        if (!result.Completed || inlineTask == null) throw new InvalidOperationException("inline appointment creation");
        var inlinePlan = new ActionReminderPlan(ConfigStore.DeepClone(inlineTask), new()); opened.Clear();
        result = new ActionRuntime().Run(inlinePlan.Action, new() { OpenUrl = opened.Add, InitialVariables = inlinePlan.InitialVariables }, inlinePlan.Document);
        if (!result.Completed || opened.Single() != "https://www.google.com/search?q=a%26b")
            throw new InvalidOperationException("inline appointment data pipeline");
        appointmentSample = AppointmentActionSample(); created = null;
        ((ActionProgram)appointmentSample.Caller.Content).Steps[0].Inputs["mode"].Value = "ask";
        result = new ActionRuntime().Run(appointmentSample.Caller, new() { OpenUrl = _ => throw new InvalidOperationException("rule ran before due"),
            PickAppointmentTiming = (_, _) => new() { RecurType = "monthly", MonthlyDay = 31, Time = "10:30", IntervalMinutes = 20 },
            ScheduleAction = (request, _) => { created = ActionAppointment.Prepare(request, appointmentSample.Document, DateTime.Now); return created.Id; } }, appointmentSample.Document);
        if (!result.Completed || created is not { RecurType: "monthly", MonthlyDay: 31, IntervalMinutes: 20, ScheduledAt: null })
            throw new InvalidOperationException("appointment timing choice pipeline");
        duePlan = new ActionReminderPlan(ConfigStore.DeepClone(created), new()); opened.Clear();
        result = new ActionRuntime().Run(duePlan.Action, new() { OpenUrl = opened.Add }, duePlan.Document, duePlan.Reference.InputParameter);
        if (!result.Completed || opened.Single() != "https://www.google.com/search?q=a%26b") throw new InvalidOperationException("recurring appointment data pipeline");
        foreach (var mode in new[] { "1", "2" })
        {
            result = new ActionRuntime().Run(new() { Name = "text pipeline", Content = TextModuleSample(mode) },
                new() { OpenUrl = _ => throw new InvalidOperationException("text probe must stay pure") });
            if (!result.Completed || !Equals(result.ReturnValue, mode == "1" ? "1:a,1" : "2:a1,b2"))
                throw new InvalidOperationException("text module and regex object pipeline: " + result.Events.LastOrDefault()?.Error);
        }
        result = new ActionRuntime().Run(new() { Name = "string processing", Content = StringProcessSample() },
            new() { OpenUrl = _ => throw new InvalidOperationException("string probe must stay pure") });
        if (!result.Completed || !Equals(result.ReturnValue, "***文")) throw new InvalidOperationException("code page and string expression pipeline");
        foreach (var (method, data, expected) in new[]
        {
            ("sha256Hash", "abc", "ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad"),
            ("toCnNum", "10000.01", "壹万元零壹分"), ("cn2num", "一万零一点五", "10001.5"),
        })
        {
            var step = ActionModules.Create(ActionStringProcess.Key); step.Inputs["method"].Value = method; step.Inputs["data"].Value = data;
            var output = ActionStringProcess.Execute(key => ActionParameters.Resolve(step.Inputs[key],
                ActionStringProcess.Module.Inputs.Single(p => p.Key == key).Type, new Dictionary<string, object>()), () => false);
            if (!output.Success || !Equals(output.Outputs["output"], expected)) throw new InvalidOperationException("string processing: " + method);
        }
        result = new ActionRuntime().Run(new() { Name = "typed text", Content = TypedTextSample() },
            new() { OpenUrl = _ => throw new InvalidOperationException("typed text probe must stay pure") });
        string typedExpected = "2/6/5/2/" + new DateTime(2031, 2, 3).ToString("yyyy-MM-dd", System.Globalization.CultureInfo.CurrentCulture) + "/9007199254740994";
        if (!result.Completed || !Equals(result.ReturnValue, typedExpected))
            throw new InvalidOperationException("Int64, DateTime and text modules: " + result.Events.LastOrDefault()?.Error);
        foreach (var type in new[] { ActionValueType.Integer, ActionValueType.DateTime })
        {
            object value = type == ActionValueType.Integer ? 9007199254740993L : new DateTime(2031, 2, 3, 4, 5, 6, DateTimeKind.Utc);
            var restored = ActionCapturedValues.Read(ActionCapturedValues.Freeze(value, type), type);
            if (!Equals(value, restored) || value is DateTime date && ((DateTime)restored).Kind != date.Kind)
                throw new InvalidOperationException("typed capture " + type);
        }
        bool rejectedFraction = false;
        try { ActionParameters.Resolve(new() { Value = "$= \"1.000000000000000000000000000001\"" }, ActionValueType.Integer, new Dictionary<string, object>()); }
        catch (ActionExpressionException) { rejectedFraction = true; }
        if (!rejectedFraction) throw new InvalidOperationException("integer textual precision through formula fallback");
        result = new ActionRuntime().Run(new() { Name = "JSON pipeline", Content = JsonModuleSample() },
            new() { OpenUrl = _ => throw new InvalidOperationException("JSON probe must stay pure") });
        if (!result.Completed || !Equals(result.ReturnValue, "a,b:2031:dotted:9223372036854775809:7"))
            throw new InvalidOperationException("JSONPath and object expression pipeline: " + result.Events.LastOrDefault()?.Error);
        using var jsonLicense = typeof(ActionJsonExtract).Assembly.GetManifestResourceStream("Clockwork.Newtonsoft.Json.License.txt");
        if (jsonLicense == null) throw new InvalidOperationException("embedded JSON dependency license");
        result = new ActionRuntime().Run(new() { Name = "dictionary pipeline", Content = DictionarySample() },
            new() { OpenUrl = _ => throw new InvalidOperationException("dictionary probe must stay pure") });
        if (!result.Completed || !Equals(result.ReturnValue, "q=a%2Bb&count=42:42:True"))
            throw new InvalidOperationException("dictionary operations and typed expression pipeline: " + result.Events.LastOrDefault()?.Error);
        var dictionary = (Dictionary<string, object>)ActionParameters.ConvertValue("json:{\"nested\":{\"x\":[true,null]}}", ActionValueType.Dictionary);
        var dictionaryCapture = ActionCapturedValues.Freeze(dictionary, ActionValueType.Dictionary);
        var restoredDictionary = (Dictionary<string, object>)ActionParameters.ConvertValue(ActionCapturedValues.Read(dictionaryCapture, ActionValueType.Dictionary), ActionValueType.Dictionary);
        if (ActionDictionary.Text(dictionary) != ActionDictionary.Text(restoredDictionary)) throw new InvalidOperationException("dictionary capture round trip");
        result = new ActionRuntime().Run(new() { Name = "assignment pipeline", Content = AssignmentSample() },
            new() { OpenUrl = _ => throw new InvalidOperationException("assignment probe must stay pure") });
        if (!result.Completed || !Equals(result.ReturnValue, "old:changed:one:two|three"))
            throw new InvalidOperationException("assignment copies and multiline list conversion: " + result.Events.LastOrDefault()?.Error);
        result = new ActionRuntime().Run(new() { Name = "clipboard custom", Content = ClipboardSample("Custom") },
            new() { OpenUrl = _ => throw new InvalidOperationException("clipboard probe must stay pure"), ReadClipboard = (_, _) => new(System.Text.Encoding.UTF8.GetBytes("中文🙂\0padding"), 42) });
        if (!result.Completed || !Equals(result.ReturnValue, "中文🙂:42")) throw new InvalidOperationException("clipboard custom encoding pipeline");
        result = new ActionRuntime().Run(new() { Name = "clipboard HTML", Content = ClipboardSample("Html") },
            new() { OpenUrl = _ => throw new InvalidOperationException("clipboard probe must stay pure"), ReadClipboard = (_, _) => new(System.Text.Encoding.UTF8.GetBytes("<html><!--StartFragment-->中文🙂<!--EndFragment--></html>"), 17) });
        if (!result.Completed || !Equals(result.ReturnValue, "中文🙂::17")) throw new InvalidOperationException("clipboard HTML fragment pipeline");
        var waitClipboard = ActionModules.Create(ActionClipboardWait.Key); waitClipboard.Inputs["maxWaitSeconds"].Value = "$= 0.025";
        waitClipboard.Outputs["isSuccess"] = "changed"; long waitClock = 0;
        result = new ActionRuntime().Run(new() { Name = "clipboard wait", Content = new ActionProgram {
            Variables = [new() { Name = "changed", Type = ActionValueType.Boolean }], Steps = [waitClipboard] } },
            new() { OpenUrl = _ => throw new InvalidOperationException("wait probe must stay pure"), MonotonicMilliseconds = () => waitClock,
                Wait = ms => { waitClock += ms; return true; }, ClipboardSnapshot = () => new(waitClock < 20 ? 10u : 11u) });
        if (!result.Completed || !Equals(result.Variables["changed"], true) || waitClock != 20) throw new InvalidOperationException("clipboard sequence wait pipeline");
        var clipboardWrite = ClipboardWriteSample("html"); int writtenFormats = 0;
        result = new ActionRuntime().Run(new() { Name = "clipboard write HTML", Content = clipboardWrite }, new() {
            OpenUrl = _ => throw new InvalidOperationException("write probe must stay pure"), WriteClipboard = (request, cancelled) => {
                var formats = Engine.ActionClipboardWriteEncoding.Build(request, 65001, cancelled); writtenFormats = formats.Count;
                var html = System.Text.Encoding.UTF8.GetString(formats[0].Data).TrimEnd('\0');
                if (ActionClipboardHtml.Parse(html, formats[0].Data).Fragment != "<b>中文🙂</b>") throw new InvalidOperationException("CF_HTML write offsets"); } });
        if (!result.Completed || writtenFormats != 2) throw new InvalidOperationException("clipboard HTML write pipeline");
        clipboardWrite = ClipboardWriteSample("image");
        var imageAssign = ActionModules.Create("sys:assign"); imageAssign.Inputs["input"].Value = "$= System.Windows.Media.Imaging.BitmapSource.Create(1,1,96,96,System.Windows.Media.PixelFormats.Bgra32,null,new byte[] {10,20,30,128},4)";
        imageAssign.Outputs["output"] = "image"; clipboardWrite.Steps.Insert(0, imageAssign);
        var imageReturn = ActionModules.Create("sys:stop"); imageReturn.Inputs["return"].Value = "$= {image}.PixelWidth"; clipboardWrite.Steps.Add(imageReturn);
        result = new ActionRuntime().Run(new() { Name = "clipboard write image", Content = clipboardWrite }, new() {
            OpenUrl = _ => throw new InvalidOperationException("write probe must stay pure"), WriteClipboard = (request, cancelled) =>
                writtenFormats = Engine.ActionClipboardWriteEncoding.Build(request, 65001, cancelled).Count });
        if (!result.Completed || writtenFormats != 3 || !Equals(result.ReturnValue, 1)) throw new InvalidOperationException("typed image write pipeline");
        var imageData = Engine.ActionClipboardWriteEncoding.Build(new("image", Image: (System.Windows.Media.Imaging.BitmapSource)result.Variables["image"]), 65001, () => false);
        foreach (var (format, bytes) in new[] { ("PNG", imageData[0].Data), ("DIBV5", imageData[1].Data), ("DIB", imageData[2].Data) })
        {
            writtenFormats = 0;
            var imageResult = new ActionRuntime().Run(new() { Name = "clipboard read image", Content = ClipboardImageSample() }, new() {
                OpenUrl = _ => throw new InvalidOperationException("image probe must stay pure"), ReadClipboardImage = _ => new(format, bytes, 42),
                WriteClipboard = (request, cancelled) => writtenFormats = Engine.ActionClipboardWriteEncoding.Build(request, 65001, cancelled).Count });
            if (!imageResult.Completed || writtenFormats != 3 || !Equals(imageResult.Variables["age"], 42L)) throw new InvalidOperationException("image read/If/write pipeline: " + format);
            int scriptWrites = 0;
            var scriptImage = new ActionRuntime().Run(new() { Name = "script image", Content = new ScriptOperation { Source =
                "string Main() { using var image=qk.Clipboard.GetImage(); using var crop=image.Crop(new Rect(0,0,1,1)); using var rotated=crop.Rotate(90); qk.Clipboard.SetImage(rotated); return rotated.ToBase64(true); }" } }, new() {
                OpenUrl = _ => throw new InvalidOperationException("script image probe must stay pure"), ReadClipboardImage = _ => new(format, bytes),
                WriteClipboard = (request, cancelled) => scriptWrites = Engine.ActionClipboardWriteEncoding.Build(request, 65001, cancelled).Count,
            });
            if (!scriptImage.Completed || scriptWrites != 3 || scriptImage.ReturnValue is not string uri || !uri.StartsWith("data:image/png;base64,", StringComparison.Ordinal))
                throw new InvalidOperationException("script image bridge: " + format + ": " + scriptImage.Failure?.Error);
        }
        result = new ActionRuntime().Run(new() { Name = "quiet clipboard failure", Content = ClipboardImageSample() }, new() {
            OpenUrl = _ => throw new InvalidOperationException("image probe must stay pure"), ReadClipboardImage = _ => null });
        if (!result.Completed || result.ShouldReportFailure || !Equals(result.Variables["ok"], false)) throw new InvalidOperationException("quiet image read failure");
        var keyboardProgram = KeyboardSample(); keyboardProgram.Steps[0].Inputs["help"].Value = "";
        long keyboardClock = 100; int keyboardOpens = 0;
        var keyboardSource = new ProbeKeyboardSource(state => { state.Receive(new(65, true, false, keyboardClock)); keyboardClock += 25; state.Receive(new(65, false, false, keyboardClock)); });
        result = new ActionRuntime().Run(new() { Name = "keyboard wait", Content = keyboardProgram }, new() {
            OpenUrl = _ => keyboardOpens++, MonotonicMilliseconds = () => keyboardClock, CreateKeyboardSource = _ => keyboardSource });
        if (!result.Completed || keyboardOpens != 1 || !Equals(result.Variables["hold"], 25L) || !Equals(result.Variables["value"], 65L) || !keyboardSource.Disposed)
            throw new InvalidOperationException("keyboard wait/If/cleanup pipeline");
        keyboardSource = new ProbeKeyboardSource(state => state.Receive(new(162, false, false, keyboardClock)));
        result = new ActionRuntime().Run(new() { Name = "keyboard release", Content = KeyboardSample(true) }, new() {
            OpenUrl = _ => keyboardOpens++, MonotonicMilliseconds = () => keyboardClock, CreateKeyboardSource = _ => keyboardSource });
        if (!result.Completed || keyboardOpens != 2 || !keyboardSource.Disposed) throw new InvalidOperationException("keyboard all-up pipeline");
        int windowChecks = 0, windowOpens = 0; long windowClock = 0;
        var windowProbe = new ProbeNativeWindow(() => new(++windowChecks == 1 ? [] : [new(42, "Document", "APP", "FRAME", true, false, false)]));
        result = new ActionRuntime().Run(new() { Name = "native window wait", Content = NativeWindowSample() }, new() {
            OpenUrl = _ => windowOpens++, CreateWindowProbe = _ => windowProbe, MonotonicMilliseconds = () => windowClock, Wait = ms => { windowClock += ms; return true; } });
        if (!result.Completed || windowOpens != 1 || !Equals(result.Variables["w_attemptCount"], 2L) || !Equals(result.Variables["w_elapsedMs"], 20L) || !windowProbe.Disposed)
            throw new InvalidOperationException("native window multioutput/If/cleanup pipeline");
        windowProbe = new ProbeNativeWindow(() => new([], ActionWindowTargetState.Reused));
        result = new ActionRuntime().Run(new() { Name = "lost native window", Content = NativeWindowSample("handle") }, new() {
            OpenUrl = _ => throw new InvalidOperationException("lost target must not open a URL"), CreateWindowProbe = _ => windowProbe });
        if (!result.Completed || !Equals(result.Variables["w_outcome"], "targetLost") || !windowProbe.Disposed) throw new InvalidOperationException("native handle identity outcome");
        foreach (string mode in ActionWindowInformation.Modes)
        {
            result = new ActionRuntime().Run(new() { Name = "window information " + mode, Content = WindowInformationSample(mode) }, new() {
                OpenUrl = _ => throw new InvalidOperationException("window information probes must stay pure"), CreateWindowInformation = () => new ProbeWindowInformation(),
                Invocation = new(ActionEntrySource.Panel, "probe") { Pointer = new(2, 1) }, PickWindow = _ => 2 });
            if (!result.Completed || !Equals(result.Variables["i_isSuccess"], true)) throw new InvalidOperationException("window information mode: " + mode);
        }
        foreach (string mode in ActionWindowOperations.Modes)
        {
            var probe = new ProbeWindowOperations();
            result = new ActionRuntime().Run(new() { Name = "window operation " + mode, Content = WindowOperationSample(mode) }, new() {
                OpenUrl = _ => throw new InvalidOperationException("window operation probes must stay pure"), CreateWindowOperations = () => probe });
            if (!result.Completed || !Equals(result.Variables["ok"], true) || probe.Calls.Count != 1 || probe.Calls[0] != mode) throw new InvalidOperationException("window operation mode: " + mode);
            if (mode == "edgeAutoHide" && !Equals(result.Variables["edge"], true)) throw new InvalidOperationException("edge enabled output");
            if (ActionWindowOperations.IsSimilar(mode) && !Equals(result.Variables["o_matchedCount"], 3L)) throw new InvalidOperationException("similar-window counters: " + mode);
        }
        var partialWindows = WindowOperationSample("closeSimilar"); partialWindows.Steps[0].Inputs["stopIfFail"].Value = "false";
        result = new ActionRuntime().Run(new() { Name = "partial window close", Content = partialWindows }, new() { OpenUrl = _ => throw new InvalidOperationException("pure batch probe"), CreateWindowOperations = () => new ProbeWindowOperations { DenyClose = true } });
        if (!result.Completed || !Equals(result.Variables["ok"], false) || !Equals(result.Variables["o_requestedCount"], 2L) || !Equals(result.Variables["o_permissionDeniedCount"], 1L)) throw new InvalidOperationException("partial window close counts");
        var infoProgram = WindowInformationSample("child_windows");
        var infoBranch = ActionModules.Create("sys:if"); infoBranch.Inputs["condition"].Value = "$= {i_isSuccess} && ((dynamic){i_childWindowDetails}[\"3\"]).Depth == 2 && ((dynamic){i_childWindowDetails}[\"3\"]).Index == 1";
        var infoReturn = ActionModules.Create("sys:stop"); infoReturn.Inputs["return"].Value = "$= ((dynamic){i_childWindowDetails}[\"3\"]).Width"; infoBranch.Then.Add(infoReturn); infoProgram.Steps.Add(infoBranch);
        result = new ActionRuntime().Run(new() { Name = "dynamic child details", Content = infoProgram }, new() { OpenUrl = _ => throw new InvalidOperationException("pure info probe"), CreateWindowInformation = () => new ProbeWindowInformation() });
        if (!result.Completed || !Equals(result.ReturnValue, 400L)) throw new InvalidOperationException("dynamic window details expression");
    }

    // Menus need their own measurement: their popup surfaces are outside the window layout.
    private void CheckActionMenusFit()
    {
        const double smallestWorkArea = 768 / 1.25 - 48;
        foreach (var culture in new string?[] { null, "de", "ru" })
        {
            Strings.ApplyCulture(culture);
            var startup = new MainWindow { AllowClose = true };
            try { MeasureMenu(startup.BuildLaunchAddMenu(), "startup action menu", culture, smallestWorkArea); }
            finally { startup.Close(); }
            var task = new ReminderEditorWindow(ReminderEditorWindow.NewReminderSeed(), actions: new());
            try { MeasureMenu(task.BuildTaskActionMenu(), "reminder action menu", culture, smallestWorkArea); }
            finally { task.Close(); }
        }
        Strings.ApplyCulture(null);
    }

    private void MeasureMenu(ContextMenu menu, string what, string? culture, double limit)
    {
            // ContextMenu 不进可视树就没有尺寸：挂到一个停在屏外的窗口上开一下，量完就关。
            var host = new Window { Width = 200, Height = 100, ContextMenu = menu };
            Park(host);
            host.Show();
            menu.PlacementTarget = host;
            menu.IsOpen = true;
            PumpToIdle();
            menu.UpdateLayout();
            double h = menu.ActualHeight;
            // 收尾要收干净。ContextMenu 的 popup 是一扇**独立的顶层窗口**，不在 host 的可视树里：
            // 只置 IsOpen=false 就撒手，那扇窗会一直挂着，进程到最后退不掉（实测：冒烟写完 OK 就再也不返回）。
            // 断开引用之后各泵一轮，让 popup 与 host 的 HWND 都真的销毁。
            menu.IsOpen = false;
            PumpToIdle();
            menu.PlacementTarget = null;
            host.ContextMenu = null;
            host.Close();
            PumpToIdle();
            if (h <= 0) throw new InvalidOperationException($"{what} laid out to zero height");
            if (h > limit)
                throw new InvalidOperationException(
                    $"{what} ({culture ?? "zh"}) is {h:F0}px tall, over the {limit:F0}px work area");
    }

    // WPF 的 TabControl 只实例化当前选中页：只 Show 一下，非首页的几个 Tab 其实一行都没跑过，
    // 里面写错的 StaticResource / 绑定名能一路带到发版——正是这个开关要替用户堆掉的那类问题。
    // 逐个选一遍，把每页都 realize 出来；选中事件里的懒加载（扫自启项 / 扫端口）一并跑到。
    private void VisitAllTabs(Window w)
    {
        VisitPages(w, _ => CheckInputViewports(w));
    }

    private void VisitPages(DependencyObject root, Action<string> visit, string suffix = "")
    {
        var tabs = root as TabControl ?? VisualChildren(root).OfType<TabControl>().FirstOrDefault();
        if (tabs == null) { visit(suffix); return; }
        object? original = tabs.SelectedItem;
        for (int index = 0; index < tabs.Items.Count; index++)
        {
            var item = tabs.Items[index];
            if (item is System.Windows.Controls.TabItem tab && tab.Visibility != Visibility.Visible) continue;
            tabs.SelectedItem = item;
            PumpToIdle();
            tabs.UpdateLayout();
            string page = suffix + $"-{index + 1}{TabSlug(tabs)}";
            if (tabs.SelectedContent is DependencyObject content) VisitPages(content, visit, page);
            else visit(page);
        }
        tabs.SelectedItem = original;
        PumpToIdle();
    }

    private static IEnumerable<DependencyObject> VisualChildren(DependencyObject root)
    {
        for (int index = 0; index < VisualTreeHelper.GetChildrenCount(root); index++)
        {
            var child = VisualTreeHelper.GetChild(root, index);
            yield return child;
            foreach (var nested in VisualChildren(child)) yield return nested;
        }
    }

    private static void CheckInputViewports(Window window)
    {
        foreach (var input in VisualChildren(window).OfType<System.Windows.Controls.TextBox>())
        {
            if (!input.IsVisible || input.ActualHeight <= 0 || input.AcceptsReturn
                || input.TextWrapping != TextWrapping.NoWrap || string.IsNullOrEmpty(input.Text)) continue;
            if (input.Template.FindName("PART_ContentHost", input) is System.Windows.Controls.ScrollViewer scroll
                && scroll.ViewportHeight > 0 && scroll.ExtentHeight > scroll.ViewportHeight + 0.5)
                throw new InvalidOperationException($"{window.GetType().Name}/{input.Name}: text line {scroll.ExtentHeight:F1} exceeds viewport {scroll.ViewportHeight:F1}");
        }
    }

    private static double[] ShotDimensions(string variable, double[] fallback)
    {
        string? value = Environment.GetEnvironmentVariable(variable);
        if (string.IsNullOrWhiteSpace(value)) return fallback;
        return value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(item => double.TryParse(item, System.Globalization.NumberStyles.Float,
                System.Globalization.CultureInfo.InvariantCulture, out double dimension) && dimension is >= 200 and <= 8192
                ? dimension : throw new ArgumentException($"{variable}: invalid dimension '{item}'"))
            .Distinct().OrderBy(dimension => dimension).ToArray();
    }

    // README 里那三张截图。单独一个模式而不是从 --shots 的几千张里挑：
    // README 要的是**固定的三种语言、固定的一个尺寸、固定的一页**，与那套「验裁切」的矩阵目标不同；
    // 而且繁体中文根本不在那套矩阵的语言里（那边挑的是最容易出事的六种，不是最多人看的三种）。
    // 截图每次界面一改就得重出，所以它得是一条能重跑的命令，而不是某次手工摆拍。
    private void RunScreenshots(string[] args)
    {
        int i = Array.IndexOf(args, "--screenshots");
        string dir = i >= 0 && i + 1 < args.Length && !args[i + 1].StartsWith("--")
            ? args[i + 1]
            : Path.Combine(Path.GetTempPath(), "clockwork-screenshots");
        Directory.CreateDirectory(dir);

        // 与 README 里现有那三张同名，直接覆盖 assets/ 即可。
        foreach (var (lang, file) in new[] { ("en", "screenshot.png"), ("zh-CN", "screenshot.zh.png"), ("zh-TW", "screenshot.zh-Hant.png") })
        {
            Strings.ApplyCulture(lang);
            App.ApplyTheme("dark");
            var cfg = RootConfig.Default();
            cfg.Settings.Language = lang;
            // 示例步骤全部勾上：README 的图要展示「配好之后长什么样」，
            // 而首次载入的示例刻意全不勾（不勾就什么都不会跑），照原样拍出来是一列空框。
            var w = StartupMainSample(cfg);
            try
            {
                Park(w);
                w.Show();
                w.Width = 1457;
                w.MaxHeight = 771;
                PumpToIdle();
                w.UpdateLayout();
                int pw = (int)Math.Ceiling(w.ActualWidth), ph = (int)Math.Ceiling(w.ActualHeight);
                var rtb = new RenderTargetBitmap(pw, ph, 96, 96, PixelFormats.Pbgra32);
                rtb.Render(w);

                // **必须压成不透明**：Ceiling 会多出一圈窗口没画到的像素（实测右 6px、下 15px），
                // 它们在 Pbgra32 里是全透明的。README 图在 GitHub 浅色主题下一渲染，
                // 那圈透明就成了白边——看起来像截图带了个白框。
                // 垫一层画布色再叠上去，比事后裁掉更稳：裁掉要猜边到底有多宽。
                var bg = new SolidColorBrush(System.Windows.Application.Current.Resources["Ink"] is System.Windows.Media.Color ink
                                             ? ink : System.Windows.Media.Colors.Black);
                var dv = new DrawingVisual();
                using (var dc = dv.RenderOpen())
                {
                    dc.DrawRectangle(bg, null, new System.Windows.Rect(0, 0, pw, ph));
                    dc.DrawImage(rtb, new System.Windows.Rect(0, 0, pw, ph));
                }
                var flat = new RenderTargetBitmap(pw, ph, 96, 96, PixelFormats.Pbgra32);
                flat.Render(dv);

                var enc = new PngBitmapEncoder();
                enc.Frames.Add(BitmapFrame.Create(flat));
                using var fs = File.Create(Path.Combine(dir, file));
                enc.Save(fs);
            }
            finally { try { w.Close(); } catch { } }
        }
        File.WriteAllText(Path.Combine(Path.GetTempPath(), "clockwork-shots.txt"), "OK");
        Shutdown(0);
    }

    private void RunShots(string[] args)
    {
        string marker = Path.Combine(Path.GetTempPath(), "clockwork-shots.txt");
        try
        {
            // --shots 后面跟目录；没给就落到临时目录。
            int i = Array.IndexOf(args, "--shots");
            string dir = i >= 0 && i + 1 < args.Length && !args[i + 1].StartsWith("--")
                ? args[i + 1]
                : Path.Combine(Path.GetTempPath(), "clockwork-shots");
            Directory.CreateDirectory(dir);

            // 工作区高度（DIP）= 物理高 / 缩放 - 任务栏（Win11 约 48 DIP）。
            // 第一档就是最容易出事的 1366×768 @125%。
            // 模拟的可用高度 = 屏高 / 缩放 − 任务栏。每一档都对应一台真机上会出现的配置：
            //   464  1366×768 @150%   —— 小本上把缩放调到 150 的人不少，这是**最紧的一档**
            //   566  1366×768 @125%   —— 小本的出厂设置
            //   672  1920×1080 @150%  —— 最常见的一档
            //  1032  1920×1080 @100%
            //  2112  3840×2160 @100%  —— 4K 直出，验的是「窗口会不会被拉得空空荡荡」
            // 之前最小只到 566，于是 464 那一档下会不会把「确定 / 取消」挤出屏幕，从来没人看过。
            var waHeights = ShotDimensions("CW_SHOT_HEIGHTS", [768 / 1.5 - 48, 768 / 1.25 - 48, 1080 / 1.5 - 48, 1080.0 - 48, 2160.0 - 48]);
            // 高危语言：中文基线 / 英文 / 德语 / 西语 / 俄语 / 阿语（RTL）。
            // “德语最长”只是平均意义上成立，逐条看并不是：端口页那两个复选框
            // （Solo servidores de desarrollo / Mostrar todos los puertos）西语比德语长一截，
            // 俄语在另一批串上同理。只跑德语就会把这类裁切放过去（实测已发生过一次）。
            // RTL 不走 App 里的 OverrideMetadata（每类型只能调一次，逐语言循环会炸），逐窗口设 FlowDirection。
            var langs = new[] { "zh-CN", "en", "de", "es", "ru", "ar" };
            // 宽度三档：820 是用户能拖到的最窄处（MinWidth），1040 是默认开窗宽，
            // 1600 验的是拉宽之后版面会不会散架（星号列吃掉全部余量、按钮飘到天边）。
            var widths = ShotDimensions("CW_SHOT_WIDTHS", [820.0, 1040.0, 1600.0]);
            // 定向重渲：全矩阵几千张，复验单条发现太慢。CW_SHOT_LANGS / CW_SHOT_WINDOWS
            // 给逗号分隔清单即只渲子集（窗口按名前缀匹配）。语言是**并集**：清单里能对上的
            // 用矩阵里的写法，对不上的（ja/ko 这类六档之外的高危语言）直接按给定 code 渲。
            // 早先的写法是「有匹配就丢掉没匹配的」，于是 de,ru,ar,hi 只出三档、hi 静默为零——
            // 少渲的语言不会报错，只会在报告里根本不出现。
            var langKeep = (Environment.GetEnvironmentVariable("CW_SHOT_LANGS") ?? "")
                .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            if (langKeep.Length > 0)
            {
                var picked = langs.Where(l => langKeep.Any(k => l.StartsWith(k, StringComparison.OrdinalIgnoreCase))).ToArray();
                var extra = langKeep.Where(k => !picked.Any(l => l.StartsWith(k, StringComparison.OrdinalIgnoreCase))).ToArray();
                langs = picked.Concat(extra).ToArray();
            }

            var winKeep = (Environment.GetEnvironmentVariable("CW_SHOT_WINDOWS") ?? "")
                .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            var shotWindows = winKeep.Length == 0
                ? AllXamlWindows()
                : AllXamlWindows().Where(w => winKeep.Any(k => w.Name.StartsWith(k, StringComparison.OrdinalIgnoreCase))).ToArray();

            int count = 0;
            var fails = new List<string>();

            // 给了过滤清单却一个名字都没匹配上，这一遍就什么都不会渲——而报告照样写
            // 「OK 0 shots」。绿灯的空跑比红更难发现：实测把分隔符写成 ';'（这里认逗号）
            // 就静默产出 0 张，看起来像「跑过了、没问题」。
            if (winKeep.Length > 0 && shotWindows.Length == 0)
                fails.Add($"CW_SHOT_WINDOWS 一个窗口名都没匹配上（给了 {winKeep.Length} 项：{string.Join(",", winKeep)}）"
                          + "——窗口名按前缀匹配、清单用逗号分隔；0 张不是通过");

            // ── 浅色主题：单尺寸、全语言、全窗口 ──
            // 版面不随主题变，变的只有颜色，所以浅色不必把 15 组尺寸再跑一遍——
            // 那只会多出两千张只有色号不同的图。要验的是「这个色在这套皮下还读得出来吗」，
            // 一个尺寸足够；尺寸相关的裁切由深色那一轮负责。
            foreach (var lang in langs)
            {
                Strings.ApplyCulture(lang);
                App.ApplyTheme("light");
                foreach (var (name, make) in shotWindows)
                {
                    Window? w = null;
                    string shot = $"{name}@{lang}@light";
                    try
                    {
                        Park(w = make());
                        w.FlowDirection = Strings.IsRightToLeft
                            ? System.Windows.FlowDirection.RightToLeft
                            : System.Windows.FlowDirection.LeftToRight;
                        w.Show();
                        w.MaxHeight = 1032;
                        if (w.MinWidth <= 1040) w.Width = 1040;
                        PumpToIdle();
                        w.UpdateLayout();
                        VisitPages(w, suffix =>
                        {
                            var rtb = new RenderTargetBitmap(
                                (int)Math.Ceiling(w.ActualWidth), (int)Math.Ceiling(w.ActualHeight),
                                96, 96, PixelFormats.Pbgra32);
                            rtb.Render(w);
                            var enc = new PngBitmapEncoder();
                            enc.Frames.Add(BitmapFrame.Create(rtb));
                            using (var fs = File.Create(Path.Combine(dir, shot + suffix + ".png"))) enc.Save(fs);
                            count++;
                        });
                    }
                    catch (Exception ex) { fails.Add($"{shot}: {ex.Message}"); }
                    finally { try { w?.Close(); } catch { } }
                }
            }
            App.ApplyTheme("dark");

            foreach (var lang in langs)
            {
                Strings.ApplyCulture(lang);
                foreach (var (name, make) in shotWindows)
                {
                    // 有些对话框自带宽度比矩阵最窄档还小（提醒编辑器 640 < 820）：矩阵测的
                    // 「最窄」其实比用户实际看到的更宽，窄态溢出永远抓不到。这类窗口按自身宽度补一档。
                    //
                    // **`make()` 不是纯构造，量完宽度必须把那扇窗关掉。** GestureTrail 那档的
                    // 5 个 Point() 里第 2 个就触发 ShowGated，把一扇满屏、置顶、点不着的覆盖窗
                    // 摆到了用户屏幕上；而覆盖窗不在这批截图的范围里，于是矩阵跑完照样「全绿」，
                    // 屏幕上却留着一扇窗——每种语言一扇（2026-10-17 报的就是这个：
                    // 一条蓝色 L 形轨迹赖在屏幕上不走，那是 (300,200)→(540,440) 那几个探针点）。
                    // 同一批 make() 的正式那一份在下面被 Close 掉（try 末尾一处、catch 里一处），
                    // 只有这次量宽度的临时那一份是漏的——它连 try 都没进。
                    var probe = make();
                    double native = probe.Width;
                    try { probe.Close(); } catch { }   // 关不掉也不能让整轮矩阵挂在这上面
                    var ws = native > 0 && native < widths[0] ? widths.Append(native).ToArray() : widths;
                    foreach (var wa in waHeights)
                        foreach (var ww in ws)
                        {
                            Window? w = null;
                            string shot = $"{name}@{lang}@{(int)ww}x{(int)wa}";
                            try
                            {
                                Park(w = make());
                                w.FlowDirection = Strings.IsRightToLeft
                                    ? System.Windows.FlowDirection.RightToLeft
                                    : System.Windows.FlowDirection.LeftToRight;
                                w.Show();
                                w.MaxHeight = wa;   // 必须 Show 之后设，否则被 FitToWorkArea 按真实显示器算的值覆盖
                                                                // 窗口自己的 MinWidth 优先，不提供它不允许的尺寸。
                                // 实现了 INaturalWidthShot 的窗口**跳过**这一句：那一类窗的自然宽度
                                // 本身就是它要展示的东西（面板管理器按内容定宽，SizeToContent 说了算），
                                // 被矩阵强行拉到 820/1040 之后，窗宽由最宽的那一行决定这件事就看不见了——
                                // 「卡片两侧一大片黑」正是这么漏出截图矩阵的。
                                if (w.MinWidth <= ww && w is not INaturalWidthShot) w.Width = ww;
                                PumpToIdle();
                                w.UpdateLayout();

                                // 一个窗口可能有多页（MainWindow 的 6 个 Tab）。WPF 只实例化当前选中页，
                                // 不逐个选一遍，截出来的图里有 5/6 的界面从没被渲染过。
                                VisitPages(w, suffix =>
                                {
                                    var rtb = new RenderTargetBitmap(
                                        (int)Math.Ceiling(w.ActualWidth), (int)Math.Ceiling(w.ActualHeight),
                                        96, 96, PixelFormats.Pbgra32);
                                    rtb.Render(w);
                                    var enc = new PngBitmapEncoder();
                                    enc.Frames.Add(BitmapFrame.Create(rtb));
                                    using (var fs = File.Create(Path.Combine(dir, $"{name}{suffix}@{lang}@{(int)ww}x{(int)wa}.png")))
                                        enc.Save(fs);
                                    count++;
                                });
                                w.Close();
                            }
                            catch (Exception ex)
                            {
                                string diag = w == null ? "ctor" :
                                    $"aw={w.ActualWidth} vis={w.IsVisible} loaded={w.IsLoaded} visprop={w.Visibility} " +
                                    $"hwnd={new System.Windows.Interop.WindowInteropHelper(w).Handle}";
                                fails.Add($"{shot} [{diag}] {ex.GetType().Name}: {ex.Message}");
                                try { w?.Close(); } catch { }
                            }
                        }
                }
            }
            // 兜底的那一条：不管过滤器有没有给，一张都没渲出来就是失败。
            // 上面那条给的是「清单写错了」这个具体原因，这条给的是「什么都没出来」这个事实——
            // 少了它，任何一条让渲染循环空转的改动都会以「OK 0 shots」的形式通过。
            if (count == 0) fails.Add($"一张都没渲出来（{dir}）——0 张不是通过");
            File.WriteAllText(marker, fails.Count == 0
                ? $"OK {count} shots -> {dir}"
                : $"FAIL {fails.Count}/{count + fails.Count}\r\n" + string.Join("\r\n", fails));
            Shutdown(fails.Count == 0 ? 0 : 1);
        }
        catch (Exception ex)
        {
            try { File.WriteAllText(marker, ex.ToString()); } catch { }
            Shutdown(1);
        }
    }
}
