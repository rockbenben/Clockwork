using Clockwork.Core;

namespace Clockwork.Tests.Core;

public class ActionScriptCompilerTests
{
    [Theory]
    [InlineData("void Other() {}", "INVALID_ENTRY")]
    [InlineData("void Main(){} void Main(int x){}", "INVALID_ENTRY")]
    [InlineData("void Main<T>() {}", "INVALID_ENTRY")]
    [InlineData("void Main() { while(true) { lock(new object()){} } }", "UNSUPPORTED_SYNTAX")]
    [InlineData("async void Main() { await System.Threading.Tasks.Task.Delay(1); }", "UNSUPPORTED_SYNTAX")]
    [InlineData("object Main() { yield return 1; }", "UNSUPPORTED_SYNTAX")]
    [InlineData("void Main() { goto end; end: return; }", "UNSUPPORTED_SYNTAX")]
    [InlineData("void Main() { try{} catch {throw;} }", "UNSUPPORTED_SYNTAX")]
    [InlineData("void Main() { T Identity<T>(T value)=>value; }", "UNSUPPORTED_SYNTAX")]
    [InlineData("class Extra {} void Main() {}", "UNSUPPORTED_SYNTAX")]
    [InlineData("void Main(float value) {}", "INVALID_PARAMETER")]
    [InlineData("void Main([ActionParameter(\"n\", Options=\"a|1\")] int value) {}", "INVALID_PARAMETER")]
    [InlineData("void Main([ActionParameter(\"s\", Options=\"a|x\\nb|x\")] string value) {}", "INVALID_PARAMETER")]
    [InlineData("void Main([ActionParameter(\"s\",Ask=true)] string quicker_in_param=\"\") {}", "INVALID_PARAMETER")]
    [InlineData("void Main([ActionParameter(null)] string value) {}", "INVALID_PARAMETER")]
    public void Unsupported_language_and_parameter_contracts_are_rejected_without_execution(string source, string code)
    { var error = Assert.Throws<ActionScriptException>(() => ActionScriptCompiler.Analyze(source)); Assert.Equal(code, error.Code); }

    [Fact]
    public void Parameter_rules_and_explicit_required_overrides_are_inferred_without_running_main()
    {
        var schema = ActionScriptCompiler.Analyze("void Main(string required, string? optional, [ActionParameter(\"title\", Required=false, MultiLine=true, Description=\"help\")] string relaxed, string quicker_in_param) { throw new Exception(\"not during analysis\"); }");
        Assert.True(schema[0].Required); Assert.False(schema[1].Required); Assert.False(schema[2].Required);
        Assert.True(schema[2].MultiLine); Assert.Equal("help", schema[2].Description); Assert.False(schema[3].Required); Assert.True(schema[3].HasDefault);
        string many = "void Main(" + string.Join(",", Enumerable.Range(0, 65).Select(i => "int p" + i)) + "){}";
        Assert.Equal("INVALID_ENTRY", Assert.Throws<ActionScriptException>(() => ActionScriptCompiler.Analyze(many)).Code);
    }
}
