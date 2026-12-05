using System.IO;
using System.Text.Json;
using Clockwork.Core;

namespace Clockwork.Tests.Core;

public class ActionSendKeysTests
{
    internal static ActionProgramStep Step(string keys) { var step = ActionModules.Create(ActionSendKeys.Key); step.Inputs["keys"].Value = keys; return step; }
    internal static ActionFlowHost Host(Action<string, Func<bool>> send) => new() { OpenUrl = _ => throw new InvalidOperationException(), SendKeys = send };
    [Fact]
    public void Complete_module_contract_matches_the_target_catalog_without_invented_outputs_or_options()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory); while (root != null && !File.Exists(Path.Combine(root.FullName, "app.Tests/Fixtures/QuickerSendKeysContract.json"))) root = root.Parent; Assert.NotNull(root);
        using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(root.FullName, "app.Tests/Fixtures/QuickerSendKeysContract.json")));
        Assert.Equal(ActionSendKeys.Key, doc.RootElement.GetProperty("key").GetString());
        var input = Assert.Single(doc.RootElement.GetProperty("inputs").EnumerateArray()); var port = Assert.Single(ActionSendKeys.Module.Inputs);
        Assert.Equal(input.GetProperty("key").GetString(), port.Key); Assert.Equal(input.GetProperty("defaultValue").GetString(), port.DefaultValue); Assert.Equal(input.GetProperty("type").GetString(), port.Type.ToString());
        Assert.Empty(doc.RootElement.GetProperty("outputs").EnumerateArray()); Assert.Empty(ActionSendKeys.Module.Outputs); Assert.Single(ActionModules.All, m => m.Key == ActionSendKeys.Key);
    }
    public static TheoryData<string> Valid => new() {
        "", "^c", "^+s", "Hello~New Line", "中文字符", "🙂", "+(ec)", "^(kc)", "^kc", "{LEFT 10}", "{h 10}", "{F16}", "{f1}", "{BACKSPACE}{BS}{BKSP}",
        "{BREAK}{CAPSLOCK}{DEL}{DELETE}{DOWN}{END}{ENTER}{ESC}{HELP}{HOME}{INS}{INSERT}{LEFT}{NUMLOCK}{PGDN}{PGUP}{PRTSC}{RIGHT}{SCROLLLOCK}{TAB}{UP}",
        "{ADD}{SUBTRACT}{MULTIPLY}{DIVIDE}", "{+}{^}{%}{~}{(}{)}{[}{]}{{}{}}", "{} 3}", "{x 0}", "{LEFT }", "{TAB\t2}", "abc def", "[literal]", "(((x)))", "^+(a%b)", "^~c", "^", "{ESCAPE}{CLEAR}"
    };
    public static TheoryData<string> Invalid => new() {
        "{", "}", "{}", "{UNKNOWN}", "{WIN}", "{F17}", "{F24}", "{F01}", "{MEDIA_PLAY_PAUSE}", "{LEFT -1}", "{h 2147483648}", "{LEFT 1 }", "{h two}",
        "(abc", "abc)", "((((x))))", "^^c", "+(a+b)", "%~%a", "x\0y"
    };
    [Theory] [MemberData(nameof(Valid))]
    public void Supported_SendWait_syntax_is_preserved_byte_for_byte(string keys) => Assert.Equal(keys, ActionSendKeys.Validate(keys));
    [Theory] [MemberData(nameof(Invalid))]
    public void Invalid_syntax_is_rejected_before_entering_the_host(string keys)
    {
        int calls = 0; var result = ActionFlowRunner.Run(new ActionProgram { Steps = [Step(keys)] }, Host((_, _) => calls++));
        Assert.False(result.Completed); Assert.Equal(0, calls); var failure = Assert.Single(result.Events); Assert.Equal("keys", failure.ExpressionError?.Field);
    }
    // Pass code units as numbers so xUnit gives each unpaired surrogate its own test ID.
    [Theory] [InlineData(0xd800)] [InlineData(0xdc00)]
    public void Unpaired_surrogates_are_rejected_before_entering_the_host(int codeUnit)
        => Invalid_syntax_is_rejected_before_entering_the_host(((char)codeUnit).ToString());
    [Fact]
    public void Empty_sequence_is_a_successful_no_op_even_without_a_native_host()
    {
        var result = ActionFlowRunner.Run(new ActionProgram { Steps = [Step("")] }, new() { OpenUrl = _ => { } }); Assert.True(result.Completed); Assert.True(Assert.Single(result.Events).Success);
    }
    [Fact]
    public void Missing_host_and_native_error_stop_the_sequence_without_an_invented_success_output()
    {
        var program = new ActionProgram { Steps = [Step("^c"), Step("^v")] };
        var missing = ActionFlowRunner.Run(program, new() { OpenUrl = _ => { } }); Assert.False(missing.Completed); Assert.Single(missing.Events);
        int calls = 0; var failed = ActionFlowRunner.Run(program, Host((_, _) => { calls++; throw new InvalidOperationException("denied"); }));
        Assert.False(failed.Completed); Assert.Equal(1, calls); Assert.Contains("denied", Assert.Single(failed.Events).Error); Assert.Single(failed.Variables); Assert.DoesNotContain("isSuccess", failed.Variables.Keys);
    }
    [Fact]
    public void Bound_sequences_and_interpolation_are_evaluated_again_inside_a_loop()
    {
        var loop = ActionModules.Create("sys:repeat"); loop.Inputs["count"].Value = "2";
        var send = Step("$$^{key}"); loop.Then.Add(send);
        var assign = ActionModules.Create(ActionAssignment.Key); assign.Inputs["input"].Value = "b"; assign.Outputs["output"] = "key"; loop.Then.Add(assign);
        var program = new ActionProgram { Variables = [new() { Name = "key", DefaultValue = "a" }], Steps = [loop, Step("$= \"{LEFT 2}\"")] };
        var bound = Step(""); bound.Inputs["keys"].Variable = "key"; program.Steps.Add(bound); var calls = new List<string>();
        var result = ActionFlowRunner.Run(program, Host((keys, _) => calls.Add(keys)));
        Assert.True(result.Completed); Assert.Equal(new[] { "^a", "^b", "{LEFT 2}", "b" }, calls);
    }
    [Fact]
    public void Invalid_dynamic_expression_identifies_the_original_step_and_field()
    {
        var step = Step("$= 1L / {zero}"); var result = ActionFlowRunner.Run(new ActionProgram { Variables = [new() { Name = "zero", Type = ActionValueType.Integer, DefaultValue = "0" }], Steps = [step] }, Host((_, _) => Assert.Fail("must not send")));
        var failure = Assert.Single(result.Events); Assert.False(result.Completed); Assert.Equal(step.Id, failure.ExpressionError?.StepId); Assert.Equal("keys", failure.ExpressionError?.Field);
    }
    [Theory] [InlineData(false)] [InlineData(true)]
    public void Cancellation_before_admission_or_after_the_synchronous_call_does_not_run_later_steps(bool during)
    {
        bool cancelled = !during; int calls = 0;
        var result = ActionFlowRunner.Run(new ActionProgram { Steps = [Step("abc"), Step("def")] }, Host((_, check) => { Assert.False(check()); calls++; cancelled = true; }) with { IsCancelled = () => cancelled });
        Assert.True(result.Cancelled); Assert.Equal(during ? 1 : 0, calls); Assert.Empty(result.Events);
    }
}
