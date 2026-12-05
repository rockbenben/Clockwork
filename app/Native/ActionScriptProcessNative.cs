using System.Diagnostics;
using System.ComponentModel;
using System.Runtime.InteropServices;
using Clockwork.Core;

namespace Clockwork.Native;

internal static class ActionScriptProcessNative
{
    [DllImport("kernel32.dll", SetLastError = true)] private static extern uint GetActiveProcessorCount(ushort group);
    internal static IActionScriptProcessSource Create(Func<bool> cancelled)
    {
        if (Win32.InTestHost) throw new InvalidOperationException("script process queries require an explicit test replacement");
        return new Source(cancelled, null);
    }
    internal static IActionScriptProcessSource CreateForTests(Func<bool> cancelled, Func<string?, Process[]> enumerate) => new Source(cancelled, enumerate);
    private sealed class Source : IActionScriptProcessSource
    {
        private readonly Func<bool> _cancelled;
        private readonly Func<string?, Process[]> _enumerate;
        private readonly List<Lease> _leases = [];
        private bool _disposed;
        internal Source(Func<bool> cancelled, Func<string?, Process[]>? enumerate)
        {
            _cancelled = cancelled;
            _enumerate = enumerate ?? (name => name == null ? Process.GetProcesses() : Process.GetProcessesByName(name));
            using var current = Process.GetCurrentProcess(); SessionId = current.SessionId;
            uint processors = GetActiveProcessorCount(ushort.MaxValue);
            if (processors == 0) throw new Win32Exception(Marshal.GetLastWin32Error());
            ProcessorCount = checked((int)processors);
        }
        public int SessionId { get; }
        public int ProcessorCount { get; }
        private void Check() { ObjectDisposedException.ThrowIf(_disposed, this); if (_cancelled()) throw new OperationCanceledException(); }
        public IReadOnlyList<IActionScriptProcessLease> Enumerate(string? name)
        {
            Check(); var processes = _enumerate(name); int admitted = 0;
            try
            {
                foreach (var process in processes) { Check(); _leases.Add(new(process, _cancelled)); admitted++; }
                Check(); return _leases.ToArray();
            }
            finally { for (int index = admitted; index < processes.Length; index++) processes[index].Dispose(); }
        }
        public void Dispose()
        {
            if (_disposed) return; _disposed = true;
            foreach (var lease in _leases) lease.Dispose(); _leases.Clear();
        }
    }
    private sealed class Lease(Process process, Func<bool> cancelled) : IActionScriptProcessLease
    {
        private IActionProcessLease? _details;
        private DateTime? _usageStart;
        private bool _disposed;
        private void Check() { ObjectDisposedException.ThrowIf(_disposed, this); if (cancelled()) throw new OperationCanceledException(); }
        public int Pid { get { Check(); return process.Id; } }
        public int SessionId { get { Check(); return process.SessionId; } }
        public string Name { get { Check(); return process.ProcessName; } }
        private IActionProcessLease Details { get { Check(); return _details ??= ActionProcessNative.Open(Pid, Name, cancelled); } }
        public string ReadPath() => Details.ReadPath();
        public DateTimeOffset? ReadStartedAt() => new DateTimeOffset(Details.ReadStartTime());
        public ActionScriptProcessCounters ReadUsage()
        {
            Check(); DateTime started = Details.ReadStartTime(); process.Refresh();
            if (_usageStart is { } original && original != started) throw new InvalidOperationException("process sample is no longer available");
            _usageStart ??= started;
            long cpu = process.TotalProcessorTime.Ticks, memory = process.WorkingSet64; Check();
            _ = Details.ReadStartTime();
            return new(cpu, memory);
        }
        public void Dispose()
        {
            if (_disposed) return; _disposed = true;
            try { _details?.Dispose(); } finally { process.Dispose(); }
        }
    }
}
