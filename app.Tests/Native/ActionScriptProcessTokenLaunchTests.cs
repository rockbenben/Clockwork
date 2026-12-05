using System.Diagnostics;
using System.IO;
using System.Text;
using Clockwork.Core;
using Clockwork.Engine;
using Clockwork.Native;

namespace Clockwork.Tests.Native;

public class ActionScriptProcessTokenLaunchTests
{
    private static string PowerShell => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "WindowsPowerShell", "v1.0", "powershell.exe");
    private static string[] Command(string script) => ["-NoLogo", "-NoProfile", "-NonInteractive", "-Command", "[Console]::OutputEncoding=[Text.UTF8Encoding]::new($false);" + script];
    private static ActionScriptProcessExecutor Runner() => new(ActionScriptTokenLaunch.StartCurrent, _ => throw new InvalidOperationException());
    [Fact]
    public void Startup_raw_command_preserves_the_argument_string()
    {
        var info = new ProcessStartInfo(@"C:\Program Files\Example\Tool.exe", "  \"two words\" \"\" --tail\\");
        Assert.Equal("\"C:\\Program Files\\Example\\Tool.exe\"   \"two words\" \"\" --tail\\",
            ActionScriptTokenLaunch.Command(info, rawArguments: true));
        Assert.Throws<ArgumentException>(() => ActionScriptTokenLaunch.Command(info));
    }
    [Fact]
    public void Elevated_startup_launches_an_owned_child_as_the_ordinary_desktop_user()
    {
        Assert.SkipUnless(Environment.GetEnvironmentVariable("CW_TEST_STARTUP_TOKEN") == "1",
            "Set CW_TEST_STARTUP_TOKEN=1 in an elevated interactive desktop session.");
        Assert.True(ActionScriptProcessTokens.Current().Elevated);
        using var token = ActionScriptProcessTokens.Select();
        Assert.NotNull(token);

        var directory = Directory.CreateTempSubdirectory("cw-startup-token-");
        string receipt = Path.Combine(directory.FullName, "receipt.txt");
        try
        {
            const string script = "$identity=[Security.Principal.WindowsIdentity]::GetCurrent();"
                + "$principal=[Security.Principal.WindowsPrincipal]::new($identity);"
                + "$admin=$principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator);"
                + "[IO.File]::WriteAllLines($env:CW_STARTUP_PROBE_RECEIPT,@($identity.User.Value,\"$admin\",\"$PID\"))";
            string arguments = string.Join(' ', Command(script).Select(ActionScriptTokenLaunch.Quote));
            var info = new ProcessStartInfo(PowerShell, arguments) {
                WorkingDirectory = directory.FullName, WindowStyle = ProcessWindowStyle.Hidden, CreateNoWindow = true
            };
            using var child = ActionScriptTokenLaunch.StartRaw(info, token, new Dictionary<string, string> { ["CW_STARTUP_PROBE_RECEIPT"] = receipt });
            Assert.True(SpinWait.SpinUntil(() => child.HasExited, 15000), "The owned startup probe did not finish.");
            Assert.Equal(0, child.ExitCode);
            Assert.Equal([token.Identity.User, "False", child.Id.ToString(System.Globalization.CultureInfo.InvariantCulture)], File.ReadAllLines(receipt));
        }
        finally { File.Delete(receipt); directory.Delete(); }
    }
    [Fact]
    public void Native_extended_startup_drains_both_strict_streams_and_preserves_the_exit_code()
    {
        using var runner = Runner(); var result = runner.Run(new(new(PowerShell, Command("[Console]::Out.Write('中文');[Console]::Error.Write('stderr');exit 9"), ""), "utf-8", 15000), () => false, _ => { });
        Assert.Equal(new(9, "中文", "stderr"), result);
    }
    [Fact]
    public void Native_child_receives_literal_argv_and_the_requested_working_directory()
    {
        string directory = Path.Combine(Path.GetTempPath(), "cw-token-argv-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(directory);
        string script = Path.Combine(directory, "owned probe.ps1");
        try
        {
            File.WriteAllText(script, "[Console]::OutputEncoding=[Text.UTF8Encoding]::new($false);[Console]::WriteLine([Environment]::CurrentDirectory);$all=[Environment]::GetCommandLineArgs();foreach($value in $all[($all.Length-6)..($all.Length-1)]){[Console]::WriteLine([Convert]::ToBase64String([Text.Encoding]::UTF8.GetBytes($value)))}", new UTF8Encoding(true));
            string[] values = ["a b", "", "a\"b", "tail\\", "space tail\\", "a\\\"b"];
            using var runner = Runner(); var result = runner.Run(new(new(PowerShell, ["-NoLogo", "-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-File", script, .. values], directory), "utf-8", 15000), () => false, _ => { });
            Assert.Equal(0, result.ExitCode); string[] lines = result.StandardOutput.Replace("\r\n", "\n").Split('\n'); Assert.Equal(directory, lines[0]);
            Assert.Equal(values, lines[1..^1].Select(value => Encoding.UTF8.GetString(Convert.FromBase64String(value))));
        }
        finally { File.Delete(script); Directory.Delete(directory); }
    }
    [Theory] [InlineData(false)] [InlineData(true)]
    public void Stop_or_timeout_terminates_only_the_owned_hidden_child_and_joins_reads(bool stop)
    {
        Process? owned = null; var watch = Stopwatch.StartNew();
        using var runner = new ActionScriptProcessExecutor(info => { var child = ActionScriptTokenLaunch.StartCurrent(info); owned = Process.GetProcessById(child.Id); _ = owned.SafeHandle; return child; }, _ => { });
        try
        {
            var failure = Assert.ThrowsAny<Exception>(() => runner.Run(new(new(PowerShell, Command("Start-Sleep -Seconds 30"), ""), "utf-8", stop ? 0 : 300), () => stop && owned != null && watch.ElapsedMilliseconds >= 300, _ => { }));
            if (stop) Assert.IsType<OperationCanceledException>(failure); else Assert.Equal("PROCESS_TIMEOUT", Assert.IsType<ActionScriptProcessException>(failure).Code);
            Assert.NotNull(owned); Assert.True(owned.WaitForExit(5000)); Assert.True(watch.Elapsed < TimeSpan.FromSeconds(10));
        }
        finally { if (owned != null) { if (!owned.HasExited) { owned.Kill(true); owned.WaitForExit(5000); } owned.Dispose(); } }
    }
    [Fact]
    public void Closing_the_native_detached_start_handle_does_not_kill_the_owned_process()
    {
        Process? owned = null;
        using var runner = new ActionScriptProcessExecutor(info => { info.CreateNoWindow = true; info.WindowStyle = ProcessWindowStyle.Hidden; return ActionScriptTokenLaunch.StartCurrent(info); }, _ => { });
        try { int pid = runner.Start(new(PowerShell, Command("Start-Sleep -Seconds 30"), ""), () => false); owned = Process.GetProcessById(pid); _ = owned.SafeHandle; runner.Dispose(); Assert.False(owned.HasExited); }
        finally { if (owned != null) { if (!owned.HasExited) { owned.Kill(true); owned.WaitForExit(5000); } owned.Dispose(); } }
    }
    [Fact]
    public void Native_readers_keep_strict_utf8_even_with_a_foreign_bom()
    {
        using var runner = Runner(); Assert.Throws<DecoderFallbackException>(() => runner.Run(new(new(PowerShell, Command("$s=[Console]::OpenStandardOutput();$b=[byte[]](255,254,65,0);$s.Write($b,0,$b.Length)"), ""), "utf-8", 15000), () => false, _ => { }));
    }
    [Fact]
    public void Native_creation_failure_keeps_the_windows_error_and_returns_no_child()
    {
        var info = new ProcessStartInfo(Path.Combine(Path.GetTempPath(), "cw-missing-" + Guid.NewGuid().ToString("N") + ".exe")) { CreateNoWindow = true, WindowStyle = ProcessWindowStyle.Hidden };
        Assert.Throws<System.ComponentModel.Win32Exception>(() => ActionScriptTokenLaunch.StartCurrent(info));
    }
}
