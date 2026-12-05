using Clockwork.Core;

namespace Clockwork.Tests.Core;

public class ActionExpressionCompletionTests
{
    private static (ActionScriptLanguage.Completion Completion, string Text, int Caret) At(string marked, params ActionVariable[] variables)
    { int at = marked.IndexOf('|'); Assert.True(at >= 0); string text = marked.Remove(at, 1); return (ActionExpression.Complete(text, at, variables), text, at); }
    internal static ActionVariable Hint(string type = "Newtonsoft.Json.Linq.JToken", string name = "token") => new() { Name = name, Type = ActionValueType.Any, CSharpType = type };
    [Theory]
    [InlineData("$= {token}.Ty|", "Newtonsoft.Json.Linq.JToken", "Type")]
    [InlineData("$= {token}.Ye|", "System.DateTime", "Year")]
    [InlineData("$= {token}.Co|", "List<int>", "Count")]
    [InlineData("$= {token}?.Ty|", "Newtonsoft.Json.Linq.JToken", "Type")]
    [InlineData("$= {token}.Wh|", "List<int>", "Where")]
    public void Any_type_hints_supply_real_member_and_extension_symbols(string text, string type, string name)
    { var result = At(text, Hint(type)); Assert.Contains(result.Completion.Items, item => item.Name == name); }
    [Theory]
    [InlineData("$= Math.Ab|", "Abs")]
    [InlineData("$= System.IO.Fi|", "File")]
    [InlineData("$= \"abc\".Le|", "Length")]
    [InlineData("$= new[] { 1, 2 }.Wh|", "Where")]
    public void Completion_uses_the_expression_host_imports_and_receiver_types(string text, string name)
    { Assert.Contains(At(text).Completion.Items, item => item.Name == name); }
    [Fact]
    public void Specified_types_and_basic_variables_supply_members_without_execution()
    {
        Assert.Contains(At("$= {token}.Le|", new ActionVariable { Name = "token", Type = ActionValueType.Text }).Completion.Items, item => item.Name == "Length");
        Assert.Contains(At("$= {token}.Co|", ActionSpecifiedTypeTests.Variable("List<int>", name: "token")).Completion.Items, item => item.Name == "Count");
    }
    [Theory]
    [InlineData("$= \"{to|\"")]
    [InlineData("$= \"\"\"{to|\"\"\"")]
    [InlineData("$= // {to|\n 1")]
    [InlineData("$= /* {to| */ 1")]
    [InlineData("plain {to|")]
    [InlineData("$= \"new n|\"")]
    [InlineData("$= // n|\n 1")]
    [InlineData("$= {unknown}.Ty|")]
    public void Data_comments_unknown_receivers_and_raw_text_have_no_invented_candidates(string text)
    { Assert.Empty(At(text, Hint()).Completion.Items); }
    [Theory]
    [InlineData("$= {zhong|}")]
    [InlineData("$= {zw|")]
    [InlineData("$$标题 {中文|")]
    public void Variable_completion_supports_names_full_pinyin_and_initials(string text)
    { var result = At(text, Hint(name: "中文变量")); var item = Assert.Single(result.Completion.Items); Assert.Equal("{中文变量}", item.Text); Assert.Equal("中文变量", item.Name); }
    [Fact]
    public void Empty_variable_filter_includes_the_builtin_input_and_escapes_keyword_names_as_placeholders()
    {
        var result = At("$= {|}", Hint(name: "public")); Assert.Contains(result.Completion.Items, item => item.Name == ActionModules.InputParameterName);
        var item = Assert.Single(result.Completion.Items, item => item.Name == "public"); Assert.Equal("{public}", item.Text);
        Assert.Equal("$= {public}", result.Text.Remove(result.Completion.Start, result.Completion.Length).Insert(result.Completion.Start, item.Text));
    }
    [Fact]
    public void Member_replacement_preserves_UTF16_offsets_variable_casts_and_text_after_the_identifier()
    {
        var result = At("$= /*😀*/ {token}.Le|ngth + 1", Hint("string")); var item = Assert.Single(result.Completion.Items, item => item.Name == "Length");
        Assert.Equal("Length", result.Text.Substring(result.Completion.Start, result.Completion.Length));
        string changed = result.Text.Remove(result.Completion.Start, result.Completion.Length).Insert(result.Completion.Start, item.Text);
        Assert.Equal("$= /*😀*/ {token}.Length + 1", changed); Assert.Equal(4, ActionExpression.Evaluate(changed, new Dictionary<string, object> { ["token"] = "abc" }));
    }
    [Fact]
    public void Completion_after_a_dot_inserts_without_removing_the_next_operator()
    {
        var result = At("$= {token}.| + 1", Hint("string")); Assert.Equal(0, result.Completion.Length); Assert.Equal(result.Caret, result.Completion.Start);
    }
    [Theory] [InlineData("n", "new")] [InlineData("nu", "null")] [InlineData("tr", "true")]
    public void Value_expression_keywords_are_offered_only_in_code(string prefix, string name)
    { Assert.Contains(At("$= " + prefix + "|").Completion.Items, item => item.Name == name); Assert.DoesNotContain(At("$= Math.n|", Hint()).Completion.Items, item => item.Name == name); }
    [Theory] [InlineData("")] [InlineData("Unavailable.Package.Widget")] [InlineData("List<")]
    public void Absent_or_unavailable_Any_hints_do_not_invent_members_or_restrict_runtime_values(string type)
    {
        var variable = Hint(type); variable.DefaultValue = "$= 12";
        Assert.Empty(At("$= {token}.Ty|", variable).Completion.Items);
        var output = new ActionVariable { Name = "n", Type = ActionValueType.Any, DefaultValue = "$= {token} + 1" };
        var body = new ActionProgram { Variables = [variable, output] }; ActionProgramValidator.Validate(body);
        var result = new ActionRuntime().Run(new() { Name = "hint", Content = body }, new() { OpenUrl = _ => { } }); Assert.True(result.Completed, result.Failure?.Error); Assert.Equal(13, result.Variables["n"]);
    }
    [Fact]
    public void Completion_never_initializes_defaults_or_executes_expression_methods()
    {
        string key = "cw-complete-" + Guid.NewGuid().ToString("N");
        try
        {
            var variable = Hint("string"); variable.DefaultValue = "$= AppDomain.CurrentDomain.SetData(\"" + key + "\", 1)";
            var result = At("$= AppDomain.CurrentDomain.SetData(\"" + key + "\", 2).|", variable); Assert.Null(AppDomain.CurrentDomain.GetData(key));
            Assert.Contains(At("$= {token}.Le|", variable).Completion.Items, item => item.Name == "Length"); Assert.Null(AppDomain.CurrentDomain.GetData(key));
        }
        finally { AppDomain.CurrentDomain.SetData(key, null); }
    }
    [Fact]
    public void Any_hint_changes_do_not_change_the_public_subprogram_runtime_interface()
    {
        var before = ActionPublicSubprogramChangesTests.Document(); before.PublicSubprograms[0].Variables[0].Type = ActionValueType.Any;
        var after = ConfigStore.DeepClone(before); after.PublicSubprograms[0].Variables[0].CSharpType = "Newtonsoft.Json.Linq.JToken";
        Assert.Empty(ActionPublicSubprogramChanges.Find(before, after));
    }
    [Fact]
    public void An_unknown_reference_elsewhere_does_not_hide_known_receiver_members()
    { Assert.Contains(At("$= {missing} == null ? {token}.Le| : 0", Hint("string")).Completion.Items, item => item.Name == "Length"); }
    [Fact]
    public void A_JToken_hint_does_not_replace_JObjects_dynamic_member_semantics_with_a_CLR_cast()
    {
        var values = new Dictionary<string, object> { ["token"] = Newtonsoft.Json.Linq.JObject.Parse("{\"name\":\"value\"}") }; var hint = Hint();
        Assert.Contains(At("$= {token}.Ty|", hint).Completion.Items, item => item.Name == "Type");
        Assert.Null(ActionExpression.Evaluate("$= {token}.Type", values, new ActionVariableTypes([hint])));
        Assert.Equal(Newtonsoft.Json.Linq.JTokenType.Object, ActionExpression.Evaluate("$= ((JToken){token}).Type", values, new ActionVariableTypes([hint])));
    }
}
