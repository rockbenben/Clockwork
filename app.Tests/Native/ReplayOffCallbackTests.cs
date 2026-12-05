using System.IO;
using System.Runtime.InteropServices;
using Clockwork.Core;
using Clockwork.Native;
using Xunit;

// 「补发注入绝不在钩子回调里」的守卫与它带来的行为。
//
// 逼出这条纪律的是本机读数，不是推测。21:07 那次手动重钩把一整任钩子（19:06 装、两小时真实使用）
// 的账打出来：
//     callbackMax=313ms  chainMax=125ms  injectMax=313ms
// `chain=` 是 `CallNextHookEx`——链上别人的钩子（在场七家：AutoHotkey、Listary、LogiOptions+、
// Nutstore、PowerToys、RustDesk、Snipaste）峰值 125ms；`inject=` 是我们自己的 `SendInput`，
// 峰值 313ms，且 `callbackMax` 就等于它。**回调里最慢的一件事是我们自己干的**，而 313ms 已经
// 越过系统摘钩的预算（`LowLevelHooksTimeout`，本机 300ms，见 MouseHook 类头第 2 条）——
// 越过的后果不是报错，是钩子被静默卸掉，而此刻正被我们 `return 1` 扣着的那次按下没人补发。
// 用户看到的正是「右键多点几下就迟缓、而且经常被吞」。
//
// 另一侧的证据是同类的做法：WGestures 回调只 `Post(WM.GESTBTN_*)`、注入在队列消费侧；
// NextGestures 回调只 `tx.try_send`、注入在 `"gesture-engine"` 线程（`hook.rs:203` → `engine.rs:109`）。
// 五家里只有 MouseInc 在回调里 `::SendInput`，而它比我们的形状更重。
//
// 这几条守卫盯的都是**改回去也不会编译出错、单测也不会红**的地方——`MouseHook.cs` 类头那句
// 「SendInput 是微秒级的，留在回调里安全」就是这么写下来的，而它被实测推翻了。
public class ReplayOffCallbackTests
{
    private const int WM_RBUTTONDOWN = 0x0204, WM_RBUTTONUP = 0x0205;

    [StructLayout(LayoutKind.Sequential)]
    private struct MSLLHOOKSTRUCT { public int X, Y; public uint MouseData, Flags, Time; public IntPtr DwExtraInfo; }

    private static string RepoRoot()
    {
        var d = new DirectoryInfo(System.AppContext.BaseDirectory);
        while (d != null && !Directory.Exists(Path.Combine(d.FullName, "app", "Resources"))) d = d.Parent;
        Assert.NotNull(d);   // 找不到就是布局变了，宁可红也别静默跳过
        return d!.FullName;
    }

    private static string Source(params string[] parts)
        => File.ReadAllText(Path.Combine(new[] { RepoRoot(), "app" }.Concat(parts).ToArray()));

    private static string Code(string src)
        => string.Join("\n", src.Split('\n').Where(l =>
        {
            var t = l.TrimStart();
            return !t.StartsWith("//") && !t.StartsWith("*") && !t.StartsWith("/*");
        }));

    // 取方法体：签名往后到第一个「四个空格收尾的 }」为止（缩进取法，与 OffUiThreadTests 同一口径，
    // 用固定长度截会盖不住方法尾几行——那条老坑在这份仓库真红过一次）。
    private static string BodyOf(string src, string signature)
    {
        int start = src.IndexOf(signature);
        Assert.True(start >= 0, $"找不到 {signature}：这段守卫要跟着它走");
        int end = src.IndexOf("\n    }", start);
        Assert.True(end > start, $"{signature} 的方法体没找到收尾括号");
        return Code(src.Substring(start, end - start));
    }

    private static IntPtr Send(MouseHook hook, int msg, int x, int y)
    {
        var cb = typeof(MouseHook).GetMethod("Callback",
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
        var ptr = Marshal.AllocHGlobal(Marshal.SizeOf<MSLLHOOKSTRUCT>());
        try
        {
            Marshal.StructureToPtr(new MSLLHOOKSTRUCT { X = x, Y = y }, ptr, false);
            return (IntPtr)cb.Invoke(hook, new object[] { 0, new IntPtr(msg), ptr })!;
        }
        finally { Marshal.FreeHGlobal(ptr); }
    }

    // 四个注入出口，一个都不许漏——只盯 `SendRightDownTagged` 的话，中键那条路可以随便改回去。
    private static readonly string[] Injectors =
    {
        "Win32.SendRightDownTagged", "Win32.SendRightUpTagged",
        "Win32.SendMiddleDownTagged", "Win32.SendMiddleUpTagged",
    };

    // ── 1. 回调与它的同步下游里不许出现注入 ──
    //
    // 让它变红的生产改动：把 `ReplayClick` 改回「当场 SendInput」，或在 `CallbackCore` 里直接调
    // `Win32.Send*Tagged`（比如为了"省一次排队"）。两种都编译通过、行为照旧、只在链上有人不回话时
    // 把整条输入链按住——正是这次要治的病。
    [Fact]
    public void Nothing_is_injected_on_the_callback_path()
    {
        var src = Source("Native", "MouseHook.cs");
        var replay = BodyOf(src, "private bool ReplayClick(ReplayKind kind)");
        foreach (var injector in Injectors)
        {
            Assert.DoesNotContain(injector, replay);
            Assert.DoesNotContain(injector, BodyOf(src, "private IntPtr CallbackCore("));
        }
        // 例外只许有一处，且它必须待在 CallbackCore 之外、自己报名。
        // （拖拽救援那条中键按下要抢在眼前这条移动放行之前到下游，排到别的线程上就落到后面，
        //  中键自动滚动整个功能消失——理由与代价见 MouseHook.RescueDragDown / SendSync。）
        Assert.Single(System.Text.RegularExpressions.Regex.Matches(src, @"SendSync\(\(\) => Win32"));
        Assert.Contains("RescueDragDown();", BodyOf(src, "private IntPtr CallbackCore("));
    }

    // ── 1b. 那唯一一处同步注入不许再往里叠一层 ──
    //
    // 限深闸存在的理由是 2026-10-14 06:42–06:49 那 41 条 `hook-callback slow`：同一秒里若干条
    // **无归因尾巴**的递增时长（735 → 1078 → 1422 → 1781…），最后一条才是带
    // `chain=…ms ours=0ms` 的最外层。无归因 = `_cbDepth > 1`（见 Callback 的 finally），
    // 递增 = 真嵌套，最深一簇 **8 层**。那一簇 ours=0ms 说明时间全在链上、不是我们的计算——
    // 一次链堵被自己的注入乘上了层数，而 LowLevelHooksTimeout 本机只有 300ms。
    //
    // 为什么盯**闸的位置与判据**而不只是「有这个 if」：
    //   · 写成 `_cbDepth > 0`（在入口就挡）会把祖先那次也挡掉，中键自动滚动整个失效；
    //   · 闸放进 `SendSync` 会连补发线程之外将来的同步注入一起误伤，而那条唯一出口
    //     的语义是「唯一的例外」，加闸不该改它的定义；
    //   · 删掉 return 直接落注，是最自然的「优化」——三处都编译通过、单测全绿，
    //     直到某台机器上链真的堵住为止。
    // 让它变红：把 `_cbDepth > 1` 改成 `>= 0`，或把 `return;` 删掉。
    [Fact]
    public void The_drag_rescue_does_not_stack_a_second_injection_inside_a_reentry()
    {
        var src = Source("Native", "MouseHook.cs");
        var rescue = BodyOf(src, "private void RescueDragDown()");
        // 闸必须在注入**之前**、且带 return —— 少 return 那一句就等于闸不存在。
        Assert.Contains("if (_cbDepth > 1)", rescue);
        Assert.Contains("Interlocked.Increment(ref _rescueSkipped);", rescue);
        Assert.Contains("return;", rescue);
        Assert.Contains("SendSync(() => Win32.SendMiddleDownTagged());", rescue);
        // 顺序是承重的：`return` 之前不能已经发起注入，否则闸只是个记数器。
        Assert.True(rescue.IndexOf("return;", StringComparison.Ordinal)
                  < rescue.IndexOf("SendSync(() => Win32", StringComparison.Ordinal),
            "闸必须在 SendSync 之前收工——晚一步就等于没挡");
        // 退出动作不许偷偷改成别的键或别的线程（那会让这道闸守着一个假的例外）。
        Assert.DoesNotContain("Thread.", rescue);
    }

    // 跳过必须**可见**：与 ReplayDropped 同一纪律（静默的退让和判定没走到长得一模一样）。
    // 让它变红：把 `_rescueSkipped` 的自增删掉，或把它从公开读数里摘掉。
    [Fact]
    public void A_skipped_rescue_is_counted_and_readable()
    {
        var src = Source("Native", "MouseHook.cs");
        Assert.Contains("private int _rescueSkipped;", src);
        Assert.Contains("public int RescueSkipped => Volatile.Read(ref _rescueSkipped);", src);
        // 卡顿行与重装行都要带上它，否则排障时那两个现场都答不出「当时闸挡过没有」。
        var coord = Source("Services", "GestureCoordinator.cs");
        Assert.Contains("_mouseHook.RescueSkipped", coord);
        Assert.Contains("rescueSkipped={rescueSkipped}", coord);
        Assert.Contains("rescueSkipped={_prevRescueSkipped}", coord);
    }

    // ── 2. 注入只能发生在补发线程上，而那条线程必须是具名的后台线程 ──
    //
    // 让它变红的改动：把 worker 的代码合回回调、或者起线程时漏掉 `IsBackground`（前台线程 =
    // 用户点退出之后进程赖着不走，本仓库为写盘线程钉过同一件事）、或者漏掉 `Name`
    //（排障时它是唯一能认出这条线程的东西）。
    [Fact]
    public void The_replay_thread_is_the_only_injector_and_is_a_named_background_thread()
    {
        var src = Source("Native", "MouseHook.cs");
        // 按下的两个出口都在补发那一侧：`ReplayLoop` 发按下，抬起走**单一发送出口**。
        var loop = BodyOf(src, "private void ReplayLoop(");
        var up = BodyOf(src, "private bool SendUpUnit(");
        Assert.Contains("Win32.SendRightDownTagged()", loop);
        Assert.Contains("Win32.SendMiddleDownTagged()", loop);
        // **抬起只有一个出口**（整个类里唯一把抬起注入系统的地方）：
        // 多一个出口就多一条「同一笔账发两次」的路，而多发一次是一个没有配对的抬起，
        // 会合成一个莫名菜单。所以这里数的是**全文件的命中数**，不是「某一处出现过」。
        // **数的是去掉注释之后的代码**：文档里提一句那个调用名不算一个出口，
        // 而它会让这条守卫红在一个让人摸不着头脑的地方。
        var code = Code(src);
        Assert.Single(System.Text.RegularExpressions.Regex.Matches(code, @"Win32\.SendRightUpTagged\(\)"));
        Assert.Single(System.Text.RegularExpressions.Regex.Matches(code, @"Win32\.SendMiddleUpTagged\(\)"));
        // **不许跨 SendInput 持锁**：钩子线程也会走这一条（让路时结账、拆卸时结清），
        // 它在锁上等着就越过了 LowLevelHooksTimeout，Windows 会静默摘掉这个钩子。
        Assert.DoesNotContain("lock (", up);
        // **抬起也在这条线程上发**，而且走的是**单一发送出口**：
        // 补发线程先按 token 认领**它自己那一笔**（认领「队首那一笔」会把别人的账领走，
        // 于是自己那一笔的抬起反而没人发），再从那个出口发出去。
        // 而看门狗若已经替我们发过了，这一笔就不在账上了——那正好说明抬起已经出去了，
        // 不再发第二次。
        Assert.Contains("SendUpUnit(mine)", loop);
        // **「只结一次」那一环必须钉住**：抬起是「认领（TryClaimToken）一笔账 → 发出」，
        // 认领就是那个从队列里取走的动作。少了它，抬起照发、账不减 → 看门狗稍后补发一次 →
        // 就是这个 delta 要修的「凭空多出一次右键」，而这一整片测试仍然绿。
        // **两档点击各一次**（只盯右键那一档的话，中键那条路可以改回「领最老的一笔」，
        // 而中键卡在全系统按下态 = 中键拖拽永远在拖）。
        Assert.Equal(2, System.Text.RegularExpressions.Regex.Matches(loop, @"TryClaimToken\(unit\.Token").Count);
        // **认领成功才发**：写成「先发再认领」的话，会多出一个没有配对按下的抬起。
        Assert.Equal(2, System.Text.RegularExpressions.Regex.Matches(loop, @"TryClaimToken\(unit\.Token, out var mine\) && !SendUpUnit\(mine\)").Count);
        // **「还那一笔欠账」也必须按 token 领**：它要还的是**那一笔**，
        // 领「队首那一笔」会把别人的账领走，而自己那一笔永远没人还。
        Assert.Contains("TryClaimToken(item.Token", loop);
        // **账上记的是哪个键**：记错了键，补发出去的抬起就打在另一个键上
        //（右键卡住，中键被凭空松开）。
        Assert.Contains("Owe(MouseUpButton.Right", loop);
        Assert.Contains("Owe(MouseUpButton.Middle", loop);
        // **配对期要放掉**：补发线程把抬起发完了就把闸门收回来，
        // 不放的话看门狗会白晚半秒才敢动账。三处各有主人：右键那一档、中键那一档、
        // 以及补发线程死在半路时（异常那条路不收窗，闸门就要白等到自己过期）。
        Assert.Equal(3, System.Text.RegularExpressions.Regex.Matches(loop, @"ReleasePairing\(\)").Count);
        // **异常那条路只放掉自己占着的那一份**：配对窗是全局共享的引用计数，
        // 而这条补发线程可能被换掉（拆过又装回来时新旧两条同时在跑）。
        // 无条件放掉就等于在另一条线程还压着「按下已进系统、抬起还没发」的那一笔时
        // 把闸门打开——看门狗领走那一笔，零长度点击就此出现（症状是「这一下右键凭空消失」）。
        //
        // 上面那条只数「有几处 ReleasePairing」，改回无条件放掉它照样满足；
        // 这一条才钉住「catch 里那一放带条件」。
        Assert.Contains("if (pairingHeld) _upLedger.ReleasePairing();", loop);
        // 按下与抬起之间必须留着那一段间隔：同批注入的 down/up 时间戳完全相同，
        // 零长度点击会被下游当噪声丢掉（理由见 MouseHook.ClickGapMs 处，是本地的实测口径）。
        // **两档点击各一次**——只断言「出现过」的话，摘掉其中一条什么也不会红（打过这一发）。
        // 括号必须转义：正则里 `(ClickGapMs)` 是捕获组，不转义就永远 0 命中——这条守卫会因此
        // 「一直红」，而按名字筛不出来的时候很容易顺手把它删掉。同一格里 `SendSync\(` 那两处已转义。
        Assert.Equal(2, System.Text.RegularExpressions.Regex.Matches(loop, @"Thread\.Sleep\(ClickGapMs\)").Count);

        var start = BodyOf(src, "private void StartReplayWorker()");
        Assert.Contains("Name = \"Clockwork.Replay\"", start);
        Assert.Contains("IsBackground = true", start);
    }

    // ── 3. 探针答「注入不了」时，那一下必须原样放行，而不是吞掉 ──
    //
    // 异步化唯一真正的新风险：抬起已经吞了，之后才发现注入被 UIPI 拒，那一下右键**彻底消失**——
    // 那是把用户报的症状换了个成因。兜法是抬起前先做一次同步的「能不能注入」探测，
    // 探测不过（含读不出来）就当不能，走放行真事件那条老路。
    // 让它变红的改动：把探针写成恒 `true`、或者把 `return false` 改成 `return true`。
    [Fact]
    public void A_blocked_injection_passes_the_real_press_instead_of_eating_it()
    {
        // 探针=注入不了 → ReplayClick 必须返回 false，回调必须放行那条真抬起。
        var gate = new GestureGate(_ => false, 40);
        using var hook = new MouseHook(350, () => { }, a => a(), gesture: gate, canInject: () => false,
            procNameForPid: _ => "", modifierHeld: () => false);
        Assert.Equal(new IntPtr(1), Send(hook, WM_RBUTTONDOWN, 200, 200));   // 按下照旧吞
        Assert.NotEqual(new IntPtr(1), Send(hook, WM_RBUTTONUP, 200, 200));  // 抬起必须放行
    }

    // ── 4. 补发排队失败（worker 没起来 / 队列满）也不许吃掉那一键，且丢了要看得见 ──
    //
    // NextGestures 的 `let _ = tx.try_send(ev)` 就是这个洞：队列满或消费端吊死时静默丢事件，
    // 丢掉的那一次就是用户「被吞掉的一下右键」。我们比它多两道——投递失败当场报出去让调用方
    // 放行真事件，并且把丢过的次数记下来，让"静默"这件事在日志里有名字。
    // 这里钉形状不钉行为：真去灌队列会往开发机桌面注入一连串真右键（MouseHookThreadTests 里
    // `gate.Reset()` 那条注释防的就是同一个坑），而这两条改回静默丢弃都不掉任何编译症状。
    [Fact]
    public void A_dropped_replay_is_reported_to_the_caller_and_counted()
    {
        var src = Source("Native", "MouseHook.cs");
        var enq = BodyOf(src, "private bool EnqueueReplay(ReplayKind kind");
        Assert.Contains("TryAdd", enq);                                   // 有界队列 + 不等待
        Assert.Contains("_replayDropped", enq);                           // 投不进去要计数
        Assert.DoesNotContain("_ = _replay", enq);                        // 不看结果的投递 = 那个洞本身
        Assert.Contains("return EnqueueReplay(kind);", BodyOf(src, "private bool ReplayClick(ReplayKind kind)"));
    }

    // ── 7. 「能不能注入」这句探针的判据本身 ──
    //
    // UIPI 拦注入的依据是**完整性级别**，不是"是否管理员"：目标进程的 IL 高于我们时 `SendInput`
    // 会被静默丢弃（`MouseHook._injectRejected` 记的就是这一档）。这里只钉纯函数那半截——
    // 真去开一个提权窗口的句子在单测里做不到，而读不到时的**取向**是行为决定：读不到就当送不进去，
    // 因为"放行真事件"最坏是多弹一次菜单，"吞掉再发现送不进去"最坏是那一下右键彻底没了。
    [Theory]
    [InlineData(0x2000u, 0x3000u, true)]    // 我们在 Medium，前台在 High（UAC 提权窗）→ 拦
    [InlineData(0x2000u, 0x2000u, false)]   // 同级 → 不拦
    [InlineData(0x3000u, 0x2000u, false)]   // 我们更高 → 不拦（提权运行的 Clockwork 能注入普通窗口）
    [InlineData(0x2000u, 0x1000u, false)]   // 目标更低 → 不拦
    [InlineData(0x2000u, 0x0000u, true)]    // 读不到目标的 IL → 按拦处理（取向见上）
    public void Uipi_blocks_when_the_target_is_stronger(uint self, uint target, bool blocks)
        => Assert.Equal(blocks, Win32.IntegrityBlocksInjection(self, target));

    // 让它变红的改动：探针漏掉安全桌面那一档——UAC 提示屏上没有低级钩子的事，
    // 抬起本来就收不到，但如果这里判成「能注入」，我们会把一次投不进队列的补发当成成功。
    [Fact]
    public void The_probe_also_checks_for_the_secure_desktop()
    {
        var body = BodyOf(Source("Native", "Win32.cs"), "public static bool InputNotBlockedNow()");
        Assert.Contains("IntegrityBlocksInjection", body);
        Assert.Contains("ShellWindow", body);   // 安全桌面：当前桌面上问不到 shell 窗
    }

    // ── 5. 未匹配的笔迹不再吃掉右键（行为，见 GestureGateTests）──
    // 这里只钉上层那半边：它现在走 ReplayClick，所以"你画的 X 没绑动作"那句提示必须换个地方报，
    // 不能跟着 Swallow 那一档一起消失——沉默是这个功能最难自证的状态。
    [Fact]
    public void The_unmatched_note_survives_the_verdict_change()
    {
        var src = Source("Native", "MouseHook.cs");
        var cb = BodyOf(src, "private IntPtr CallbackCore(");
        Assert.Contains("_unmatched(", cb);
        Assert.Contains("_gesture.Path", cb);
    }

    // ── 6. 「把手势关掉」这件事必须在日志里看得见 ──
    //
    // 用户 19:14 改了 `gesturesEnabled=false`，之后卡顿照旧，而日志从 19:06 起一个字没写——
    // 因为 `mouse hook reinstalled` 那行只在**重装**时写（`_prevBeat == null` 就 return），
    // `off` / `reapply` 这两条拆钩路一行都不留。于是"开关到底生效没有"从日志里判不出来，
    // 而"右键被吞"的两种解释恰恰要靠它分开。
    // 让它变红的改动：`DisposeMouseHook` 只 Dispose 不记，或记的这行不带两个开关的读数。
    [Fact]
    public void Detaching_the_hook_reports_which_switches_were_live()
    {
        var body = Code(BodyOf(Source("Services", "GestureCoordinator.cs"),
                               "private void DisposeMouseHook(string why"));
        // 盯的是**调用形态**，不是那串文字。为什么：这一发的第一次尝试用 `if (false) AppendErrorLog(...)`
        // 去打「只 grep 文字」的守卫，打不红——注释里、死代码里的字符串都算「出现过」。
        // 所以日志内容做成纯函数 HookDetachLine（内容由下面那条断言管），这里只管「有没有无条件调它」。
        //
        // 「无条件」是就**这一格的写法**说的：它现在被 `if (!accountLineFollows)` 挡着，
        // 而那正是本条不变式的另一半——后面跟着带账的重装行时不该重复写（见 HookDetachSourceTests）。
        // off / reapply 那两条路后面没有重装行，所以这一格照样写。
        Assert.Contains("AppendErrorLog(HookDetachLine(", body);
    }

    // 那一行到底写了哪几格：两个开关的读数必须在，否则「关掉了还卡」照样分不清是谁。
    [Fact]
    public void The_detach_line_names_both_switches_and_the_readings()
    {
        var line = Clockwork.Services.GestureCoordinator.HookDetachLine(
            "off", gestures: false, panel: true, minLeg: 0, middleTolerance: 9, stranded: 2);
        Assert.Equal("mouse hook detached: source=off gestures=False panel=True minLeg=0 "
                   + "middleTolerance=9 stranded=2", line);
    }
}
