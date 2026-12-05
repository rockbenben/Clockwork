using System.Text.RegularExpressions;

namespace Clockwork.Core;

// Shared display, process-name and UI/consumer bounds; no legacy step data is interpreted here.
public static class StepHelpers
{
    // 开机延迟秒数夹取：0..600（10 分钟）。设置页与开机消费侧共用同一口径，避免魔数分家、UI 收了值而开机静默只等一半。
    public static int ClampStartupDelay(int seconds) => Math.Clamp(seconds, 0, 600);

    // 中键长按阀值夹取：150..2000 ms。同样设置页与消费侧共用。
    //
    // 必须夹在**消费侧**而不只夹在设置页：设置页那一句只在用户重新保存时跑，
    // 而这个值还能从手改 / 导入的 json 直接进来（ConfigStore.Normalize 不夹任何数值）。
    // 下界 150 不是审美：LongPressGate 自己的底线只有 50 ms，比任何人的一次中键点击
    // （约 90 ms）都短——`"panelLongPressMs": 60` 这样的配置会让**每一次**中键点击都被
    // 判成长按：按下已经被吞、抬起也被吞，面板弹出来，于是新标签页 / 粘贴 / 自动滚动
    // 全系统失效，而用户看不出是这个程序干的。上界 2000：按到两秒还没反应，人早就以为坏了。
    public static int ClampLongPressMs(int ms) => Math.Clamp(ms, 150, 2000);

    // 「插到第 index 项之后」的落点：index<0（无选中）或越界则追加到末尾。
    public static int InsertPosition(int index, int count) => (index >= 0 && index < count) ? index + 1 : count;

    // 文本超长截断加省略号（列表/标签显示用），默认 30 字。
    public static string Ellipsis(string text, int max = 30)
    {
        var t = text ?? "";
        if (t.Length <= max) return t;
        int cut = max;
        if (char.IsHighSurrogate(t[cut - 1])) cut--;   // 别切在代理对中间(emoji/扩展汉字)，否则末尾显示 �
        return t.Substring(0, cut) + "…";
    }

    // 归一进程标识：去目录（最后一个 / 或 \ 前全删）+ 去结尾 .exe（不分大小写），裸名原样。
    // 窗口动作/发送文本靠 GetProcessesByName 找窗口，它只认裸进程名。
    public static string ToProcessName(string value)
    {
        var n = Regex.Replace((value ?? "").Trim(), @".*[\\/]", "");
        return Regex.Replace(n, @"(?i)\.exe$", "");
    }
}
