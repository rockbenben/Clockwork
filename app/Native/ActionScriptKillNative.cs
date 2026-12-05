using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using Clockwork.Core;
using Clockwork.I18n;
using Microsoft.Win32.SafeHandles;

namespace Clockwork.Native;

internal static class ActionScriptKillNative
{
    [DllImport("kernel32.dll", SetLastError = true)] private static extern SafeProcessHandle OpenProcess(uint access, bool inherit, int pid);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern uint WaitForSingleObject(SafeProcessHandle process, uint milliseconds);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern bool IsProcessCritical(SafeProcessHandle process, out bool critical);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern bool ProcessIdToSessionId(int pid, out uint session);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern bool TerminateProcess(SafeProcessHandle process, uint code);
    private static void Require(bool ok) { if (!ok) throw new Win32Exception(Marshal.GetLastWin32Error()); }
    internal static IActionScriptProcessKiller Create(Func<bool> cancelled)
    {
        if (Win32.InTestHost) throw new InvalidOperationException("process termination requires an explicit test replacement");
        return new Source(cancelled, Find);
    }
    internal static IActionScriptProcessKiller CreateForTests(Func<bool> cancelled, Func<int?, string?, Process[]> find) => new Source(cancelled, find);
    private static Process[] Find(int? pid, string? name)
    {
        if (pid == null) return Process.GetProcessesByName(name!);
        try { return [Process.GetProcessById(pid.Value)]; } catch (ArgumentException) { return []; }
    }
    internal static bool ProtectedImage(int pid, string path, int ownPid, string ownPath, string explorerPath)
        => pid == ownPid || string.Equals(path, ownPath, StringComparison.OrdinalIgnoreCase)
            || string.Equals(path, explorerPath, StringComparison.OrdinalIgnoreCase);
    internal static Exception DiscoveryError(int error, string name, Win32Exception? cause = null)
    {
        // Some built-in critical processes deny even limited queries; their failure must still refuse the whole set.
        string ownName = Path.GetFileNameWithoutExtension(Environment.ProcessPath ?? "");
        bool protectedName = name.Equals(ownName, StringComparison.OrdinalIgnoreCase)
            || name.ToLowerInvariant() is "explorer" or "csrss" or "wininit" or "logonui" or "smss" or "services" or "conhost" or "winlogon";
        return error == 5 && protectedName
            ? new ActionScriptProcessException("INVALID_ARGUMENT", Strings.Get("Script_ProcessProtected"), cause ?? new Win32Exception(error))
            : cause ?? new Win32Exception(error);
    }
    private sealed class Source : IActionScriptProcessKiller
    {
        private readonly Func<bool> _cancelled;
        private readonly Func<int?, string?, Process[]> _find;
        private readonly List<Target> _targets = [];
        private bool _disposed;
        internal Source(Func<bool> cancelled, Func<int?, string?, Process[]> find)
        {
            _cancelled = cancelled; _find = find;
            using var current = Process.GetCurrentProcess(); SessionId = current.SessionId;
        }
        public int SessionId { get; }
        private void Check() { ObjectDisposedException.ThrowIf(_disposed, this); if (_cancelled()) throw new OperationCanceledException(); }
        public IReadOnlyList<IActionScriptProcessKillTarget> Find(int? pid, string? name)
        {
            Check();
            if (pid == 4) throw new ActionScriptProcessException("INVALID_ARGUMENT", Strings.Get("Script_ProcessProtected"));
            var processes = _find(pid, name);
            try
            {
                foreach (var process in processes)
                {
                    Check();
                    if (process.SessionId != SessionId)
                    {
                        if (pid == null) continue;
                        throw new ActionScriptProcessException("INVALID_ARGUMENT", Strings.Get("Script_ProcessProtected"));
                    }
                    var handle = OpenProcess(0x101000, false, process.Id);
                    if (handle.IsInvalid)
                    {
                        int error = Marshal.GetLastWin32Error(); handle.Dispose();
                        if (error == 87) continue;
                        throw DiscoveryError(error, process.ProcessName);
                    }
                    try
                    {
                        if (Exited(handle)) continue;
                        Require(ProcessIdToSessionId(process.Id, out uint session));
                        string path = ActionProcessNative.ReadPath(handle, Check);
                        var target = new Target(process.Id, checked((int)session), path, handle, Check); _targets.Add(target); handle = null!;
                    }
                    catch (Win32Exception) when (Exited(handle)) { }
                    catch (Win32Exception error) { throw DiscoveryError(error.NativeErrorCode, process.ProcessName, error); }
                    finally { handle?.Dispose(); }
                }
                Check(); return _targets.ToArray();
            }
            finally { foreach (var process in processes) process.Dispose(); }
        }
        public void Dispose() { if (_disposed) return; _disposed = true; foreach (var target in _targets) target.Dispose(); _targets.Clear(); }
    }
    private static bool Exited(SafeProcessHandle handle) => WaitForSingleObject(handle, 0) switch
    { 0 => true, 258 => false, _ => throw new Win32Exception(Marshal.GetLastWin32Error()) };
    private sealed class Target(int pid, int session, string path, SafeProcessHandle handle, Action check) : IActionScriptProcessKillTarget, IDisposable
    {
        public int Pid => pid;
        public int SessionId => session;
        public string Name => Path.GetFileNameWithoutExtension(path);
        public bool HasExited { get { check(); return Exited(handle); } }
        public bool IsProtected
        {
            get
            {
                check();
                string ownPath = Environment.ProcessPath ?? throw new InvalidOperationException(Strings.Get("Flow_ProcessUnavailable"));
                if (ProtectedImage(pid, path, Environment.ProcessId, ownPath, Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe"))) return true;
                Require(IsProcessCritical(handle, out bool critical)); return critical;
            }
        }
        public bool Terminate()
        {
            check(); if (HasExited) return false;
            if (IsProtected) throw new ActionScriptProcessException("INVALID_ARGUMENT", Strings.Get("Script_ProcessProtected"));
            // The query lease remains open while obtaining termination rights, so the PID cannot name a replacement.
            using var writable = OpenProcess(0x1001, false, pid);
            if (writable.IsInvalid)
            {
                int error = Marshal.GetLastWin32Error(); if (HasExited) return false; throw new Win32Exception(error);
            }
            check(); Require(IsProcessCritical(writable, out bool critical));
            if (critical) throw new ActionScriptProcessException("INVALID_ARGUMENT", Strings.Get("Script_ProcessProtected"));
            check(); if (HasExited) return false;
            if (TerminateProcess(writable, 1)) return true;
            int failure = Marshal.GetLastWin32Error(); if (HasExited) return false; throw new Win32Exception(failure);
        }
        public void Dispose() => handle.Dispose();
    }
}
