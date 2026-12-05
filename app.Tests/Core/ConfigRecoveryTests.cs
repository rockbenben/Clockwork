using System.Globalization;
using System.Reflection;
using System.Runtime.CompilerServices;
using Clockwork;
using Clockwork.Core;
using Xunit;
using System.IO;

public class ConfigRecoveryTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Failed_load_blocks_common_save_even_after_relocalization(bool backupBlocked)
    {
        var dir = Path.Combine(Path.GetTempPath(), "cw-recovery-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        var path = Path.Combine(dir, "settings.json");
        var culture = CultureInfo.CurrentUICulture;
        try
        {
            File.WriteAllText(path, "{broken");
            var original = File.ReadAllBytes(path);
            CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo("cs-CZ");
            var config = ConfigStore.Read(path, out _, out var unreadable);
            Assert.True(unreadable);
            if (backupBlocked) Directory.CreateDirectory(path + ".bad");
            var error = ConfigStore.TryBackupUnreadable(path);
            Assert.Equal(backupBlocked, error != null);
            if (!backupBlocked) Assert.Equal(original, File.ReadAllBytes(path + ".bad"));
            CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo("en");
            Assert.True(SampleText.Relocalize(config));
            // 不构造 App，避免注册系统服务或取得正在运行的用户实例。
            var app = (App)RuntimeHelpers.GetUninitializedObject(typeof(App));
            void Set(string name, object value) => typeof(App).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(app, value);
            Set("_configUnreadable", unreadable);
            Set("_config", config);
            Set("_cfgPath", path);
            typeof(App).GetMethod("SaveConfigCore", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(app, null);
            Assert.Equal(original, File.ReadAllBytes(path));
            Assert.False(File.Exists(path + ".tmp"));
        }
        finally { CultureInfo.CurrentUICulture = culture; Directory.Delete(dir, true); }
    }
}
