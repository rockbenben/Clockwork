using System.IO;
using System.Text.Json;
using Clockwork.Core;

namespace Clockwork.Tests.Core;

public class ActionKeyboardWaitTests
{
    internal static ActionKeyboardOptions Options(string keys = "A", string modifiers = "", bool release = false, bool ignore = false,
        string operation = "waitKeyDown", long maximum = 100) => new(operation, ActionKeyboardWait.ParseKeys(keys),
            ActionKeyboardWait.ParseModifiers(modifiers), maximum, true, release, ignore, "", "", "TopCenter", true);
    internal sealed class Source : IActionKeyboardSource
    {
        public ActionKeyboardState? State;
        public Action<ActionKeyboardState>? OnStart { get; set; }
        public Exception? Error { get; set; }
        public int Disposals;
        public void Start(ActionKeyboardState state) { State = state; state.Seed([]); OnStart?.Invoke(state); }
        public void Dispose() => Disposals++;
    }
    private sealed class Cleanup(Action dispose) : IDisposable { public void Dispose() => dispose(); }
    internal static ActionProgram Program(params ActionProgramStep[] steps) => new() {
        Variables = [new() { Name = "ok", Type = ActionValueType.Boolean, DefaultValue = "false" }, new() { Name = "key", Type = ActionValueType.Text, DefaultValue = "original" },
            new() { Name = "value", Type = ActionValueType.Integer, DefaultValue = "999" }, new() { Name = "hold", Type = ActionValueType.Integer, DefaultValue = "999" }], Steps = steps.ToList() };
    internal static ActionProgramStep Step()
    {
        var step = ActionModules.Create(ActionKeyboardWait.Key); step.Inputs["help"].Value = ""; step.Inputs["maxWaitSeconds"].Value = "0.1";
        step.Inputs["waitingKeys"].Value = "A"; step.Outputs = new() { ["isSuccess"] = "ok", ["keyCode"] = "key", ["keyValue"] = "value", ["holdTimeMs"] = "hold" }; return step;
    }
    [Fact]
    public void Module_matches_the_independent_target_catalog_extract()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory != null && !File.Exists(Path.Combine(directory.FullName, "app.Tests", "Fixtures", "QuickerKeyboardWaitContract.json"))) directory = directory.Parent;
        Assert.NotNull(directory);
        using var catalog = JsonDocument.Parse(File.ReadAllText(Path.Combine(directory.FullName, "app.Tests", "Fixtures", "QuickerKeyboardWaitContract.json")));
        var module = ActionKeyboardWait.Module; Assert.Equal(catalog.RootElement.GetProperty("key").GetString(), module.Key);
        foreach (var (name, ports) in new[] { ("inputs", module.Inputs), ("outputs", module.Outputs) })
        {
            var declared = catalog.RootElement.GetProperty(name).EnumerateArray().ToArray(); Assert.Equal(declared.Select(p => p.GetProperty("key").GetString()), ports.Select(p => p.Key));
            for (int i = 0; i < ports.Length; i++)
            {
                string type = declared[i].GetProperty("type").GetString()!;
                Assert.Equal(type is "Enum" or "TextEnum" ? ActionValueType.Text : Enum.Parse<ActionValueType>(type), ports[i].Type);
                if (name == "inputs") Assert.Equal(declared[i].GetProperty("defaultValue").GetString(), ports[i].DefaultValue);
            }
        }
    }
    [Theory]
    [InlineData("LMenu,RMenu", 164, 165)] [InlineData("112,113", 112, 113)] [InlineData("LButton,A", 1, 65)]
    [InlineData("ControlKey,Control", 17, 17)] [InlineData("ShiftKey,Shift", 16, 16)] [InlineData("Menu,Alt", 18, 18)]
    public void Keys_use_WinForms_names_and_numeric_virtual_keys(string text, int a, int b)
        => Assert.True(ActionKeyboardWait.ParseKeys(text).SetEquals(new[] { a, b }));
    [Theory]
    [InlineData("Ctrl+S")] [InlineData("A,,B")] [InlineData("NotAKey")] [InlineData("65535")] [InlineData("0")]
    public void Invalid_targets_are_rejected_instead_of_becoming_an_unlimited_wait(string keys)
        => Assert.ThrowsAny<Exception>(() => ActionKeyboardWait.ParseKeys(keys));
    [Fact]
    public void Empty_keys_are_keyboard_only_and_mouse_is_never_intercepted()
    {
        var state = new ActionKeyboardState(Options("")); state.Seed([]);
        Assert.False(state.Receive(new(1, true, false, 1, true))); Assert.False(state.Complete);
        Assert.True(state.Receive(new(65, true, false, 2))); Assert.True(state.Complete);
        var mouse = new ActionKeyboardState(Options("LButton", release: true)); mouse.Seed([]);
        Assert.False(mouse.Receive(new(1, true, false, 1, true))); Assert.True(mouse.Complete); Assert.Equal(0L, mouse.Result().Outputs["holdTimeMs"]);
    }
    [Theory]
    [InlineData("ControlKey", 162)] [InlineData("Control", 163)] [InlineData("ShiftKey", 160)] [InlineData("Shift", 161)] [InlineData("Menu", 164)]
    public void Generic_modifiers_match_either_side_and_return_the_actual_side(string key, int actual)
    {
        var state = new ActionKeyboardState(Options(key)); state.Seed([]);
        Assert.True(state.Receive(new(actual, true, false, 1))); Assert.True(state.Complete);
        Assert.Equal((long)actual, state.Result().Outputs["keyValue"]); Assert.NotEqual(key, state.Result().Outputs["keyCode"]);
    }
    [Fact]
    public void A_modifier_listed_as_part_of_the_shortcut_is_never_intercepted()
    {
        var state = new ActionKeyboardState(Options("ControlKey", "ctrl", release: true)); state.Seed([]);
        Assert.False(state.Receive(new(162, true, false, 1))); Assert.False(state.Receive(new(162, false, false, 2))); Assert.True(state.Complete);
    }
    [Fact]
    public void Shortcut_requires_all_requested_modifiers_and_allows_extra_modifiers()
    {
        var state = new ActionKeyboardState(Options("S", "ctrl,shift")); state.Seed([162]);
        Assert.False(state.Receive(new(83, true, false, 1))); Assert.False(state.Complete);
        state.Receive(new(83, false, false, 1));
        Assert.False(state.Receive(new(160, true, false, 2))); Assert.False(state.Receive(new(164, true, false, 3)));
        Assert.True(state.Receive(new(83, true, false, 4))); Assert.True(state.Complete);
    }
    [Fact]
    public void Release_wait_tracks_one_press_without_resetting_on_repeat_or_injected_release()
    {
        var state = new ActionKeyboardState(Options(release: true)); state.Seed([]);
        Assert.True(state.Receive(new(65, true, false, 10))); Assert.True(state.Receive(new(65, true, false, 20)));
        Assert.False(state.Receive(new(65, false, true, 25))); Assert.False(state.Complete);
        Assert.True(state.Receive(new(65, false, false, 35))); Assert.True(state.Complete);
        Assert.Equal(25L, state.Result().Outputs["holdTimeMs"]);
        Assert.False(state.Receive(new(65, true, false, 40)));
    }
    [Fact]
    public void Injected_keyboard_mouse_and_modifier_events_are_excluded_when_requested()
    {
        var state = new ActionKeyboardState(Options("A,LButton,wheel", "ctrl", ignore: true)); state.Seed([]);
        foreach (var e in new[] { new ActionKeyEvent(162, true, true, 1), new(65, true, true, 2), new(1, true, true, 3, true), new(-1, true, true, 4, true) }) Assert.False(state.Receive(e));
        Assert.False(state.Receive(new(65, true, false, 5))); Assert.False(state.Complete);
        state.Receive(new(65, false, false, 5));
        state.Receive(new(162, true, false, 6)); Assert.True(state.Receive(new(65, true, false, 7))); Assert.True(state.Complete);
    }
    [Fact]
    public void Injected_input_is_accepted_by_default_and_filter_can_be_disabled()
    {
        var state = new ActionKeyboardState(Options() with { FilterEvent = false }); state.Seed([]);
        Assert.False(state.Receive(new(65, true, true, 1))); Assert.True(state.Complete);
    }
    [Fact]
    public void An_already_held_or_previously_unmatched_press_is_not_captured_on_repeat()
    {
        var state = new ActionKeyboardState(Options("A", "ctrl", release: true)); state.Seed([65]);
        Assert.False(state.Receive(new(65, true, false, 1))); state.Receive(new(162, true, false, 2));
        Assert.False(state.Receive(new(65, true, false, 3))); Assert.False(state.Receive(new(65, false, false, 4))); Assert.False(state.Complete);
        state.Receive(new(162, false, false, 5)); Assert.False(state.Receive(new(65, true, false, 6)));
        state.Receive(new(162, true, false, 7)); Assert.False(state.Receive(new(65, true, false, 8))); Assert.False(state.Receive(new(65, false, false, 9)));
        Assert.True(state.Receive(new(65, true, false, 10))); Assert.True(state.Receive(new(65, false, false, 25)));
        Assert.True(state.Complete); Assert.Equal(15L, state.Result().Outputs["holdTimeMs"]);
    }
    [Fact]
    public void All_up_ignores_mouse_and_simulation_and_waits_for_all_initial_physical_keys()
    {
        var state = new ActionKeyboardState(Options(operation: "waitAllKeyUp")); state.Seed([162, 65, 1]);
        state.Receive(new(65, false, true, 1)); state.Receive(new(1, false, false, 2, true)); Assert.False(state.Complete);
        state.Receive(new(65, false, false, 3)); Assert.False(state.Complete);
        state.Receive(new(162, false, false, 4)); Assert.True(state.Complete);
        Assert.Single(state.Result().Outputs);
    }
    [Fact]
    public void Events_at_or_after_deadline_pass_through_and_do_not_replace_the_last_key()
    {
        var state = new ActionKeyboardState(Options(maximum: 30)); state.Begin(10); state.Seed([]);
        state.Receive(new(66, true, false, 20)); Assert.False(state.Receive(new(65, true, false, 40))); Assert.False(state.Complete);
        Assert.Equal(66L, state.Result("timeout").Outputs["keyValue"]);
    }
    [Fact]
    public void Wheel_has_a_text_name_and_no_fabricated_virtual_key_or_hold_time()
    {
        var state = new ActionKeyboardState(Options("wheel", release: true)); state.Seed([]);
        Assert.False(state.Receive(new(-1, true, false, 1, true))); Assert.True(state.Complete);
        Assert.Equal("wheel", state.Result().Outputs["keyCode"]); Assert.Equal(0L, state.Result().Outputs["keyValue"]); Assert.Equal(0L, state.Result().Outputs["holdTimeMs"]);
    }
    [Fact]
    public void Runtime_resolves_dynamic_inputs_and_carries_multioutput_into_If()
    {
        var source = new Source(); long clock = 0; var step = Step();
        step.Inputs["waitingKeys"].Value = "$= \"A\""; step.Inputs["maxWaitSeconds"].Value = "$= 0.03";
        string opened = "";
        var branch = ActionModules.Create("sys:if"); branch.Inputs["condition"].Value = "$= {ok} && {value} == 65 && {key} == \"A\"";
        var url = ActionModules.Create("sys:openUrl"); url.Inputs["url"].Value = "https://example.com/"; branch.Then.Add(url);
        var result = ActionFlowRunner.Run(Program(step, branch), new() { OpenUrl = value => opened = value,
            CreateKeyboardSource = _ => source, MonotonicMilliseconds = () => clock,
            Wait = ms => { clock += ms; source.State!.Receive(new(65, true, false, clock)); return true; } });
        Assert.True(result.Completed); Assert.Equal("https://example.com/", opened); Assert.Equal(1, source.Disposals);
    }
    [Theory]
    [InlineData(false)] [InlineData(true)]
    public void Timeout_writes_false_and_last_key_and_obeys_failure_policy(bool stop)
    {
        var source = new Source(); long clock = 0; var step = Step(); step.Inputs["stopIfFail"].Value = stop ? "true" : "false";
        var result = ActionFlowRunner.Run(Program(step), new() { OpenUrl = _ => Assert.Fail("side effect"), CreateKeyboardSource = _ => source,
            MonotonicMilliseconds = () => clock, Wait = ms => { clock += ms; source.State!.Receive(new(66, true, false, clock)); return true; } });
        Assert.Equal(!stop, result.Completed); Assert.Equal(false, result.Variables["ok"]); Assert.Equal("B", result.Variables["key"]);
        Assert.Equal(66L, result.Variables["value"]); Assert.Equal(0L, result.Variables["hold"]); Assert.Equal(1, source.Disposals);
    }
    [Fact]
    public void No_press_timeout_returns_None_and_zero_and_unlimited_wait_can_be_cancelled_without_output_writes()
    {
        var source = new Source(); long clock = 0; var step = Step();
        var host = new ActionFlowHost { OpenUrl = _ => Assert.Fail("side effect"), CreateKeyboardSource = _ => source, MonotonicMilliseconds = () => clock,
            Wait = ms => { clock += ms; return true; } };
        var result = ActionFlowRunner.Run(Program(step), host); Assert.Equal("None", result.Variables["key"]); Assert.Equal(0L, result.Variables["value"]);
        step.Inputs["maxWaitSeconds"].Value = "0"; bool cancelled = false; source = new Source();
        result = ActionFlowRunner.Run(Program(step), host with { IsCancelled = () => cancelled, Wait = _ => { cancelled = true; return false; } });
        Assert.True(result.Cancelled); Assert.Equal("original", result.Variables["key"]); Assert.Equal(999L, result.Variables["value"]); Assert.Equal(1, source.Disposals);
    }
    [Theory]
    [InlineData("waitingKeys", "$= \"Ctrl+S\"")] [InlineData("modifierKeys", "$= \"bad\"")]
    [InlineData("operation", "$= \"bad\"")] [InlineData("maxWaitSeconds", "$= -1")] [InlineData("winLocation", "$= \"bad\"")]
    [InlineData("fontfamily", "$= \"https://unused.invalid/Fonts/#Test\"")]
    public void Invalid_dynamic_parameters_point_to_the_field_before_installing_any_source(string key, string expression)
    {
        var step = Step(); step.Inputs[key].Value = expression;
        var result = ActionFlowRunner.Run(Program(step), new() { OpenUrl = _ => Assert.Fail("side effect"), CreateKeyboardSource = _ => throw new Exception("must not start") });
        Assert.False(result.Completed); Assert.Equal(step.Id, result.Events.Last().ExpressionError!.StepId); Assert.Equal(key, result.Events.Last().ExpressionError!.Field);
    }
    [Fact]
    public void All_up_skips_invalid_inactive_fields_and_preserves_inactive_outputs()
    {
        var step = Step(); step.Inputs["operation"].Value = "waitAllKeyUp";
        foreach (var pair in step.Inputs.Where(p => !ActionKeyboardWait.UsesInput(step, p.Key))) pair.Value.Value = "$= unknown";
        step.Outputs = new() { ["isSuccess"] = "ok" }; var source = new Source();
        var result = ActionFlowRunner.Run(Program(step), new() { OpenUrl = _ => Assert.Fail("side effect"), CreateKeyboardSource = _ => source });
        Assert.True(result.Completed); Assert.Equal(true, result.Variables["ok"]); Assert.Equal("original", result.Variables["key"]);
        Assert.False(ActionModules.UsesOutput(step, "keyCode"));
    }
    [Fact]
    public void Prompt_and_source_are_cleaned_up_in_order_on_error_and_noninteractive_entries_never_create_them()
    {
        var step = Step(); step.Inputs["help"].Value = "prompt"; var calls = new List<string>(); var source = new Source { Error = new IOException("source failed") };
        var result = ActionFlowRunner.Run(Program(step), new() { OpenUrl = _ => Assert.Fail("side effect"), CreateKeyboardSource = _ => source,
            ShowKeyboardPrompt = _ => new Cleanup(() => { Assert.Equal(1, source.Disposals); calls.Add("closed"); }) });
        Assert.False(result.Completed); Assert.Single(calls);
        result = ActionFlowRunner.Run(Program(step), new() { OpenUrl = _ => Assert.Fail("side effect"), Invocation = new(Interactive: false),
            CreateKeyboardSource = _ => throw new Exception("must not create"), ShowKeyboardPrompt = _ => throw new Exception("must not show") });
        Assert.False(result.Completed); Assert.DoesNotContain("must not", result.Events.Last().Error);
    }
    [Theory]
    [InlineData("waitKeyDown")] [InlineData("waitAllKeyUp")]
    public void Unattended_waits_without_a_prompt_do_not_require_a_window(string operation)
    {
        var step = Step(); step.Inputs["operation"].Value = operation;
        if (operation == "waitAllKeyUp") step.Outputs = new() { ["isSuccess"] = "ok" };
        var source = new Source { OnStart = state => state.Receive(new(65, true, false, Environment.TickCount64)) };
        var result = ActionFlowRunner.Run(Program(step), new() { OpenUrl = _ => Assert.Fail("side effect"), Invocation = new(Interactive: false),
            CreateKeyboardSource = _ => source, ShowKeyboardPrompt = _ => throw new Exception("must not show") });
        Assert.True(result.Completed); Assert.Equal(1, source.Disposals);
    }
}
