using System.Text;
using Clockwork.I18n;

namespace Clockwork.Core;

// 手动重跑整份启动清单之前，摊给用户看的那一份清单（纯计算，不碰 UI、不碰配置）。
//
// 为什么要有它：托盘菜单里那一句「重新运行启动清单」只有七个字，而清单里的步骤多半不可逆
// ——关窗口、发按键、结束程序。点下去就没有回头路，连日志都要等跑完才写。
// 所以跑之前先把「这一次会做哪几件事」摊开，让人看着内容按下去，而不是按完才知道。
//
// Display names come from the frozen startup plan. Re-evaluating nested steps here would duplicate
// the runtime and imply that confirmation has already evaluated dynamic conditions.
//
// 只显示冻结计划中的启用引用；动作内的动态条件由执行器运行时求值。
public static class LaunchPreview
{
    // 一次最多摊几行。摊多了确认框就得滚动，而要滚动的确认框多半被直接点掉——
    // 那道闸就白设了。摊少了又显得清单比实际小，余下的条数由 More 那一条补上。
    public const int MaxLines = 6;
    public static (int total, IReadOnlyList<string> lines, int more) Build(IReadOnlyList<string> names, int maxLines = MaxLines)
    {
        var lines = names.Take(Math.Max(0, maxLines)).Select(name => "· " + name).ToList();
        return (names.Count, lines, names.Count - lines.Count);
    }

    /// <summary>确认框上那段话：题干 + 摊开的清单 + 余下的条数。</summary>
    ///
    /// 摆在这里而不是调用点：这句话只有一处真正要说（手动重跑之前那道确认），
    /// 但**要看它长什么样**的地方有两处 —— 真机上的那个框，和截图矩阵里那一档。
    /// 两处各拼一遍，日后改文案就只改得动其中一处，于是截图验的是一个死句子。
    public static string Message(IReadOnlyList<string> lines, int more)
    {
        var sb = new StringBuilder(Strings.Get("Confirm_RerunLaunchList"));
        foreach (var line in lines) sb.Append('\n').Append(line);
        if (more > 0) sb.Append('\n').Append(Strings.Lf("Confirm_RerunLaunchListMore", more));
        return sb.ToString();
    }
}
