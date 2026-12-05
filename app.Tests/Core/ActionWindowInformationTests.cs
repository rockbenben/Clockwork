using System.IO;
using System.Text.Json;
using Clockwork.Core;

namespace Clockwork.Tests.Core;

public class ActionWindowInformationTests
{
    internal sealed class Source : IActionWindowInformationSource
    {
        public readonly Dictionary<long, ActionWindowNode> Nodes = new() {
            [1] = Node(1, "Main", "Frame", 42, 0), [2] = Node(2, "Child", "Button", 42, 1),
            [3] = Node(3, "Grandchild", "Edit", 42, 2), [4] = Node(4, "Other", "Frame", 77, 0, visible: false) };
        public long Fore = 1, Point = 3, FoundTop = 1, FoundChild = 2;
        public List<long> Top = [4, 1], Descendants = [2, 3];
        public int TopFinds, Enumerations, PointQueries, Reads, Appearances;
        public bool? IncludeBorder;
        public Action? OnRead { get; set; }
        public static ActionWindowNode Node(long handle, string title, string name, uint pid, long parent, bool visible = true)
            => new(handle, title, name, pid, pid == 42 ? "App" : "Other", "C:\\App.exe", parent, visible);
        public long Foreground() => Fore;
        public long Pointed() { PointQueries++; return Point; }
        public long Ancestor(long handle, bool owner = false) => owner ? 9 : handle == 4 ? 4 : 1;
        public long FindTopCandidate(string className) { TopFinds++; return FoundTop; }
        public long FindChildCandidate(long parent, long after, string className) => after == 0 ? FoundChild : 0;
        public IReadOnlyList<long> TopWindows(Func<bool> cancelled) { Enumerations++; return Top; }
        public IReadOnlyList<long> Children(long parent, Func<bool> cancelled) => parent == 1 ? Descendants : parent == 2 ? new long[] { 3 } : [];
        public ActionWindowNode? Read(long handle) { Reads++; OnRead?.Invoke(); return Nodes.GetValueOrDefault(handle); }
        public ActionWindowAppearance Appearance(long handle, bool includeInvisibleBorder)
        {
            Appearances++; IncludeBorder = includeInvisibleBorder; return new(new(-200, -100, 200, 300), true, 3, 128, "#123456");
        }
    }
    internal static ActionWindowInformationRequest Request(string mode = "foreground") => new(mode, 0, "", "", "", "default", true, false, false);
    private static ActionModuleResult Run(ActionWindowInformationRequest request, Source source, ActionPointerSnapshot? pointer = null, Func<Func<bool>, long>? pick = null, IReadOnlySet<string>? bound = null)
        => ActionWindowInformation.Execute(request, () => source, pick, pointer, true, () => false, bound);
    internal static ActionProgramStep Step(string mode)
    {
        var step = ActionModules.Create(ActionWindowInformation.Key); step.Inputs["which"].Value = mode;
        foreach (var port in ActionWindowInformation.Module.Outputs.Where(p => ActionWindowInformation.Uses(mode, p.Key, true))) step.Outputs[port.Key] = "v_" + port.Key;
        return step;
    }
    internal static ActionProgram Program(params ActionProgramStep[] steps) => new() {
        Variables = ActionWindowInformation.Module.Outputs.Select(p => new ActionVariable { Name = "v_" + p.Key, Type = p.Type }).ToList(), Steps = steps.ToList() };
    [Fact]
    public void Contract_pins_all_ports_defaults_modes_and_active_field_matrices()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "app.Tests", "Fixtures", "QuickerWindowInformationContract.json"))) dir = dir.Parent;
        Assert.NotNull(dir); using var catalog = JsonDocument.Parse(File.ReadAllText(Path.Combine(dir.FullName, "app.Tests", "Fixtures", "QuickerWindowInformationContract.json")));
        Assert.Equal(ActionWindowInformation.Key, catalog.RootElement.GetProperty("key").GetString());
        foreach (var (name, ports) in new[] { ("inputs", ActionWindowInformation.Module.Inputs), ("outputs", ActionWindowInformation.Module.Outputs) })
        {
            var defined = catalog.RootElement.GetProperty(name).EnumerateArray().ToArray(); Assert.Equal(defined.Select(p => p.GetProperty("key").GetString()), ports.Select(p => p.Key));
            for (int i = 0; i < ports.Length; i++)
            {
                string type = defined[i].GetProperty("type").GetString()!;
                Assert.Equal(type == "Dict" ? ActionValueType.Dictionary : type == "Enum" ? ActionValueType.Text : Enum.Parse<ActionValueType>(type), ports[i].Type);
                if (name == "inputs") Assert.Equal(defined[i].GetProperty("defaultValue").GetString(), ports[i].DefaultValue);
                foreach (string mode in ActionWindowInformation.Modes)
                {
                    bool expected = !defined[i].TryGetProperty("validForList", out var list) || list.EnumerateArray().Any(p => p.GetString() == mode);
                    Assert.Equal(expected, ActionWindowInformation.Uses(mode, ports[i].Key, name == "outputs"));
                }
            }
        }
        foreach (string key in new[] { "which", "onlyVisible" }) Assert.Equal(catalog.RootElement.GetProperty("selections").GetProperty(key).GetProperty("items").EnumerateArray()
            .Select(p => p.GetProperty("value").GetString()), ActionWindowInformation.Choices(key).Select(p => p.Key));
    }
    [Theory]
    [InlineData("foreground", 1)] [InlineData("fromHwnd", 1)] [InlineData("pointing", 2)] [InlineData("pointing_root", 1)]
    [InlineData("pointing_now", 3)] [InlineData("pointing_now_root", 1)] [InlineData("selectWindow", 4)]
    public void Direct_modes_use_their_own_target_and_never_substitute_a_different_context(string mode, long expected)
    {
        var source = new Source(); var result = Run(Request(mode), source, new(2, 1), _ => 4);
        Assert.True(result.Success); Assert.Equal(expected, result.Outputs["handle"]);
        Assert.Equal(mode.StartsWith("pointing_now", StringComparison.Ordinal) ? 1 : 0, source.PointQueries);
    }
    [Fact]
    public void Explicit_handle_overrides_foreground_and_zero_or_empty_literals_use_foreground()
    {
        Assert.Equal(2L, Run(Request("fromHwnd") with { Handle = 2 }, new()).Outputs["handle"]);
        var step = Step("fromHwnd"); Assert.Equal("", step.Inputs["hWnd"].Value);
        var result = ActionFlowRunner.Run(Program(step), new() { OpenUrl = _ => Assert.Fail("side effect"), CreateWindowInformation = () => new Source() });
        Assert.True(result.Completed); Assert.Equal(1L, result.Variables["v_handle"]);
    }
    [Fact]
    public void Full_single_window_outputs_keep_physical_bounds_types_and_owned_border_color()
    {
        var result = Run(Request() with { IncludeInvisibleBorder = true }, new());
        Assert.Equal("-200,-100,200,300,400,400", result.Outputs["rect"]); Assert.Equal("-200,-100,200,300", result.Outputs["rectNoSize"]);
        var rect = Assert.IsType<Dictionary<string, object>>(result.Outputs["rectDict"]); Assert.Equal(-200L, rect["Left"]); Assert.Equal(400L, rect["Height"]);
        Assert.Equal(42L, result.Outputs["pid"]); Assert.Equal(9L, result.Outputs["rootOwner"]); Assert.Equal(3L, result.Outputs["showState"]);
        Assert.Equal(128L, result.Outputs["alpha"]); Assert.Equal("#123456", result.Outputs["borderColor"]);
    }
    [Fact]
    public void Literal_unfiltered_find_uses_FindWindow_and_can_return_a_hidden_window()
    {
        var source = new Source { FoundTop = 4 }; var result = Run(Request("findWindow") with { WindowName = "Other" }, source);
        Assert.True(result.Success); Assert.Equal(4L, result.Outputs["handle"]); Assert.Equal(1, source.TopFinds); Assert.Equal(0, source.Enumerations);
    }
    [Theory]
    [InlineData("App.exe")] [InlineData("app")] [InlineData("42")]
    public void Process_name_or_PID_requires_visibility_by_default_and_supports_explicit_override(string process)
    {
        var source = new Source(); source.Nodes[1] = source.Nodes[1] with { Visible = false };
        var request = Request("findWindow") with { Process = process }; var result = Run(request, source);
        Assert.False(result.Success); Assert.Equal(0, source.TopFinds);
        result = Run(request with { OnlyVisible = "0" }, source); Assert.True(result.Success); Assert.Equal(1L, result.Outputs["handle"]);
    }
    [Fact]
    public void Top_level_lists_support_title_requirements_exact_matching_and_empty_successful_results()
    {
        var source = new Source(); source.Nodes[4] = source.Nodes[4] with { Title = "" };
        var result = Run(Request("top_windows"), source); Assert.True(result.Success); Assert.Single(Assert.IsType<Dictionary<string, object>>(result.Outputs["topLevelWindows"]));
        result = Run(Request("top_windows") with { ClassName = "NotThere" }, source); Assert.True(result.Success); Assert.Empty(Assert.IsType<Dictionary<string, object>>(result.Outputs["topLevelWindows"]));
        result = Run(Request("top_windows") with { RequireTitle = false }, source); Assert.Equal(2, Assert.IsType<Dictionary<string, object>>(result.Outputs["topLevelWindows"]).Count);
    }
    [Fact]
    public void Regex_search_matches_both_fields_and_does_not_use_literal_native_find()
    {
        var source = new Source(); var result = Run(Request("findWindow") with { Regex = true, ClassName = "^Fra", WindowName = "(?i)^ma" }, source);
        Assert.True(result.Success); Assert.Equal(1L, result.Outputs["handle"]); Assert.Equal(0, source.TopFinds);
        result = Run(Request("findWindow") with { ClassName = "Fra" }, source); Assert.False(result.Success);
    }
    [Fact]
    public void Invalid_regex_fails_before_a_native_source_is_created()
    {
        var result = ActionWindowInformation.Execute(Request("findWindow") with { Regex = true, ClassName = "[" }, () => throw new Exception("must not create"), null, null, true, () => false);
        Assert.False(result.Success); Assert.Single(result.Outputs); Assert.DoesNotContain("must not create", result.Error);
    }
    [Fact]
    public void Single_child_search_only_exposes_handle_and_rectangle_ports()
    {
        var result = Run(Request("findChildWindow"), new()); Assert.True(result.Success); Assert.Equal(2L, result.Outputs["handle"]);
        Assert.Equal(new[] { "handle", "isSuccess", "rectDict", "rectNoSize" }, result.Outputs.Keys.Order());
    }
    [Fact]
    public void Descendant_details_keep_actual_depth_and_contiguous_match_indexes_with_dynamic_access()
    {
        var result = Run(Request("child_windows") with { Regex = true, ClassName = "Button|Edit" }, new()); Assert.True(result.Success);
        var details = Assert.IsType<Dictionary<string, object>>(result.Outputs["childWindowDetails"]);
        dynamic child = details["2"], grand = details["3"];
        Assert.Equal(1L, (long)child.Depth); Assert.Equal(2L, (long)grand.Depth); Assert.Equal(0L, (long)child.Index); Assert.Equal(1L, (long)grand.Index);
        Assert.Equal(2L, (long)grand.ParentHandle); Assert.Equal(-200L, (long)grand.Left); Assert.Equal(400L, (long)grand.Width);
        result = Run(Request("child_windows") with { WindowName = "Grandchild" }, new()); details = Assert.IsType<Dictionary<string, object>>(result.Outputs["childWindowDetails"]);
        dynamic only = details["3"]; Assert.Equal(2L, (long)only.Depth); Assert.Equal(0L, (long)only.Index);
    }
    [Fact]
    public void Unbound_child_details_do_not_query_rectangles_and_failed_reads_do_not_write_partial_results()
    {
        var source = new Source(); var result = Run(Request("child_windows"), source, bound: new HashSet<string> { "allChildWindows" });
        Assert.True(result.Success); Assert.Equal(0, source.Appearances); Assert.DoesNotContain("childWindowDetails", result.Outputs.Keys);
        source.FoundChild = 0; result = Run(Request("findChildWindow"), source); Assert.False(result.Success); Assert.Single(result.Outputs);
    }
    [Theory]
    [InlineData("pointing")] [InlineData("pointing_root")]
    public void Missing_panel_context_fails_before_reading_current_pointer(string mode)
    {
        var source = new Source(); var result = Run(Request(mode), source); Assert.False(result.Success); Assert.Equal(0, source.Reads); Assert.Equal(0, source.PointQueries);
    }
    [Fact]
    public void Unattended_selection_fails_before_constructing_a_source_or_opening_a_picker()
    {
        var result = ActionWindowInformation.Execute(Request("selectWindow"), () => throw new Exception("must not create"), _ => throw new Exception("must not pick"), null, false, () => false);
        Assert.False(result.Success); Assert.DoesNotContain("must not", result.Error);
    }
    [Fact]
    public void Action_stop_preserves_outputs_and_never_executes_a_following_step()
    {
        var source = new Source(); bool cancelled = false; source.OnRead = () => cancelled = true; var step = Step("foreground");
        var program = Program(step); program.Variables.Single(v => v.Name == "v_output").DefaultValue = "original";
        var result = ActionFlowRunner.Run(program, new() { OpenUrl = _ => Assert.Fail("side effect"), CreateWindowInformation = () => source, IsCancelled = () => cancelled });
        Assert.True(result.Cancelled); Assert.Equal("original", result.Variables["v_output"]);
    }
    [Fact]
    public void Dynamic_child_details_flow_into_If_and_an_open_URL_replacement()
    {
        var step = Step("child_windows"); step.Inputs["className"].Value = "$= \"Edit\"";
        var branch = ActionModules.Create("sys:if"); branch.Inputs["condition"].Value = "$= {v_isSuccess} && ((dynamic){v_childWindowDetails}[\"3\"]).Depth == 2";
        var url = ActionModules.Create("sys:openUrl"); url.Inputs["url"].Value = "https://example.com/"; branch.Then.Add(url); int opened = 0;
        var result = ActionFlowRunner.Run(Program(step, branch), new() { OpenUrl = _ => opened++, CreateWindowInformation = () => new Source() });
        Assert.True(result.Completed); Assert.Equal(1, opened);
    }
    [Fact]
    public void Mode_switching_skips_invalid_inactive_inputs_and_omitted_handle_keeps_its_documented_default()
    {
        var step = Step("fromHwnd"); foreach (var p in step.Inputs.Where(p => !ActionWindowInformation.UsesInput(step, p.Key))) p.Value.Value = "$= MissingName";
        var result = ActionFlowRunner.Run(Program(step), new() { OpenUrl = _ => Assert.Fail("side effect"), CreateWindowInformation = () => new Source() });
        Assert.True(result.Completed); Assert.Equal(1L, result.Variables["v_handle"]);
    }
    [Theory]
    [InlineData(false)] [InlineData(true)]
    public void Failed_lookup_writes_only_status_and_follows_stop_policy(bool stop)
    {
        var step = Step("fromHwnd"); step.Inputs["hWnd"].Value = "999"; step.Inputs["stopIfFail"].Value = stop ? "true" : "false";
        var program = Program(step); program.Variables.Single(v => v.Name == "v_output").DefaultValue = "original";
        var result = ActionFlowRunner.Run(program, new() { OpenUrl = _ => Assert.Fail("side effect"), CreateWindowInformation = () => new Source() });
        Assert.Equal(!stop, result.Completed); Assert.Equal(false, result.Variables["v_isSuccess"]); Assert.Equal("original", result.Variables["v_output"]);
    }
    [Fact]
    public void Saved_root_is_not_recomputed_and_stale_pointer_handles_do_not_fall_back_to_current_pointer()
    {
        var source = new Source(); var result = Run(Request("pointing_root"), source, new(2, 4));
        Assert.Equal(4L, result.Outputs["handle"]); Assert.Equal(0, source.PointQueries);
        source.Nodes.Remove(2); result = Run(Request("pointing"), source, new(2, 4)); Assert.False(result.Success); Assert.Equal(0, source.PointQueries);
    }
    [Fact]
    public void Moved_or_cyclic_child_nodes_are_excluded_from_both_detail_and_simple_maps()
    {
        var source = new Source(); source.Nodes[2] = source.Nodes[2] with { Parent = 4 };
        var result = Run(Request("child_windows"), source);
        Assert.Empty(Assert.IsType<Dictionary<string, object>>(result.Outputs["allChildWindows"])); Assert.Empty(Assert.IsType<Dictionary<string, object>>(result.Outputs["childWindowDetails"]));
        source.Nodes[2] = source.Nodes[2] with { Parent = 3 }; result = Run(Request("child_windows"), source);
        Assert.Empty(Assert.IsType<Dictionary<string, object>>(result.Outputs["allChildWindows"]));
    }
    [Fact]
    public void Nested_action_calls_inherit_the_panel_pointer_snapshot()
    {
        var step = Step("pointing"); var stop = ActionModules.Create("sys:stop"); stop.Inputs["return"].Value = "$= {v_handle}";
        var child = new ActionDefinition { Name = "pointer child", Content = Program(step, stop) };
        var call = ActionModules.Create("sys:runAction"); call.Inputs["actionId"].Value = child.Id; call.Outputs["output"] = "value";
        var parent = new ActionDefinition { Name = "parent", Content = new ActionProgram { Variables = [new() { Name = "value", Type = ActionValueType.Any }], Steps = [call] } };
        var source = new Source(); var result = new ActionRuntime().Run(parent, new() { OpenUrl = _ => Assert.Fail("side effect"), CreateWindowInformation = () => source,
            Invocation = new(ActionEntrySource.Panel, "location") { Pointer = new(2, 1) } }, new() { Actions = [parent, child] });
        Assert.True(result.Completed); Assert.Equal("2", Assert.IsType<string>(result.Variables["value"])); Assert.Equal(0, source.PointQueries);
    }
    [Fact]
    public void Invalid_bound_handle_expression_reports_the_input_field_before_any_window_query()
    {
        var step = Step("fromHwnd"); step.Inputs["hWnd"].Value = "$= \"bad\"";
        var result = ActionFlowRunner.Run(Program(step), new() { OpenUrl = _ => Assert.Fail("side effect"), CreateWindowInformation = () => throw new Exception("must not read") });
        Assert.False(result.Completed); Assert.Equal(step.Id, result.Events.Last().ExpressionError!.StepId); Assert.Equal("hWnd", result.Events.Last().ExpressionError!.Field);
    }
}
