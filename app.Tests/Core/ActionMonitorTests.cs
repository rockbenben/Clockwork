using System.Data;
using System.IO;
using System.Text.Json;
using Clockwork.Core;

namespace Clockwork.Tests.Core;

public class ActionMonitorTests
{
    internal static readonly ActionMonitorDevice Primary = new("screen-a", "Primary", "DISPLAY1", true, 0, 0, 1920, 1080, 0, 0, 1920, 1040, 96, 96);
    internal static readonly ActionMonitorDevice Other = new("screen-b", "Left", "DISPLAY2", false, -2560, -200, 2560, 1440, -2560, -200, 2560, 1400, 144, 144);
    internal sealed class Brightness : IActionMonitorBrightness
    {
        public double Value = 40; public int Reads, Writes, Disposals; public Exception? Error; public Action? OnWrite;
        public double Read() { Reads++; if (Error != null) throw Error; return Value; }
        public double Set(double percentage) { Writes++; OnWrite?.Invoke(); Value = Math.Round(percentage / 5) * 5; return Value; }
        public void Dispose() => Disposals++;
    }
    internal sealed class Source(params ActionMonitorDevice[] devices) : IActionMonitorSource
    {
        public IReadOnlyList<ActionMonitorDevice> Devices { get; } = devices.Length == 0 ? [Primary, Other] : devices;
        public string? MouseLogicalName { get; set; } = "DISPLAY2";
        public readonly Dictionary<string, Brightness> Levels = new() { ["screen-a"] = new(), ["screen-b"] = new() { Value = 95 } };
        public int Opens, Disposals;
        public IActionMonitorBrightness Open(ActionMonitorDevice device) { Opens++; return Levels[device.Id]; }
        public void Dispose() => Disposals++;
    }
    internal static ActionProgram Body(string operation = "get", string target = "primary")
    {
        var step = ActionModules.Create(ActionMonitor.Key); step.Inputs["operation"].Value = operation; step.Inputs["target"].Value = target;
        step.Inputs["screenId"].Value = "screen-b"; step.Inputs["stopIfFail"].Value = "false";
        step.Outputs = new() { ["isSuccess"] = "ok", ["results"] = "results", ["brightness"] = "value", ["screenId"] = "id", ["errMessage"] = "error" };
        return new() { Variables = [new() { Name = "ok", Type = ActionValueType.Boolean, DefaultValue = "true" }, new() { Name = "results", Type = ActionValueType.Table },
            new() { Name = "value", Type = ActionValueType.Number, DefaultValue = "17" }, new() { Name = "id", DefaultValue = "old" }, new() { Name = "error", DefaultValue = "old" }], Steps = [step] };
    }
    internal static ActionFlowHost Host(Source source) => new() { OpenUrl = _ => { }, CreateMonitorSource = _ => source };
    [Fact]
    public void Catalog_defaults_choices_and_conditional_ports_match_the_independent_target_snapshot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory); while (dir != null && !File.Exists(Path.Combine(dir.FullName, "app.Tests/Fixtures/QuickerMonitorContract.json"))) dir = dir.Parent; Assert.NotNull(dir);
        using var json = JsonDocument.Parse(File.ReadAllText(Path.Combine(dir.FullName, "app.Tests/Fixtures/QuickerMonitorContract.json"))); var root = json.RootElement;
        foreach (string direction in new[] { "inputs", "outputs" }) {
            var ports = direction == "inputs" ? ActionMonitor.Module.Inputs : ActionMonitor.Module.Outputs; var entries = root.GetProperty(direction).EnumerateArray().ToArray();
            Assert.Equal(entries.Select(e => e.GetProperty("key").GetString()), ports.Select(p => p.Key));
            foreach (var port in ports) {
                var entry = entries.Single(e => e.GetProperty("key").GetString() == port.Key);
                Assert.Equal(entry.GetProperty("type").GetString() switch { "Number" => ActionValueType.Number, "Integer" => ActionValueType.Integer, "Boolean" => ActionValueType.Boolean, "Table" => ActionValueType.Table, _ => ActionValueType.Text }, port.Type);
                if (direction == "inputs") { Assert.Equal(entry.GetProperty("defaultValue").GetString(), port.DefaultValue); Assert.Equal(entry.TryGetProperty("required", out var required) && required.GetBoolean(), port.Required); }
                foreach (string operation in ActionMonitor.Operations) foreach (string target in ActionMonitor.Targets) {
                    bool Expected(JsonElement item) {
                        if (item.TryGetProperty("visibleWhen", out var visible)) return visible.GetProperty("conditions").EnumerateArray().All(c => c.GetProperty("values").EnumerateArray().Any(v => v.GetString() == (c.GetProperty("fieldKey").GetString() == "operation" ? operation : target)));
                        if (item.TryGetProperty("validForList", out var modes)) { var values = modes.EnumerateArray().Select(v => v.GetString()).ToArray(); return values.Contains(values.Any(v => ActionMonitor.Operations.Contains(v!)) ? operation : target); }
                        return true;
                    }
                    Assert.Equal(Expected(entry), direction == "inputs" ? ActionMonitor.UsesInput(operation, target, port.Key) : ActionMonitor.UsesOutput(operation, target, port.Key));
                }
            }
        }
        foreach (string field in new[] { "operation", "target" }) Assert.Equal(root.GetProperty("selections").GetProperty(field).GetProperty("items").EnumerateArray().Select(e => e.GetProperty("value").GetString()), ActionMonitor.Choices(field).Select(c => c.Key));
        Assert.Equal("listMonitors", ActionModules.Create(ActionMonitor.Key).Inputs["operation"].Value); Assert.Equal("get", ActionMonitor.Module.Inputs[0].DefaultValue);
    }
    [Theory] [InlineData("listMonitors", "all")] [InlineData("getMonitor", "mouse")]
    public void Information_results_are_typed_preserve_negative_pixels_and_never_open_brightness(string operation, string target)
    {
        var source = new Source(); var body = Body(operation, target);
        foreach (string field in body.Steps[0].Inputs.Keys.Where(key => !ActionMonitor.UsesInput(operation, target, key))) body.Steps[0].Inputs[field].Value = "$= int.Parse(\"unused\")";
        var result = ActionFlowRunner.Run(body, Host(source)); Assert.True(result.Completed, result.Failure?.Error); Assert.Equal(true, result.Variables["ok"]);
        var table = Assert.IsType<DataTable>(result.Variables["results"]); Assert.Equal(operation == "listMonitors" ? 2 : 1, table.Rows.Count); Assert.Equal(-2560, table.Rows[table.Rows.Count - 1]["x"]);
        Assert.Equal(14, table.Columns.Count); Assert.Equal(0, source.Opens); Assert.Equal(1, source.Disposals); Assert.Equal(17d, result.Variables["value"]);
    }
    [Theory] [InlineData("primary", "screen-a", 40)] [InlineData("mouse", "screen-b", 95)] [InlineData("specified", "screen-b", 95)]
    public void A_single_target_produces_its_actual_id_and_read_brightness(string target, string id, double value)
    {
        var source = new Source(); var result = ActionFlowRunner.Run(Body(target: target), Host(source)); Assert.True(result.Completed, result.Failure?.Error);
        Assert.Equal(id, result.Variables["id"]); Assert.Equal(value, result.Variables["value"]); Assert.Equal(1, source.Levels[id].Disposals);
    }
    [Theory] [InlineData(-20, 0)] [InlineData(160, 100)] [InlineData(53, 55)]
    public void Set_clamps_the_requested_percentage_and_reports_readback_not_the_request(double requested, double actual)
    {
        var source = new Source(); var body = Body("set"); body.Steps[0].Inputs["targetBrightness"].Value = "$= " + requested;
        var result = ActionFlowRunner.Run(body, Host(source)); Assert.True(result.Completed, result.Failure?.Error); Assert.Equal(actual, result.Variables["value"]);
        var row = Assert.IsType<DataTable>(result.Variables["results"]).Rows[0]; Assert.Equal(Math.Clamp(requested, 0, 100), row["targetBrightness"]); Assert.Equal(actual, row["brightness"]);
    }
    [Fact]
    public void All_targets_are_processed_even_when_one_fails_and_prior_success_is_not_rolled_back()
    {
        var source = new Source(); source.Levels["screen-a"].Error = new IOException("unsupported");
        var body = Body("increase", "all"); body.Steps[0].Inputs["step"].Value = "10"; body.Steps[0].Inputs["stopIfFail"] = new() { Variable = "ok" };
        var result = ActionFlowRunner.Run(body, Host(source)); Assert.False(result.Completed); Assert.Equal(false, result.Variables["ok"]); Assert.Equal(2, source.Opens);
        Assert.Equal(100, source.Levels["screen-b"].Value); Assert.Equal(1, source.Levels["screen-a"].Disposals); Assert.Equal(1, source.Levels["screen-b"].Disposals);
        var table = Assert.IsType<DataTable>(result.Variables["results"]); Assert.Equal("error", table.Rows[0]["status"]); Assert.Equal(DBNull.Value, table.Rows[0]["brightness"]); Assert.Equal("success", table.Rows[1]["status"]);
        Assert.Equal(17d, result.Variables["value"]); Assert.Equal("old", result.Variables["id"]);
    }
    [Fact]
    public void A_failed_read_preserves_the_previous_scalar_instead_of_writing_zero()
    {
        var source = new Source(); source.Levels["screen-a"].Error = new IOException("unplugged"); var result = ActionFlowRunner.Run(Body(), Host(source));
        Assert.True(result.Completed); Assert.Equal(false, result.Variables["ok"]); Assert.Equal(17d, result.Variables["value"]); Assert.Contains("unplugged", result.Variables["error"].ToString());
    }
    [Theory] [InlineData("step", "$= 0", "increase")] [InlineData("step", "$= 101", "decrease")] [InlineData("targetBrightness", "$= double.NaN", "set")] [InlineData("screenId", "", "get")]
    public void Invalid_dynamic_fields_fail_before_native_admission(string field, string value, string operation)
    {
        var body = Body(operation, "specified"); body.Steps[0].Inputs[field].Value = value; bool called = false;
        var result = ActionFlowRunner.Run(body, new() { OpenUrl = _ => { }, CreateMonitorSource = _ => { called = true; return new Source(); } });
        Assert.False(result.Completed); Assert.False(called); Assert.Equal(field, result.Failure!.ExpressionError!.Field);
    }
    [Fact]
    public void Cancellation_after_a_write_prevents_late_outputs_but_still_releases_the_device()
    {
        var source = new Source(); bool stop = false; source.Levels["screen-a"].OnWrite = () => stop = true;
        var result = ActionFlowRunner.Run(Body("set"), new() { OpenUrl = _ => { }, IsCancelled = () => stop, CreateMonitorSource = _ => source });
        Assert.True(result.Cancelled); Assert.Equal(true, result.Variables["ok"]); Assert.Equal(17d, result.Variables["value"]); Assert.Equal(1, source.Levels["screen-a"].Disposals); Assert.Equal(1, source.Disposals);
    }
    [Fact]
    public void Missing_or_ambiguous_targets_do_not_fall_back_to_primary_or_change_hardware()
    {
        foreach (var source in new[] { new Source(Primary, Other with { IsPrimary = true }), new Source() { MouseLogicalName = null } }) {
            var result = ActionFlowRunner.Run(Body("set", source.MouseLogicalName == null ? "mouse" : "primary"), Host(source)); Assert.Equal(false, result.Variables["ok"]); Assert.Equal(0, source.Opens);
        }
        var body = Body("set", "specified"); body.Steps[0].Inputs["screenId"].Value = "gone"; var missing = new Source(); Assert.Equal(false, ActionFlowRunner.Run(body, Host(missing)).Variables["ok"]); Assert.Equal(0, missing.Opens);
    }
    [Fact]
    public void Requesting_unavailable_osd_fails_before_brightness_writes()
    {
        var body = Body("set"); body.Steps[0].Inputs["showOsd"].Value = "true"; var source = new Source(); var result = ActionFlowRunner.Run(body, Host(source));
        Assert.Equal(false, result.Variables["ok"]); Assert.Equal(0, source.Opens); Assert.Equal(40, source.Levels["screen-a"].Value);
    }
    [Fact]
    public void A_monitor_result_table_can_drive_each_dictionary_rows_and_if_without_reading_brightness()
    {
        var body = Body("listMonitors"); body.Variables.Add(new() { Name = "row", Type = ActionValueType.Dictionary });
        var each = ActionModules.Create(ActionEach.Key); each.Inputs["input"].Value = "$= {results}.Rows"; each.Outputs["item"] = "row";
        var branch = ActionModules.Create("sys:if"); branch.Inputs["condition"].Value = "$= (bool){row}[\"isPrimary\"]"; branch.Then = [ActionStepGroupTests.Open("primary")]; branch.Else = [ActionStepGroupTests.Open("secondary")]; each.Then = [branch]; body.Steps.Add(each);
        var source = new Source(); var urls = new List<string>(); var result = ActionFlowRunner.Run(body, Host(source) with { OpenUrl = urls.Add });
        Assert.True(result.Completed, result.Failure?.Error); Assert.Equal(new[] { "https://example.com/primary", "https://example.com/secondary" }, urls); Assert.Equal(0, source.Opens);
    }
    [Fact]
    public void Unknown_information_is_database_null_and_missing_hosts_still_return_a_typed_table()
    {
        var unknown = new Source(Primary with { DpiX = null, DpiY = null, Width = null });
        var result = ActionFlowRunner.Run(Body("listMonitors"), Host(unknown)); var table = Assert.IsType<DataTable>(result.Variables["results"]);
        Assert.Equal(DBNull.Value, table.Rows[0]["dpiX"]); Assert.Equal(DBNull.Value, table.Rows[0]["width"]);
        result = ActionFlowRunner.Run(Body(), new() { OpenUrl = _ => { } }); Assert.Equal(false, result.Variables["ok"]); Assert.Empty(Assert.IsType<DataTable>(result.Variables["results"]).Rows);
    }
}
