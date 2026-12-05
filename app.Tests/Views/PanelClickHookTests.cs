using System.IO;
using System.Linq;
using Xunit;

// 统计剪枝的持久化接线。
public class PanelClickHookTests
{
    private static string Source(params string[] parts)
    {
        var d = new DirectoryInfo(System.AppContext.BaseDirectory);
        while (d != null && !Directory.Exists(Path.Combine(d.FullName, "app", "Resources"))) d = d.Parent;
        Assert.NotNull(d);   // 找不到就是布局变了，宁可红也别静默跳过
        return File.ReadAllText(Path.Combine(new[] { d!.FullName, "app" }.Concat(parts).ToArray()));
    }

    // 启动时剪掉的墓碑键必须真的落盘。PruneUnreferenced 只改内存字典，SaveUsage 头上有脏标记闸，
    // 「if (... > 0) SaveUsage()」那种不接返回值的写法会让剪枝空转：墓碑键每次启动读回来再忘，文件只增不减。
    [Fact]
    public void Startup_prune_is_captured_and_persisted()
        => Assert.Contains("var pruned = Core.PanelUsageStore.PruneUnreferenced(_panelUsage, liveIds)", Source("Services", "PanelUsageTracker.cs"));
}
