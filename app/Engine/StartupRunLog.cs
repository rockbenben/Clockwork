using System.IO;
using System.Text;
using Clockwork.I18n;
using Clockwork.Core;

namespace Clockwork.Engine;

public sealed record ActionStartupSummary(int Total, int Fail, bool Stopped, bool Truncated);
public sealed record ActionStartupResult(ActionStartupSummary Summary, IReadOnlyList<string> LogLines, string? BootNote);

public static class StartupRunLog
{
    public static void Write(string path, ActionStartupResult r, DateTime when)
    {
        var s = r.Summary;
        var bootHdr = string.IsNullOrEmpty(r.BootNote) ? "" : r.BootNote + "\r\n";
        // 截停与手动急停是两回事：截停时 Stopped 也为 true（循环因此提前退出），但真相是撞了步数上限，
        // 不是用户按了急停/托盘「停止」——两者都占位时优先说更具体、更真实的截停（复用正文预算行的措辞）。
        var stopHdr = s.Truncated ? "⏹ " + Strings.Lf("Log_BudgetHit", RunBudget.MaxRunSteps) + "\r\n"
            : s.Stopped ? "⏹ " + Strings.Get("Log_HdrStopped") + "\r\n" : "";
        var sb = new StringBuilder();
        sb.Append("Clockwork · " + Strings.Get("Log_Title") + "\r\n");
        // **这里的日期故意不钉 InvariantCulture。** 这份日志是给用户看的
        // （托盘「查看上次启动日志」）且**全本地化**，见 GestureCoordinator 装钩日志（OnHookInstalled）那边的对照注释：
        // 固定英文的是 clockwork.error.log（那份是拿去贴 issue 的）。泰国用户在一份为他
        // 本地化的日志里看到泰历年份是对的，德语看到 "1,5" 也是对的。
        //
        // DurationText.DatePattern 那条「一律公历」的作用域是**配置里的日期**，
        // 理由是它们要被解析回去（泰历年份会让提醒永不到期）。本文件没有任何消费者
        // 解析它（只有 WriteAllText 写、托盘用 shell 打开），所以那条规矩在这里不适用。
        // 已经被当成缺陷提过一次，留这段免得反复。
        sb.Append(Strings.Lf("Log_When", when.ToString("yyyy-MM-dd HH:mm:ss")) + "\r\n");
        sb.Append(bootHdr).Append(stopHdr);
        sb.Append(Strings.Lf("Log_Summary", s.Total, s.Fail) + "\r\n");
        sb.Append(new string('=', 40)).Append("\r\n");
        sb.Append(string.Join("\r\n", r.LogLines));
        File.WriteAllText(path, sb.ToString(), new UTF8Encoding(false));
    }
}
