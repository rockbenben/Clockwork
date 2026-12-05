using Clockwork.Core;

namespace Clockwork.Tests.Core;

public class ActionSourceFoldingTests
{
    [Theory]
    [InlineData("void Main(){ return; }", 0)]
    [InlineData("void Main()\n{\n return;\n}", 1)]
    [InlineData("void Main()\r\n{\r\n if(true)\r\n {\r\n }\r\n}", 2)]
    [InlineData("class C\n{\n void M()\n {\n }\n}", 2)]
    [InlineData("void Main()\n{\n var x = new[]{\n 1,2\n };\n}", 2)]
    [InlineData("void Main()\n{\n // {\n // }\n}", 1)]
    [InlineData("void Main()\n{\n /* {\n } */\n}", 1)]
    [InlineData("string Main()\n{\n return @\"{\n }\";\n}", 1)]
    [InlineData("string Main()\n{\n return \"\"\"\n {\n }\n \"\"\";\n}", 1)]
    [InlineData("string Main()\n{\n return $\"value={\n 1+2}\";\n}", 1)]
    [InlineData("void Main()\n{\n return;", 0)]
    [InlineData("void Main()\n{\n if (true)\n {\n }", 1)]
    [InlineData("", 0)]
    public void Only_complete_multiline_syntax_brace_pairs_fold(string source, int count)
    {
        var regions = ActionSourceFolding.Find(source); Assert.Equal(count, regions.Length);
        Assert.Equal(regions.OrderBy(region => region.Start), regions);
        foreach (var region in regions) { Assert.Equal('{', source[region.Start]); Assert.Equal('}', source[region.End - 1]); Assert.Contains('\n', source[region.Start..region.End]); }
    }

    [Fact]
    public void Offsets_refer_to_original_utf16_source_without_execution_or_rewriting()
    {
        const string source = "// 😀\nvoid Main()\n{\n throw new Exception();\n}";
        var region = Assert.Single(ActionSourceFolding.Find(source));
        Assert.Equal(source.IndexOf('{'), region.Start); Assert.Equal(source.Length, region.End);
    }
}
