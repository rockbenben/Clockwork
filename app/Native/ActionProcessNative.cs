using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using Clockwork.Core;
using Clockwork.I18n;
using Microsoft.Win32.SafeHandles;

namespace Clockwork.Native;

internal static class ActionProcessNative
{
    [DllImport("kernel32.dll", SetLastError = true)] private static extern SafeProcessHandle OpenProcess(uint access, bool inherit, int pid);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern bool QueryFullProcessImageName(SafeProcessHandle process, uint flags, StringBuilder path, ref uint count);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern bool GetProcessTimes(SafeProcessHandle process, out long created, out long exited, out long kernel, out long user);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern uint WaitForSingleObject(SafeProcessHandle process, uint milliseconds);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(nint window, out uint pid);
    private delegate bool EnumCallback(nint window, nint data);
    [DllImport("user32.dll", SetLastError = true)] private static extern bool EnumWindows(EnumCallback callback, nint data);
    private static Exception Failure() => Marshal.GetLastWin32Error() is var error && error != 0 ? new Win32Exception(error) : new InvalidOperationException(Strings.Get("Flow_ProcessUnavailable"));
    internal static string ReadPath(SafeProcessHandle handle, Action check)
    {
        check();
        for (int capacity = 1024; capacity <= 32768; capacity *= 2) {
            var text = new StringBuilder(capacity); uint count = (uint)capacity;
            if (QueryFullProcessImageName(handle, 0, text, ref count)) { check(); return text.ToString(); }
            int error = Marshal.GetLastWin32Error(); if (error != 122) throw Failure();
        }
        throw ActionModules.Invalid("path");
    }
    public static IActionProcessSource Create(Func<bool> cancelled)
    {
        if (Win32.InTestHost) throw new InvalidOperationException("native process queries require an explicit test replacement");
        return new Source(cancelled);
    }
    internal static int[] Find(ActionProcessQuery query, Func<bool> cancelled)
    {
        void Check() { if (cancelled()) throw new OperationCanceledException(); }
        Check(); ActionProcessInformation.Validate(query);
        Process[] processes;
        if (query.Pid is { } pid) {
            try { processes = [Process.GetProcessById(pid)]; }
            catch (ArgumentException) { return []; }
        } else {
            processes = Process.GetProcessesByName(query.Name);
        }
        try { var ids = new List<int>(); foreach (var process in processes) { Check(); ids.Add(process.Id); } return ids.ToArray(); }
        finally { foreach (var process in processes) process.Dispose(); }
    }
    internal static IActionProcessLease Open(int pid, string expectedName, Func<bool> cancelled)
    {
        if (cancelled()) throw new OperationCanceledException();
        // Query and synchronization rights let all reads share one identity and detect exit without inspecting another process's memory.
        var handle = OpenProcess(0x101000, false, pid);
        if (handle.IsInvalid) { var error = Failure(); handle.Dispose(); throw error; }
        var lease = new Lease(pid, handle, cancelled);
        try {
            lease.Check();
            if (expectedName.Length > 0 && !ActionProcessInformation.Name(lease.ReadPath()).Equals(expectedName, StringComparison.OrdinalIgnoreCase)) throw new InvalidOperationException(Strings.Get("Flow_ProcessUnavailable"));
            return lease;
        } catch { lease.Dispose(); throw; }
    }
    internal static IActionProcessLease? CaptureWindow(long window, Func<bool> cancelled)
    {
        if (cancelled()) throw new OperationCanceledException();
        uint thread = GetWindowThreadProcessId((nint)window, out uint pid);
        if (thread == 0 || pid is 0 or > int.MaxValue) return null;
        var lease = Open((int)pid, "", cancelled);
        try {
            if (cancelled()) throw new OperationCanceledException();
            if (GetWindowThreadProcessId((nint)window, out uint after) == thread && pid == after) return lease;
            lease.Dispose(); return null;
        } catch { lease.Dispose(); throw; }
    }
    private sealed class Source(Func<bool> cancelled) : IActionProcessSource
    {
        private bool _disposed;
        private IActionProcessLease? _foreground;
        private void Check() { ObjectDisposedException.ThrowIf(_disposed, this); if (cancelled()) throw new OperationCanceledException(); }
        public IReadOnlyList<int> Find(ActionProcessQuery query) { Check(); return ActionProcessNative.Find(query, cancelled); }
        public int? ForegroundPid()
        {
            Check(); _foreground?.Dispose(); _foreground = null;
            _foreground = CaptureWindow(Win32.GetForegroundWindow().ToInt64(), cancelled); return _foreground?.Id;
        }
        public IActionProcessLease Open(int pid, string expectedName)
        {
            Check();
            if (_foreground is { } captured && captured.Id == pid && expectedName.Length == 0) { _foreground = null; return captured; }
            return ActionProcessNative.Open(pid, expectedName, cancelled);
        }
        public void Dispose() { _disposed = true; _foreground?.Dispose(); _foreground = null; }
    }
    private sealed class Lease(int pid, SafeProcessHandle handle, Func<bool> cancelled) : IActionProcessLease
    {
        public int Id => pid;
        internal void Check()
        {
            if (cancelled()) throw new OperationCanceledException(); ObjectDisposedException.ThrowIf(handle.IsClosed, this);
            uint wait = WaitForSingleObject(handle, 0);
            if (wait == uint.MaxValue) throw Failure();
            if (wait != 258) throw new InvalidOperationException(Strings.Get("Flow_ProcessUnavailable"));
        }
        public string ReadPath()
            => ActionProcessNative.ReadPath(handle, Check);
        public DateTime ReadStartTime()
        {
            Check(); if (!GetProcessTimes(handle, out long created, out _, out _, out _)) throw Failure();
            Check(); return DateTime.FromFileTimeUtc(created).ToLocalTime();
        }
        public ActionProcessMainWindow ReadMainWindow()
        {
            Check(); nint selected = 0; Exception? failure = null;
            bool enumerated = EnumWindows((window, _) => {
                try {
                    Check();
                    if (!Win32.IsWindowVisible(window) || Win32.GetWindow(window, 4) != 0 || GetWindowThreadProcessId(window, out uint owner) == 0 || owner != pid) return true;
                    selected = window; return false;
                } catch (Exception error) { failure = error; return false; }
            }, 0);
            if (failure != null) throw failure;
            if (!enumerated && selected == 0) throw Failure();
            Check(); if (selected == 0) return new(0, "");
            uint thread = GetWindowThreadProcessId(selected, out uint before);
            string title = new WindowWaitNative().ReadCaption(selected.ToInt64(), (uint)pid); Check();
            if (thread == 0 || before != pid || GetWindowThreadProcessId(selected, out uint after) != thread || after != pid) throw new InvalidOperationException(Strings.Get("Flow_ProcessUnavailable"));
            return new(selected.ToInt64(), title);
        }
        public void Dispose() => handle.Dispose();
    }
}
