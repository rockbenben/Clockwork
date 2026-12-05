using System.Diagnostics;
using System.IO;
using System.Text;
using Clockwork.Core;
using Clockwork.I18n;

namespace Clockwork.Engine;

internal interface IActionScriptChild : IDisposable
{
    int Id { get; }
    bool HasExited { get; }
    int ExitCode { get; }
    TextReader? Stdout { get; }
    TextReader? Stderr { get; }
    void KillTree();
}

internal sealed class ActionScriptProcessExecutor(Func<ProcessStartInfo, IActionScriptChild?> start, Action<ProcessStartInfo> open,
    Action? admit = null, Func<long>? clock = null) : IActionScriptProcessExecutor
{
    private long Now => (clock ?? (() => Environment.TickCount64))();
    internal static ProcessStartInfo Prepare(ActionScriptProcessLaunch request, string? encoding = null)
    {
        var info = new ProcessStartInfo(request.Executable) { UseShellExecute = false, WorkingDirectory = request.WorkingDirectory };
        foreach (string argument in request.Arguments) info.ArgumentList.Add(argument);
        if (encoding != null)
        {
            info.WindowStyle = ProcessWindowStyle.Hidden; info.CreateNoWindow = true;
            info.RedirectStandardOutput = info.RedirectStandardError = true;
            info.StandardOutputEncoding = info.StandardErrorEncoding = ActionScriptProcess.Encoding(encoding);
        }
        return info;
    }
    private static void Check(Func<bool> cancelled) { if (cancelled()) throw new OperationCanceledException(); }
    public int Start(ActionScriptProcessLaunch request, Func<bool> cancelled)
    {
        Check(cancelled); admit?.Invoke(); var info = Prepare(request); Check(cancelled);
        // Closing our handle must not terminate a detached Start, including a stop racing with admission.
        using var process = start(info) ?? throw new InvalidOperationException(Strings.Get("Flow_RunNoProcess"));
        return process.Id;
    }
    public void Open(string target, Func<bool> cancelled)
    {
        Check(cancelled); admit?.Invoke(); Check(cancelled);
        open(new(target) { UseShellExecute = true, Verb = "open" });
    }
    public ProcResult Run(ActionScriptProcessRun request, Func<bool> cancelled, Action<string> warn)
        => RunAsync(request, cancelled, warn).GetAwaiter().GetResult();
    private async Task<ProcResult> RunAsync(ActionScriptProcessRun request, Func<bool> cancelled, Action<string> warn)
    {
        Check(cancelled); admit?.Invoke(); var info = Prepare(request.Launch, request.Encoding); Check(cancelled);
        long started = Now; IActionScriptChild? process = null; using var reads = new CancellationTokenSource();
        Task<string>? stdout = null, stderr = null; bool completed = false;
        try
        {
            process = start(info) ?? throw new InvalidOperationException(Strings.Get("Flow_RunNoProcess"));
            stdout = Drain(process.Stdout ?? throw new InvalidOperationException(Strings.Get("Flow_RunNoProcess")), reads.Token);
            stderr = Drain(process.Stderr ?? throw new InvalidOperationException(Strings.Get("Flow_RunNoProcess")), reads.Token);
            while (true)
            {
                Check(cancelled);
                if (request.TimeoutMs > 0 && Now - started >= request.TimeoutMs) throw new ActionScriptProcessException("PROCESS_TIMEOUT", Strings.Get("Script_ProcessTimeout"));
                if (stdout.IsFaulted) await stdout.ConfigureAwait(false);
                if (stderr.IsFaulted) await stderr.ConfigureAwait(false);
                if (process.HasExited && stdout.IsCompleted && stderr.IsCompleted) break;
                await Task.Delay(10).ConfigureAwait(false);
            }
            string output = await stdout.ConfigureAwait(false), error = await stderr.ConfigureAwait(false); Check(cancelled);
            int exit = process.ExitCode; completed = true; return new(exit, output, error);
        }
        finally
        {
            if (!completed && process != null)
            {
                try { process.KillTree(); }
                catch (Exception error) { try { warn(error.Message); } catch { } }
            }
            reads.Cancel();
            try { process?.Dispose(); } catch (Exception error) { try { warn(error.Message); } catch { } }
            if (stdout != null || stderr != null)
            {
                var pending = Task.WhenAll(new[] { stdout, stderr }.OfType<Task<string>>());
                try { await pending.ConfigureAwait(false); }
                catch { }
            }
        }
    }
    private static async Task<string> Drain(TextReader reader, CancellationToken cancelled)
    {
        var value = new StringBuilder(); var buffer = new char[4096]; int count;
        while ((count = await reader.ReadAsync(buffer.AsMemory(), cancelled).ConfigureAwait(false)) != 0)
        {
            if (value.Length > 524288 - count) throw new ActionScriptProcessException("LIMIT_EXCEEDED", Strings.Get("Flow_RunOutputLimit"));
            value.Append(buffer, 0, count);
        }
        return value.ToString();
    }
    public void Dispose() { }
}
