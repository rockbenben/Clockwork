using Clockwork.I18n;
using System.Text.Json.Serialization;

namespace Clockwork.Core;

// Current reminder and application settings data.
// 不引用 WPF / Win32，可被 xUnit 直接测。属性名 PascalCase，经 System.Text.Json 的 CamelCase 策略映射到既有 JSON 键。

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed class Reminder
{
    public ActionReminderReference? LibraryAction { get; set; }
    public DateTime? ScheduledAt { get; set; }
    // 稳定身份：计时器运行时状态按它做键，改文案/同名同时刻不串状态
    public string Id { get; set; } = Guid.NewGuid().ToString();
    public bool Enabled { get; set; } = true;
    public string Trigger { get; set; } = "time";
    // 缺时刻时的兜底值。写成常量是因为 ConfigStore.Normalize 也要用它：老配置里 "time": null
    // 会让 Decide 拼出解析不了的串、这条从此静默不响，补值得和这里的默认是同一个数。
    public const string DefaultTime = "09:00";
    public string Time { get; set; } = DefaultTime;
    public List<int> Days { get; set; } = new();
    public string Message { get; set; } = "";
    // Older tasks only stored the text. Keep that name until the user clears it.
    public bool UseAutomaticName { get; set; }
    public bool Speak { get; set; }
    // 到点时先响一声系统提示音（卡片与弹窗两种形态都响；静默动作不响——「静默」的字面意思）。
    // 默认关：升级不该让所有存量提醒突然开始出声。内置样例开着，新用户一上手就是有声的。
    // 卡片不抢焦点、不置顶，人在看别的屏幕就是错过——朗读能补，但那是为了"听清内容"，
    // 而这里要的只是"抬头看一眼"。用 SystemSounds 而非自带音频：不增体积，且跟随用户的系统声音方案。
    public bool Sound { get; set; }
    // 托盘「快速提醒」建出来的一次性条目：响完即从配置里删掉，而不是像普通「仅一次」那样取消勾选留行。
    // 不删的话，用几周就在定时任务列表里攒一堆"25 分钟到了"的死行，得手动清。
    public bool Temporary { get; set; }
    public int GraceMinutes { get; set; } = 5;
    // 错过必补：到点没弹(PC 休眠/关机/程序没跑)时，下次程序在跑且当天还没弹过就补弹一次，不受 grace 窗口上限约束。
    public bool CatchUpIfMissed { get; set; }
    public int DelaySeconds { get; set; }
    public int RandomDelaySeconds { get; set; }
    public int RepeatMinutes { get; set; }
    public string RepeatUntil { get; set; } = "";
    public string RecurType { get; set; } = "daily";
    public int IntervalDays { get; set; } = 1;
    public int MonthlyDay { get; set; } = 1;
    public string AnchorDate { get; set; } = "";
    public int PopupTimeoutSeconds { get; set; }
    public string StartupHourMode { get; set; } = "any";
    public int StartupHour { get; set; } = 9;
    // 「登录时」只认真正的开机时段：开机超过 N 分钟后再启动本程序不算登录（0=每次启动都算）
    public int StartupWithinMinutes { get; set; } = 10;
    // 循环运行：>0 则本条到点后每隔 N 分钟再跑一轮（确认不终止——与「催促」的区别），直到 intervalUntil（空=当天 23:59）。
    public int IntervalMinutes { get; set; }
    public string IntervalUntil { get; set; } = "";
    // 周期=once 时的目标日期（yyyy-MM-dd，空=今天）。触发完成后由 App 自动取消勾选（条目保留）。
    public string OnceDate { get; set; } = "";
    // 这条提醒跑到哪一天为止（yyyy-MM-dd，空=永不到期）。到期当天仍算活着，次日起不再产生新的触发，
    // 并由 App 自动取消勾选（与 once 响完自停同一条路）。老配置没有这个字段=永不到期，行为一字不变。
    public string UntilDate { get; set; } = "";
    // 事件触发（Trigger ∈ ReminderEvent.All）专用参数：
    //   idle       —— 连续无键鼠操作满 IdleMinutes 分钟触发一次，人回来即复位（一次离开只触发一次）
    //   busy       —— 连续用满 BusyMinutes 分钟触发一次（久坐提醒），离开满一分钟即复位重新计时
    //   lowBattery —— 电量跌到 BatteryPercent 以下触发一次，充回阈值以上才复位
    // 其余事件（解锁/锁屏/唤醒/插拔电源/显示器变化/网络通断/U 盘插入）没有参数，三个字段留默认即可。
    public int IdleMinutes { get; set; } = 10;
    // 默认 30 分钟：久坐提醒的通行刻度（番茄钟 25、职业健康建议 30-45），比 IdleMinutes 的 10 分钟大得多——
    // 两者虽然读同一个空闲计数，问的却是相反的问题，默认值不该互相看齐。
    public int BusyMinutes { get; set; } = 30;
    public int BatteryPercent { get; set; } = 20;
}

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed class AppSettings
{
    public KeyboardAssistantSettings? KeyboardAssistant { get; set; }
    public int TickSeconds { get; set; } = 30;    public bool StartMinimized { get; set; }
    public bool StartupWaitForReady { get; set; }
    public int StartupDelaySeconds { get; set; } = 30;
    public string StopHotkey { get; set; } = "Ctrl+Alt+Q";

    // 开机检查更新。**默认关**，而且是本程序**唯一**会联网的行为——其余一切都在本机完成。
    //
    // 为什么默认关：一个不打招呼就联网的常驻程序，跟用户对这个程序的预期不一样。托盘常驻的
    // 工具尤其如此——它开机就在跑，没人知道它在跟谁说话。勾上之后它的行为是明确的：每次启动
    // 问一次 GitHub 有没有新版本；有就把自包含的那份 zip 下载下来、核对发布页附的 SHA-256，
    // 再解压到 %LOCALAPPDATA%\Clockwork\Updates\<版本>\，然后说一声新程序在哪。
    //
    // **它不覆盖正在运行的自己**：Windows 锁着运行中的 exe，原地覆写会撞共享冲突，还会留下
    // 半个装坏的安装。换不换是用户的事，得先把旧的那个关掉——所以「在哪儿」得说清楚。
    //
    // 关掉之后仍有「检查更新」那颗按钮可用：那是用户明确要的一次性动作，跟默认行为无关。
    public bool CheckUpdates { get; set; } = false;
    // 快捷面板的呼出键。默认给一个，理由与急停键相同：不给默认值的功能等于藏起来了，
    // 而热键被占用时已有现成的处理（注册失败会点名 toast，见 RebindFunctionHotkey），代价可控。
    // 空=不绑定，面板仍可从托盘菜单或中键长按打开——所以「关掉这个键」不等于关掉这个功能。
    //
    // 为什么是 Ctrl+Alt+Space（候选都查过占用方，别再重挑一轮）：
    //   ✗ Alt+Space            —— Windows 的窗口系统菜单；且 PowerToys Run / uTools / Flow Launcher
    //                             全默认抢它，装了任一个就注册失败，而那正是最可能装本程序的一批人。
    //   ✗ Ctrl+Shift+Space     —— Visual Studio 的「参数信息」。全局热键会把它从 VS 手里抢走。
    //   ✗ Ctrl+Alt+A           —— QQ 截图。
    //   ✗ Ctrl+Alt+Z / +W      —— QQ/TIM 与微信的「激活窗口」默认键。
    //   ✗ Ctrl+Space / Shift+Space —— 输入法开关与全半角，中文用户天天在按。
    //   ✗ Ctrl+Alt+Q           —— 本程序自己的急停键。
    //   ✓ Ctrl+Alt+Space       —— 无已知占用方，且 Ctrl / Alt / 空格全在左手：右手可以一直不离开
    //                             鼠标，而面板恰恰弹在鼠标处。唯一瑕疵是欧洲键盘上 AltGr+Space
    //                             是不间断空格，属于非破坏性冲突。
    // 快捷面板的总开关。**默认开**——它一直就是开着的（热键有默认值），把既有用户升级成「关」
    // 会让一个天天在用的功能凭空消失，同 Sound 那条：升级不该改变既有行为。
    //
    // 为什么需要它：在此之前「不想用面板」只能靠**清空热键 + 不勾中键长按**间接达成，
    // 而那样托盘菜单里还留着入口，用户也没法确认自己到底关没关。
    // 手势那边一直有总开关（GesturesEnabled），面板这边没有，两个鼠标功能不对称。
    //
    // 关掉之后：热键不注册、中键钩子不装、托盘那一项不显示、TogglePanel 直接返回。
    // 面板页那些数据不动——关的是「用不用」，不是「删不删」，所以「管理面板…」照旧进得去。
    public bool PanelEnabled { get; set; } = true;

    public string PanelHotkey { get; set; } = "Ctrl+Alt+Space";

    // 一键直达热键（RunAny 式「选中即开」）：任意程序里选中文字，按一下自动识别
    // 网址 / 文件文件夹路径 / 磁力链接 / 注册表路径并直达。空串 = 不绑定。
    //
    // 默认 Ctrl+Oem3（Oem3 是 Esc 下方、数字 1 左边那个反引号 ` 键）。选它的账：
    //   · RunAny 自己默认就是裸 `——单键最快，但裸键必须**全局劫持**这个键，
    //     用户在任何程序里都打不出反引号，写代码/Markdown 时是灾难，故这里坚持要一个修饰键；
    //   · Ctrl+` 是 VS Code/终端「切换终端面板」的常用键，但那是**应用内**快捷键，
    //     全局注册只在那些窗口前台时盖过它，代价可接受（JetBrains 系的 Quick Documentation 同理）；
    //   · 不和本程序自己的急停 Ctrl+Alt+Q、面板 Ctrl+Alt+Space 撞车。
    //
    // 这个默认值**留在模型属性上，不搬进 RootConfig.Default()**：字段 2026-09-12 就随版本发出去了，
    // 而序列化只写「与新鲜实例不同」的值——从没动过这一项的人，盘上根本没有这个键。
    // 搬走它等于替他取消绑定：升级后 Ctrl+` 不响应，而他什么都没做过（AGENTS §3 后半句）。
    // 要改分两步：先发一版把当前值显式写进老配置，再动默认值。钉住这件事的是 ReleasedDefaultsTests。
    public string QuickOpenHotkey { get; set; } = "Ctrl+Oem3";

    // 长按鼠标中键唤出快捷面板。**默认关**——它要装一个全局低级鼠标钩子，
    // 而那个钩子必须先吞掉每一次中键按下（按下的当口还不知道是长按还是普通点击），
    // 判定为短按后再补发一次真实中键。这套机制正常时无感，出错时的样子是「全系统中键失灵」。
    // 让所有人升级后默认承担这个风险是不对的（同 Sound 字段那条：升级不该改变既有行为）；
    // 想要的人在设置页勾一下即可，那时他知道自己开了什么。
    public bool PanelMiddleLongPress { get; set; }

    // 按住多久算长按（毫秒）。350 是手感与误触之间的常见折中：短于 ~250 会把稍慢的普通中键
    // 点击误判成长按，长于 ~500 按着会开始觉得"是不是没反应"。
    // 做成可配是因为这是个物理量——鼠标微动开关的手感、用户的按键习惯、远程桌面的输入延迟，
    // 都会让同一个数字在不同机器上感觉不同，留个旋钮比猜一个"正确值"实在。
    public int PanelLongPressMs { get; set; } = 350;

    // —— 面板外观（都在面板管理器的外观列里改；范围与合法值由 Core.PanelMetrics 统一把关）——
    // 面板两条导航栏的开关。默认开，但**空的时候本来就不画**（只有一页就没有页签栏，
    // 只有一类就没有分类栏），所以这两个开关的实际用途是「我知道有好几页，但我就是不想看见那条栏」。
    public bool PanelLeftTabs { get; set; } = true;
    public bool PanelTopTabs { get; set; } = true;

    // 每列格子数。4 列是照着「一屏放得下常用的一批、又不横跨半个屏幕」定的默认值。
    public int PanelColumns { get; set; } = 4;
    // 凹槽分上下两条带，各自的行数。两条带没有语义差别——它们是**版面节奏**：
    // 一整块 7 行的方格阵读起来是一堵墙，切成 3 + 4 之后眼睛有了落点，找格子快得多
    //（同键盘分区、仪表分区的道理）。
    // 上下加起来是**一屏看得见几行**：这一页还有别的格子时，它们排在下面、在坑里往下滚，
    // 不会被切成第二页（以前这两个数决定的是「一页切几屏」，页名于是被拆成「第 1 屏 / 第 2 屏」）。
    // 设置面给的是**每屏行数**与**上带行数**，下带行数是算出来的（换算见 PanelMetrics.BandsOf），
    // 存进配置的还是这两个数——旧配置不用搬，它那对数的意思没变。
    // 下带设 0 就退回单条带的老样子。
    public int PanelTopRows { get; set; } = 3;
    public int PanelBottomRows { get; set; } = 4;
    // 格子尺寸档位：compact | normal | roomy。用字符串而不是枚举，与本模型里 Kind / IfPower /
    // RecurType 同一口径——配置是人可以手改的 json，字符串在那里比数字可读得多。
    public string PanelTileSize { get; set; } = "normal";
    // 是否显示底部那排自带操作（重跑清单 / 停止 / 勿扰 / 打开窗口）。
    // 默认开：它们是「面板存在的第二个理由」，但把它关掉是合理偏好——热键和托盘都够得着。
    // 「重跑清单」会在跑之前弹一道整清单确认（见 RunOrchestrator.ConfirmRerunLaunchList），
    // 所以它在这一排里是安全的；那一排四颗均分，少一颗就不成一排。
    public bool PanelShowOps { get; set; } = true;
    // 只显示图标、不显示文字。格子会收成接近正方，一屏能放下的数量大幅增加。
    // 名字仍在 ToolTip 上，所以这不是「藏起信息」，是「把信息挪到需要时才看」。
    public bool PanelIconOnly { get; set; }

    /// <summary>本程序自己占着的全局功能键（键 → 属于谁），给动作编辑器查重用。</summary>
    // 只有一处清单，**加了新的功能键就往这儿添一行**：各调用点各抄一份的年代已经出过事
    // （面板键加进来的那一轮就漏抄过一处，于是面板与急停键可以撞在一起而没人拦）。
    // 放在这儿而不是某个窗口里，是因为查重需要它的不止一扇窗。
    public IReadOnlyList<(string Key, string Owner)> FunctionHotkeys() => new[]
    {
        (StopHotkey, Clockwork.I18n.Strings.Get("Settings_StopHotkey")),
        (PanelHotkey, Clockwork.I18n.Strings.Get("Settings_PanelHotkey")),
        (QuickOpenHotkey, Clockwork.I18n.Strings.Get("Settings_QuickOpenHotkey")),
    };

    /// <summary>鼠标手势的总开关。关掉即完全不监听右键。</summary>
    //
    // 与「每条手势自己的启用」是两件事：那个是「这一条灵不灵」，这个是
    // 「Clockwork 到底能不能碰右键」。有它是因为监听期间右键按住拖放用不了
    // （资源管理器里右键拖文件——见 GestureGate 头部那条 ponytail 注释）：
    // 临时要用那个手法时，翻一个开关，比把五条手势逐个取消勾选强。
    //
    // 默认 true：老配置里没有这个键，反序列化落到这个初始值上，行为与从前一致。
    // 模型默认保持 true：老配置没有这个键，读回来必须还是升级前的行为。
    // **新装**那条路由 RootConfig.Default() 显式写 false（见那里的注释）。
    public bool GesturesEnabled { get; set; } = true;
    // 鼠标手势灵敏度："low"（长笔画，防误触）| "normal"（默认 2.5% 屏宽）| "high"（短笔画，省力）。
    public string GestureSensitivity { get; set; } = "normal";
    // 鼠标手势轨迹宽度/显示方式："off"（不显笔迹）| "thin"（细）| "normal"（标准）| "thick"（粗）。
    public string GestureTrailWidth { get; set; } = "normal";

    /// <summary>笔迹样式："classic"（经典）| "neon"（霓虹）| "rainbow"（彩虹）| "dashed"（虚线）| "dots"（圆点）。</summary>
    //
    // **默认是 classic；这个 id 不能换，但它现在画的是流光 Lumen**（约 2px 起笔、向笔头展开到
    // 8–10px 的丝带，深钢带身 + 冰蓝亮芯 + 冷光外缘 + 深色描边）。存量配置没有这一项时落到它上面，
    // 看到的是当前默认外观，而不是升级前那条等粗线——id 保留只是为了不迁移配置文件。
    public string GestureTrailStyle { get; set; } = GestureTrailStyles.DefaultId;

    /// <summary>尾迹淡出：画着的那条线，尾巴变暗、笔尖留一段亮的（彗星那样）。</summary>
    //
    // **默认关**：它是另一种观感，不是「更好」。
    // 而且它动到了「画的是什么」——认一条手势靠的正是那条线的形状，
    // 尾巴淡下去之后形状本身会变难认，所以这件事只该由用户自己决定要不要。
    public bool GestureTrailFade { get; set; }

    /// <summary>这些程序里**根本不接管手势**：右键完全交给程序自己。</summary>
    //
    // 与「分应用绑定」（步骤上的 ForProcess）是一对，缺一不可：
    //   · ForProcess 说的是「在这个程序里，↑ 是另一件事」（同一个形状换个意思）；
    //   · 这一格说的是「在这个程序里，根本不要画」（整件事不成立）。
    // 后者从前没有，于是只有一条出路：把总开关关掉——而那是全局的，把其它程序里的手势也一起关了。
    //
    // **为什么这一格是常事而不是边角**：远程桌面、虚拟机、游戏、3D 视口、画图软件，
    // 这些地方程序自己就管右键（多义右键、右键旋转、右键拖拽），我们插一脚只会碍事。
    // 别的工具（WGestures / StrokesPlus / Quicker）都有这一份「按程序排除」的名单，
    // 而本项目的用户指南从前把这条写成了「人家的长处、我们的取舍」——那是一个可以补上的取舍。
    //
    // 存的是**裸进程名**（与 ForProcess 同一套写法，见 StepHelpers.ToProcessName）：
    // 「chrome」与「chrome.exe」等价，带路径也等价。判据在 GestureGate.IsIgnoredApp（纯函数、有测试）。
    public List<string> GestureIgnoreApps { get; set; } = new();

    /// <summary>画到一半认出某条手势时，笔迹旁边报一句「这将要做的事」。</summary>
    //
    // 为什么需要这一格：笔迹「亮了」只说明**认出形状了**，不说明**认出的是哪一个动作**。
    // 而手势是**分应用**的——同一个 ↑ 在浏览器里是「搜索」、在编辑器里是「复制」，
    // 于是「亮了」这件事本身是有歧义的：用户知道认出来了，却不知道松手会发生什么。
    // 一个不确定的反馈比没有反馈更糟：它让人以为已经知道会发生什么，于是不再确认。
    //
    // 默认开：分应用绑定一开，「亮了但不知道是哪件事」就从罕见变成常态。
    // 这一格是**可关的**：有人要那种极简的「只有一条线」的手感，翻掉它即可。
    //
    // 与上面那条热键同样：默认值留在模型属性上，2026-10-20 就发出去了，
    // 没动过这一项的配置里没有这个键，把默认改成 false 会让所有人升级后那行字凭空消失。
    public bool GestureShowActionLabel { get; set; } = true;

    public string Language { get; set; } = "";   // 空=跟随系统显示语言（App 启动时解析成具体 code 并落盘）

    // Existing configurations that omit this field retain their original dark appearance.
    // First-run configuration chooses the system mode in RootConfig.Default().
    public string Theme { get; set; } = "dark";
    public string ActionNotifyPlacement { get; set; } = "";
    public int ActionNotifyDurationSeconds { get; set; }
    // 端口页「只看项目服务」的勾选状态。存进配置而不是像系统启动项页那个复选框一样只活在内存：
    // 那边是「偶尔看一眼只读项」，这边是「我就是个写代码的」——后者每次重启都要重新勾一遍就是磨人。
    // 默认开：这个页存在的理由就是找你自己起的服务；页面是跟功能一起新增的，不存在「升级后行为突变」的存量用户。
    public bool PortsDevOnly { get; set; } = true;
}

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed class RootConfig
{
    public List<Reminder> Reminders { get; set; } = new();
    public AppSettings Settings { get; set; } = new();
    public List<SiteEntry> Sites { get; set; } = new();

    public static RootConfig Default() => new()
    {
        Reminders = DefaultReminders(),
        Settings = new AppSettings { GesturesEnabled = false, Theme = "system", ActionNotifyPlacement = "FixedBottomCenter" },
    };

    public static List<Reminder> DefaultReminders() => new()
    {
        // 样例一律开提示音：卡片不抢焦点、不置顶，静默弹出等于没弹——新用户第一次见到提醒就该听见它。
        // 模型默认仍是关（Reminder.Sound=false），升级的存量提醒不会突然集体出声。
        new Reminder { Time = "10:00", Days = new() { 1, 2, 3, 4, 5 }, Message = Strings.Get("Smp_RemWater"), Sound = true, Enabled = false },
        new Reminder { Time = "17:30", Days = new() { 1, 2, 3, 4, 5 }, Message = Strings.Get("Smp_RemWrapUp"), Speak = true, Sound = true, Enabled = false },
        new Reminder { Time = "23:00", Message = Strings.Get("Smp_RemSleep"), Sound = true, Enabled = false },
        new Reminder { Time = "09:00", RecurType = "monthly", MonthlyDay = 1, Message = Strings.Get("Smp_RemBills"), Sound = true, Enabled = false },
    };
}
