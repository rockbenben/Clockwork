using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Security;
using System.Text;
using Clockwork.Core;
using Clockwork.I18n;
using Clockwork.Native;

namespace Clockwork.Engine;

internal interface IActionRunProcess : IDisposable
{
    int Id { get; }
    bool HasExited { get; }
    int ExitCode { get; }
    bool WaitInputIdle(int milliseconds);
    ActionProcessMainWindow MainWindow();
    TextReader? Stdout { get; }
    TextReader? Stderr { get; }
}

internal sealed class ActionProcessRunner(string executable, Func<ProcessStartInfo, IActionRunProcess?> start,
    Func<string, string?>? search = null, Func<ActionRunProcessRequest, Func<bool>, IActionRunProcess?>? reuse = null, Action<string>? warn = null,
    Func<ProcessStartInfo, IReadOnlyDictionary<string, string>, IActionRunProcess?>? startOrdinary = null)
{
    internal const int OutputLimit = 2_097_152;
    private static bool Exists(string path)
    {
        try { File.GetAttributes(path); return true; }
        catch (FileNotFoundException) { return false; }
        catch (DirectoryNotFoundException) { return false; }
    }
    private readonly string _self = System.IO.Path.GetFullPath(executable);
    private readonly string _base = System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(executable))!;
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern uint SearchPath(string? path, string file, string? extension, int capacity, StringBuilder buffer, nint part);
    [DllImport("kernel32.dll")] private static extern uint GetOEMCP();
    private static string? Search(string target)
    {
        var text = new StringBuilder(32768); uint length = SearchPath(null, target, System.IO.Path.HasExtension(target) ? null : ".exe", text.Capacity, text, 0);
        return length is > 0 and < 32768 ? text.ToString() : null;
    }
    internal static Func<ActionRunProcessRequest, Func<bool>, Task<ActionModuleResult>> Create(Action<string>? warn = null)
    {
        if (Win32.InTestHost) throw new InvalidOperationException("native process execution requires an explicit test replacement");
        return new ActionProcessRunner(System.Environment.ProcessPath!, StartNative, Search, Reuse, warn, StartOrdinary).Run;
    }
    internal static IActionRunProcess? StartNative(ProcessStartInfo info)
    {
        var process = Process.Start(info); if (process == null) return null;
        try { return new NativeProcess(process, info.RedirectStandardOutput); } catch { process.Dispose(); throw; }
    }
    private static IActionRunProcess? StartOrdinary(ProcessStartInfo info, IReadOnlyDictionary<string, string> environment)
    {
        if (info.UseShellExecute)
        {
            if (ActionScriptProcessTokens.CurrentIsOrdinary()) return StartNative(info);
            ActionScriptShellOpen.Open(info);
            return null;
        }
        using var token = ActionScriptProcessTokens.Select();
        return token == null ? StartNative(info) : ActionScriptTokenLaunch.StartRaw(info, token, environment);
    }
    internal ProcessStartInfo Prepare(ActionRunProcessRequest request)
    {
        ActionRun.Validate(request);
        var environment = ActionRun.EnvironmentVariables(request.Environment);
        string target = LaunchTarget.NormalizeTarget(request.Path);
        string Resolve(string path) => System.IO.Path.IsPathFullyQualified(path) ? System.IO.Path.GetFullPath(path) : System.IO.Path.GetFullPath(path, _base);
        bool uri = Uri.TryCreate(target, UriKind.Absolute, out var address) && !address.IsFile;
        if (address?.IsFile == true && target.StartsWith("file:", StringComparison.OrdinalIgnoreCase)) target = address.LocalPath;
        if (target.Contains('"') || target.Length == 0) throw ActionModules.Invalid("path");
        bool named = !uri && !System.IO.Path.IsPathRooted(target) && target.IndexOfAny(['\\', '/']) < 0;
        if (!uri) {
            string candidate = Resolve(target);
            if (Exists(candidate)) target = candidate;
            else if (named && (search?.Invoke(target) is { } found)) target = Resolve(found);
            else if (!named) target = candidate;
        }
        if (!uri && !Exists(target) && (!named || request.AlternativePath.Length > 0)) {
            ActionRun.Text(request.AlternativePath, "alternativePath", true);
            foreach (string line in request.AlternativePath.Split('\n', StringSplitOptions.RemoveEmptyEntries)) {
                string path = LaunchTarget.NormalizeTarget(line); if (!System.IO.Path.IsPathFullyQualified(path)) throw ActionModules.Invalid("alternativePath");
                if (Exists(path)) { target = Resolve(path); break; }
            }
        }
        bool inheritToken = request.RunAs && !request.Interactive && request.UseStartupToken;
        bool ordinaryStartup = !request.RunAs && !request.Interactive && request.UseStartupToken;
        string arguments = request.Arguments;
        string workingDirectory = request.WorkingDirectory;
        if ((inheritToken || ordinaryStartup) && !uri && target.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase) &&
            ReadExecutableShortcut(target) is { } shortcut) {
            target = shortcut.Target;
            if (shortcut.Arguments.Length != 0)
                arguments = arguments.Length == 0 ? shortcut.Arguments : shortcut.Arguments + " " + arguments;
            if (workingDirectory == "1" && shortcut.Directory.Length != 0)
                workingDirectory = shortcut.Directory;
        }
        if (LaunchTarget.IsSelfTarget(target, [_self]) || named && (target.Equals(System.IO.Path.GetFileName(_self), StringComparison.OrdinalIgnoreCase) || target.Equals(System.IO.Path.GetFileNameWithoutExtension(_self), StringComparison.OrdinalIgnoreCase)))
            throw new InvalidOperationException(Strings.Lf("Warn_SelfSkip", target));
        // Direct creation keeps the current process token and avoids Shell elevation for executables.
        bool credentials = request.Username.Length > 0;
        bool direct = request.Capture || credentials || environment.Count > 0 ||
            (inheritToken || ordinaryStartup) && !uri && target.EndsWith(".exe", StringComparison.OrdinalIgnoreCase);
        if (credentials && (inheritToken || ordinaryStartup || request.ActivateIfRunning) ||
            request.RunAs && !request.Capture && (credentials || !inheritToken && environment.Count > 0))
            throw new NotSupportedException(Strings.Get("Flow_RunOptionsUnavailable"));
        if (request.RunAs && !request.Capture && !request.Interactive && !inheritToken)
            throw new InvalidOperationException(Strings.Get("Flow_RunOptionsUnavailable"));
        if ((request.ActivateIfRunning || request.ActivateHotkey.Length > 0) && (!System.IO.Path.IsPathFullyQualified(target) || !target.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))) throw ActionModules.Invalid("activateWindowIfRunning");
        string directory = LaunchTarget.NormalizeTarget(workingDirectory);
        if (directory is "" or "0") directory = "";
        else if (directory == "1") directory = uri ? "" : System.IO.Path.IsPathFullyQualified(target) ? Directory.Exists(target) ? target : System.IO.Path.GetDirectoryName(target)! : throw ActionModules.Invalid("setWorkingDir");
        else { directory = Resolve(directory); if (!Directory.Exists(directory)) throw new DirectoryNotFoundException(directory); }
        var info = new ProcessStartInfo(target) { UseShellExecute = !direct, Arguments = arguments, WorkingDirectory = directory,
            WindowStyle = request.WindowStyle switch { "1" => ProcessWindowStyle.Hidden, "2" => ProcessWindowStyle.Minimized, "3" => ProcessWindowStyle.Maximized, _ => ProcessWindowStyle.Normal },
            CreateNoWindow = direct && request.WindowStyle == "1", RedirectStandardOutput = request.Capture, RedirectStandardError = request.Capture };
        if (request.Capture) {
            Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
            var encoding = request.OutputEncoding == "utf8" ? new UTF8Encoding(false) : Encoding.GetEncoding(checked((int)GetOEMCP()));
            info.StandardOutputEncoding = info.StandardErrorEncoding = encoding;
        }
        if (request.RunAs && !request.Capture && request.Interactive) info.Verb = "runas";
        foreach (var pair in environment) info.Environment[pair.Key] = pair.Value;
        if (credentials) {
            string user = request.Username, domain = ""; int slash = user.IndexOf('\\');
            if (slash >= 0) { domain = user[..slash]; user = user[(slash + 1)..]; if (domain.Length == 0 || user.Length == 0 || user.Contains('\\')) throw ActionModules.Invalid("username"); }
            info.UserName = user; info.Domain = user.Contains('@') ? null : domain;
            var password = new SecureString();
            try { foreach (char character in request.Password) password.AppendChar(character); password.MakeReadOnly(); info.Password = password; }
            catch { password.Dispose(); throw; }
        }
        return info;
    }

    private static (string Target, string Arguments, string Directory)? ReadExecutableShortcut(string path)
    {
        if (!File.Exists(path)) return null;
        var type = Type.GetTypeFromProgID("WScript.Shell");
        if (type == null) return null;
        object? shell = Activator.CreateInstance(type);
        if (shell == null) return null;
        object? link = null;
        try {
            link = ((dynamic)shell).CreateShortcut(path);
            if (link == null) return null;
            dynamic shortcut = link;
            string target = LaunchTarget.NormalizeTarget((string)shortcut.TargetPath);
            if (!System.IO.Path.IsPathFullyQualified(target) || !target.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) return null;
            if (!File.Exists(target)) throw new FileNotFoundException(Strings.Get("Input_Invalid"), target);
            return (target, (string)shortcut.Arguments, (string)shortcut.WorkingDirectory);
        }
        finally {
            if (link != null) Marshal.ReleaseComObject(link);
            Marshal.ReleaseComObject(shell);
        }
    }
    internal async Task<ActionModuleResult> Run(ActionRunProcessRequest request, Func<bool> cancelled)
    {
        var outputs = new Dictionary<string, object> { ["isSuccess"] = false }; Exception? failure = null;
        ProcessStartInfo? info = null; IActionRunProcess? process = null; using var reads = new CancellationTokenSource(); Task<string>? stdout = null, stderr = null;
        void Check() { if (cancelled()) throw new OperationCanceledException(); }
        try {
            Check(); info = Prepare(request); Check();
            if (request.RunAs && request.Capture) { warn?.Invoke(Strings.Get("Flow_RunCaptureElevation")); Check(); }
            if (request.ActivateIfRunning || request.ActivateHotkey.Length > 0) {
                process = reuse?.Invoke(request with { Path = info.FileName }, cancelled) ?? (reuse == null ? throw new NotSupportedException(Strings.Get("Flow_RunOptionsUnavailable")) : null); Check();
            }
            // Ordinary startup must never fall back to the elevated launcher, even for shell associations.
            process ??= !request.RunAs && !request.Interactive && request.UseStartupToken
                ? (startOrdinary ?? throw new InvalidOperationException(Strings.Get("Script_ProcessNormal")))(info, ActionRun.EnvironmentVariables(request.Environment))
                : start(info);
            Check();
            if (process == null) { if (request.AwaitExit || request.WaitInputIdle || request.Outputs.Any(key => key != "isSuccess")) throw new InvalidOperationException(Strings.Get("Flow_RunNoProcess")); }
            else {
                outputs["pid"] = (long)process.Id;
                if (request.Capture) {
                    stdout = Drain(process.Stdout ?? throw new InvalidOperationException(Strings.Get("Flow_RunNoProcess")), request.Outputs.Contains("stdout") || request.Outputs.Contains("stdoutOnly"), reads.Token);
                    stderr = Drain(process.Stderr ?? throw new InvalidOperationException(Strings.Get("Flow_RunNoProcess")), request.Outputs.Contains("stdout") || request.Outputs.Contains("stderr"), reads.Token);
                }
                void CheckReads() { Check(); if (stdout?.IsFaulted == true) stdout.GetAwaiter().GetResult(); if (stderr?.IsFaulted == true) stderr.GetAwaiter().GetResult(); }
                if (request.WaitInputIdle) { while (true) { CheckReads(); if (process.WaitInputIdle(25)) break; await Task.Delay(10).ConfigureAwait(false); } }
                if (request.AwaitExit) { while (!process.HasExited) { CheckReads(); await Task.Delay(25).ConfigureAwait(false); } CheckReads(); outputs["exitCode"] = (long)process.ExitCode; }
                if (stdout != null && stderr != null) {
                    var complete = Task.WhenAll(stdout, stderr);
                    while (!complete.IsCompleted) { CheckReads(); await Task.Delay(25).ConfigureAwait(false); }
                    await complete.ConfigureAwait(false); Check();
                    outputs["stdout"] = stdout.Result.Length == 0 ? stderr.Result : stdout.Result; outputs["stdoutOnly"] = stdout.Result; outputs["stderr"] = stderr.Result;
                }
                if (request.Outputs.Contains("mainWinHandle") || request.Outputs.Contains("mainWinTitle")) { var window = process.MainWindow(); Check(); outputs["mainWinHandle"] = window.Handle; outputs["mainWinTitle"] = window.Title; }
            }
            Check();
        } catch (Exception error) { failure = error; }
        finally {
            try { reads.Cancel(); } catch (Exception error) { failure = error; }
            try { process?.Dispose(); } catch (Exception error) { failure = error; }
            info?.Password?.Dispose();
            foreach (var task in new[] { stdout, stderr }) if (task != null) { try { await task.ConfigureAwait(false); } catch (Exception) { } }
        }
        Check(); if (failure != null) return new(false, outputs, failure.Message);
        outputs["isSuccess"] = true; return new(true, outputs);
    }
    private static async Task<string> Drain(TextReader reader, bool retain, CancellationToken cancelled)
    {
        var text = new StringBuilder(); var buffer = new char[4096]; int count;
        while ((count = await reader.ReadAsync(buffer.AsMemory(), cancelled).ConfigureAwait(false)) != 0) {
            if (!retain) continue; if (text.Length > OutputLimit - count) throw new InvalidOperationException(Strings.Get("Flow_RunOutputLimit")); text.Append(buffer, 0, count);
        }
        return text.ToString();
    }
    private static IActionRunProcess? Reuse(ActionRunProcessRequest request, Func<bool> cancelled)
    {
        using var source = ActionProcessNative.Create(cancelled); string name = ActionProcessInformation.Name(request.Path);
        var matches = new List<(int Id, DateTime Started, ActionProcessMainWindow Window)>();
        foreach (int id in source.Find(new(name))) {
            if (cancelled()) throw new OperationCanceledException(); using var lease = source.Open(id, name);
            if (lease.ReadPath().Equals(request.Path, StringComparison.OrdinalIgnoreCase)) matches.Add((id, lease.ReadStartTime(), lease.ReadMainWindow()));
        }
        if (matches.Count == 0) return null;
        if (matches.Count != 1) throw new InvalidOperationException(Strings.Get("Flow_RunAmbiguous"));
        if (request.Capture || request.Username.Length > 0) throw new NotSupportedException(Strings.Get("Flow_RunOptionsUnavailable"));
        var match = matches[0]; var process = Process.GetProcessById(match.Id);
        try {
            _ = process.SafeHandle;
            if (process.StartTime != match.Started || process.HasExited) throw new InvalidOperationException(Strings.Get("Flow_ProcessUnavailable"));
            if (request.ActivateHotkey.Length > 0) {
                ActionSendKeysNative.Send(request.ActivateHotkey, cancelled);
                var watch = Stopwatch.StartNew(); while (Win32.WindowPid(Win32.GetForegroundWindow()) != match.Id && watch.ElapsedMilliseconds < 500) { if (cancelled()) throw new OperationCanceledException(); Thread.Sleep(10); }
                if (Win32.WindowPid(Win32.GetForegroundWindow()) != match.Id) throw new InvalidOperationException(Strings.Get("Flow_OpFailed"));
            } else {
                if (match.Window.Handle == 0 || Win32.WindowPid((nint)match.Window.Handle) != match.Id) throw new InvalidOperationException(Strings.Get("Flow_OpFailed"));
                var result = ActionWindowOperations.Execute(new("SET_FOREGROUND", match.Window.Handle), WindowOperationsNative.Create, cancelled);
                if (!result.Success) throw new InvalidOperationException(result.Error);
            }
            if (cancelled()) throw new OperationCanceledException(); return new NativeProcess(process, false);
        } catch { process.Dispose(); throw; }
    }
    internal sealed class NativeProcess : IActionRunProcess
    {
        private readonly Process _process; public int Id { get; }
        public NativeProcess(Process process, bool capture) { _process = process; Id = process.Id; if (capture) { Stdout = process.StandardOutput; Stderr = process.StandardError; } }
        public bool HasExited => _process.HasExited;
        public int ExitCode => _process.ExitCode;
        public bool WaitInputIdle(int milliseconds) => _process.WaitForInputIdle(milliseconds);
        public TextReader? Stdout { get; } public TextReader? Stderr { get; }
        public ActionProcessMainWindow MainWindow()
        {
            if (_process.HasExited) return new(0, ""); _process.Refresh(); nint handle = _process.MainWindowHandle;
            if (handle == 0 || _process.HasExited) return new(0, "");
            if (Win32.WindowPid(handle) != Id) throw new InvalidOperationException(Strings.Get("Flow_ProcessUnavailable"));
            string title = new WindowWaitNative().ReadCaption(handle.ToInt64(), (uint)Id);
            if (_process.HasExited) return new(0, "");
            if (Win32.WindowPid(handle) != Id) throw new InvalidOperationException(Strings.Get("Flow_ProcessUnavailable")); return new(handle.ToInt64(), title);
        }
        public void Dispose()
        {
            try { Stdout?.Dispose(); } finally { try { Stderr?.Dispose(); } finally { _process.Dispose(); } }
        }
    }
}
