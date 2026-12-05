using System.Diagnostics;
using System.IO;
using Clockwork.Core;
using Clockwork.Engine;

namespace Clockwork.Tests.Engine;

public class ActionProcessRunnerTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "cw-process-runner-" + Guid.NewGuid().ToString("N"));
    internal sealed class Child : IActionRunProcess
    {
        public int Id => 777;
        public bool Exited = true;
        public bool HasExited { get { ExitReads++; return Exited; } }
        public int ExitCode => 7;
        public int ExitReads, IdleReads, WindowReads, Disposals;
        public Exception? DisposeError;
        public TextReader? Stdout { get; set; } = new StringReader("out"); public TextReader? Stderr { get; set; } = new StringReader("err");
        public bool WaitInputIdle(int milliseconds) { IdleReads++; return IdleReads >= 2; }
        public ActionProcessMainWindow MainWindow() { WindowReads++; return new(123, "owned"); }
        public void Dispose() { Disposals++; Stdout?.Dispose(); Stderr?.Dispose(); if (DisposeError != null) throw DisposeError; }
    }
    internal sealed class PendingReader : TextReader
    {
        public readonly TaskCompletionSource Started = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public override async ValueTask<int> ReadAsync(Memory<char> buffer, CancellationToken cancellationToken = default) { Started.TrySetResult(); await Task.Delay(Timeout.Infinite, cancellationToken); return 0; }
    }
    public ActionProcessRunnerTests() { Directory.CreateDirectory(_directory); File.WriteAllText(Path.Combine(_directory, "tool.exe"), "fixture"); Directory.CreateDirectory(Path.Combine(_directory, "work")); }
    private string Tool => Path.Combine(_directory, "tool.exe");
    private ActionProcessRunner Runner(Func<ProcessStartInfo, IActionRunProcess?>? start = null, Func<string, string?>? search = null, Func<ActionRunProcessRequest, Func<bool>, IActionRunProcess?>? reuse = null, Action<string>? warn = null,
        Func<ProcessStartInfo, IReadOnlyDictionary<string, string>, IActionRunProcess?>? startOrdinary = null)
        => new(Path.Combine(_directory, "Clockwork.exe"), start ?? (_ => throw new InvalidOperationException("unexpected start")), search, reuse, warn, startOrdinary);
    private ActionRunProcessRequest Request(params string[] outputs) => new(Tool) { Outputs = outputs.ToHashSet(StringComparer.Ordinal) };
    [Fact]
    public void Prepare_preserves_raw_arguments_resolves_the_target_and_honors_working_directory_modes()
    {
        var runner = Runner(search: name => name == "named" ? Tool : null);
        var info = runner.Prepare(new("named", "\"a b\" %CW_LITERAL%")); Assert.Equal(Tool, info.FileName); Assert.Equal(_directory, info.WorkingDirectory); Assert.Equal("\"a b\" %CW_LITERAL%", info.Arguments); Assert.True(info.UseShellExecute);
        Assert.Equal("", runner.Prepare(new(Tool, WorkingDirectory: "0")).WorkingDirectory); Assert.Equal(Path.Combine(_directory, "work"), runner.Prepare(new(Tool, WorkingDirectory: "work")).WorkingDirectory);
        Assert.Throws<InvalidDataException>(() => runner.Prepare(new("unresolved"))); Assert.Throws<DirectoryNotFoundException>(() => runner.Prepare(new(Tool, WorkingDirectory: "missing")));
    }
    [Fact]
    public void Alternate_paths_are_only_used_for_missing_targets_and_self_launch_is_rejected()
    {
        Assert.Equal(Tool, Runner().Prepare(new(Path.Combine(_directory, "missing.exe"), AlternativePath: Path.Combine(_directory, "absent.exe") + "\n" + Tool)).FileName);
        Assert.Throws<InvalidDataException>(() => Runner().Prepare(new(Path.Combine(_directory, "missing.exe"), AlternativePath: "relative.exe")));
        Assert.Throws<InvalidOperationException>(() => Runner().Prepare(new(Path.Combine(_directory, "Clockwork.exe"))));
        Assert.Throws<InvalidOperationException>(() => Runner().Prepare(new("Clockwork")));
    }
    [Theory] [InlineData("0", ProcessWindowStyle.Normal)] [InlineData("1", ProcessWindowStyle.Hidden)] [InlineData("2", ProcessWindowStyle.Minimized)] [InlineData("3", ProcessWindowStyle.Maximized)]
    public void All_window_styles_map_to_the_exact_process_option(string style, ProcessWindowStyle expected)
        => Assert.Equal(expected, Runner().Prepare(Request() with { WindowStyle = style }).WindowStyle);
    [Fact]
    public void Shell_uris_files_and_direct_execution_options_are_kept_distinct()
    {
        var uri = Runner().Prepare(new("ms-settings:")); Assert.True(uri.UseShellExecute); Assert.Equal("", uri.WorkingDirectory);
        var file = Runner().Prepare(new(new Uri(Tool).AbsoluteUri)); Assert.Equal(Tool, file.FileName);
        string? previous = System.Environment.GetEnvironmentVariable("CW_RUN_ONLY");
        var direct = Runner().Prepare(Request("stdoutOnly") with { WindowStyle = "1", OutputEncoding = "utf8", Environment = "CW_RUN_ONLY=a=b\nEMPTY=" });
        Assert.False(direct.UseShellExecute); Assert.True(direct.CreateNoWindow); Assert.True(direct.RedirectStandardOutput); Assert.True(direct.RedirectStandardError);
        Assert.Equal("utf-8", direct.StandardOutputEncoding!.WebName); Assert.Equal("a=b", direct.Environment["CW_RUN_ONLY"]); Assert.Equal("", direct.Environment["EMPTY"]); Assert.Equal(previous, System.Environment.GetEnvironmentVariable("CW_RUN_ONLY"));
    }
    [Fact]
    public void Credentials_are_prepared_without_shell_with_a_readonly_secure_password()
    {
        var info = Runner().Prepare(Request() with { Username = "DOMAIN\\user", Password = "pw" });
        try { Assert.False(info.UseShellExecute); Assert.Equal("DOMAIN", info.Domain); Assert.Equal("user", info.UserName); Assert.Equal(2, info.Password!.Length); Assert.True(info.Password.IsReadOnly()); } finally { info.Password?.Dispose(); }
        info = Runner().Prepare(Request() with { Username = "user@example.com" }); try { Assert.Equal("", info.Domain); Assert.Equal("user@example.com", info.UserName); } finally { info.Password?.Dispose(); }
    }
    [Theory] [InlineData("env")] [InlineData("credentials")] [InlineData("unattended")]
    public void Unsupported_elevation_combinations_fail_before_start(string mode)
    {
        var request = Request() with { RunAs = true, Environment = mode == "env" ? "CW_RUN_TEST=x" : "", Username = mode == "credentials" ? "user" : "", Interactive = mode != "unattended" };
        Assert.ThrowsAny<Exception>(() => Runner().Prepare(request));
    }
    [Fact]
    public void Startup_elevation_creates_executables_under_the_current_token_and_manual_launch_requests_UAC()
    {
        var request = Request() with { RunAs = true, UseStartupToken = true, Interactive = false };
        var startup = Runner().Prepare(request);
        Assert.False(startup.UseShellExecute);
        Assert.Empty(startup.Verb);
        Assert.True(request.RunAs);
        var manual = Runner().Prepare(request with { Interactive = true, UseStartupToken = false });
        Assert.True(manual.UseShellExecute);
        Assert.Equal("runas", manual.Verb);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Startup_resolves_executable_shortcuts_without_losing_their_arguments(bool runAs)
    {
        string path = Path.Combine(_directory, "app.lnk");
        string directory = Path.Combine(_directory, "work");
        dynamic shell = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell")!)!;
        dynamic shortcut = shell.CreateShortcut(path);
        try {
            shortcut.TargetPath = Tool;
            shortcut.Arguments = "\"shortcut arg\"";
            shortcut.WorkingDirectory = directory;
            shortcut.Save();
        }
        finally {
            System.Runtime.InteropServices.Marshal.ReleaseComObject((object)shortcut);
            System.Runtime.InteropServices.Marshal.ReleaseComObject((object)shell);
        }

        var request = new ActionRunProcessRequest(path, "--action", RunAs: runAs) { Interactive = false, UseStartupToken = true };
        var info = Runner().Prepare(request);
        Assert.Equal(Tool, info.FileName);
        Assert.Equal("\"shortcut arg\" --action", info.Arguments);
        Assert.Equal(directory, info.WorkingDirectory);
        Assert.False(info.UseShellExecute);
        Assert.Empty(info.Verb);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Startup_only_inherits_elevation_for_the_admin_option(bool runAs)
    {
        int current = 0, ordinary = 0;
        var child = new Child();
        var request = Request() with { RunAs = runAs, Interactive = false, UseStartupToken = true, Environment = "CW_LOCAL=override" };
        var result = await Runner(_ => { current++; return child; }, startOrdinary: (info, environment) => {
            ordinary++;
            Assert.False(info.UseShellExecute);
            Assert.Empty(info.Verb);
            Assert.Equal("override", environment["CW_LOCAL"]);
            return child;
        }).Run(request, () => false);
        Assert.True(result.Success, result.Error);
        Assert.Equal(runAs ? 1 : 0, current);
        Assert.Equal(runAs ? 0 : 1, ordinary);
    }

    [Fact]
    public async Task Unavailable_ordinary_startup_token_does_not_retry_with_the_current_token()
    {
        var request = Request() with { Interactive = false, UseStartupToken = true };
        var result = await Runner(_ => throw new InvalidOperationException("unexpected current token"),
            startOrdinary: (_, _) => throw new InvalidOperationException("ordinary token unavailable")).Run(request, () => false);
        Assert.False(result.Success);
        Assert.Equal("ordinary token unavailable", result.Error);
    }
    [Fact]
    public async Task Secure_password_lifetime_ends_after_the_start_callback()
    {
        System.Security.SecureString? password = null;
        var result = await Runner(info => { password = info.Password; Assert.NotNull(password); Assert.Equal(2, password.Length); return new Child(); }).Run(Request() with { Username = "user", Password = "pw" }, () => false);
        Assert.True(result.Success, result.Error); Assert.NotNull(password); Assert.Throws<ObjectDisposedException>(() => password.Length);
    }
    [Fact]
    public async Task Capture_warns_once_ignores_extra_elevation_and_reports_nonzero_exit_as_successful_start()
    {
        var child = new Child(); var warnings = new List<string>(); ProcessStartInfo? captured = null;
        var result = await Runner(info => { captured = info; return child; }, warn: warnings.Add).Run(Request("stdoutOnly", "exitCode") with { RunAs = true }, () => false);
        Assert.True(result.Success, result.Error); Assert.Single(warnings); Assert.NotNull(captured); Assert.False(captured.UseShellExecute); Assert.Equal("", captured.Verb);
        Assert.Equal(7L, result.Outputs["exitCode"]); Assert.Equal("out", result.Outputs["stdoutOnly"]); Assert.Equal(1, child.Disposals);
    }
    [Theory] [InlineData("", "error", "error")] [InlineData("answer", "error", "answer")]
    public async Task Combined_console_output_falls_back_only_when_stdout_is_empty(string stdout, string stderr, string combined)
    {
        var child = new Child { Stdout = new StringReader(stdout), Stderr = new StringReader(stderr) }; var result = await Runner(_ => child).Run(Request("stdout", "stdoutOnly", "stderr"), () => false);
        Assert.True(result.Success, result.Error); Assert.Equal(combined, result.Outputs["stdout"]); Assert.Equal(stdout, result.Outputs["stdoutOnly"]); Assert.Equal(stderr, result.Outputs["stderr"]);
    }
    [Fact]
    public async Task No_wait_does_not_probe_exit_or_windows_but_an_exit_output_waits_until_the_process_finishes()
    {
        var child = new Child { Exited = false }; var result = await Runner(_ => child).Run(Request("pid"), () => false);
        Assert.True(result.Success); Assert.Equal(0, child.ExitReads); Assert.Equal(0, child.WindowReads); Assert.Equal(1, child.Disposals);
        child = new() { Exited = false }; var pending = Runner(_ => child).Run(Request("exitCode"), () => false); Assert.False(pending.IsCompleted); child.Exited = true;
        result = await pending; Assert.True(result.Success); Assert.Equal(7L, result.Outputs["exitCode"]);
    }
    [Fact]
    public async Task Input_idle_and_window_receipts_are_only_requested_when_needed()
    {
        var child = new Child(); var result = await Runner(_ => child).Run(Request("mainWinTitle", "mainWinHandle") with { WaitInputIdle = true }, () => false);
        Assert.True(result.Success, result.Error); Assert.Equal(2, child.IdleReads); Assert.Equal(1, child.WindowReads); Assert.Equal("owned", result.Outputs["mainWinTitle"]); Assert.Equal(123L, result.Outputs["mainWinHandle"]);
    }
    [Theory] [InlineData(false)] [InlineData(true)]
    public async Task A_shell_without_a_process_can_only_complete_when_no_process_receipts_or_waits_are_requested(bool wait)
    {
        var result = await Runner(_ => null).Run(Request() with { WaitExit = wait }, () => false); Assert.Equal(!wait, result.Success); Assert.False(result.Outputs.ContainsKey("pid"));
    }
    [Fact]
    public async Task Retained_output_has_a_limit_while_unbound_streams_are_drained_without_retaining_them()
    {
        var child = new Child { Stdout = new StringReader(new string('x', ActionProcessRunner.OutputLimit + 1)) };
        var result = await Runner(_ => child).Run(Request("stdoutOnly"), () => false); Assert.False(result.Success); Assert.Equal(1, child.Disposals);
        child = new() { Stdout = new StringReader(new string('x', ActionProcessRunner.OutputLimit + 1)) }; result = await Runner(_ => child).Run(Request("stderr"), () => false); Assert.True(result.Success, result.Error); Assert.Equal("err", result.Outputs["stderr"]);
    }
    [Fact]
    public async Task Cancellation_of_a_pending_capture_finishes_both_readers_and_releases_the_process()
    {
        var output = new PendingReader(); var error = new PendingReader(); var child = new Child { Exited = false, Stdout = output, Stderr = error }; using var cancel = new CancellationTokenSource();
        var pending = Runner(_ => child).Run(Request("stdoutOnly"), () => cancel.IsCancellationRequested); await Task.WhenAll(output.Started.Task, error.Started.Task); cancel.Cancel();
        await Assert.ThrowsAsync<OperationCanceledException>(() => pending); Assert.Equal(1, child.Disposals);
    }
    [Fact]
    public async Task Reusing_an_existing_process_does_not_start_another_and_still_uses_common_wait_and_output_rules()
    {
        var child = new Child(); int calls = 0;
        var result = await Runner(reuse: (request, _) => { calls++; Assert.Equal(Tool, request.Path); return child; }).Run(Request("exitCode") with { ActivateIfRunning = true }, () => false);
        Assert.True(result.Success, result.Error); Assert.Equal(1, calls); Assert.Equal(7L, result.Outputs["exitCode"]); Assert.Equal(1, child.Disposals);
    }
    [Fact]
    public async Task Cleanup_errors_are_not_reported_as_success_and_an_unavailable_reuse_host_does_not_launch()
    {
        var child = new Child { DisposeError = new IOException("cleanup failed") }; var result = await Runner(_ => child).Run(Request(), () => false); Assert.False(result.Success); Assert.Contains("cleanup failed", result.Error);
        result = await Runner().Run(Request() with { ActivateIfRunning = true }, () => false); Assert.False(result.Success);
    }
    [Fact]
    public void Production_execution_factory_is_not_available_to_tests() => Assert.Throws<InvalidOperationException>(() => ActionProcessRunner.Create());
    public void Dispose()
    {
        string root = Path.GetFullPath(Path.GetTempPath()), full = Path.GetFullPath(_directory); if (!full.StartsWith(root, StringComparison.OrdinalIgnoreCase) || !Path.GetFileName(full).StartsWith("cw-process-runner-", StringComparison.Ordinal)) throw new InvalidOperationException("unexpected test directory");
        Directory.Delete(full, true);
    }
}
