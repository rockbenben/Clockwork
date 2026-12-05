using System.Globalization;
using System.IO;
using System.Text.Json;
using Clockwork.Core;

namespace Clockwork.Tests.Core;

public class ActionInputScriptParserTests
{
    private static JsonElement Contract()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory != null && !File.Exists(Path.Combine(directory.FullName, "app.Tests/Fixtures/QuickerInputScriptContract.json"))) directory = directory.Parent;
        Assert.NotNull(directory); using var json = JsonDocument.Parse(File.ReadAllText(Path.Combine(directory.FullName, "app.Tests/Fixtures/QuickerInputScriptContract.json"))); return json.RootElement.Clone();
    }
    public static IEnumerable<object[]> Examples() => Contract().GetProperty("examples").EnumerateArray().Select(row => new object[] { row.GetProperty("script").GetString()!, row.Clone() });
    [Theory] [MemberData(nameof(Examples))]
    public void Target_examples_produce_typed_instructions_without_executing_any_input(string source, JsonElement row)
    {
        var plan = ActionInputScript.Parse(source); Assert.Equal(source, plan.Source);
        Assert.Equal(row.GetProperty("kinds").EnumerateArray().Select(k => k.GetString()), plan.Instructions.Select(i => i.Kind.ToString()));
        if (row.TryGetProperty("text", out var text)) Assert.Equal(text.GetString(), plan.Instructions[0].Text);
        if (row.TryGetProperty("number", out var number)) Assert.Equal(number.GetInt64(), plan.Instructions[0].Number);
    }
    [Fact]
    public void Target_snapshot_covers_every_documented_kind_and_keeps_the_module_contract()
    {
        var contract = Contract(); Assert.Equal(ActionInputScript.Key, contract.GetProperty("key").GetString()); Assert.False(contract.GetProperty("inFlightStop").GetBoolean());
        Assert.Equal(new[] { "data", "stopIfFail" }, contract.GetProperty("inputs").EnumerateArray().Select(p => p.GetProperty("key").GetString()));
        Assert.Equal("isSuccess", Assert.Single(contract.GetProperty("outputs").EnumerateArray()).GetProperty("key").GetString());
        var kinds = contract.GetProperty("examples").EnumerateArray().SelectMany(row => ActionInputScript.Parse(row.GetProperty("script").GetString()!).Instructions).Select(i => i.Kind).Distinct().Order().ToArray();
        Assert.Equal(Enum.GetValues<ActionInputScriptKind>().Order(), kinds);
    }
    [Fact]
    public void Comments_CRLF_CR_LF_and_aliases_preserve_original_offsets_and_logical_lines()
    {
        const string source = " // comment\r\n input:a:b ;still text;;delay:5\rmove:1,2\n";
        var plan = ActionInputScript.Parse(source); Assert.Equal(new[] { 2, 3, 4 }, plan.Instructions.Select(i => i.Line));
        Assert.Equal("a:b ;still text", plan.Instructions[0].Text);
        Assert.Equal(new[] { " input:a:b ;still text", "delay:5", "move:1,2" }, plan.Instructions.Select(i => source.Substring(i.Offset, i.Length)));
    }
    [Fact]
    public void Text_spaces_backslashes_percent_and_expression_prefixes_remain_literal()
    {
        const string text = "  $= {variable} + %20 中文🙂 \\t  "; var plan = ActionInputScript.Parse("input:" + text + "\npaste:" + text);
        Assert.All(plan.Instructions, i => Assert.Equal(text, i.Text));
        Assert.Equal("a\tb\r\nc\\d", Assert.Single(ActionInputScript.Parse(@"input2:a\tb\r\nc\\d").Instructions).Text);
    }
    [Fact]
    public void Chords_and_percent_coordinates_have_independent_immutable_values()
    {
        var plan = ActionInputScript.Parse("hotkey:Ctrl+Alt+D1\nmoveto:50%,25%\nmove:-1.5,2"); var chord = plan.Instructions[0];
        Assert.Equal(new ushort[] { 0x11, 0x12 }, chord.Modifiers); Assert.Equal(new ushort[] { 0x31 }, chord.Keys);
        Assert.Equal(new[] { new ActionMouseCoordinate(50, true), new ActionMouseCoordinate(25, true) }, plan.Instructions[1].Coordinates);
        Assert.Throws<NotSupportedException>(() => ((IList<ushort>)chord.Keys)[0] = 0x42);
        Assert.Throws<NotSupportedException>(() => ((IList<ActionInputScriptInstruction>)plan.Instructions).Clear());
    }
    [Theory]
    [InlineData("unknown:x")] [InlineData("input")]
    [InlineData("sendkeys:{UNKNOWN}")] [InlineData("sendkeys:^(x")]
    [InlineData("delay:-1")] [InlineData("delay:1.5")] [InlineData("delay:2147483648")]
    [InlineData("wheel:1,5")] [InlineData("wheeldelta:NaN")] [InlineData("hwheel:--1")]
    [InlineData("moveto:1")] [InlineData("moveto:NaN,2")] [InlineData("move:50%,2")] [InlineData("move:2147483648,0")]
    [InlineData("click:fourth")] [InlineData("down:")]
    [InlineData("keypress:#0")] [InlineData("keypress:#255")] [InlineData("keypress:#1")] [InlineData("keypress:175")]
    [InlineData("keypress:A,B")] [InlineData("keypress:Control+S")] [InlineData("keypress:NoSuchKey")]
    [InlineData("hotkey:Ctrl++S")] [InlineData("hotkey:Ctrl+Ctrl+S")] [InlineData("hotkey:Ctrl+LControlKey+S")]
    [InlineData("input2:\\q")] [InlineData("input2:trailing\\")]
    [InlineData("pastefile:")] [InlineData("pastefile:C:\\a;")]
    public void Invalid_rows_fail_before_a_plan_can_be_admitted_and_point_to_the_original_row(string invalid)
    {
        string source = "// before\r\ninput:valid;;" + invalid; var error = Assert.Throws<ActionInputScriptException>(() => ActionInputScript.Parse(source));
        Assert.Equal(3, error.Line); Assert.Equal("// before\r\ninput:valid;;".Length, error.Offset);
        Assert.Equal(invalid.Split(";;", StringSplitOptions.None)[0], source.Substring(error.Offset, error.Length));
    }
    [Theory] [InlineData("keydown:Ctrl", 1)] [InlineData("input:x\nkeydown:F1", 2)] [InlineData("delay:0;;down:left", 2)]
    public void An_unclosed_key_or_mouse_down_points_back_to_its_original_row(string source, int line)
    {
        var error = Assert.Throws<ActionInputScriptException>(() => ActionInputScript.Parse(source)); Assert.Equal(line, error.Line);
        Assert.Contains(source.Substring(error.Offset, error.Length), new[] { "keydown:Ctrl", "keydown:F1", "down:left" });
    }
    [Fact]
    public void Generic_and_left_key_names_pair_and_repeated_downs_still_require_one_release()
    {
        var plan = ActionInputScript.Parse("keydown:Ctrl\nkeydown:LControlKey\nkeypress:S\nkeyup:LControlKey\ndown:x1\ndown:x1\nup:x1"); Assert.Equal(7, plan.Instructions.Count);
        Assert.Single(ActionInputScript.Parse("keyup:Ctrl").Instructions); Assert.Single(ActionInputScript.Parse("up:left").Instructions);
        Assert.Throws<ActionInputScriptException>(() => ActionInputScript.Parse("keydown:LControlKey\nkeyup:RControlKey"));
    }
    [Fact]
    public void File_lists_are_split_once_image_paths_are_single_and_parsing_does_not_read_files()
    {
        var plan = ActionInputScript.Parse("pastefile:C:\\missing &+%20.png;D:\\also missing.txt\npasteimage:C:\\literal;name.png");
        Assert.Equal(new[] { @"C:\missing &+%20.png", @"D:\also missing.txt" }, plan.Instructions[0].Paths);
        Assert.Equal(new[] { @"C:\literal;name.png" }, plan.Instructions[1].Paths);
    }
    [Fact]
    public void Numeric_parsing_is_invariant_and_wheel_delta_units_are_not_conflated()
    {
        var before = CultureInfo.CurrentCulture;
        try { CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("de-DE"); var plan = ActionInputScript.Parse("wheel:-2\nwheeldelta:-60\nhwheel:+2\nhwheeldelta:1\nmove:1.5,-2.5");
            Assert.Equal(new long[] { -2, -60, 2, 1, 0 }, plan.Instructions.Select(i => i.Number)); Assert.Equal(1.5, plan.Instructions[4].Coordinates[0].Value); }
        finally { CultureInfo.CurrentCulture = before; }
    }
    [Theory] [InlineData(false)] [InlineData(true)]
    public void Invalid_text_has_the_correct_row_even_after_a_valid_instruction(bool surrogate)
    { string source = "input:x\ninput:" + (surrogate ? '\ud800' : '\0'); var error = Assert.Throws<ActionInputScriptException>(() => ActionInputScript.Parse(source)); Assert.Equal(2, error.Line); Assert.Equal(source.IndexOf('\n') + 1, error.Offset); }
    [Fact]
    public void Local_allocation_guards_are_checked_without_constructing_a_session()
    {
        Assert.Throws<ActionInputScriptException>(() => ActionInputScript.Parse(new string('x', ActionInputScript.TextLimit + 1)));
        Assert.Equal(ActionInputScript.InstructionLimit, ActionInputScript.Parse(string.Join('\n', Enumerable.Repeat("delay:0", ActionInputScript.InstructionLimit))).Instructions.Count);
        var error = Assert.Throws<ActionInputScriptException>(() => ActionInputScript.Parse(string.Join('\n', Enumerable.Repeat("delay:0", ActionInputScript.InstructionLimit + 1)))); Assert.Equal(ActionInputScript.InstructionLimit + 1, error.Line);
    }
}
