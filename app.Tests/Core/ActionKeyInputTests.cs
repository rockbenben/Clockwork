using System.IO;
using System.Text.Json;
using Clockwork.Core;

namespace Clockwork.Tests.Core;

public class ActionKeyInputTests
{
    internal static readonly ActionKeyboardChord Chord = new([164], [72]);
    internal static ActionProgramStep Step(string repeat = "1", string interval = "1", string hold = "-1")
    {
        var step = ActionModules.Create(ActionKeyInput.Key); step.Inputs["keys"].Value = Chord.Serialize(); step.Inputs["repeat"].Value = repeat; step.Inputs["interval"].Value = interval; step.Inputs["holdMs"].Value = hold; return step;
    }
    internal sealed class Session(List<string> calls) : IActionKeyInputSession
    {
        internal Action? OnStroke;
        public void Stroke(ActionKeyboardChord chord, long holdMs, Func<int, bool> wait) { calls.Add($"stroke:{holdMs}"); Assert.Equal(new ushort[] { 164 }, chord.CtrlKeys); Assert.Equal(new ushort[] { 72 }, chord.Keys); OnStroke?.Invoke(); }
        public void Dispose() => calls.Add("dispose");
    }
    [Fact]
    public void Complete_catalog_matches_four_fixed_inputs_no_outputs_and_the_target_keyboard_object()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory); while (root != null && !File.Exists(Path.Combine(root.FullName, "app.Tests/Fixtures/QuickerKeyInputContract.json"))) root = root.Parent; Assert.NotNull(root);
        using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(root.FullName, "app.Tests/Fixtures/QuickerKeyInputContract.json"))); var catalog = doc.RootElement;
        Assert.Equal(ActionKeyInput.Key, catalog.GetProperty("key").GetString()); var expected = catalog.GetProperty("inputs").EnumerateArray().ToArray();
        Assert.Equal(expected.Select(p => p.GetProperty("key").GetString()), ActionKeyInput.Module.Inputs.Select(p => p.Key));
        foreach (var (data, port) in expected.Zip(ActionKeyInput.Module.Inputs)) {
            Assert.Equal(data.GetProperty("defaultValue").GetString(), port.DefaultValue); Assert.Equal("Input", data.GetProperty("variableMode").GetString()); Assert.Equal(port.Key == "keys", port.LiteralOnly);
            Assert.Equal(data.GetProperty("type").GetString() == "Keyboard" ? "Text" : data.GetProperty("type").GetString(), port.Type.ToString()); Assert.Equal(port.Key != "keys", ActionModules.CanBindInput(port, port.Type));
        }
        Assert.Empty(catalog.GetProperty("outputs").EnumerateArray()); Assert.Empty(ActionKeyInput.Module.Outputs);
        Assert.Equal(expected[0].GetProperty("name").GetString(), Clockwork.I18n.Strings.TryGet(ActionKeyInput.Module.Inputs[0].Label, System.Globalization.CultureInfo.GetCultureInfo("zh-CN")));
        var chord = ActionKeyInput.Parse("{\"CtrlKeys\":[164],\"Keys\":[72]}"); Assert.Equal(Chord.Serialize(), chord.Serialize());
    }
    [Theory]
    [InlineData("1", "-1", 0)] [InlineData("3", "25", 25)]
    public void Repetitions_wait_only_between_strokes_and_minus_one_uses_local_atomic_default(string repeat, string hold, long expectedHold)
    {
        var calls = new List<string>(); var result = ActionFlowRunner.Run(new ActionProgram { Steps = [Step(repeat, "60", hold)] }, new() { OpenUrl = _ => { }, CreateKeyInput = _ => new Session(calls), Wait = ms => { calls.Add("wait:" + ms); return true; } });
        Assert.True(result.Completed); Assert.Equal(int.Parse(repeat), calls.Count(c => c == "stroke:" + expectedHold)); Assert.Equal(int.Parse(repeat) - 1, calls.Count(c => c == "wait:50")); Assert.Equal(int.Parse(repeat) - 1, calls.Count(c => c == "wait:10")); Assert.Equal("dispose", calls.Last()); Assert.Single(result.Variables);
    }
    [Fact]
    public void Zero_repetitions_are_an_explicit_validated_no_op_without_a_factory()
    {
        Assert.True(ActionFlowRunner.Run(new ActionProgram { Steps = [Step("0")] }, new() { OpenUrl = _ => { } }).Completed);
    }
    [Theory]
    [InlineData("repeat", "-1")] [InlineData("interval", "-1")] [InlineData("holdMs", "-2")]
    [InlineData("keys", "")] [InlineData("keys", "Ctrl+H")] [InlineData("keys", "{\"CtrlKeys\":[],\"Keys\":[]}")]
    [InlineData("keys", "{\"CtrlKeys\":[65],\"Keys\":[72]}")] [InlineData("keys", "{\"CtrlKeys\":[],\"Keys\":[1]}")]
    [InlineData("keys", "{\"CtrlKeys\":[],\"Keys\":[17]}")] [InlineData("keys", "{\"CtrlKeys\":[],\"Keys\":[72,72]}")]
    [InlineData("keys", "{\"CtrlKeys\":[],\"Keys\":[256]}")] [InlineData("keys", "{\"CtrlKeys\":[],\"Keys\":[72],\"Keys\":[73]}")]
    public void Invalid_fixed_values_fail_validation_with_original_step_and_field(string field, string value)
    {
        var step = Step(); step.Inputs[field].Value = value; var error = Assert.Throws<ActionExpressionException>(() => ActionProgramValidator.Validate(new() { Steps = [step] })); Assert.Equal(step.Id, error.StepId); Assert.Equal(field, error.Field);
    }
    [Fact]
    public void Recorded_keys_reject_variable_binding_and_missing_keys_do_not_gain_a_default_chord()
    {
        var bound = Step(); bound.Inputs["keys"].Variable = "value"; Assert.ThrowsAny<Exception>(() => ActionProgramValidator.Validate(new() { Variables = [new() { Name = "value" }], Steps = [bound] }));
        var missing = Step(); missing.Inputs.Remove("keys"); Assert.Throws<ActionExpressionException>(() => ActionProgramValidator.Validate(new() { Steps = [missing] }));
    }
    [Fact]
    public void Numeric_inputs_share_variable_interpolation_expression_and_formula_resolution()
    {
        var step = Step(); step.Inputs["repeat"].Variable = "times"; step.Inputs["interval"].Value = "$${gap}"; step.Inputs["holdMs"].Value = "1+1";
        var body = new ActionProgram { Variables = [new() { Name = "times", Type = ActionValueType.Integer, DefaultValue = "$= 1L + 1L" }, new() { Name = "gap", Type = ActionValueType.Integer, DefaultValue = "5" }], Steps = [step] };
        var calls = new List<string>(); var result = ActionFlowRunner.Run(body, new() { OpenUrl = _ => { }, CreateKeyInput = _ => new Session(calls), Wait = ms => { calls.Add("wait:" + ms); return true; } });
        Assert.True(result.Completed); Assert.Equal(new[] { "stroke:2", "wait:5", "stroke:2", "dispose" }, calls);
    }
    [Fact]
    public void Cancellation_between_repeats_disposes_the_session_without_another_stroke()
    {
        bool cancelled = false; var calls = new List<string>(); var result = ActionFlowRunner.Run(new ActionProgram { Steps = [Step("3")] }, new() { OpenUrl = _ => { }, IsCancelled = () => cancelled, CreateKeyInput = _ => new Session(calls) { OnStroke = () => cancelled = true } });
        Assert.True(result.Cancelled); Assert.Equal(new[] { "stroke:0", "dispose" }, calls); Assert.Empty(result.Events);
    }
    [Fact]
    public void Unavailable_or_failed_host_stops_without_fabricated_outputs()
    {
        foreach (bool absent in new[] { true, false }) { int calls = 0; var result = ActionFlowRunner.Run(new ActionProgram { Steps = [Step(), Step()] }, new() { OpenUrl = _ => { }, CreateKeyInput = absent ? null : _ => { calls++; throw new InvalidOperationException("denied"); } }); Assert.False(result.Completed); Assert.Single(result.Events); Assert.Single(result.Variables); Assert.Equal(absent ? 0 : 1, calls); }
    }
}
