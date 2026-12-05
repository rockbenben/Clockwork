using System.IO;
using System.Text.Json;
using Clockwork.Core;

namespace Clockwork.Tests.Core;

public class ActionProcessInformationTests
{
    internal static readonly DateTime Started = new(2026, 1, 2, 3, 4, 5, DateTimeKind.Local);
    internal sealed class ProcessLease(int id = 42) : IActionProcessLease
    {
        public int Id => id;
        public string Path = @"C:\Apps\sample.exe";
        public ActionProcessMainWindow Window = new(1234, "Sample");
        public Exception? PathError, WindowError, TimeError;
        public Action? AfterPath;
        public int PathReads, TimeReads, WindowReads, Disposals;
        public string ReadPath() { PathReads++; if (PathError != null) throw PathError; AfterPath?.Invoke(); return Path; }
        public DateTime ReadStartTime() { TimeReads++; if (TimeError != null) throw TimeError; return Started; }
        public ActionProcessMainWindow ReadMainWindow() { WindowReads++; if (WindowError != null) throw WindowError; return Window; }
        public void Dispose() => Disposals++;
    }
    internal sealed class Source : IActionProcessSource
    {
        public IReadOnlyList<int> Ids = new[] { 42, 12 };
        public ProcessLease Lease = new();
        public int? Active = 42;
        public Exception? FindError, OpenError, CloseError;
        public Action? AfterFind;
        public ActionProcessQuery? Query;
        public (int Pid, string Name)? Opened;
        public int Finds, ForegroundReads, Opens, Disposals;
        public IReadOnlyList<int> Find(ActionProcessQuery query) { Finds++; Query = query; if (FindError != null) throw FindError; AfterFind?.Invoke(); return Ids; }
        public int? ForegroundPid() { ForegroundReads++; return Active; }
        public IActionProcessLease Open(int pid, string expectedName) { Opens++; Opened = (pid, expectedName); if (OpenError != null) throw OpenError; return Lease; }
        public void Dispose() { Disposals++; if (CloseError != null) throw CloseError; }
    }
    internal static ActionProgram Body(bool active = false)
    {
        var module = active ? ActionProcessInformation.ActiveModule : ActionProcessInformation.CheckModule;
        var step = ActionModules.Create(module.Key); if (!active) step.Inputs["process"].Value = "sample";
        step.Outputs = module.Outputs.ToDictionary(port => port.Key, port => port.Key);
        return new() { Variables = module.Outputs.Select(port => new ActionVariable { Name = port.Key, Type = port.Type, DefaultValue = port.Key switch {
            "isExists" => "true", "pid" => "99", "path" or "procName" or "mainwinTitle" => "previous", "startTime" => "2000-01-01T00:00:00", "pidList" => "[99]", _ => "",
        } }).ToList(), Steps = [step] };
    }
    internal static ActionFlowHost Host(Source source) => new() { OpenUrl = _ => { }, CreateProcessSource = _ => source };
    [Theory] [InlineData(false)] [InlineData(true)]
    public void Ports_types_required_fields_and_defaults_match_the_independent_target_snapshot(bool active)
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory); while (dir != null && !File.Exists(System.IO.Path.Combine(dir.FullName, "app.Tests/Fixtures/QuickerProcessInformationContract.json"))) dir = dir.Parent;
        Assert.NotNull(dir); using var snapshot = JsonDocument.Parse(File.ReadAllText(System.IO.Path.Combine(dir.FullName, "app.Tests/Fixtures/QuickerProcessInformationContract.json")));
        var module = active ? ActionProcessInformation.ActiveModule : ActionProcessInformation.CheckModule; var contract = snapshot.RootElement.GetProperty(active ? "active" : "check");
        Assert.Equal(contract.GetProperty("key").GetString(), module.Key);
        foreach (string direction in new[] { "inputs", "outputs" }) {
            var ports = direction == "inputs" ? module.Inputs : module.Outputs; var expected = contract.GetProperty(direction).EnumerateArray().ToArray();
            Assert.Equal(expected.Select(port => port.GetProperty("key").GetString()), ports.Select(port => port.Key));
            foreach (var port in ports) {
                var entry = expected.Single(item => item.GetProperty("key").GetString() == port.Key);
                Assert.Equal(Enum.Parse<ActionValueType>(entry.GetProperty("type").GetString()!), port.Type);
                if (direction == "inputs") { Assert.Equal(entry.GetProperty("defaultValue").GetString(), port.DefaultValue); Assert.Equal(entry.TryGetProperty("required", out var required) && required.GetBoolean(), port.Required); }
            }
        }
    }
    [Theory] [InlineData(" sample.EXE ", "sample", null)] [InlineData("sample", "sample", null)] [InlineData("42", "", 42)] [InlineData("00042", "", 42)] [InlineData("0", "", 0)] [InlineData("123.exe", "123", null)]
    public void Queries_normalize_names_and_parse_only_decimal_pid_values(string text, string name, int? pid)
        => Assert.Equal(new ActionProcessQuery(name, pid), ActionProcessInformation.Query(text));
    [Theory] [InlineData("")] [InlineData(" ")] [InlineData(".exe")] [InlineData("-1")] [InlineData("+42")] [InlineData("2147483648")]
    [InlineData("sample\nother")] [InlineData("*.exe")] [InlineData("C:\\Apps\\sample.exe")] [InlineData("name/child")]
    public void Invalid_queries_report_the_actual_input_field_without_native_admission(string text)
    {
        var body = Body(); body.Steps[0].Inputs["process"].Value = "$= " + JsonSerializer.Serialize(text); bool admitted = false;
        var result = ActionFlowRunner.Run(body, Host(new()) with { CreateProcessSource = _ => { admitted = true; return new Source(); } });
        Assert.False(result.Completed); Assert.False(admitted); Assert.Equal("process", result.Failure!.ExpressionError!.Field);
    }
    [Fact]
    public void Required_literal_input_is_rejected_before_execution_and_a_numeric_executable_name_remains_a_name()
    {
        var body = Body(); body.Steps[0].Inputs["process"].Value = "";
        Assert.Equal("process", Assert.Throws<ActionExpressionException>(() => ActionProgramValidator.Validate(body)).Field);
        var source = new Source(); source.Lease.Path = @"C:\Apps\123.exe"; body.Steps[0].Inputs["process"].Value = "123.exe";
        var result = ActionFlowRunner.Run(body, Host(source)); Assert.True(result.Completed, result.Failure?.Error); Assert.Equal(new ActionProcessQuery("123"), source.Query);
    }
    [Fact]
    public void Not_found_is_success_clears_existence_and_the_list_and_preserves_unavailable_details()
    {
        var source = new Source { Ids = [] }; var result = ActionFlowRunner.Run(Body(), Host(source));
        Assert.True(result.Completed, result.Failure?.Error); Assert.Equal(true, result.Variables["isSuccess"]); Assert.Equal(false, result.Variables["isExists"]);
        Assert.Empty(Assert.IsAssignableFrom<IEnumerable<object>>(result.Variables["pidList"])); Assert.Equal(99L, result.Variables["pid"]); Assert.Equal("previous", result.Variables["path"]);
        Assert.Equal(0, source.Opens); Assert.Equal(1, source.Disposals);
    }
    [Fact]
    public void The_first_match_supplies_details_without_sorting_or_reading_other_processes()
    {
        var source = new Source(); var result = ActionFlowRunner.Run(Body(), Host(source));
        Assert.True(result.Completed, result.Failure?.Error); Assert.Equal(42L, result.Variables["pid"]); Assert.Equal(new object[] { 42L, 12L }, Assert.IsAssignableFrom<IEnumerable<object>>(result.Variables["pidList"]));
        Assert.Equal(@"C:\Apps\sample.exe", result.Variables["path"]); Assert.Equal(1234L, result.Variables["mainWinHandle"]); Assert.Equal("Sample", result.Variables["mainwinTitle"]); Assert.Equal(Started, result.Variables["startTime"]);
        Assert.Equal((42, "sample"), source.Opened); Assert.Equal(1, source.Opens); Assert.Equal(1, source.Lease.Disposals); Assert.Equal(1, source.Disposals);
    }
    [Theory] [InlineData(true)] [InlineData(false)]
    public void Partial_failure_keeps_known_existence_and_details_and_obeys_the_resolved_stop_policy(bool stop)
    {
        var source = new Source(); source.Lease.PathError = new UnauthorizedAccessException("access denied"); var body = Body(); body.Steps[0].Inputs["stopIfFail"].Value = stop.ToString().ToLowerInvariant();
        var result = ActionFlowRunner.Run(body, Host(source)); Assert.Equal(!stop, result.Completed); Assert.Equal(false, result.Variables["isSuccess"]); Assert.Equal(true, result.Variables["isExists"]);
        Assert.Equal(42L, result.Variables["pid"]); Assert.Equal("previous", result.Variables["path"]); Assert.Equal(Started, result.Variables["startTime"]); Assert.Equal("Sample", result.Variables["mainwinTitle"]);
        Assert.Contains("access denied", Assert.Single(result.Events).Error); Assert.Equal(1, source.Lease.Disposals); Assert.Equal(1, source.Disposals);
    }
    [Fact]
    public void Enumeration_failure_does_not_claim_that_a_process_is_absent()
    {
        var source = new Source { FindError = new IOException("enumeration failed") }; var result = ActionFlowRunner.Run(Body(), Host(source));
        Assert.False(result.Completed); Assert.Equal(true, result.Variables["isExists"]); Assert.Equal(new object[] { 99d }, Assert.IsAssignableFrom<IEnumerable<object>>(result.Variables["pidList"])); Assert.Equal(0, source.Opens); Assert.Equal(1, source.Disposals);
    }
    [Fact]
    public void An_open_failure_preserves_the_confirmed_pid_and_does_not_fall_back_to_another_match()
    {
        var source = new Source { OpenError = new IOException("process exited") }; var result = ActionFlowRunner.Run(Body(), Host(source));
        Assert.False(result.Completed); Assert.Equal(true, result.Variables["isExists"]); Assert.Equal(42L, result.Variables["pid"]); Assert.Equal(1, source.Opens); Assert.Equal(1, source.Disposals);
    }
    [Theory] [InlineData("ids")] [InlineData("pid")] [InlineData("name")] [InlineData("window")]
    public void Inconsistent_source_data_fails_instead_of_fabricating_details(string kind)
    {
        var source = new Source();
        if (kind == "ids") source.Ids = [42, 42]; if (kind == "pid") source.Lease = new(12);
        if (kind == "name") source.Lease.Path = @"C:\Apps\another.exe"; if (kind == "window") source.Lease.Window = new(0, "wrong");
        var result = ActionFlowRunner.Run(Body(), Host(source)); Assert.False(result.Completed); Assert.Equal(false, result.Variables["isSuccess"]);
        if (kind == "name") { Assert.Equal("previous", result.Variables["path"]); Assert.Equal(0, source.Lease.WindowReads); }
        if (kind == "window") Assert.Equal("previous", result.Variables["mainwinTitle"]);
        Assert.Equal(1, source.Disposals);
    }
    [Theory] [InlineData(false)] [InlineData(true)]
    public void Cancellation_after_native_reads_suppresses_all_output_commits_and_disposes_owned_resources(bool afterOpen)
    {
        bool stop = false; var source = new Source(); if (afterOpen) source.Lease.AfterPath = () => stop = true; else source.AfterFind = () => stop = true;
        var result = ActionFlowRunner.Run(Body(), Host(source) with { IsCancelled = () => stop });
        Assert.True(result.Cancelled); Assert.Equal(99L, result.Variables["pid"]); Assert.Equal("previous", result.Variables["path"]); Assert.Equal(1, source.Disposals); Assert.Equal(afterOpen ? 1 : 0, source.Lease.Disposals);
    }
    [Fact]
    public void Foreground_query_samples_once_and_reads_only_the_captured_process_identity()
    {
        var source = new Source(); var result = ActionFlowRunner.Run(Body(true), Host(source));
        Assert.True(result.Completed, result.Failure?.Error); Assert.Equal("sample", result.Variables["procName"]); Assert.Equal(42L, result.Variables["pid"]);
        Assert.Equal(1, source.ForegroundReads); Assert.Equal(0, source.Finds); Assert.Equal((42, ""), source.Opened); Assert.Equal(0, source.Lease.TimeReads); Assert.Equal(0, source.Lease.WindowReads);
    }
    [Theory] [InlineData(false)] [InlineData(true)]
    public void Missing_foreground_or_denied_path_returns_failure_without_clearing_unavailable_values(bool denied)
    {
        var source = new Source { Active = denied ? 42 : null }; if (denied) source.Lease.PathError = new UnauthorizedAccessException("denied");
        var result = ActionFlowRunner.Run(Body(true), Host(source)); Assert.False(result.Completed); Assert.Equal("previous", result.Variables["path"]); Assert.Equal("previous", result.Variables["procName"]); Assert.Equal(denied ? 42L : 99L, result.Variables["pid"]);
    }
    [Fact]
    public void Process_id_lists_flow_through_each_dynamic_pid_binding_and_a_conditional()
    {
        var body = Body(); body.Variables.Add(new() { Name = "currentId", Type = ActionValueType.Integer }); body.Variables.Add(new() { Name = "found", Type = ActionValueType.Boolean });
        var each = ActionModules.Create(ActionEach.Key); each.Inputs["input"] = new() { Variable = "pidList" }; each.Outputs["item"] = "currentId";
        var check = ActionModules.Create(ActionProcessInformation.CheckKey); check.Inputs["process"].Value = "$= {currentId}.ToString()"; check.Outputs["isExists"] = "found";
        var branch = ActionModules.Create("sys:if"); branch.Inputs["condition"] = new() { Variable = "found" }; branch.Then = [ActionStepGroupTests.Open("running")]; branch.Else = [ActionStepGroupTests.Open("missing")]; each.Then = [check, branch]; body.Steps.Add(each);
        int sources = 0; var urls = new List<string>(); var result = ActionFlowRunner.Run(body, Host(new()) with { OpenUrl = urls.Add, CreateProcessSource = _ => ++sources switch {
            1 => new Source(), 2 => new Source { Ids = [42] }, _ => new Source { Ids = [] },
        } });
        Assert.True(result.Completed, result.Failure?.Error); Assert.Equal(new[] { "https://example.com/running", "https://example.com/missing" }, urls);
    }
    [Fact]
    public void Independent_metadata_failures_are_aggregated_without_clearing_other_fields()
    {
        var source = new Source(); source.Lease.TimeError = new IOException("time failed"); source.Lease.WindowError = new IOException("caption failed");
        var result = ActionFlowRunner.Run(Body(), Host(source)); Assert.False(result.Completed); Assert.Equal(source.Lease.Path, result.Variables["path"]);
        Assert.Contains("time failed", result.Failure!.Error); Assert.Contains("caption failed", result.Failure.Error); Assert.Equal("previous", result.Variables["mainwinTitle"]); Assert.Equal(1, source.Lease.Disposals);
    }
    [Fact]
    public void Missing_host_and_source_cleanup_failure_are_reported()
    {
        var result = ActionFlowRunner.Run(Body(), new() { OpenUrl = _ => { } }); Assert.False(result.Completed); Assert.Equal(false, result.Variables["isSuccess"]);
        var source = new Source { CloseError = new IOException("source cleanup") }; result = ActionFlowRunner.Run(Body(), Host(source)); Assert.False(result.Completed); Assert.Contains("source cleanup", result.Failure!.Error); Assert.Equal(1, source.Lease.Disposals);
    }
}
