using System.IO;
using Clockwork.Engine;
using Clockwork.I18n;

namespace Clockwork.Tests.Engine;

public class StartupRunLogTests
{
    [Fact]
    public void The_log_reports_processed_actions_and_surfaces_write_failure()
    {
        string temporary = Path.GetFullPath(Path.GetTempPath()), directory = Path.Combine(temporary, "cw-startup-log-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(directory);
        try {
            string path = Path.Combine(directory, "startup.log"); var result = new ActionStartupResult(new(2, 1, true, false), ["first ✓", "second ⚠"], "boot note");
            StartupRunLog.Write(path, result, new(2026, 11, 11)); string text = File.ReadAllText(path);
            Assert.Contains(Strings.Lf("Log_Summary", 2, 1), text); Assert.Contains("boot note", text); Assert.Contains("second ⚠", text);
            using var locked = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
            Assert.Throws<IOException>(() => StartupRunLog.Write(path, result, DateTime.Now));
        } finally {
            string full = Path.GetFullPath(directory); if (!full.StartsWith(temporary, StringComparison.OrdinalIgnoreCase) || !Path.GetFileName(full).StartsWith("cw-startup-log-", StringComparison.Ordinal)) throw new InvalidOperationException("unexpected test directory"); Directory.Delete(full, true);
        }
    }
}
