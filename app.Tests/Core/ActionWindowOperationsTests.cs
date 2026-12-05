using System.IO;
using System.Text.Json;
using Clockwork.Core;

namespace Clockwork.Tests.Core;

public class ActionWindowOperationsTests
{
    internal sealed class Host : IActionWindowOperations
    {
        public readonly List<ActionWindowOperationCommand> Commands = [];
        public Action? During; public bool Fail;
        public ActionModuleResult Execute(ActionWindowOperationCommand command, Func<bool> cancelled)
        {
            Commands.Add(command); During?.Invoke(); if (Fail) throw new InvalidOperationException("native failure");
            var outputs = new Dictionary<string, object>();
            if (command.Type == "toggleTopMost") outputs["isTopmost"] = true;
            return new(true, outputs);
        }
    }
    internal static ActionProgramStep Step(string mode)
    {
        var step = ActionModules.Create(ActionWindowOperations.Key); step.Inputs["type"].Value = mode; step.Outputs["isSuccess"] = "ok"; return step;
    }
    internal static ActionProgram Program(params ActionProgramStep[] steps) => new() {
        Variables = [new() { Name = "ok", Type = ActionValueType.Boolean }, new() { Name = "top", Type = ActionValueType.Boolean }, new() { Name = "n", Type = ActionValueType.Integer, DefaultValue = "12" }], Steps = steps.ToList() };
    [Fact]
    public void Implemented_subset_matches_target_ports_defaults_choices_and_mode_conditions()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "app.Tests", "Fixtures", "QuickerWindowOperationsContract.json"))) dir = dir.Parent;
        Assert.NotNull(dir); using var json = JsonDocument.Parse(File.ReadAllText(Path.Combine(dir.FullName, "app.Tests", "Fixtures", "QuickerWindowOperationsContract.json")));
        var root = json.RootElement; Assert.Equal(ActionWindowOperations.Key, root.GetProperty("key").GetString());
        foreach (var (name, ports) in new[] { ("inputs", ActionWindowOperations.Module.Inputs), ("outputs", ActionWindowOperations.Module.Outputs) })
        {
            var catalog = root.GetProperty(name).EnumerateArray().Where(p => !p.TryGetProperty("validForList", out var list) || list.EnumerateArray().Any(v => ActionWindowOperations.Modes.Contains(v.GetString()))).ToArray();
            Assert.Equal(catalog.Select(p => p.GetProperty("key").GetString()), ports.Select(p => p.Key));
            for (int i = 0; i < ports.Length; i++) {
                string type = catalog[i].GetProperty("type").GetString()!; Assert.Equal(type == "Enum" ? ActionValueType.Text : Enum.Parse<ActionValueType>(type), ports[i].Type);
                if (name == "inputs") Assert.Equal(catalog[i].GetProperty("defaultValue").GetString(), ports[i].DefaultValue);
                foreach (string mode in ActionWindowOperations.Modes) Assert.Equal(!catalog[i].TryGetProperty("validForList", out var modes) || modes.EnumerateArray().Any(v => v.GetString() == mode), ActionWindowOperations.Uses(mode, ports[i].Key, name == "outputs"));
            }
        }
        foreach (string key in new[] { "type", "showCmd", "switchSimilarDirection", "edgeAutoHideAction", "edgeAutoHideEdge" }) Assert.Equal(root.GetProperty("selections").GetProperty(key).GetProperty("items").EnumerateArray()
            .Select(v => v.GetProperty("value").GetString()).Where(v => key != "type" || ActionWindowOperations.Modes.Contains(v)), ActionWindowOperations.Choices(key).Select(c => c.Key));
    }
    [Theory]
    [InlineData("move")] [InlineData("move_ex")] [InlineData("setTopmost")] [InlineData("toggleTopMost")] [InlineData("removeTopmost")] [InlineData("setBottom")]
    [InlineData("switchSimilar")] [InlineData("closeSimilar")] [InlineData("minimizeSimilar")] [InlineData("restoreSimilar")]
    [InlineData("edgeAutoHide")] [InlineData("show")] [InlineData("SET_FOREGROUND")] [InlineData("close")] [InlineData("kill")] [InlineData("set_trans")] [InlineData("setBorderColor")]
    public void All_implemented_modes_evaluate_only_active_inputs_and_dispatch_through_the_new_host(string mode)
    {
        var step = Step(mode); foreach (var p in ActionWindowOperations.Module.Inputs.Where(p => !ActionWindowOperations.Uses(mode, p.Key))) step.Inputs[p.Key].Value = "$= throw new Exception(\"inactive\")";
        var native = new Host(); var result = ActionFlowRunner.Run(Program(step), new() { OpenUrl = _ => Assert.Fail("no URL"), CreateWindowOperations = () => native });
        Assert.True(result.Completed); Assert.True((bool)result.Variables["ok"]); Assert.Equal(mode, Assert.Single(native.Commands).Type); Assert.Equal(0, native.Commands[0].Handle);
    }
    [Fact]
    public void Expressions_are_evaluated_again_at_each_step_and_typed_bindings_reach_commands()
    {
        var first = Step("move"); first.Inputs["x"].Value = "$= (int){n} + 5"; first.Inputs["width"].Value = "-999"; first.Inputs["hWnd"].Value = "42";
        var assign = ActionModules.Create("sys:assign"); assign.Inputs["input"].Value = "20"; assign.Outputs["output"] = "n";
        var second = Step("move"); second.Inputs["x"].Variable = "n"; second.Inputs["area"].Value = "$= throw new Exception()";
        var native = new Host(); var result = ActionFlowRunner.Run(Program(first, assign, second), new() { OpenUrl = _ => { }, CreateWindowOperations = () => native });
        Assert.True(result.Completed); Assert.Equal(new[] { 17, 20 }, native.Commands.Select(c => c.X)); Assert.Equal(-1L, native.Commands[0].Width); Assert.Equal(42, native.Commands[0].Handle);
    }
    [Theory]
    [InlineData("move", "x", "$= 2147483648L")] [InlineData("move", "height", "$= 2147483648L")]
    [InlineData("move_ex", "area", "$= \"0,0,20\"")] [InlineData("set_trans", "alpha", "$= \"256\"")]
    [InlineData("setBorderColor", "borderColor", "$= \"red\"")] [InlineData("show", "showCmd", "$= \"7\"")]
    [InlineData("close", "hWnd", "$= \"not a handle\"")]
    public void Bad_expression_results_point_to_the_exact_field_before_any_native_access(string mode, string field, string expression)
    {
        var step = Step(mode); step.Inputs[field].Value = expression;
        var result = ActionFlowRunner.Run(Program(step), new() { OpenUrl = _ => { }, CreateWindowOperations = () => throw new Exception("unexpected native access") });
        Assert.False(result.Completed); Assert.Equal(field, Assert.Single(result.Events).ExpressionError?.Field); Assert.Equal(step.Id, result.Events[0].StepId);
    }
    [Fact]
    public void Found_window_handle_flows_through_If_to_a_bound_operation_without_recapturing_foreground()
    {
        var query = ActionModules.Create(ActionWindowInformation.Key); query.Inputs["which"].Value = "fromHwnd"; query.Inputs["hWnd"].Value = "1";
        query.Outputs["handle"] = "target"; query.Outputs["isSuccess"] = "found";
        var branch = ActionModules.Create("sys:if"); branch.Inputs["condition"].Value = "$= {found} && {target} != 0";
        var operation = Step("setBorderColor"); operation.Inputs["hWnd"].Variable = "target"; operation.Inputs["borderColor"].Value = "$= \"#80123456\""; branch.Then.Add(operation);
        var program = Program(query, branch); program.Variables.Add(new() { Name = "target", Type = ActionValueType.Integer }); program.Variables.Add(new() { Name = "found", Type = ActionValueType.Boolean });
        var native = new Host(); var result = ActionFlowRunner.Run(program, new() { OpenUrl = _ => Assert.Fail("no URL"), CreateWindowInformation = () => new ActionWindowInformationTests.Source(), CreateWindowOperations = () => native });
        Assert.True(result.Completed); Assert.True((bool)result.Variables["ok"]); var command = Assert.Single(native.Commands); Assert.Equal(1, command.Handle); Assert.Equal("#123456", command.Border.Text);
    }
    [Fact]
    public void Failure_can_continue_without_overwriting_the_other_result_and_stop_cancels_before_outputs()
    {
        var step = Step("toggleTopMost"); step.Outputs["isTopmost"] = "top"; step.Inputs["stopIfFail"].Value = "false";
        var program = Program(step); program.Variables.Single(v => v.Name == "top").DefaultValue = "true";
        var result = ActionFlowRunner.Run(program, new() { OpenUrl = _ => { }, CreateWindowOperations = () => new Host { Fail = true } });
        Assert.True(result.Completed); Assert.False((bool)result.Variables["ok"]); Assert.True((bool)result.Variables["top"]);
        step.Inputs["stopIfFail"].Value = "true"; Assert.False(ActionFlowRunner.Run(program, new() { OpenUrl = _ => { }, CreateWindowOperations = () => new Host { Fail = true } }).Completed);
        bool stop = false; program.Variables.Single(v => v.Name == "ok").DefaultValue = "true";
        result = ActionFlowRunner.Run(program, new() { OpenUrl = _ => { }, IsCancelled = () => stop, CreateWindowOperations = () => new Host { During = () => stop = true } });
        Assert.True(result.Cancelled); Assert.True((bool)result.Variables["ok"]); Assert.True((bool)result.Variables["top"]);
    }
    [Theory]
    [InlineData("test")]
    public void Pending_or_undefined_operations_never_fall_back_to_the_old_runner(string mode)
    {
        var result = ActionWindowOperations.Execute(new(mode, 0), () => throw new Exception("unexpected host"), () => false);
        Assert.False(result.Success); Assert.Contains(mode, result.Error); Assert.Single(result.Outputs); Assert.False((bool)result.Outputs["isSuccess"]);
    }
    [Fact]
    public void Enhanced_coordinates_mix_absolute_pixels_and_monitor_work_area_percentages()
    {
        var work = new ActionWindowRect(-1920, 40, 0, 1080);
        Assert.Equal(new(-960, 40, 0, 1080), ActionWindowOperations.AreaRect(ActionWindowOperations.ParseArea("50%,0%,100%,100%"), work));
        Assert.Equal(new(-1000, 300, 0, 1080), ActionWindowOperations.AreaRect(ActionWindowOperations.ParseArea("-1000,25%,100%,100%"), work));
        Assert.Equal(new(12, 13, 112, 213), ActionWindowOperations.MoveRect(new("move", 0) { X = 12, Y = 13, Width = -1, Height = -2 }, new(0, 0, 100, 200)));
        Assert.ThrowsAny<Exception>(() => ActionWindowOperations.AreaRect(ActionWindowOperations.ParseArea("100,0,0,100"), work));
        Assert.ThrowsAny<Exception>(() => ActionWindowOperations.ParseArea("NaN,0,0,0"));
    }
    [Theory]
    [InlineData("0", 200, 0)] [InlineData("255", 0, 255)] [InlineData("+20", 250, 255)] [InlineData("-30", 20, 0)]
    [InlineData("+9223372036854775807", 1, 255)] [InlineData("-9223372036854775808", 255, 0)]
    public void Opacity_absolute_relative_and_saturation_are_distinct(string text, byte current, byte expected)
        => Assert.Equal(expected, ActionWindowOperations.Alpha(ActionWindowOperations.ParseAlpha(text), current));
    [Theory]
    [InlineData("", 0xffffffff, "")] [InlineData(" none ", 0xfffffffe, "none")]
    [InlineData("#123456", 0x563412, "#123456")] [InlineData("#80123456", 0x563412, "#123456")]
    public void Border_colors_normalize_rgb_and_convert_to_native_colorref(string text, uint expected, string display)
        => Assert.Equal(new(expected, display), ActionWindowOperations.ParseBorder(text));
}
