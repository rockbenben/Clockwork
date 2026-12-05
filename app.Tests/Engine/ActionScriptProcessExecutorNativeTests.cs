using System.Diagnostics;
using System.IO;
using System.Text;
using Clockwork.Core;
using Clockwork.Engine;
using Clockwork.Native;

namespace Clockwork.Tests.Engine;

public class ActionScriptProcessExecutorNativeTests
{
    private static string PowerShell => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "WindowsPowerShell", "v1.0", "powershell.exe");
    private static string[] Command(string script) => ["-NoLogo", "-NoProfile", "-NonInteractive", "-Command", "[Console]::OutputEncoding=[Text.UTF8Encoding]::new($false);" + script];
    // These owned-child probes exercise lifecycle and I/O, not the elevated-to-normal launch policy.
    private static ActionScriptProcessExecutor Runner() => new(ActionScriptLaunchNative.Start, _ => throw new InvalidOperationException("Shell opening is not used by native probes."), () => { });
    [Fact]
    public void Production_factory_cannot_launch_from_the_test_host()
        => Assert.Throws<InvalidOperationException>(() => ActionScriptLaunchNative.Create());
    [Fact]
    public void Owned_hidden_child_returns_unicode_output_stderr_and_a_nonzero_exit()
    {
        using var runner = Runner(); var value = runner.Run(new(new(PowerShell, Command("[Console]::Out.Write('中文');[Console]::Error.Write('error');exit 7"), ""), "utf-8", 15000), () => false, _ => { });
        Assert.Equal(new(7, "中文", "error"), value);
    }
    [Fact]
    public void Owned_child_receives_the_literal_argument_vector_including_empty_quotes_and_trailing_slashes()
    {
        string directory = Path.Combine(Path.GetTempPath(), "cw-process-arguments-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(directory);
        try
        {
            string script = Path.Combine(directory, "owned argument probe.ps1");
            File.WriteAllText(script, "[Console]::OutputEncoding=[Text.UTF8Encoding]::new($false);$all=[Environment]::GetCommandLineArgs();foreach($value in $all[($all.Length-5)..($all.Length-1)]){[Console]::WriteLine([Convert]::ToBase64String([Text.Encoding]::UTF8.GetBytes($value)))}", new UTF8Encoding(true));
            string[] values = ["a b", "", "a\"b", "tail\\", "中文"];
            string[] args = ["-NoLogo", "-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-File", script, .. values];
            using var runner = Runner(); var result = runner.Run(new(new(PowerShell, args, directory), "utf-8", 15000), () => false, _ => { }); Assert.Equal(0, result.ExitCode);
            string[] encoded = result.StandardOutput.Replace("\r\n", "\n").Split('\n'); Assert.Equal("", encoded[^1]); Assert.Equal(values, encoded[..^1].Select(value => Encoding.UTF8.GetString(Convert.FromBase64String(value))));
        }
        finally { foreach (string file in Directory.GetFiles(directory)) File.Delete(file); Directory.Delete(directory); }
    }
    [Fact]
    public void Timeout_terminates_the_owned_hidden_child_and_readers_finish()
    {
        Process? owned = null; int pid = 0;
        using var runner = new ActionScriptProcessExecutor(info => { var child = ActionScriptLaunchNative.Start(info); pid = child!.Id; owned = Process.GetProcessById(pid); _ = owned.SafeHandle; return child; }, _ => { }, () => { });
        try
        {
            var watch = Stopwatch.StartNew(); var error = Assert.Throws<ActionScriptProcessException>(() => runner.Run(new(new(PowerShell, Command("Start-Sleep -Seconds 30"), ""), "utf-8", 250), () => false, _ => { }));
            Assert.Equal("PROCESS_TIMEOUT", error.Code); Assert.True(pid > 0); Assert.True(owned!.WaitForExit(5000)); Assert.True(watch.Elapsed < TimeSpan.FromSeconds(10));
        }
        finally { if (owned != null) { if (!owned.HasExited) { owned.Kill(true); owned.WaitForExit(5000); } owned.Dispose(); } }
    }
    [Fact]
    public void Detached_Start_survives_caller_stop_and_executor_disposal()
    {
        Process? owned = null; bool stopped = false;
        using var runner = new ActionScriptProcessExecutor(info => { info.CreateNoWindow = true; info.WindowStyle = ProcessWindowStyle.Hidden; return ActionScriptLaunchNative.Start(info); }, _ => { }, () => { });
        try
        {
            int pid = runner.Start(new(PowerShell, Command("Start-Sleep -Seconds 30"), ""), () => stopped); owned = Process.GetProcessById(pid); _ = owned.SafeHandle; stopped = true; runner.Dispose(); Assert.False(owned.HasExited);
        }
        finally { if (owned != null) { if (!owned.HasExited) { owned.Kill(true); owned.WaitForExit(5000); } owned.Dispose(); } }
    }
    [Fact]
    public void Default_utf8_decoding_rejects_invalid_bytes_instead_of_switching_on_a_foreign_bom()
    {
        using var runner = Runner(); Assert.Throws<DecoderFallbackException>(() => runner.Run(new(new(PowerShell,
            Command("$stream=[Console]::OpenStandardOutput();$bytes=[byte[]](255,254,65,0);$stream.Write($bytes,0,$bytes.Length)"), ""), "utf-8", 15000), () => false, _ => { }));
    }
    [Fact]
    public void The_actual_runtime_returns_the_owned_native_result_through_the_script_api()
    {
        string literal(string value) => System.Text.Json.JsonSerializer.Serialize(value);
        string source = "ProcResult Main()=>qk.Process.Run(" + literal(PowerShell) + ",new[]{" + string.Join(",", Command("[Console]::Out.Write('owned');exit 3").Select(literal)) + "},timeoutMs:15000);";
        var action = new ActionDefinition { Id = "owned-run-api", Name = "owned run API", Content = new ScriptOperation { Source = source } };
        var result = new ActionRuntime().Run(action, new() { OpenUrl = _ => { }, CreateScriptProcessExecutor = Runner });
        Assert.True(result.Completed, result.Failure?.Error); using var data = System.Text.Json.JsonDocument.Parse((string)result.ReturnValue!);
        Assert.Equal(3, data.RootElement.GetProperty("exitCode").GetInt32()); Assert.Equal("owned", data.RootElement.GetProperty("standardOutput").GetString()); Assert.Equal("", data.RootElement.GetProperty("standardError").GetString());
    }
}
