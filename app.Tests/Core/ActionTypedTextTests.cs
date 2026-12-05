using System.Globalization;
using System.IO;
using Clockwork.Core;

namespace Clockwork.Tests.Core;

public class ActionTypedTextTests
{
    private static ActionFlowHost Host() => new() { OpenUrl = _ => Assert.Fail("pure probe") };
    private static ActionProgramStep Format(string template)
    {
        var step = ActionModules.Create("sys:formatString"); step.Inputs["formatString"].Value = template; step.Outputs["output"] = "text"; return step;
    }

    [Fact]
    public void Integer_variables_keep_Int64_precision_in_defaults_formulas_and_numeric_output_conversion()
    {
        var format = Format("{0:D}/{1:D}"); format.Inputs["p0"].Variable = "big"; format.Inputs["p1"].Variable = "next";
        var program = new ActionProgram { Variables = [new() { Name = "big", Type = ActionValueType.Integer, DefaultValue = "9007199254740993" },
            new() { Name = "next", Type = ActionValueType.Integer, DefaultValue = "$= {big} + 1" }, new() { Name = "text" }], Steps = [format] };
        var result = ActionFlowRunner.Run(program, Host()); Assert.True(result.Completed);
        Assert.Equal(9007199254740993L, Assert.IsType<long>(result.Variables["big"]));
        Assert.Equal("9007199254740993/9007199254740994", result.Variables["text"]);
        Assert.Equal(long.MaxValue, ActionParameters.Resolve(new() { Value = long.MaxValue.ToString(CultureInfo.InvariantCulture) }, ActionValueType.Integer, new Dictionary<string, object>()));
        Assert.Equal(7L, ActionParameters.Resolve(new() { Value = "1 + 2 * 3" }, ActionValueType.Integer, new Dictionary<string, object>()));
        Assert.Equal(7L, ActionParameters.Resolve(new() { Value = "$= \"1 + 2 * 3\"" }, ActionValueType.Integer, new Dictionary<string, object>()));
        Assert.Equal(1L, ActionParameters.ConvertValue("1000e-3", ActionValueType.Integer));
        Assert.Equal(5L, ActionParameters.ConvertValue(5d, ActionValueType.Integer));
        Assert.Equal(5d, ActionParameters.ConvertValue(5L, ActionValueType.Number));
        Assert.Equal(typeof(long), ActionExpression.Evaluate("$= {n}.GetType()", new Dictionary<string, object> { ["n"] = 3 }));
    }

    [Theory]
    [InlineData("1.5")]
    [InlineData("9223372036854775808")]
    [InlineData("-9223372036854775809")]
    [InlineData("NaN")]
    [InlineData("true")]
    [InlineData("1e-40")]
    [InlineData("9223372036854775807.000000000000000000001")]
    public void Invalid_integers_do_not_round_truncate_or_wrap(string input)
        => Assert.Throws<InvalidDataException>(() => ActionParameters.ConvertValue(input, ActionValueType.Integer));

    [Fact]
    public void Numeric_text_cannot_bypass_integer_precision_checks_through_formula_fallback()
    {
        const string fraction = "1.000000000000000000000000000001";
        foreach (string source in new[] { fraction, "$$" + fraction, "$= \"" + fraction + "\"" })
        {
            var error = Assert.Throws<ActionExpressionException>(() => ActionParameters.Resolve(new() { Value = source }, ActionValueType.Integer, new Dictionary<string, object>()));
            Assert.Equal(ActionExpressionStage.Conversion, error.Stage); Assert.Equal(source, error.Expression);
        }
        var step = ActionModules.Create("sys:delay"); step.Inputs["delayMs"].Value = fraction;
        var invalid = Assert.Throws<ActionExpressionException>(() => ActionProgramValidator.Validate(new() { Steps = [step] }));
        Assert.Equal("delayMs", invalid.Field);
        step.Inputs["delayMs"].Value = "$$" + fraction;
        var result = ActionFlowRunner.Run(new ActionProgram { Steps = [step] }, Host());
        Assert.False(result.Completed); Assert.Equal("delayMs", Assert.Single(result.Events).ExpressionError!.Field);
    }

    [Fact]
    public void Integer_floating_boundaries_nonfinite_values_and_fractional_binding_fail_before_side_effects()
    {
        foreach (object value in new object[] { double.NaN, double.PositiveInfinity, 9223372036854775808d, 1.25d, 1.25m, ulong.MaxValue })
            Assert.Throws<InvalidDataException>(() => ActionParameters.ConvertValue(value, ActionValueType.Integer));
        Assert.Equal(long.MinValue, ActionParameters.ConvertValue((double)long.MinValue, ActionValueType.Integer));
        var delay = ActionModules.Create("sys:delay"); delay.Inputs["delayMs"].Value = "$= 1.5";
        var result = ActionFlowRunner.Run(new ActionProgram { Steps = [delay] }, new() { OpenUrl = _ => { }, Wait = _ => { Assert.Fail("bad input must not wait"); return true; } });
        var error = Assert.Single(result.Events).ExpressionError; Assert.False(result.Completed);
        Assert.Equal("delayMs", error!.Field); Assert.Equal(ActionExpressionStage.Conversion, error.Stage);
    }

    [Theory]
    [InlineData(DateTimeKind.Unspecified)]
    [InlineData(DateTimeKind.Utc)]
    [InlineData(DateTimeKind.Local)]
    public void DateTime_variables_and_declared_captures_preserve_ticks_and_kind(DateTimeKind kind)
    {
        var date = DateTime.SpecifyKind(new DateTime(2031, 2, 3, 4, 5, 6).AddTicks(12345), kind);
        var variable = new ActionVariable { Name = "date", Type = ActionValueType.DateTime, DefaultValue = date.ToString("O", CultureInfo.InvariantCulture) };
        var initial = Assert.IsType<DateTime>(ActionParameters.InitialValue(variable)); Assert.Equal(date, initial); Assert.Equal(kind, initial.Kind);
        var frozen = ActionCapturedValues.Freeze(initial, variable.Type); var restored = Assert.IsType<DateTime>(ActionCapturedValues.Read(frozen, variable.Type));
        Assert.Equal(initial, restored); Assert.Equal(kind, restored.Kind);
        Assert.Throws<InvalidDataException>(() => ActionCapturedValues.Freeze(date));
        Assert.Throws<InvalidDataException>(() => ActionCapturedValues.Read(frozen, ActionValueType.Integer));
    }

    [Fact]
    public void Dates_have_explicit_empty_defaults_and_are_parsed_independently_of_interface_culture()
    {
        var previous = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("de-DE");
            Assert.Equal(DateTime.MinValue, ActionParameters.InitialValue(new() { Type = ActionValueType.DateTime }));
            Assert.Equal(0L, ActionParameters.InitialValue(new() { Type = ActionValueType.Integer }));
            var program = new ActionProgram { Variables = [new() { Name = "date", Type = ActionValueType.DateTime, DefaultValue = "2031-02-03T04:05:06Z" },
                new() { Name = "next", Type = ActionValueType.DateTime, DefaultValue = "$= {date}.AddDays(1)" }] };
            var result = ActionFlowRunner.Run(program, Host()); Assert.True(result.Completed);
            Assert.Equal(4, ((DateTime)result.Variables["next"]).Day); Assert.Equal(DateTimeKind.Utc, ((DateTime)result.Variables["next"]).Kind);
            Assert.Throws<InvalidDataException>(() => ActionParameters.ConvertValue("not a date", ActionValueType.DateTime));
            Assert.Throws<InvalidDataException>(() => ActionParameters.ConvertValue(123L, ActionValueType.DateTime));
        }
        finally { CultureInfo.CurrentCulture = previous; }
    }

    [Fact]
    public void Formatting_uses_five_typed_arguments_alignment_escaped_braces_dates_and_current_culture()
    {
        var previous = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("de-DE");
            var format = Format("{{{0,4:D3}}}|{1,-4}|{2:N2}|{3:yyyy-MM-dd}|{4}");
            format.Inputs["p0"].Value = "$= 7L"; format.Inputs["p1"].Value = "a"; format.Inputs["p2"].Value = "$= 1234.5m";
            format.Inputs["p3"].Value = "$= new DateTime(2031,2,3)"; format.Inputs["p4"].Value = "$= (object)null";
            var result = ActionFlowRunner.Run(new ActionProgram { Variables = [new() { Name = "text" }], Steps = [format] }, Host());
            Assert.True(result.Completed); Assert.Equal("{ 007}|a   |1.234,50|2031-02-03|", result.Variables["text"]);
            format.Inputs["formatString"].Value = "{0}/{4}"; format.Inputs["p0"].Value = "literal";
            format.Inputs["p4"].Value = "";
            Assert.Equal("literal/", ActionFlowRunner.Run(new ActionProgram { Variables = [new() { Name = "text" }], Steps = [format] }, Host()).Variables["text"]);
        }
        finally { CultureInfo.CurrentCulture = previous; }
    }

    [Fact]
    public void Formatting_errors_keep_output_unchanged_and_argument_expressions_keep_slot_locations()
    {
        var format = Format("{5}");
        var program = new ActionProgram { Variables = [new() { Name = "text", DefaultValue = "preserved" }], Steps = [format] };
        var result = ActionFlowRunner.Run(program, Host()); Assert.False(result.Completed); Assert.Equal("preserved", result.Variables["text"]);
        Assert.Equal(format.Id, Assert.Single(result.Events).StepId);
        format.Inputs["formatString"].Value = "{0}";
        format.Inputs["p4"].Value = "$= int.Parse(\"bad\")";
        result = ActionFlowRunner.Run(program, Host()); Assert.False(result.Completed);
        var error = Assert.Single(result.Events).ExpressionError; Assert.Equal("p4", error!.Field); Assert.DoesNotContain("{0}", error.Context);
        Assert.Equal("preserved", result.Variables["text"]);
        format.Inputs["p4"].Value = ""; format.Inputs["formatString"].Value = "$= \"{0:D2}\""; format.Inputs["p0"].Value = "$= 7L";
        Assert.Equal("07", ActionFlowRunner.Run(program, Host()).Variables["text"]);
    }

    [Theory]
    [InlineData("", 0, 0, 0, 0)]
    [InlineData("abc\r\n中 \t\n", 3, 9, 4, 1)]
    [InlineData("中𠀀😀 \u200B", 1, 7, 6, 2)]
    [InlineData("a\rb\nc\r\nd", 4, 8, 4, 0)]
    public void Counter_returns_four_Int64_outputs_with_explicit_whitespace_and_unicode_rules(string text, long lines, long count, long visible, long han)
    {
        var step = ActionModules.Create("sys:textCounter"); step.Inputs["content"].Variable = "input";
        step.Outputs = new() { ["line"] = "lines", ["char"] = "chars", ["visableChar"] = "visible", ["cnChar"] = "han" };
        var program = new ActionProgram { Variables = [new() { Name = "input", DefaultValue = text },
            new() { Name = "lines", Type = ActionValueType.Integer }, new() { Name = "chars", Type = ActionValueType.Integer },
            new() { Name = "visible", Type = ActionValueType.Integer }, new() { Name = "han", Type = ActionValueType.Number }], Steps = [step] };
        var result = ActionFlowRunner.Run(program, Host()); Assert.True(result.Completed);
        Assert.Equal(lines, Assert.IsType<long>(result.Variables["lines"])); Assert.Equal(count, result.Variables["chars"]);
        Assert.Equal(visible, result.Variables["visible"]); Assert.Equal((double)han, result.Variables["han"]);
        Assert.All(ActionModules.Get("sys:textCounter").Outputs, p => Assert.Equal(ActionValueType.Integer, p.Type));
    }

    [Theory]
    [InlineData("plain")]
    [InlineData("$$value")]
    [InlineData("$= \"value\"")]
    public void Counter_rejects_all_input_box_forms_and_requires_an_existing_variable(string input)
    {
        var counter = ActionModules.Create("sys:textCounter"); counter.Inputs["content"].Value = input;
        var program = new ActionProgram { Steps = [counter] };
        Assert.Contains("content", Assert.Throws<InvalidDataException>(() => ActionProgramValidator.Validate(program)).Message);
        counter.Inputs["content"].Variable = "missing"; Assert.Throws<InvalidDataException>(() => ActionProgramValidator.Validate(program));
        counter.Inputs["content"].Variable = ActionModules.InputParameterName;
        Assert.True(ActionFlowRunner.Run(program, Host()).Completed);
    }

    [Fact]
    public void Cancelling_the_counter_keeps_every_bound_output_unchanged()
    {
        var counter = ActionModules.Create("sys:textCounter"); counter.Inputs["content"].Variable = "input";
        counter.Outputs = new() { ["line"] = "lines", ["char"] = "chars" };
        var program = new ActionProgram { Variables = [new() { Name = "input", DefaultValue = new string('中',100) },
            new() { Name = "lines", Type = ActionValueType.Integer, DefaultValue = "7" }, new() { Name = "chars", Type = ActionValueType.Integer, DefaultValue = "9" }], Steps = [counter] };
        int checks = 0; var result = ActionFlowRunner.Run(program, new() { OpenUrl = _ => { }, IsCancelled = () => ++checks >= 20 });
        Assert.True(result.Cancelled); Assert.Equal(7L, result.Variables["lines"]); Assert.Equal(9L, result.Variables["chars"]);
    }

    [Fact]
    public void Typed_subprogram_transfers_preserve_dates_and_failed_integer_output_conversion_is_atomic()
    {
        var sub = new ActionSubprogram { Name = "typed", Variables = [new() { Name = "date", Type = ActionValueType.DateTime, IsInput = true, IsOutput = true },
            new() { Name = "number", Type = ActionValueType.Number, DefaultValue = "1.5", IsOutput = true }] };
        var call = ActionModules.Create("sys:subprogram"); call.SubprogramId = sub.Id; call.Inputs["input:date"] = new() { Value = "$= new DateTime(2031,2,3)" };
        call.Outputs = new() { ["isSuccess"] = "ok", ["output:date"] = "date", ["output:number"] = "number" };
        var program = new ActionProgram { Variables = [new() { Name = "ok", Type = ActionValueType.Boolean }, new() { Name = "date", Type = ActionValueType.DateTime },
            new() { Name = "number", Type = ActionValueType.Integer, DefaultValue = "7" }], Subprograms = [sub], Steps = [call] };
        var result = ActionFlowRunner.Run(program, Host()); Assert.False(result.Completed);
        Assert.Equal(false, result.Variables["ok"]); Assert.Equal(DateTime.MinValue, result.Variables["date"]); Assert.Equal(7L, result.Variables["number"]);
        sub.Variables[1].DefaultValue = "2";
        result = ActionFlowRunner.Run(program, Host()); Assert.True(result.Completed);
        Assert.Equal(new DateTime(2031,2,3), result.Variables["date"]); Assert.Equal(2L, result.Variables["number"]);
    }

    [Fact]
    public async Task Initial_values_are_frozen_before_preparation_without_losing_typed_integer_or_date()
    {
        var date = new DateTime(2031, 2, 3, 4, 5, 6, DateTimeKind.Utc);
        var values = new Dictionary<string, object> { ["big"] = 9007199254740993L, ["date"] = date };
        var stop = ActionModules.Create("sys:stop"); stop.Inputs["return"].Value = "$= {big}.ToString() + \"/\" + {date}.ToString(\"O\")";
        var action = new ActionDefinition { Name = "typed inputs", Content = new ActionProgram { Variables = [new() { Name = "big", Type = ActionValueType.Integer },
            new() { Name = "date", Type = ActionValueType.DateTime }], Steps = [stop] } };
        var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var runtime = new ActionRuntime(); var running = runtime.RunAsync(action, new() { OpenUrl = _ => { }, InitialVariables = values }, prepare: _ => ready.Task);
        values["big"] = 3L; values["date"] = date.AddDays(1); ready.SetResult();
        var result = await running.WaitAsync(TimeSpan.FromSeconds(10)); Assert.True(result.Completed);
        Assert.Equal("9007199254740993/" + date.ToString("O", CultureInfo.InvariantCulture), result.ReturnValue);
    }

    [Fact]
    public void Durable_typed_captures_survive_real_config_reload_and_a_fresh_runtime()
    {
        var now = new DateTime(2030,1,1); var date = new DateTime(2031,2,3,4,5,6,DateTimeKind.Utc);
        var block = ActionModules.Create(ActionAppointment.StepsModule); block.Inputs["capture"].Value = "[\"big\",\"date\"]";
        var format = Format("{0:D}/{1:O}"); format.Inputs["p0"].Variable = "big"; format.Inputs["p1"].Variable = "date";
        var stop = ActionModules.Create("sys:stop"); stop.Inputs["return"].Variable = "text"; block.Then = [format, stop];
        var action = new ActionDefinition { Name = "typed appointment", Content = new ActionProgram { Variables = [new() { Name = "big", Type = ActionValueType.Integer, DefaultValue = "9007199254740993" },
            new() { Name = "date", Type = ActionValueType.DateTime, DefaultValue = date.ToString("O",CultureInfo.InvariantCulture) }, new() { Name = "text" }], Steps = [block] } };
        Reminder? reminder = null;
        Assert.True(new ActionRuntime().Run(action, new() { OpenUrl = _ => { }, Now = () => now, ScheduleAction = (request, _) => { reminder = ActionAppointment.Prepare(request, new(), now); return reminder.Id; } }).Completed);
        Assert.Equal(9007199254740993L, reminder!.LibraryAction!.CapturedVariables["big"].GetInt64());
        var directory = Path.Combine(Path.GetTempPath(), "cw-typed-capture-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(directory);
        try
        {
            var path = Path.Combine(directory,"settings.json"); ConfigStore.Write(new() { Reminders = [reminder] }, path);
            var plan = new ActionReminderPlan(ConfigStore.Read(path).Reminders.Single(), new());
            var result = new ActionRuntime().Run(plan.Action, new() { OpenUrl = _ => { }, InitialVariables = plan.InitialVariables }, plan.Document);
            Assert.True(result.Completed); Assert.Equal("9007199254740993/" + date.ToString("O", CultureInfo.InvariantCulture), result.ReturnValue);
            Assert.Equal(DateTimeKind.Utc, ((DateTime)result.Variables["date"]).Kind);
        }
        finally { Directory.Delete(directory, true); }
    }
}
