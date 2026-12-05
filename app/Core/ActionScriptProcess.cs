using Clockwork.I18n;

namespace Clockwork.Core;

public sealed record ProcInfo(int Pid, string Name, string Path, DateTimeOffset? StartedAt);
public sealed record ProcUsage(int Pid, string Name, double CpuPercent, long MemoryBytes);
public sealed record ProcResult(int ExitCode, string StandardOutput, string StandardError);
public sealed record ActionScriptProcessLaunch(string Executable, IReadOnlyList<string> Arguments, string WorkingDirectory);
public sealed record ActionScriptProcessRun(ActionScriptProcessLaunch Launch, string Encoding, int TimeoutMs);
public sealed class ActionScriptProcessException(string code, string message, Exception? inner = null) : Exception(message, inner)
{ public string Code { get; } = code; }
public interface IActionScriptProcessExecutor : IDisposable
{
    int Start(ActionScriptProcessLaunch request, Func<bool> cancelled);
    void Open(string target, Func<bool> cancelled);
    ProcResult Run(ActionScriptProcessRun request, Func<bool> cancelled, Action<string> warn);
}
public sealed record ActionScriptProcessCounters(long ProcessorTicks, long MemoryBytes);
public interface IActionScriptProcessLease : IDisposable
{
    int Pid { get; }
    int SessionId { get; }
    string Name { get; }
    string ReadPath();
    DateTimeOffset? ReadStartedAt();
    ActionScriptProcessCounters ReadUsage();
}
public interface IActionScriptProcessSource : IDisposable
{
    int SessionId { get; }
    int ProcessorCount { get; }
    IReadOnlyList<IActionScriptProcessLease> Enumerate(string? name);
}
public interface IActionScriptProcessKillTarget
{
    int Pid { get; }
    int SessionId { get; }
    string Name { get; }
    bool HasExited { get; }
    bool IsProtected { get; }
    bool Terminate();
}
public interface IActionScriptProcessKiller : IDisposable
{
    int SessionId { get; }
    IReadOnlyList<IActionScriptProcessKillTarget> Find(int? pid, string? name);
}

public sealed class ActionScriptProcess(ActionScriptExecution execution)
{
    private T Call<T>(string member, Func<T> call)
    {
        string operation = "Process." + member;
        try { execution.BeforeApi(false); return call(); }
        catch (ActionApiException error) when (error.OperationId == operation) { execution.BeforeApi(true); throw; }
        catch (ActionScriptException error)
        { execution.BeforeApi(true); throw execution.ApiError(operation, error.Code, error.Message, error.Detail, error); }
        catch (ActionScriptProcessException error)
        { execution.BeforeApi(true); throw execution.ApiError(operation, error.Code, error.Message, inner: error); }
        catch (Exception error) when (error is not ActionScriptStopped and not ActionScriptExit)
        { execution.BeforeApi(true); throw execution.ApiError(operation, "PROCESS_FAILED", error.Message, inner: error); }
    }
    private string? Name(string? name)
    {
        if (name == null) return null;
        if (name.Any(char.IsControl)) throw execution.Error("INVALID_ARGUMENT", "");
        name = name.Trim();
        if (name.Length is 0 or > 260 || name.IndexOfAny(['\\', '/', ':', '"', '*', '?']) >= 0)
            throw execution.Error("INVALID_ARGUMENT", "");
        name = ActionProcessInformation.Name(name);
        return name.Length > 0 ? name : throw execution.Error("INVALID_ARGUMENT", "");
    }
    private IActionScriptProcessSource Open() => execution.Host.CreateScriptProcessSource?.Invoke(execution.ApiCancelled)
        ?? throw execution.Error("HOST_UNAVAILABLE", Strings.Get("Flow_ProcessUnavailable"));
    private IActionScriptProcessExecutor Executor() => execution.Host.CreateScriptProcessExecutor?.Invoke()
        ?? throw execution.Error("HOST_UNAVAILABLE", Strings.Get("Flow_ProcessUnavailable"));
    private ActionScriptProcessLaunch Launch(string executable, string[]? arguments, string workingDirectory)
    {
        if (string.IsNullOrWhiteSpace(executable) || executable.Contains('\0') || workingDirectory == null || workingDirectory.Contains('\0')
            || arguments?.Any(value => value == null || value.Contains('\0')) == true) throw execution.Error("INVALID_ARGUMENT", "");
        return new(executable, Array.AsReadOnly(arguments?.ToArray() ?? []), workingDirectory);
    }
    public int Start(string executable, string[]? arguments = null, string workingDirectory = "") => Call(nameof(Start), () =>
    {
        var request = Launch(executable, arguments, workingDirectory); using var executor = Executor();
        int pid = executor.Start(request, execution.ApiCancelled); execution.BeforeApi(false);
        return pid > 0 ? pid : throw execution.Error("PROCESS_FAILED", Strings.Get("Flow_ProcessUnavailable"));
    });
    public void Open(string target) => Call<object?>(nameof(Open), () =>
    {
        if (string.IsNullOrWhiteSpace(target) || target.Contains('\0')) throw execution.Error("INVALID_ARGUMENT", "");
        using var executor = Executor(); executor.Open(target, execution.ApiCancelled); execution.BeforeApi(false); return null;
    });
    public ProcResult Run(string executable, string[]? arguments = null, string workingDirectory = "", string encoding = "utf-8", int timeoutMs = 0) => Call(nameof(Run), () =>
    {
        var launch = Launch(executable, arguments, workingDirectory);
        if (timeoutMs < 0 || string.IsNullOrWhiteSpace(encoding)) throw execution.Error("INVALID_ARGUMENT", "");
        try { _ = Encoding(encoding); }
        catch (ArgumentException) { throw execution.Error("INVALID_ARGUMENT", ""); }
        using var executor = Executor(); var result = executor.Run(new(launch, encoding, timeoutMs), execution.ApiCancelled, execution.Warn);
        execution.BeforeApi(false);
        if (result.StandardOutput.Length > 524288 || result.StandardError.Length > 524288) throw execution.Error("LIMIT_EXCEEDED", "");
        return result;
    });
    internal static System.Text.Encoding Encoding(string name)
    {
        System.Text.Encoding.RegisterProvider(System.Text.CodePagesEncodingProvider.Instance);
        return System.Text.Encoding.GetEncoding(name, System.Text.EncoderFallback.ExceptionFallback, System.Text.DecoderFallback.ExceptionFallback);
    }
    public int Kill(int pid) => Call(nameof(Kill), () =>
    {
        if (pid <= 0) throw execution.Error("INVALID_ARGUMENT", "");
        return KillTargets(pid, null);
    });
    public int Kill(string name) => Call(nameof(Kill), () =>
    {
        name = Name(name) ?? throw execution.Error("INVALID_ARGUMENT", "");
        return KillTargets(null, name);
    });
    private int KillTargets(int? pid, string? name)
    {
        using var source = execution.Host.CreateScriptProcessKiller?.Invoke(execution.ApiCancelled)
            ?? throw execution.Error("HOST_UNAVAILABLE", Strings.Get("Flow_ProcessUnavailable"));
        int session = source.SessionId;
        if (session < 0) throw execution.Error("PROCESS_FAILED", Strings.Get("Flow_ProcessUnavailable"));
        var targets = new List<IActionScriptProcessKillTarget>(); var seen = new HashSet<int>();
        // Inspect every selected identity before admitting any termination, including name-based calls.
        foreach (var target in source.Find(pid, name))
        {
            execution.BeforeApi(false);
            if (target.HasExited || pid is { } requested && target.Pid != requested) continue;
            if (target.SessionId != session)
            {
                if (pid != null) throw execution.Error("INVALID_ARGUMENT", Strings.Get("Script_ProcessProtected"));
                continue;
            }
            if (name != null && !name.Equals(target.Name, StringComparison.OrdinalIgnoreCase)) continue;
            if (target.IsProtected) throw execution.Error("INVALID_ARGUMENT", Strings.Get("Script_ProcessProtected"));
            if (target.Pid <= 0) throw execution.Error("PROCESS_FAILED", Strings.Get("Flow_ProcessUnavailable"));
            if (seen.Add(target.Pid)) targets.Add(target);
        }
        int count = 0; Exception? failure = null;
        foreach (var target in targets)
        {
            execution.BeforeApi(false);
            try { if (target.Terminate()) count++; }
            catch (Exception error) when (Skippable(error))
            {
                execution.BeforeApi(false);
                if (error is ActionScriptProcessException { Code: "INVALID_ARGUMENT" }) throw;
                failure ??= error;
            }
        }
        execution.BeforeApi(false);
        if (count == 0 && failure != null) throw new ActionScriptProcessException("PROCESS_FAILED", failure.Message, failure);
        return count;
    }
    private static bool Skippable(Exception error) => error is not ActionScriptStopped and not ActionScriptExit and not OperationCanceledException;
    private T Optional<T>(Func<T> read, T missing)
    {
        try { return read(); }
        catch (Exception error) when (Skippable(error)) { execution.BeforeApi(false); return missing; }
    }
    private bool Candidate(IActionScriptProcessLease process, int session, string? name, out int pid, out string actual)
    {
        pid = 0; actual = "";
        try
        {
            execution.BeforeApi(false);
            if (process.SessionId != session) return false;
            pid = process.Pid; actual = process.Name;
            return pid > 0 && !string.IsNullOrEmpty(actual) && (name == null || name.Equals(actual, StringComparison.OrdinalIgnoreCase));
        }
        catch (Exception error) when (Skippable(error)) { execution.BeforeApi(false); return false; }
    }
    public ProcInfo[] List(string? name = null) => Call(nameof(List), () =>
    {
        name = Name(name); using var source = Open(); int session = source.SessionId;
        if (session < 0) throw execution.Error("PROCESS_FAILED", Strings.Get("Flow_ProcessUnavailable"));
        var result = new List<ProcInfo>();
        foreach (var process in source.Enumerate(name))
        {
            if (!Candidate(process, session, name, out int pid, out string actual)) continue;
            if (result.Count == 4096) throw execution.Error("LIMIT_EXCEEDED", "");
            string path = Optional(process.ReadPath, ""); DateTimeOffset? started = Optional(process.ReadStartedAt, null);
            execution.BeforeApi(false); result.Add(new(pid, actual, path, started));
        }
        execution.BeforeApi(false); return result.ToArray();
    });
    public ProcUsage[] ListUsage(int limit = 10, string sort = "cpu", string? name = null) => Call(nameof(ListUsage), () =>
    {
        if (limit is < 1 or > 100 || !string.Equals(sort, "cpu", StringComparison.OrdinalIgnoreCase) && !string.Equals(sort, "memory", StringComparison.OrdinalIgnoreCase))
            throw execution.Error("INVALID_ARGUMENT", "");
        name = Name(name); using var source = Open(); int session = source.SessionId, processors = source.ProcessorCount;
        if (session < 0 || processors < 1) throw execution.Error("PROCESS_FAILED", Strings.Get("Flow_ProcessUnavailable"));
        var samples = new List<(IActionScriptProcessLease Process, int Pid, string Name, long Cpu, long At)>();
        foreach (var process in source.Enumerate(name))
        {
            if (!Candidate(process, session, name, out int pid, out string actual)) continue;
            try
            {
                var first = process.ReadUsage();
                if (first.ProcessorTicks >= 0 && first.MemoryBytes >= 0) samples.Add((process, pid, actual, first.ProcessorTicks, execution.Host.MonotonicMilliseconds()));
            }
            catch (Exception error) when (Skippable(error)) { execution.BeforeApi(false); }
        }
        // Keep the same leases across both reads: a newly started process cannot enter the second sample.
        execution.Wait(500);
        var result = new List<(ProcUsage Value, double Cpu)>();
        foreach (var sample in samples)
        {
            execution.BeforeApi(false);
            try
            {
                var last = sample.Process.ReadUsage(); long elapsed = execution.Host.MonotonicMilliseconds() - sample.At;
                if (elapsed <= 0 || last.ProcessorTicks < sample.Cpu || last.MemoryBytes < 0) continue;
                double cpu = Math.Clamp(((double)last.ProcessorTicks - sample.Cpu) / TimeSpan.TicksPerMillisecond / elapsed / processors * 100, 0, 100);
                result.Add((new(sample.Pid, sample.Name, Math.Round(cpu, 1), last.MemoryBytes), cpu));
            }
            catch (Exception error) when (Skippable(error)) { execution.BeforeApi(false); }
        }
        execution.BeforeApi(false);
        return (sort.Equals("memory", StringComparison.OrdinalIgnoreCase) ? result.OrderByDescending(item => item.Value.MemoryBytes) : result.OrderByDescending(item => item.Cpu))
            .ThenBy(item => item.Value.Pid).Take(limit).Select(item => item.Value).ToArray();
    });
}
