using System.Text.Json;
using Clockwork.Core;

namespace Clockwork.Tests.Core;

public class ActionScriptProcessRunTests
{
    private sealed class Executor : IActionScriptProcessExecutor
    {
        internal bool Disposed;
        internal ActionScriptProcessLaunch? Started;
        internal string? Opened;
        internal ActionScriptProcessRun? Ran;
        internal Action? AfterStart;
        internal Func<ProcResult> Result = () => new(7, "", "stderr only");
        public int Start(ActionScriptProcessLaunch request, Func<bool> cancelled) { Started = request; AfterStart?.Invoke(); return 123; }
        public void Open(string target, Func<bool> cancelled) => Opened = target;
        public ProcResult Run(ActionScriptProcessRun request, Func<bool> cancelled, Action<string> warn) { Ran = request; return Result(); }
        public void Dispose() => Disposed = true;
    }
    private static ActionFlowResult Run(string source, ActionFlowHost host, bool debug = false)
    {
        using var session = debug ? new ActionScriptDebugSession("process-run", source) : null;
        return new ActionRuntime().Run(new() { Id = "process-run", Name = "process run", Content = new ScriptOperation { Source = source, TimeoutSeconds = 0 } }, host with { ScriptDebug = session });
    }
    private static ActionFlowHost Host(Executor executor) => new() { OpenUrl = _ => { }, CreateScriptProcessExecutor = () => executor };
    [Fact]
    public void Start_copies_literal_argument_vectors_and_preserves_empty_unicode_quote_and_newline_arguments()
    {
        var executor = new Executor();
        var result = Run("int Main(){string[] args={\"a b\",\"\",\"\\\"q\\\"\",\"中文\",\"line\\nbreak\"};int pid=qk.Process.Start(\"tool.exe\",args,\"work dir\");args[0]=\"changed\";return pid;}", Host(executor));
        Assert.True(result.Completed, result.Failure?.Error); Assert.Equal(123, result.ReturnValue); Assert.Equal("tool.exe", executor.Started!.Executable); Assert.Equal("work dir", executor.Started.WorkingDirectory);
        Assert.Equal(new[] { "a b", "", "\"q\"", "中文", "line\nbreak" }, executor.Started.Arguments); Assert.Throws<NotSupportedException>(() => ((IList<string>)executor.Started.Arguments)[0] = "rewrite"); Assert.True(executor.Disposed);
    }
    [Fact]
    public void Open_passes_one_literal_target_without_shell_command_construction()
    {
        var executor = new Executor(); var result = Run("void Main()=>qk.Process.Open(\"https://example.invalid/?a=1&b=2\");", Host(executor));
        Assert.True(result.Completed, result.Failure?.Error); Assert.Equal("https://example.invalid/?a=1&b=2", executor.Opened); Assert.True(executor.Disposed);
    }
    [Fact]
    public void Run_returns_a_nonzero_exit_and_separate_streams_as_plain_data_and_state()
    {
        var executor = new Executor(); var result = Run("object Main(){var value=qk.Process.Run(\"tool\",new[]{\"literal argument\"},\"work\",\"gbk\",500);qk.State.Set(\"result\",value);return qk.State.Get<object>(\"result\");}", Host(executor));
        Assert.True(result.Completed, result.Failure?.Error); using var data = JsonDocument.Parse((string)result.ReturnValue!);
        Assert.Equal(7, data.RootElement.GetProperty("exitCode").GetInt32()); Assert.Equal("", data.RootElement.GetProperty("standardOutput").GetString()); Assert.Equal("stderr only", data.RootElement.GetProperty("standardError").GetString());
        Assert.Equal("gbk", executor.Ran!.Encoding); Assert.Equal(500, executor.Ran.TimeoutMs); Assert.Equal("literal argument", Assert.Single(executor.Ran.Launch.Arguments)); Assert.True(executor.Disposed);
    }
    [Theory]
    [InlineData("qk.Process.Start(\"\");")]
    [InlineData("qk.Process.Start(null);")]
    [InlineData("qk.Process.Start(\"tool\",new string[]{null});")]
    [InlineData("qk.Process.Start(\"tool\",new[]{\"bad\\0arg\"});")]
    [InlineData("qk.Process.Start(\"tool\",workingDirectory:null);")]
    [InlineData("qk.Process.Open(\" \");")]
    [InlineData("qk.Process.Open(\"bad\\0target\");")]
    [InlineData("qk.Process.Run(\"tool\",timeoutMs:-1);")]
    [InlineData("qk.Process.Run(\"tool\",encoding:\"invalid-encoding\");")]
    [InlineData("qk.Process.Run(\"tool\",encoding:null);")]
    public void Invalid_arguments_are_rejected_before_opening_the_executor(string body)
    {
        int opened = 0; var result = Run("void Main(){" + body + "}", new() { OpenUrl = _ => { }, CreateScriptProcessExecutor = () => { opened++; return new Executor(); } });
        Assert.Equal("INVALID_ARGUMENT", result.Failure?.ScriptError?.Code); Assert.Equal(0, opened);
    }
    [Theory]
    [InlineData("Start", "qk.Process.Start(\"tool\");")]
    [InlineData("Open", "qk.Process.Open(\"target\");")]
    [InlineData("Run", "qk.Process.Run(\"tool\");")]
    public void Missing_backends_fail_at_the_exact_member(string member, string body)
    {
        var result = Run("void Main(){\n    " + body + "\n}", new() { OpenUrl = _ => { } }); var error = result.Failure!.ScriptError!;
        Assert.Equal("HOST_UNAVAILABLE", error.Code); Assert.Equal("Process." + member, error.OperationId); Assert.Equal(2, error.Line); Assert.Equal(5, error.Column);
    }
    [Theory] [InlineData(false)] [InlineData(true)]
    public void Timeout_preserves_the_code_member_cause_and_original_location(bool debug)
    {
        var cause = new ActionScriptProcessException("PROCESS_TIMEOUT", "owned timeout"); var executor = new Executor { Result = () => throw cause };
        var result = Run("public static ProcResult Main()\n{\n return qk.Process.Run(\"tool\");\n}", Host(executor), debug); var error = result.Failure!.ScriptError!;
        Assert.Equal("PROCESS_TIMEOUT", error.Code); Assert.Equal("Process.Run", error.OperationId); Assert.Equal(3, error.Line); Assert.Equal(9, error.Column); Assert.Same(cause, Assert.IsType<ActionApiException>(error.InnerException).InnerException); Assert.True(executor.Disposed);
    }
    [Theory] [InlineData(524288, true)] [InlineData(524289, false)]
    public void The_api_also_enforces_the_stream_bound_on_injected_backends(int length, bool valid)
    {
        var executor = new Executor { Result = () => new(0, new string('x', length), "") }; var result = Run("int Main()=>qk.Process.Run(\"tool\").StandardOutput.Length;", Host(executor));
        Assert.Equal(valid, result.Completed); if (valid) Assert.Equal(length, result.ReturnValue); else Assert.Equal("LIMIT_EXCEEDED", result.Failure?.ScriptError?.Code); Assert.True(executor.Disposed);
    }
    [Fact]
    public void A_stop_after_Start_admission_does_not_invoke_Run_or_erase_the_existing_effect()
    {
        bool stopped = false; var executor = new Executor { AfterStart = () => stopped = true }; var result = Run("void Main(){try{qk.Process.Start(\"tool\");}finally{qk.Log(\"cleanup\");}}", Host(executor) with { IsCancelled = () => stopped });
        Assert.True(result.Cancelled); Assert.NotNull(executor.Started); Assert.Null(executor.Ran); Assert.True(executor.Disposed); Assert.Equal("cleanup", Assert.Single(result.ScriptLogs).Message);
    }
    [Fact]
    public void Pre_stop_never_opens_a_process_backend()
    {
        int opened = 0; var result = Run("void Main()=>qk.Process.Run(\"tool\");", new() { OpenUrl = _ => { }, IsCancelled = () => true, CreateScriptProcessExecutor = () => { opened++; return new Executor(); } }); Assert.True(result.Cancelled); Assert.Equal(0, opened);
    }
}
