using Clockwork.Core;

namespace Clockwork.Tests.Core;

public class ActionScriptLanguageTests
{
    private static (ActionScriptLanguage Language, int Offset) At(string marked)
    { int at = marked.IndexOf('|'); Assert.True(at >= 0); return (new(marked.Remove(at, 1)), at); }

    [Theory]
    [InlineData("void Main(){qk.|}", "Clipboard")]
    [InlineData("void Main()\n{\n qk.|\n}", "Clipboard")]
    [InlineData("void Main()\n{\n qk. |\n}", "Clipboard")]
    [InlineData("void Main(){qk./* gap */ |}", "Clipboard")]
    [InlineData("void Main(){qk.Context.ActiveWindow?.|\n}", "Title")]
    [InlineData("public static void Main(){qk.|}", "Context")]
    [InlineData("void Main(){qk.Context.|}", "ActionTitle")]
    [InlineData("void Main(){qk.Context.Mouse.|}", "X")]
    [InlineData("void Main(){var c=qk.Clipboard;c.Ge|}", "GetText")]
    [InlineData("void Main(){qk.Context.ActiveWindow?.Tit|}", "Title")]
    [InlineData("void Main(){string name=\"\";name.Le|}", "Length")]
    [InlineData("void Main(string value){val|}", "value")]
    [InlineData("void Main(){int count=1;cou|}", "count")]
    [InlineData("void Main(){Math.Ab|}", "Abs")]
    [InlineData("void Main(string @class){cla|}", "class")]
    [InlineData("void Main(){var items=new[]{1};items.Le|}", "Length")]
    [InlineData("void Main(){var items=new[]{1};items.Se|}", "Select")]
    [InlineData("void Main(){var pair=(left:1,right:2);pair.le|}", "left")]
    [InlineData("void Main(){var value=new{Name=\"x\"};value.Na|}", "Name")]
    [InlineData("void Main(){System.IO.Fi|}", "File")]
    public void Completion_uses_actual_receiver_types_scopes_and_execution_modifiers(string source, string name)
    { var (language, at) = At(source); Assert.Contains(language.Complete(at).Items, item => item.Name == name); }

    [Theory]
    [InlineData("void Main(){qk.Unknown.|}")]
    [InlineData("void Main(){qk.__cw_|}")]
    [InlineData("void Main(){qk.Clipboard._|}")]
    [InlineData("void Main(){// qk.|\n}")]
    [InlineData("void Main(){/* qk.| */}")]
    [InlineData("void Main(){string x=\"qk.|\";}")]
    [InlineData("void Main(){string x=\"\"\"qk.|\"\"\";}")]
    [InlineData("void Main(){string x=$\"qk.|\";}")]
    [InlineData("void Main(){\n#if false\nqk.|\n#endif\n}")]
    public void Unsupported_private_and_data_positions_have_no_invented_candidates(string source)
    { var (language, at) = At(source); Assert.Empty(language.Complete(at).Items); }

    [Fact]
    public void Replacement_span_covers_the_entire_identifier_and_keeps_original_offsets()
    {
        const string marked = "// 😀\npublic static void Main(){qk.Cl|ipboard;}";
        var (language, at) = At(marked); var completion = language.Complete(at);
        Assert.Equal(marked.IndexOf("Cl|", StringComparison.Ordinal), completion.Start); Assert.Equal("Clipboard".Length, completion.Length);
        var item = Assert.Single(completion.Items, item => item.Name == "Clipboard"); Assert.Equal("Clipboard", item.Text); Assert.Contains(item.Signatures, signature => signature.Contains("ActionScriptClipboard", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("void Main(){qk.Log(|);}", "string level = \"info\"")]
    [InlineData("void Main(){qk.Log(\"text\",|);}", "string message")]
    [InlineData("void Main(){qk.Wait(|);}", "int durationMs")]
    [InlineData("void Main(){qk.Log(\"abc|\");}", "string message")]
    [InlineData("void Main(){qk.Log(Math.Abs(|));}", "Math.Abs")]
    [InlineData("void Main(){qk.Log(|", "string message")]
    [InlineData("void Main(){var p=new Pt(|);}", "int X")]
    public void Signatures_show_real_parameters_defaults_and_innermost_calls(string source, string expected)
    { var (language, at) = At(source); Assert.Contains(language.Signatures(at), signature => signature.Contains(expected, StringComparison.Ordinal)); }

    [Theory]
    [InlineData("void Main(){qk.Log(\"x\");|}")]
    [InlineData("void Main(){// qk.Log(|\n}")]
    [InlineData("void Main(){qk.Unknown(|);}")]
    public void Signatures_do_not_invent_unresolved_or_outside_call_contexts(string source)
    { var (language, at) = At(source); Assert.Empty(language.Signatures(at)); }

    [Fact]
    public void Hover_uses_the_original_bound_symbol_after_modifier_masking()
    {
        const string source = "public static void Main(){qk.Wait(1);}";
        var language = new ActionScriptLanguage(source); Assert.Contains(language.Describe(source.IndexOf("Wait", StringComparison.Ordinal)), signature => signature.Contains("int durationMs", StringComparison.Ordinal));
        Assert.Empty(language.Describe(source.IndexOf('1')));
    }

    [Fact]
    public void Analysis_never_emits_or_runs_the_draft()
    {
        string key = "cw-language-" + Guid.NewGuid().ToString("N"); var (language, at) = At("void Main(){AppDomain.CurrentDomain.SetData(\"" + key + "\",true);qk.|}");
        try { Assert.Contains(language.Complete(at).Items, item => item.Name == "Log"); Assert.Null(AppDomain.CurrentDomain.GetData(key)); }
        finally { AppDomain.CurrentDomain.SetData(key, null); }
    }
}
