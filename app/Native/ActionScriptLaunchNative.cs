using System.Diagnostics;
using Clockwork.Core;
using Clockwork.Engine;

namespace Clockwork.Native;

internal static class ActionScriptLaunchNative
{
    internal static IActionScriptProcessExecutor Create()
    {
        if (Win32.InTestHost) throw new InvalidOperationException("script process execution requires an explicit test replacement");
        return new ActionScriptProcessExecutor(info => StartWithContext(info, ActionScriptProcessTokens.Select, Start, ActionScriptTokenLaunch.Start),
            info => OpenWithContext(info, ActionScriptProcessTokens.CurrentIsOrdinary, Open, ActionScriptShellOpen.Open));
    }
    internal static IActionScriptChild? StartWithContext(ProcessStartInfo info, Func<NormalProcessToken?> select,
        Func<ProcessStartInfo, IActionScriptChild?> current, Func<ProcessStartInfo, NormalProcessToken, IActionScriptChild?> ordinary)
    {
        using var token = select(); return token == null ? current(info) : ordinary(info, token);
    }
    internal static void OpenWithContext(ProcessStartInfo info, Func<bool> isOrdinary, Action<ProcessStartInfo> current, Action<ProcessStartInfo> desktop)
    { if (isOrdinary()) current(info); else desktop(info); }
    internal static IActionScriptChild? Start(ProcessStartInfo info)
    {
        var process = Process.Start(info); if (process == null) return null;
        try { _ = process.SafeHandle; return new Child(process, info); }
        catch (Exception failure)
        {
            try { if (info.RedirectStandardOutput && !process.HasExited) process.Kill(entireProcessTree: true); }
            catch (Exception cleanup) { throw new AggregateException(failure, cleanup); }
            finally { process.Dispose(); }
            throw;
        }
    }
    private static void Open(ProcessStartInfo info) { using var process = Process.Start(info); }
    private sealed class Child : IActionScriptChild
    {
        private readonly Process _process;
        private readonly ActionProcessRunner.NativeProcess _reader;
        internal Child(Process process, ProcessStartInfo info)
        {
            _process = process; _reader = new(process, info.RedirectStandardOutput);
            if (info.RedirectStandardOutput)
            {
                Stdout = new System.IO.StreamReader(process.StandardOutput.BaseStream, info.StandardOutputEncoding!, detectEncodingFromByteOrderMarks: false);
                Stderr = new System.IO.StreamReader(process.StandardError.BaseStream, info.StandardErrorEncoding!, detectEncodingFromByteOrderMarks: false);
            }
        }
        public int Id => _reader.Id;
        public bool HasExited => _reader.HasExited;
        public int ExitCode => _reader.ExitCode;
        public System.IO.TextReader? Stdout { get; }
        public System.IO.TextReader? Stderr { get; }
        public void KillTree() { if (!_process.HasExited) _process.Kill(entireProcessTree: true); }
        public void Dispose()
        { try { Stdout?.Dispose(); } finally { try { Stderr?.Dispose(); } finally { _reader.Dispose(); } } }
    }
}
