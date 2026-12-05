using System.Diagnostics;
using System.IO;
using Clockwork.Core;
using Clockwork.Native;

namespace Clockwork.Tests.Native;

public class ActionScriptProcessKillNativeTests
{
    private static string PowerShell => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "WindowsPowerShell", "v1.0", "powershell.exe");
    [Fact]
    public void Production_factory_refuses_implicit_native_termination_from_the_test_host()
        => Assert.Throws<InvalidOperationException>(() => ActionScriptKillNative.Create(() => false));
    [Theory]
    [InlineData(1, "C:\\other.exe", true)]
    [InlineData(2, "C:\\Clockwork.exe", true)]
    [InlineData(2, "c:\\clockwork.EXE", true)]
    [InlineData(2, "C:\\Windows\\explorer.exe", true)]
    [InlineData(2, "C:\\owned\\explorer.exe", false)]
    [InlineData(2, "C:\\owned.exe", false)]
    public void Image_protection_uses_the_own_identity_same_executable_or_windows_explorer(int pid, string path, bool expected)
        => Assert.Equal(expected, ActionScriptKillNative.ProtectedImage(pid, path, 1, "C:\\Clockwork.exe", "C:\\Windows\\explorer.exe"));
    [Theory]
    [InlineData(5, "csrss", true)]
    [InlineData(5, "wininit", true)]
    [InlineData(5, "logonui", true)]
    [InlineData(5, "smss", true)]
    [InlineData(5, "services", true)]
    [InlineData(5, "conhost", true)]
    [InlineData(5, "winlogon", true)]
    [InlineData(5, "explorer", true)]
    [InlineData(5, "CSRSS", true)]
    [InlineData(5, "ordinary-owned", false)]
    [InlineData(87, "csrss", false)]
    [InlineData(6, "csrss", false)]
    public void Query_access_denial_of_documented_critical_names_remains_a_protection_refusal(int code, string name, bool protectedError)
    {
        var cause = new System.ComponentModel.Win32Exception(code); var error = ActionScriptKillNative.DiscoveryError(code, name, cause);
        if (protectedError) { Assert.Equal("INVALID_ARGUMENT", Assert.IsType<ActionScriptProcessException>(error).Code); Assert.Same(cause, error.InnerException); }
        else Assert.Same(cause, error);
    }
    [Fact]
    public void An_unreadable_same_executable_name_also_refuses_a_possible_helper()
        => Assert.Equal("INVALID_ARGUMENT", Assert.IsType<ActionScriptProcessException>(ActionScriptKillNative.DiscoveryError(5, Path.GetFileNameWithoutExtension(Environment.ProcessPath)!)).Code);
    [Fact]
    public void A_real_own_process_lease_is_protected_and_disposal_closes_its_admission()
    {
        var source = ActionScriptKillNative.CreateForTests(() => false, (_, _) => [Process.GetCurrentProcess()]);
        var target = Assert.Single(source.Find(Environment.ProcessId, null)); Assert.True(target.IsProtected); Assert.False(target.HasExited);
        source.Dispose(); Assert.Throws<ObjectDisposedException>(() => target.HasExited); Assert.Throws<ObjectDisposedException>(() => target.Terminate()); Assert.Throws<ObjectDisposedException>(() => source.Find(Environment.ProcessId, null));
    }
    [Fact]
    public void The_reserved_system_pid_is_rejected_before_native_discovery_or_effects()
    {
        using var source = ActionScriptKillNative.CreateForTests(() => false, (_, _) => throw new Exception("must not enumerate"));
        var error = Assert.Throws<ActionScriptProcessException>(() => source.Find(4, null)); Assert.Equal("INVALID_ARGUMENT", error.Code);
    }
    [Theory] [InlineData(false)] [InlineData(true)]
    public void A_real_script_kills_only_its_owned_parent_and_leaves_the_child_running(bool byName)
    {
        string directory = Path.Combine(Path.GetTempPath(), "cw-process-kill-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(directory);
        string marker = Path.Combine(directory, "owned-child.txt"); Process? parent = null, child = null; bool childVerified = false;
        try
        {
            var info = new ProcessStartInfo(PowerShell) { UseShellExecute = false, CreateNoWindow = true, WindowStyle = ProcessWindowStyle.Hidden };
            foreach (string argument in new[] { "-NoLogo", "-NoProfile", "-NonInteractive", "-Command",
                "$s=[Diagnostics.ProcessStartInfo]::new('" + PowerShell.Replace("'", "''") + "');$s.UseShellExecute=$false;$s.CreateNoWindow=$true;$s.WindowStyle='Hidden';$s.Arguments='-NoLogo -NoProfile -NonInteractive -Command \"Start-Sleep -Seconds 30\"';$p=[Diagnostics.Process]::Start($s);$marker='" + marker.Replace("'", "''") + "';[IO.File]::WriteAllText($marker+'.tmp',($p.Id.ToString()+'|'+$p.StartTime.ToUniversalTime().Ticks.ToString()));[IO.File]::Move($marker+'.tmp',$marker);Start-Sleep -Seconds 30" }) info.ArgumentList.Add(argument);
            parent = Process.Start(info)!; _ = parent.SafeHandle; var watch = Stopwatch.StartNew();
            while (!File.Exists(marker) && !parent.HasExited && watch.ElapsedMilliseconds < 10000) Thread.Sleep(20);
            Assert.True(File.Exists(marker), "The owned parent did not report its child."); string[] identity = File.ReadAllText(marker).Split('|');
            child = Process.GetProcessById(int.Parse(identity[0])); _ = child.SafeHandle; Assert.Equal(long.Parse(identity[1]), child.StartTime.ToUniversalTime().Ticks); childVerified = true;
            int pid = parent.Id; string name = parent.ProcessName; int finds = 0;
            string source = byName ? "int Main()=>qk.Process.Kill(" + System.Text.Json.JsonSerializer.Serialize(name) + ");" : "int Main()=>qk.Process.Kill(" + pid + ");";
            var result = new ActionRuntime().Run(new() { Id = "owned-native-kill", Name = "owned native kill", Content = new ScriptOperation { Source = source } },
                new() { OpenUrl = _ => { }, CreateScriptProcessKiller = cancelled => ActionScriptKillNative.CreateForTests(cancelled, (selected, selectedName) => {
                    finds++; Assert.Equal(byName ? null : (int?)pid, selected); Assert.Equal(byName ? name : null, selectedName); return [Process.GetProcessById(pid)]; }) });
            Assert.True(result.Completed, result.Failure?.Error); Assert.Equal(1, result.ReturnValue); Assert.Equal(1, finds); Assert.True(parent.WaitForExit(5000)); Assert.False(child.HasExited);
        }
        finally
        {
            if (child != null) { if (childVerified && !child.HasExited) { child.Kill(true); child.WaitForExit(5000); } child.Dispose(); }
            if (parent != null) { if (!parent.HasExited) { parent.Kill(true); parent.WaitForExit(5000); } parent.Dispose(); }
            if (File.Exists(marker)) File.Delete(marker); if (File.Exists(marker + ".tmp")) File.Delete(marker + ".tmp"); Directory.Delete(directory);
        }
    }
    [Fact]
    public void Cancellation_during_native_discovery_never_submits_a_termination()
    {
        bool stop = false; var result = new ActionRuntime().Run(new() { Id = "cancel-native-kill", Name = "cancel native kill", Content = new ScriptOperation { Source = "int Main()=>qk.Process.Kill(42);" } },
            new() { OpenUrl = _ => { }, IsCancelled = () => stop, CreateScriptProcessKiller = cancelled => ActionScriptKillNative.CreateForTests(cancelled, (_, _) => { stop = true; return [Process.GetCurrentProcess()]; }) });
        Assert.True(result.Cancelled); Assert.False(result.Completed);
    }
}
