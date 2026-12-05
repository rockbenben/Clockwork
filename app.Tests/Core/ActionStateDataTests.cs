using System.Text.Json;
using Clockwork.Core;

namespace Clockwork.Tests.Core;

public class ActionStateDataTests
{
    [Theory] [InlineData(null, "null")] [InlineData("text", "\"text\"")] [InlineData(7, "7")] [InlineData(true, "true")]
    public void Json_encoding_preserves_json_scalar_identity(object? value, string expected) => Assert.Equal(expected, ActionStateData.Encode(value));
    [Fact]
    public void Supported_data_roundtrips_without_running_a_script()
    {
        Assert.Equal(new Pt(3, 4), ActionStateData.Decode<Pt>(ActionStateData.Encode(new Pt(3, 4))));
        Assert.Equal(new byte[] { 1, 2, 255 }, ActionStateData.Decode<byte[]>(ActionStateData.Encode(new byte[] { 1, 2, 255 })));
        var values = new Dictionary<string, List<Pt>> { ["items"] = [new(1, 2), new(5, 6)] };
        Assert.Equal(values["items"], ActionStateData.Decode<Dictionary<string, List<Pt>>>(ActionStateData.Encode(values))!["items"]);
        Assert.Null(ActionStateData.Decode<string>("null")); Assert.Equal("text", ActionStateData.Decode<string>("\"text\""));
    }
    [Theory] [InlineData(typeof(Win))] [InlineData(typeof(Img))] [InlineData(typeof(Ctx))] [InlineData(typeof(ActionScriptExecution))] [InlineData(typeof(Dictionary<string, Win>))]
    public void Runtime_references_are_not_state_data_types(Type type) => Assert.False(ActionStateData.Supports(type));
    [Theory] [InlineData("false")] [InlineData("{}")] [InlineData("\"raw\"")]
    public void Incompatible_typed_reads_fail_instead_of_returning_a_default(string json) => Assert.Throws<JsonException>(() => ActionStateData.Decode<int>(json));
    [Fact]
    public void Size_count_and_depth_limits_apply_to_json_read_and_write()
    {
        Assert.Equal("LIMIT_EXCEEDED", Assert.Throws<ActionScriptException>(() => ActionStateData.Encode(new int[10_001])).Code);
        string many = "[" + string.Join(',', Enumerable.Repeat("0", 10_001)) + "]";
        Assert.Equal("LIMIT_EXCEEDED", Assert.Throws<ActionScriptException>(() => ActionStateData.Decode<JsonElement>(many)).Code);
        string deep = new('[', 34); deep += "0" + new string(']', 34);
        Assert.Equal("LIMIT_EXCEEDED", Assert.Throws<ActionScriptException>(() => ActionStateData.Decode<JsonElement>(deep)).Code);
        Assert.Equal("LIMIT_EXCEEDED", Assert.Throws<ActionScriptException>(() => ActionStateData.Text(new string('中', ActionStateData.MaxBytes / 3 + 1))).Code);
    }
    [Fact]
    public void Context_cannot_be_serialized_as_state_or_invoke_its_mouse_supplier()
    {
        var execution = new ActionScriptExecution(new(), new() { OpenUrl = _ => { } });
        try { Assert.Equal("CODEC_UNSUPPORTED", Assert.Throws<ActionScriptException>(() => ActionStateData.Encode(execution.Api.Context)).Code); }
        finally { execution.Finish(); }
    }
}
