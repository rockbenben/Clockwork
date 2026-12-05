using System.IO;
using System.Linq;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Threading;

using Clockwork.I18n;

namespace Clockwork.Core;

// 配置读写（原子写 + 缺失容错）。
// 原子写：先写同目录临时文件、再原子替换——直接写目标是非原子的，写到一半崩溃会截断配置、下次读失败落回默认、全部设置静默丢失。
// Root settings contain reminders, application preferences and sites; action definitions live in their own document.
public static class ConfigStore
{
    public static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,   // 中文/+ 不转义成 \uXXXX，保持可读 JSON
    };

    // Omit values equal to a fresh instance, retaining explicit values that differ from model defaults.
    // 这条规则是**构造安全**的：省略 ⇒ 读回时构造初始值就是原值；反过来，凡「类型默认值但
    // 不是构造默认值」的合法状态（enabled:false、delayMs:0、sendKey:""）都与初始值不等，
    // 照常落盘。DefaultIgnoreCondition 办不到这点——它拿**类型**默认值比较，
    // 会把 enabled:false 省掉、读回成 true（ConfigStoreTests 的显式 0 守卫就是防这个的）。
    // 引用类型（集合/对象）与初始值永不同引用 ⇒ 恒写出，语义不变。
    static ConfigStore()
    {
        var resolver = new System.Text.Json.Serialization.Metadata.DefaultJsonTypeInfoResolver();
        resolver.Modifiers.Add(SkipValuesEqualToFreshInstance);
        JsonOptions.TypeInfoResolver = resolver;
    }

    private static void SkipValuesEqualToFreshInstance(System.Text.Json.Serialization.Metadata.JsonTypeInfo ti)
    {
        if (ti.Kind != System.Text.Json.Serialization.Metadata.JsonTypeInfoKind.Object || ti.Type.IsValueType) return;
        if (ti.Type.GetConstructor(Type.EmptyTypes) is null) return;   // 构造不出「新鲜实例」的类型不参与
        object proto;
        try { proto = Activator.CreateInstance(ti.Type)!; } catch { return; }
        foreach (var p in ti.Properties)
        {
            if (p.Get is null) continue;
            object? protoValue;
            try { protoValue = p.Get(proto); } catch { continue; }
            p.ShouldSerialize = (obj, _) => !Equals(p.Get(obj), protoValue);
        }
    }

    // 深拷贝：序列化再反序列化。复制动作／提醒共用一处，与读写走同一套 JsonOptions（含未来的 [JsonIgnore] 等约定），
    // 避免各 VM 各写一份、日后改克隆策略时漏改其一。
    public static T DeepClone<T>(T obj) => JsonSerializer.Deserialize<T>(JsonSerializer.Serialize(obj, JsonOptions), JsonOptions)!;

    public static void Write(RootConfig config, string path)
        => WriteTextAtomic(path, JsonSerializer.Serialize(config, JsonOptions), attempts: 5, delayMs: 100, throwOnFail: true);

    internal static void WriteText(string path, string text)
        => WriteTextAtomic(path, text, attempts: 5, delayMs: 100, throwOnFail: true);

    internal static void WriteBytes(string path, byte[] bytes)
        => WriteAtomic(path, bytes, attempts: 5, delayMs: 100, throwOnFail: true);

    internal static string? TryBackupUnreadable(string path)
    {
        try { File.Copy(path, path + ".bad", overwrite: true); return null; }
        catch (Exception ex) { return ex.Message; }
    }

    // 单次原子写（不睡眠、失败返回 false 不抛）：给不能在调用线程阻塞重试的场景（如 UI 线程上的状态存盘快路径）。
    public static bool TryWriteTextAtomic(string path, string text, int attempts = 1, int delayMs = 0)
        => WriteTextAtomic(path, text, attempts, delayMs, throwOnFail: false);

    // 原子写文本的唯一实现：Write（配置）与 ReminderStateStore（运行态）共用，写策略只此一份。
    // 整个「写临时 + 替换」都在重试循环内：临时与目标都可能被瞬时占用（OneDrive/索引/杀软持句柄，文件常在 Documents 下）；
    // 且 File.Replace 出错时已消耗 tmp，只有每轮重写临时文件，下次重试才有源可用、不退化成 FileNotFound 误报。
    //
    // **计时是承重的，别删。** 这是全程序唯一一条「在调用线程上反复重试并 Thread.Sleep」的文件 I/O，
    // 而调用线程常常就是 UI 线程（App.SaveConfig ← 设置页/托盘菜单）。最坏情形是
    // attempts×（被持句柄时的一次阻塞）+ 4×delayMs，几秒的量级；而上面那句注释点名的
    // 「同步盘/索引器/杀软持句柄」在本机是**实景**：跑着坚果云（带文件系统过滤驱动 NutstoreDriverSvc）
    // 与 GoodSync，配置目录又在 D:\Backup 下。
    // 此前它一句计时都没有，于是「保存配置把 UI 线程按住 4 秒」在日志里什么都不留 ——
    // 而它与「一次阻塞式 GC」「渲染 pass 卡住」在只有时长时长得一模一样。
    // 名字带上第几次才成功：`config-write:attempt1` 是常态，`attempt3` 就说明有人持着句柄。
    private static bool WriteTextAtomic(string path, string text, int attempts, int delayMs, bool throwOnFail)
        => WriteAtomic(path, new UTF8Encoding(false).GetBytes(text), attempts, delayMs, throwOnFail);

    private static bool WriteAtomic(string path, byte[] bytes, int attempts, int delayMs, bool throwOnFail)
    {
        var tmp = path + ".tmp";
        long t0 = UiStallWatch.Begin();
        int attempt = 0;
        try
        {
            for (int i = 0; ; i++)
            {
                attempt = i + 1;
                try
                {
                    File.WriteAllBytes(tmp, bytes);
                    if (File.Exists(path)) File.Replace(tmp, path, null); // 第三参 null=不留备份
                    else File.Move(tmp, path);
                    return true;
                }
                catch
                {
                    // 重试耗尽（持久占用）→ 清掉本轮临时文件（尽力）；目标文件保持原样、绝不损坏。
                    if (i >= attempts - 1) { try { File.Delete(tmp); } catch { } if (throwOnFail) throw; return false; }
                    if (delayMs > 0) Thread.Sleep(delayMs);
                }
            }
        }
        // finally 而不是 return 前一句：throwOnFail 那条路是**抛出**，写盘失败同样要留下时长与次数。
        finally { UiStallWatch.End($"config-write:attempt{attempt}", t0); }
    }

    /// <summary>首启：写一份带示例的默认配置。</summary>
    //
    // **示例必须按界面语言写**——它是用户打开这个程序看到的第一批东西。
    // 中性 resx 是中文源：不先把文化定下来，写进去的就是**进程默认文化**那一门；
    // 而进程默认文化不在支持列表里时（捷克语、希腊语、乌克兰语……），
    // 界面按 Languages.ResolveFor 落到英文，文件里却是一屏中文——
    // 用户第一眼看到的是「英文界面 + 中文示例」，而这份中文从此写死在配置里，
    // 之后再改语言也救不回来（示例是数据，不是界面文案）。
    //
    // 所以这一门语言由调用方按「用户将要看到的那门」给进来，
    // 而不是由写文件时的线程文化碰运气。
    public static void WriteFirstRun(string path, string uiLanguage)
    {
        Strings.ApplyCulture(uiLanguage);
        Write(RootConfig.Default(), path);
    }

    public static RootConfig Read(string path) => Read(path, out _);

    public static RootConfig Read(string path, out bool normalized) => Read(path, out normalized, out _);

    // normalized：本次读入是否做了「重启后有影响」的规范化（剔 null 元素 / 补生或重发 id）。
    // 为 true 时调用方应把规范化结果写回文件——尤其重发的提醒 id 若不落盘，每次启动都换新 id、
    // 运行态（今天已弹/稍后）永远接不上，被去重那条提醒会每次重启都重弹。
    //
    // unreadable：文件存在但读不出来（JSON 语法错 / 上次断电留下的半截文件 / 编码坏）。
    // 调用方拿到 true 时**绝不能把返回的配置写回原路径**——这里返回的默认配置与用户的内容毫无关系，
    // 写回去就是把一份还能手工修好的配置抹掉。「文件不存在」不算 unreadable：那是首次启动，写默认是对的。
    public static RootConfig Read(string path, out bool normalized, out bool unreadable)
    {
        normalized = false;
        unreadable = false;
        if (!File.Exists(path)) return RootConfig.Default();
        RootConfig? cfg;
        try
        {
            var bytes = File.ReadAllBytes(path);
            using var reader = new StreamReader(new MemoryStream(bytes), Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
            var text = reader.ReadToEnd();
            var root = System.Text.Json.Nodes.JsonNode.Parse(text) as System.Text.Json.Nodes.JsonObject;
            cfg = root != null && V3ConfigurationMigration.IsV3(root)
                ? V3ConfigurationMigration.Migrate(path, bytes, root)
                : JsonSerializer.Deserialize<RootConfig>(text, JsonOptions);
        }
        catch
        {
            unreadable = true;
            return RootConfig.Default(); // 解析失败落回默认（不损坏、不崩溃）
        }
        if (cfg is null) { unreadable = true; return RootConfig.Default(); }   // json 字面量 "null"
        normalized = Normalize(cfg);
        return cfg;
    }

    // 反序列化后的规范化管线：启动读取与配置导入共用——「什么算合法配置」只定义这一份，
    // 导入落盘的就是规范形，不把修补推迟到下次启动。返回是否做了「重启后有影响」的修补。
    public static bool Normalize(RootConfig cfg)
    {
        bool normalized = false;
        cfg.Reminders ??= RootConfig.DefaultReminders();
        cfg.Settings ??= new();
        if (!string.IsNullOrEmpty(cfg.Settings.ActionNotifyPlacement)
            && (!ActionNotification.Placements.Contains(cfg.Settings.ActionNotifyPlacement) || cfg.Settings.ActionNotifyPlacement == "BottomCenter"))
        { cfg.Settings.ActionNotifyPlacement = ""; normalized = true; }
        if (cfg.Settings.ActionNotifyDurationSeconds is < 0 or > 30)
        { cfg.Settings.ActionNotifyDurationSeconds = 0; normalized = true; }
        var sens = (cfg.Settings.GestureSensitivity ?? "").Trim().ToLowerInvariant();
        if (sens is not ("low" or "normal" or "high")) { cfg.Settings.GestureSensitivity = "normal"; normalized = true; }
        var trail = (cfg.Settings.GestureTrailWidth ?? "").Trim().ToLowerInvariant();
        if (trail is not ("off" or "thin" or "normal" or "thick")) { cfg.Settings.GestureTrailWidth = "normal"; normalized = true; }
        var style = (cfg.Settings.GestureTrailStyle ?? "").Trim().ToLowerInvariant();
        if (!GestureTrailStyles.IsKnown(style)) { cfg.Settings.GestureTrailStyle = GestureTrailStyles.DefaultId; normalized = true; }
        cfg.Settings.GestureIgnoreApps ??= new();
        normalized |= cfg.Reminders.RemoveAll(reminder => reminder is null) > 0;
        var seenReminderIds = new HashSet<string>();
        foreach (var reminder in cfg.Reminders)
        {
            // Delivery state is keyed by reminder ID, so duplicates must not suppress another task.
            if (string.IsNullOrWhiteSpace(reminder.Id) || !seenReminderIds.Add(reminder.Id))
            {
                seenReminderIds.Add(reminder.Id = Guid.NewGuid().ToString()); normalized = true;
            }
            reminder.RepeatUntil ??= ""; reminder.IntervalUntil ??= ""; reminder.OnceDate ??= ""; reminder.UntilDate ??= "";
            if (reminder.Time is null) { reminder.Time = Reminder.DefaultTime; normalized = true; }
        }
        cfg.Sites ??= new();
        normalized |= cfg.Sites.RemoveAll(site => site is null) > 0;
        foreach (var site in cfg.Sites)
        {
            site.Hosts ??= new(); site.PathRules ??= new(); site.Name ??= ""; site.SourceRoot ??= ""; site.IndexFile ??= "";
            normalized |= site.Hosts.RemoveAll(host => host is null) > 0;
            normalized |= site.PathRules.RemoveAll(rule => rule is null) > 0;
            foreach (var rule in site.PathRules) { rule.Match ??= ""; rule.Replace ??= ""; }
        }
        return normalized;
    }
}
