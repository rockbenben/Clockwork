using System.Text.Json;
using Clockwork.Core;

namespace Clockwork.Tests.Core;

public class ActionScriptProcessQueryTests
{
    internal sealed class Lease(int pid, string name, int session = 7) : IActionScriptProcessLease
    {
        internal bool Disposed, Denied;
        internal int Reads;
        internal Func<string> Path = () => @"C:\owned\tool.exe";
        internal Func<DateTimeOffset?> Started = () => new DateTimeOffset(2026, 1, 2, 3, 4, 5, TimeSpan.FromHours(8));
        internal Func<int, ActionScriptProcessCounters> Usage = round => new(round * 1000000L, round * 1024L);
        public int Pid => pid;
        public string Name => Denied ? throw new UnauthorizedAccessException("query denied") : name;
        public int SessionId => session;
        public string ReadPath() => Path();
        public DateTimeOffset? ReadStartedAt() => Started();
        public ActionScriptProcessCounters ReadUsage() => Usage(++Reads);
        public void Dispose() => Disposed = true;
    }
    internal sealed class Source(params Lease[] processes) : IActionScriptProcessSource
    {
        internal bool Disposed;
        internal string? Query;
        internal int Enumerations;
        internal int Processors = 2, Session = 7;
        internal Func<IReadOnlyList<IActionScriptProcessLease>>? Read;
        public int SessionId => Session;
        public int ProcessorCount => Processors;
        public IReadOnlyList<IActionScriptProcessLease> Enumerate(string? name) { Query = name; Enumerations++; return Read?.Invoke() ?? processes; }
        public void Dispose() { Disposed = true; foreach (var process in processes) process.Dispose(); }
    }
    private static ActionFlowHost Host(Source source, Action<int>? waited = null, Func<bool>? cancelled = null)
    {
        long clock = 0;
        return new() { OpenUrl = _ => { }, IsCancelled = cancelled ?? (() => false), MonotonicMilliseconds = () => clock,
            Wait = milliseconds => { clock += milliseconds; waited?.Invoke(milliseconds); return true; }, CreateScriptProcessSource = _ => source };
    }
    private static ActionFlowResult Run(string source, ActionFlowHost host, bool debug = false)
    {
        using var session = debug ? new ActionScriptDebugSession("process-query", source) : null;
        return new ActionRuntime().Run(new() { Id = "process-query", Name = "process query", Content = new ScriptOperation { Source = source, TimeoutSeconds = 0 } }, host with { ScriptDebug = session });
    }
    private static JsonDocument Data(ActionFlowResult result) { Assert.True(result.Completed, result.Failure?.Error); return JsonDocument.Parse(Assert.IsType<string>(result.ReturnValue)); }
    [Fact]
    public void List_returns_data_snapshots_in_the_current_session_and_keeps_optional_read_failures_empty()
    {
        var one = new Lease(1, "tool"); var two = new Lease(2, "other") { Path = () => throw new UnauthorizedAccessException(), Started = () => throw new UnauthorizedAccessException() };
        var foreign = new Lease(3, "tool", 8); var denied = new Lease(4, "tool") { Denied = true }; var source = new Source(one, two, foreign, denied);
        using var data = Data(Run("ProcInfo[] Main() => qk.Process.List();", Host(source))); var rows = data.RootElement.EnumerateArray().ToArray();
        Assert.Equal(2, rows.Length); Assert.Equal(1, rows[0].GetProperty("pid").GetInt32()); Assert.Equal("tool", rows[0].GetProperty("name").GetString()); Assert.EndsWith("+08:00", rows[0].GetProperty("startedAt").GetString());
        Assert.Equal("", rows[1].GetProperty("path").GetString()); Assert.Equal(JsonValueKind.Null, rows[1].GetProperty("startedAt").ValueKind); Assert.Null(source.Query); Assert.True(source.Disposed); Assert.True(one.Disposed); Assert.True(foreign.Disposed); Assert.True(denied.Disposed);
    }
    [Theory] [InlineData("tool", "tool")] [InlineData("TOOL.EXE", "tool")] [InlineData(" tool.exe ", "tool")] [InlineData("123", "123")]
    public void Process_names_match_whole_names_without_paths_and_numeric_names_are_not_pids(string filter, string actual)
    {
        var source = new Source(new Lease(9, actual), new Lease(10, actual + "-other"));
        using var data = Data(Run("ProcInfo[] Main()=>qk.Process.List(" + JsonSerializer.Serialize(filter) + ");", Host(source)));
        Assert.Equal(9, Assert.Single(data.RootElement.EnumerateArray()).GetProperty("pid").GetInt32()); Assert.Equal(ActionProcessInformation.Name(filter.Trim()), source.Query);
    }
    [Theory] [InlineData("")] [InlineData("  ")] [InlineData(@"C:\tool.exe")] [InlineData("path/tool")] [InlineData("*.exe")] [InlineData(".exe")] [InlineData("tool\n")]
    public void Invalid_name_arguments_fail_before_opening_a_source(string filter)
    {
        var source = new Source(); var result = Run("void Main(){qk.Process.List(" + JsonSerializer.Serialize(filter) + ");}", Host(source));
        Assert.Equal("INVALID_ARGUMENT", result.Failure?.ScriptError?.Code); Assert.Equal("Process.List", result.Failure?.ScriptError?.OperationId); Assert.False(source.Disposed); Assert.Equal(0, source.Enumerations);
    }
    [Fact]
    public void List_limit_reports_overflow_and_disposes_every_enumerated_process()
    {
        var processes = Enumerable.Range(1, 4097).Select(pid => new Lease(pid, "tool")).ToArray(); var source = new Source(processes);
        var result = Run("ProcInfo[] Main()=>qk.Process.List();", Host(source)); Assert.Equal("LIMIT_EXCEEDED", result.Failure?.ScriptError?.Code); Assert.True(source.Disposed); Assert.All(processes, process => Assert.True(process.Disposed));
    }
    [Fact]
    public void Usage_samples_once_then_sorts_unrounded_cpu_and_normalizes_by_all_processors()
    {
        var low = new Lease(8, "tool") { Usage = round => new(round == 1 ? 0 : 500000, 100) };
        var high = new Lease(3, "tool") { Usage = round => new(round == 1 ? 0 : 2000000, 200) };
        var source = new Source(low, high); int waited = 0;
        using var data = Data(Run("ProcUsage[] Main()=>qk.Process.ListUsage(limit:2,name:\"tool.exe\");", Host(source, ms => waited += ms)));
        var rows = data.RootElement.EnumerateArray().ToArray(); Assert.Equal(500, waited); Assert.Equal(1, source.Enumerations); Assert.Equal(new[] { 3, 8 }, rows.Select(row => row.GetProperty("pid").GetInt32())); Assert.Equal(20, rows[0].GetProperty("cpuPercent").GetDouble()); Assert.Equal(5, rows[1].GetProperty("cpuPercent").GetDouble()); Assert.True(source.Disposed);
    }
    [Fact]
    public void Memory_order_still_uses_a_second_sample_and_clamps_cpu_to_its_documented_range()
    {
        var large = new Lease(1, "tool") { Usage = round => new(round == 1 ? 0 : long.MaxValue, round == 1 ? 1 : 900) };
        var small = new Lease(2, "tool") { Usage = round => new(0, 100) }; var source = new Source(small, large);
        using var data = Data(Run("ProcUsage[] Main()=>qk.Process.ListUsage(sort:\"MEMORY\",limit:1);", Host(source)));
        var row = Assert.Single(data.RootElement.EnumerateArray()); Assert.Equal(1, row.GetProperty("pid").GetInt32()); Assert.Equal(900, row.GetProperty("memoryBytes").GetInt64()); Assert.Equal(100, row.GetProperty("cpuPercent").GetDouble()); Assert.Equal(2, small.Reads); Assert.Equal(2, large.Reads);
    }
    [Fact]
    public void Usage_skips_other_sessions_unreadable_exited_and_reset_counters_without_reenumerating()
    {
        var valid = new Lease(1, "tool"); var foreign = new Lease(2, "tool", 8); var denied = new Lease(3, "tool") { Usage = _ => throw new UnauthorizedAccessException() };
        var exited = new Lease(4, "tool") { Usage = round => round == 1 ? new(0, 1) : throw new InvalidOperationException("exited") }; var reset = new Lease(5, "tool") { Usage = round => new(round == 1 ? 100 : 0, 1) };
        var source = new Source(valid, foreign, denied, exited, reset); var newer = new Lease(6, "tool"); bool second = false; source.Read = () => second ? [newer] : [valid, foreign, denied, exited, reset];
        using var data = Data(Run("ProcUsage[] Main()=>qk.Process.ListUsage();", Host(source, _ => second = true)));
        Assert.Equal(1, Assert.Single(data.RootElement.EnumerateArray()).GetProperty("pid").GetInt32()); Assert.Equal(0, foreign.Reads); Assert.Equal(0, newer.Reads); Assert.Equal(1, source.Enumerations); Assert.All(new[] { valid, foreign, denied, exited, reset }, process => Assert.True(process.Disposed));
    }
    [Theory] [InlineData(0, "cpu")] [InlineData(101, "cpu")] [InlineData(1, "other")] [InlineData(1, " cpu ")]
    public void Usage_validates_limit_and_sort_before_opening_a_source(int limit, string sort)
    {
        var source = new Source(); var result = Run("void Main(){qk.Process.ListUsage(" + limit + "," + JsonSerializer.Serialize(sort) + ");}", Host(source)); Assert.Equal("INVALID_ARGUMENT", result.Failure?.ScriptError?.Code); Assert.Equal(0, source.Enumerations);
    }
    [Fact]
    public void Stop_during_the_sampling_wait_releases_resources_and_never_reads_a_second_sample()
    {
        var process = new Lease(1, "tool"); var source = new Source(process); bool stopped = false; int waited = 0;
        var result = Run("void Main(){try {qk.Process.ListUsage();}finally{qk.Log(\"cleaned\");}}", Host(source, ms => { waited += ms; stopped = true; }, () => stopped));
        Assert.True(result.Cancelled); Assert.Equal(20, waited); Assert.Equal(1, process.Reads); Assert.True(source.Disposed); Assert.True(process.Disposed); Assert.Equal("cleaned", Assert.Single(result.ScriptLogs).Message);
    }
    [Theory] [InlineData(false)] [InlineData(true)]
    public void Host_and_validation_errors_keep_the_member_cause_and_original_callsite_in_both_modes(bool debug)
    {
        const string source = "public static ProcInfo[] Main()\n{\n return qk.Process.List();\n}"; var cause = new InvalidOperationException("injected process failure");
        var result = Run(source, new() { OpenUrl = _ => { }, CreateScriptProcessSource = _ => throw cause }, debug); var error = result.Failure!.ScriptError!;
        Assert.Equal("PROCESS_FAILED", error.Code); Assert.Equal("Process.List", error.OperationId); Assert.Equal(3, error.Line); Assert.Equal(9, error.Column); Assert.Same(cause, Assert.IsType<ActionApiException>(error.InnerException).InnerException);
    }
    [Fact]
    public void Missing_host_is_an_honest_member_error()
    {
        var result = Run("void Main(){qk.Process.ListUsage();}", new() { OpenUrl = _ => { } }); Assert.Equal("HOST_UNAVAILABLE", result.Failure?.ScriptError?.Code); Assert.Equal("Process.ListUsage", result.Failure?.ScriptError?.OperationId);
    }
    [Fact]
    public void Snapshot_records_are_data_only_and_can_pass_through_explicit_state()
    {
        var source = new Source(new Lease(1, "tool"));
        using var data = Data(Run("object Main(){var rows=qk.Process.List();qk.State.Set(\"processes\",rows);return qk.State.Get<object>(\"processes\");}", Host(source)));
        Assert.Equal(1, Assert.Single(data.RootElement.EnumerateArray()).GetProperty("pid").GetInt32());
    }
}
