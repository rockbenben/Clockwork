using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using Clockwork.Engine;
using Microsoft.Win32.SafeHandles;

namespace Clockwork.Native;

internal static class ActionScriptTokenLaunch
{
    [StructLayout(LayoutKind.Sequential)] private struct SecurityAttributes
    { internal uint Size; internal nint Descriptor; [MarshalAs(UnmanagedType.Bool)] internal bool Inherit; }
    [StructLayout(LayoutKind.Sequential)] private struct StartupInfo
    {
        internal uint Size; internal nint Reserved, Desktop, Title;
        internal uint X, Y, Width, Height, Columns, Rows, Fill, Flags;
        internal ushort Show, ReservedBytes; internal nint ReservedData, Input, Output, Error;
    }
    [StructLayout(LayoutKind.Sequential)] private struct StartupInfoEx
    { internal StartupInfo Info; internal nint Attributes; }
    [StructLayout(LayoutKind.Sequential)] private struct ProcessInformation
    { internal nint Process, Thread; internal uint Pid, ThreadId; }
    [DllImport("kernel32.dll", SetLastError = true)] private static extern bool CreatePipe(out SafeFileHandle read, out SafeFileHandle write, ref SecurityAttributes attributes, uint size);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern bool SetHandleInformation(SafeFileHandle handle, uint mask, uint flags);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern SafeFileHandle CreateFileW(string name, uint access, uint share, ref SecurityAttributes attributes, uint disposition, uint flags, nint template);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern bool InitializeProcThreadAttributeList(nint list, int count, uint flags, ref nuint size);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern bool UpdateProcThreadAttribute(nint list, uint flags, nuint attribute, nint value, nuint size, nint previous, nint returned);
    [DllImport("kernel32.dll")] private static extern void DeleteProcThreadAttributeList(nint list);
    [DllImport("userenv.dll", SetLastError = true)] private static extern bool CreateEnvironmentBlock(out nint environment, SafeAccessTokenHandle token, bool inherit);
    [DllImport("userenv.dll")] private static extern bool DestroyEnvironmentBlock(nint environment);
    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern bool CreateProcessAsUserW(SafeAccessTokenHandle token, string? application, StringBuilder command, nint processAttributes, nint threadAttributes, bool inherit, uint flags, nint environment, string? directory, ref StartupInfoEx startup, out ProcessInformation process);
    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern bool CreateProcessWithTokenW(SafeAccessTokenHandle token, uint logonFlags, string? application, StringBuilder command, uint flags, nint environment, string? directory, ref StartupInfo startup, out ProcessInformation process);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern bool CreateProcessW(string? application, StringBuilder command, nint processAttributes, nint threadAttributes, bool inherit, uint flags, nint environment, string? directory, ref StartupInfoEx startup, out ProcessInformation process);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern uint ResumeThread(SafeWaitHandle thread);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern bool TerminateProcess(SafeProcessHandle process, uint exitCode);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern uint WaitForSingleObject(SafeProcessHandle process, uint milliseconds);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern bool GetExitCodeProcess(SafeProcessHandle process, out uint code);
    private static void Require(bool ok) { if (!ok) throw new Win32Exception(Marshal.GetLastWin32Error()); }

    internal static string Quote(string value)
    {
        if (value.IndexOf('\0') >= 0) throw new ArgumentException("An argument contains NUL.");
        if (value.Length > 0 && !value.Any(c => char.IsWhiteSpace(c) || c == '"')) return value;
        var result = new StringBuilder("\""); int slashes = 0;
        foreach (char c in value)
        {
            if (c == '\\') { slashes++; continue; }
            result.Append('\\', c == '"' ? slashes * 2 + 1 : slashes); result.Append(c); slashes = 0;
        }
        return result.Append('\\', slashes * 2).Append('"').ToString();
    }
    internal static string Command(ProcessStartInfo info, bool rawArguments = false)
    {
        if (info.UseShellExecute || (rawArguments ? info.ArgumentList.Count != 0 : info.Arguments.Length != 0)
            || info.FileName.Length == 0 || info.FileName.IndexOf('"') >= 0
            || info.RedirectStandardInput || info.RedirectStandardOutput != info.RedirectStandardError)
            throw new ArgumentException("The process options cannot be used with a desktop token.");
        string command = rawArguments && info.Arguments.Length > 0
            ? Quote(info.FileName) + " " + info.Arguments
            : string.Join(' ', new[] { info.FileName }.Concat(info.ArgumentList).Select(Quote));
        if (command.Contains('\0')) throw new ArgumentException("An argument contains NUL.");
        if (command.Length >= 32767) throw new ArgumentException("The Windows command line exceeds 32766 UTF-16 units.");
        return command;
    }
    internal static IActionScriptChild Start(ProcessStartInfo info, NormalProcessToken token) => StartCore(info, token.Handle);
    internal static IActionRunProcess StartRaw(ProcessStartInfo info, NormalProcessToken token, IReadOnlyDictionary<string, string> environment)
        => StartCore(info, token.Handle, environment);
    // The same native startup and pipe path can be probed without requiring elevation or token privileges.
    internal static IActionScriptChild StartCurrent(ProcessStartInfo info) => StartCore(info, null);
    private static Child StartCore(ProcessStartInfo info, SafeAccessTokenHandle? token, IReadOnlyDictionary<string, string>? overrides = null)
    {
        string commandLine = Command(info, rawArguments: overrides != null);
        var command = new StringBuilder(commandLine); bool capture = info.RedirectStandardOutput;
        SafeFileHandle? outputRead = null, outputWrite = null, errorRead = null, errorWrite = null, input = null;
        SafeProcessHandle? process = null; SafeWaitHandle? thread = null; Child? child = null;
        nint environment = 0, mergedEnvironment = 0, attributes = 0, handles = 0, desktop = 0; bool attributesReady = false, resumed = false;
        try
        {
            var startup = new StartupInfoEx { Info = new() { Size = (uint)Marshal.SizeOf<StartupInfoEx>(), Flags = 1,
                Show = ShowWindow(info.WindowStyle) } };
            desktop = Marshal.StringToHGlobalUni("winsta0\\default"); startup.Info.Desktop = desktop;
            if (capture)
            {
                var security = new SecurityAttributes { Size = (uint)Marshal.SizeOf<SecurityAttributes>(), Inherit = true };
                Require(CreatePipe(out outputRead, out outputWrite, ref security, 0)); Require(SetHandleInformation(outputRead, 1, 0));
                Require(CreatePipe(out errorRead, out errorWrite, ref security, 0)); Require(SetHandleInformation(errorRead, 1, 0));
                input = CreateFileW("NUL", 0x80000000, 3, ref security, 3, 0, 0); Require(!input.IsInvalid);
                nuint size = 0; InitializeProcThreadAttributeList(0, 1, 0, ref size);
                attributes = Marshal.AllocHGlobal(checked((int)size)); Require(InitializeProcThreadAttributeList(attributes, 1, 0, ref size)); attributesReady = true;
                handles = Marshal.AllocHGlobal(3 * nint.Size);
                Marshal.WriteIntPtr(handles, input.DangerousGetHandle()); Marshal.WriteIntPtr(handles, nint.Size, outputWrite.DangerousGetHandle()); Marshal.WriteIntPtr(handles, 2 * nint.Size, errorWrite.DangerousGetHandle());
                Require(UpdateProcThreadAttribute(attributes, 0, 0x20002, handles, (nuint)(3 * nint.Size), 0, 0));
                startup.Attributes = attributes; startup.Info.Flags |= 0x100;
                startup.Info.Input = input.DangerousGetHandle(); startup.Info.Output = outputWrite.DangerousGetHandle(); startup.Info.Error = errorWrite.DangerousGetHandle();
            }
            if (token != null) Require(CreateEnvironmentBlock(out environment, token, false));
            if (overrides is { Count: > 0 }) mergedEnvironment = Marshal.StringToHGlobalUni(OverlayEnvironment(environment, overrides));
            nint childEnvironment = mergedEnvironment != 0 ? mergedEnvironment : environment;
            uint flags = 0x80000 | 0x400 | 4 | (info.CreateNoWindow ? 0x8000000u : 0);
            string? directory = info.WorkingDirectory.Length == 0 ? null : info.WorkingDirectory;
            ProcessInformation created;
            bool ok = token == null
                ? CreateProcessW(null, command, 0, 0, capture, flags, childEnvironment, directory, ref startup, out created)
                : CreateProcessAsUserW(token, null, command, 0, 0, capture, flags, childEnvironment, directory, ref startup, out created);
            // An elevated desktop user normally has impersonation privileges. Keep the verified token
            // when assignment privileges are unavailable, and only retry launches without inherited pipes.
            if (!ok && token != null && overrides != null && !capture && Marshal.GetLastWin32Error() == 1314)
            {
                using var secondaryToken = ActionScriptProcessTokens.DuplicateForSecondaryLogon(token);
                startup.Info.Size = (uint)Marshal.SizeOf<StartupInfo>();
                ok = CreateProcessWithTokenW(secondaryToken, 0, null, new StringBuilder(commandLine), flags & ~0x80000u,
                    childEnvironment, directory, ref startup.Info, out created);
                Require(ok);
            }
            else Require(ok);
            process = new(created.Process, true); thread = new(created.Thread, true);
            outputWrite?.Dispose(); errorWrite?.Dispose(); input?.Dispose();
            child = new(process, checked((int)created.Pid));
            if (capture)
            {
                child.Stdout = Reader(outputRead!, info.StandardOutputEncoding!); outputRead = null;
                child.Stderr = Reader(errorRead!, info.StandardErrorEncoding!); errorRead = null;
            }
            if (ResumeThread(thread) == uint.MaxValue) throw new Win32Exception(Marshal.GetLastWin32Error());
            resumed = true; return child;
        }
        catch (Exception failure)
        {
            try { if (process is { IsInvalid: false } && !resumed) Require(TerminateProcess(process, 1)); }
            catch (Exception cleanup) { throw new AggregateException(failure, cleanup); }
            finally { child?.Dispose(); process?.Dispose(); }
            throw;
        }
        finally
        {
            thread?.Dispose(); outputRead?.Dispose(); errorRead?.Dispose(); outputWrite?.Dispose(); errorWrite?.Dispose(); input?.Dispose();
            if (attributesReady) DeleteProcThreadAttributeList(attributes);
            if (attributes != 0) Marshal.FreeHGlobal(attributes); if (handles != 0) Marshal.FreeHGlobal(handles);
            if (mergedEnvironment != 0) Marshal.FreeHGlobal(mergedEnvironment);
            if (environment != 0) DestroyEnvironmentBlock(environment); if (desktop != 0) Marshal.FreeHGlobal(desktop);
        }
    }
    internal static ushort ShowWindow(ProcessWindowStyle style) => style switch {
        ProcessWindowStyle.Hidden => 0, ProcessWindowStyle.Minimized => 2, ProcessWindowStyle.Maximized => 3, _ => 1
    };
    private static string OverlayEnvironment(nint block, IReadOnlyDictionary<string, string> overrides)
    {
        var values = new SortedDictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        for (nint item = block; Marshal.PtrToStringUni(item) is { Length: > 0 } value; item += 2 * (value.Length + 1))
        {
            int equals = value.IndexOf('=', 1);
            if (equals > 0) values[value[..equals]] = value[(equals + 1)..];
        }
        foreach (var (key, value) in overrides) values[key] = value;
        return string.Join('\0', values.Select(pair => pair.Key + "=" + pair.Value)) + "\0";
    }
    private static StreamReader Reader(SafeFileHandle handle, Encoding encoding)
    {
        var stream = new FileStream(handle, FileAccess.Read);
        try { return new(stream, encoding, detectEncodingFromByteOrderMarks: false); }
        catch { stream.Dispose(); throw; }
    }
    private sealed class Child(SafeProcessHandle process, int pid) : IActionScriptChild, IActionRunProcess
    {
        public int Id => pid;
        public bool HasExited => WaitForSingleObject(process, 0) switch { 0 => true, 258 => false, _ => throw new Win32Exception(Marshal.GetLastWin32Error()) };
        public int ExitCode { get { Require(GetExitCodeProcess(process, out uint code)); return unchecked((int)code); } }
        public TextReader? Stdout { get; internal set; }
        public TextReader? Stderr { get; internal set; }
        public bool WaitInputIdle(int milliseconds)
        {
            using var owned = Process.GetProcessById(pid);
            return owned.WaitForInputIdle(milliseconds);
        }
        public Core.ActionProcessMainWindow MainWindow()
        {
            if (HasExited) return new(0, "");
            using var owned = new ActionProcessRunner.NativeProcess(Process.GetProcessById(pid), false);
            return owned.MainWindow();
        }
        public void KillTree()
        {
            if (HasExited) return;
            // Keeping the original process handle open prevents a reused PID from becoming our cleanup target.
            using var owned = Process.GetProcessById(pid); if (!owned.HasExited) owned.Kill(entireProcessTree: true);
        }
        public void Dispose() { try { Stdout?.Dispose(); } finally { try { Stderr?.Dispose(); } finally { process.Dispose(); } } }
    }
}
