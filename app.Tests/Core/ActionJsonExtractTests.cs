using System.IO;
using Clockwork.Core;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace Clockwork.Tests.Core;

public class ActionJsonExtractTests
{
    private static ActionModuleResult Extract(object data, string[]? paths = null, bool dates = false, Func<bool>? cancelled = null)
        => ActionJsonExtract.Execute(key => key switch
        {
            "data" => data, "dateAsString" => dates,
            _ => paths?.ElementAtOrDefault(int.Parse(key[1..], System.Globalization.CultureInfo.InvariantCulture)) ?? "",
        }, cancelled ?? (() => false));
    private static ActionProgramStep Step(string data, string path = "x")
    {
        var step = ActionModules.Create(ActionJsonExtract.Key); step.Inputs["data"].Value = data; step.Inputs["p0"].Value = path;
        step.Outputs = new() { ["isSuccess"] = "ok", ["v0"] = "value", ["rootToken"] = "root" }; return step;
    }
    private static ActionProgram Program(ActionProgramStep step) => new() { Variables = [new() { Name = "ok", Type = ActionValueType.Boolean, DefaultValue = "true" },
        new() { Name = "value", Type = ActionValueType.Any, DefaultValue = "preserved" }, new() { Name = "root", Type = ActionValueType.Any, DefaultValue = "old root" }], Steps = [step] };
    private static ActionFlowHost Host() => new() { OpenUrl = _ => Assert.Fail("pure JSON test") };

    [Fact]
    public void Five_paths_extract_native_scalars_and_keep_complex_values_as_JToken()
    {
        var result = Extract("{\"s\":\"text\",\"n\":9007199254740993,\"b\":true,\"z\":null,\"o\":{\"a\":[1,2]}}", ["s","n","b","z","o"]);
        Assert.True(result.Success, result.Error); Assert.Equal(true,result.Outputs["isSuccess"]);
        Assert.Equal("text",result.Outputs["v0"]); Assert.Equal(9007199254740993L,Assert.IsType<long>(result.Outputs["v1"]));
        Assert.Equal(true,result.Outputs["v2"]); Assert.Null(result.Outputs["v3"]);
        Assert.IsType<JObject>(result.Outputs["v4"]); Assert.IsType<JObject>(result.Outputs["rootToken"]);
    }

    [Fact]
    public void Numbers_beyond_Int64_remain_exact_objects_and_can_be_used_in_expressions()
    {
        var result = Extract("{\"big\":9223372036854775808,\"fraction\":1.25}",["big","fraction"]);
        Assert.True(result.Success); Assert.IsType<System.Numerics.BigInteger>(result.Outputs["v0"]); Assert.Equal(1.25d,result.Outputs["v1"]);
        Assert.Throws<InvalidDataException>(() => ActionParameters.ConvertValue(result.Outputs["v0"],ActionValueType.Integer));
        var next = ActionExpression.Evaluate("$= (System.Numerics.BigInteger){big} + 1",new Dictionary<string,object> { ["big"] = result.Outputs["v0"] });
        Assert.Equal("9223372036854775809",next.ToString());
    }

    [Fact]
    public void JsonPath_supports_recursive_queries_filters_indexes_and_quoted_keys()
    {
        const string data = "{\"Dot.Name\":\"dot\",\"Manufacturers\":[{\"Name\":\"A\",\"Products\":[{\"Name\":\"x\",\"Price\":50}]},{\"Name\":\"B\",\"Products\":[{\"Name\":\"y\",\"Price\":99.95},{\"Name\":\"z\",\"Price\":4}]}]}";
        var result = Extract(data,["['Dot.Name']","Manufacturers[0].Name","$..Products[*].Name","$..Products[?(@.Price >= 50)].Name"]);
        Assert.True(result.Success,result.Error); Assert.Equal("dot",result.Outputs["v0"]); Assert.Equal("A",result.Outputs["v1"]);
        Assert.Equal(new[] { "x","y","z" },Assert.IsType<JArray>(result.Outputs["v2"]).Values<string>());
        Assert.Equal(new[] { "x","y" },Assert.IsType<JArray>(result.Outputs["v3"]).Values<string>());
    }

    [Fact]
    public void List_prefix_forces_an_array_for_zero_one_and_multiple_matches_without_mutating_input()
    {
        var root = JObject.Parse("{\"items\":[1,2],\"one\":1}");
        var result = Extract(root,["list:missing","list:one","list:items[*]","list:$"]);
        Assert.True(result.Success,result.Error); Assert.Empty(Assert.IsType<JArray>(result.Outputs["v0"]));
        Assert.Single(Assert.IsType<JArray>(result.Outputs["v1"])); Assert.Equal(2,Assert.IsType<JArray>(result.Outputs["v2"]).Count);
        Assert.Null(root.Parent); Assert.Single(Assert.IsType<JArray>(result.Outputs["v3"]));
        Assert.Same(root,result.Outputs["rootToken"]); Assert.True(JToken.DeepEquals(root,((JArray)result.Outputs["v3"])[0]));
        Assert.False(Extract(root,["list:"]).Success);
    }

    [Fact]
    public void Blank_paths_are_unwritten_missing_paths_write_null_and_json_null_is_a_successful_value()
    {
        var result = Extract("{\"x\":null}",["","missing","x"]);
        Assert.True(result.Success); Assert.False(result.Outputs.ContainsKey("v0")); Assert.Null(result.Outputs["v1"]); Assert.Null(result.Outputs["v2"]);
        result = Extract("null",["$"]); Assert.True(result.Success); Assert.Null(result.Outputs["v0"]); Assert.IsType<JValue>(result.Outputs["rootToken"]);
        result = Extract(new JValue("not JSON text"),["$"]); Assert.True(result.Success); Assert.Equal("not JSON text",result.Outputs["v0"]);
    }

    [Fact]
    public void Date_option_preserves_lexical_text_when_parsing_but_does_not_reparse_existing_tokens()
    {
        const string timestamp = "2031-02-03T04:05:06.1234567Z";
        var normal = Extract("{\"date\":\""+timestamp+"\"}",["date"]);
        Assert.True(normal.Success); var date = Assert.IsType<DateTime>(normal.Outputs["v0"]); Assert.Equal(DateTimeKind.Utc,date.Kind);
        var text = Extract("{\"date\":\""+timestamp+"\"}",["date"],dates:true);
        Assert.Equal(timestamp,text.Outputs["v0"]); Assert.Equal(JTokenType.String,((JObject)text.Outputs["rootToken"])["date"]!.Type);
        var reuse = Extract(normal.Outputs["rootToken"],["date"],dates:true);
        Assert.IsType<DateTime>(reuse.Outputs["v0"]); Assert.Same(normal.Outputs["rootToken"],reuse.Outputs["rootToken"]);
    }

    [Theory]
    [InlineData("")]
    [InlineData("{bad}")]
    [InlineData("{} {}")]
    public void Invalid_or_multiple_root_documents_fail_without_returning_partial_outputs(string data)
    {
        var failed = Extract(data,["x"]); Assert.False(failed.Success); Assert.Single(failed.Outputs); Assert.Equal(false,failed.Outputs["isSuccess"]);
        Assert.NotEmpty(failed.Error!);
    }

    [Fact]
    public void Depth_errors_and_invalid_paths_report_the_input_or_numbered_path()
    {
        var failed = Extract(new string('[',70)+"0"+new string(']',70)); Assert.False(failed.Success); Assert.Single(failed.Outputs);
        failed = Extract("{\"x\":1}",["x","$.bad["]); Assert.False(failed.Success); Assert.Single(failed.Outputs);
        Assert.StartsWith(ActionJsonExtract.Module.Inputs.Single(p => p.Key=="p1").DisplayLabel+":",failed.Error);
        Assert.False(Extract(42L).Success);
    }

    [Fact]
    public void Failure_policy_is_resolved_before_status_writes_and_old_values_remain_available()
    {
        var step = Step("bad JSON"); var program = Program(step);
        step.Inputs["stopIfFail"].Variable = "ok";
        var result = ActionFlowRunner.Run(program,Host()); Assert.False(result.Completed); Assert.Equal(false,result.Variables["ok"]);
        Assert.Equal("preserved",result.Variables["value"]); Assert.Equal("old root",result.Variables["root"]);
        step.Inputs["stopIfFail"] = new() { Value = "false" };
        result = ActionFlowRunner.Run(program,Host()); Assert.True(result.Completed); Assert.Single(result.Events,e => !e.Success);
        step.Inputs["data"].Value = "{\"x\":1}"; step.Inputs["p1"].Value = "$= int.Parse(\"bad\").ToString()";
        result = ActionFlowRunner.Run(program,Host()); Assert.False(result.Completed);
        Assert.Equal("p1",Assert.Single(result.Events).ExpressionError!.Field); Assert.Equal(true,result.Variables["ok"]);
    }

    [Fact]
    public void Output_conversion_remains_atomic_and_is_not_hidden_by_stopIfFail()
    {
        var step = Step("{\"x\":\"not an integer\"}"); step.Inputs["stopIfFail"].Value = "false";
        var program = Program(step); program.Variables.Single(v => v.Name=="ok").DefaultValue = "false";
        program.Variables.Single(v => v.Name=="value").Type = ActionValueType.Integer; program.Variables.Single(v => v.Name=="value").DefaultValue = "7";
        var result = ActionFlowRunner.Run(program,Host()); Assert.False(result.Completed);
        Assert.Equal(false,result.Variables["ok"]); Assert.Equal(7L,result.Variables["value"]); Assert.Equal("old root",result.Variables["root"]);
    }

    [Fact]
    public void JArray_list_binding_unwraps_scalar_items_and_keeps_object_items()
    {
        var array = JArray.Parse("[1,true,\"s\",null,{\"x\":2}]");
        var values = Assert.IsType<List<object>>(ActionParameters.ConvertValue(array,ActionValueType.List));
        Assert.Equal(1L,values[0]); Assert.Equal(true,values[1]); Assert.Equal("s",values[2]); Assert.Null(values[3]); Assert.IsType<JObject>(values[4]);
        Assert.Equal(1L,ActionParameters.ConvertValue(values[0],ActionValueType.Integer));
        Assert.Throws<InvalidDataException>(() => ActionParameters.ConvertValue(JObject.Parse("{\"x\":1}"),ActionValueType.List));
        foreach (JToken token in new JToken[] { new JObject(),new JArray(),new JValue(1L) }) Assert.Throws<InvalidDataException>(() => ActionCapturedValues.Freeze(token));
    }

    [Fact]
    public void Following_expressions_can_use_JsonConvert_JToken_dynamic_indexing_and_LINQ()
    {
        var step = Step("{\"items\":[{\"name\":\"A\",\"id\":1},{\"name\":\"B\",\"id\":2}]}","items");
        var stop = ActionModules.Create("sys:stop"); stop.Inputs["return"].Value = "$= string.Join(\",\", ((JArray){value}).Select(x => (string)x[\"name\"])) + \":\" + (long){root}[\"items\"][1][\"id\"]";
        var program = Program(step); program.Steps.Add(stop);
        var result = ActionFlowRunner.Run(program,Host()); Assert.True(result.Completed,result.Events.LastOrDefault()?.Error); Assert.Equal("A,B:2",result.ReturnValue);
        Assert.IsType<JObject>(ActionExpression.Evaluate("$= JsonConvert.DeserializeObject(\"{\\\"x\\\":1}\")",new Dictionary<string,object>()));
        Assert.Equal("A",ActionExpression.Evaluate("$= (string){obj}[\"items\"][0][\"name\"]",new Dictionary<string,object> { ["obj"] = result.Variables["root"] }));
    }

    [Fact]
    public void Dynamic_paths_are_evaluated_again_in_each_iteration()
    {
        var loop = ActionModules.Create("sys:repeat"); loop.Inputs["count"].Value = "2"; loop.Outputs["count"] = "index";
        var extract = Step("{\"items\":[\"a\",\"b\"]}"); extract.Inputs["p0"].Value = "$= \"items[\" + {index} + \"]\"";
        var open = ActionModules.Create("sys:openUrl"); open.Inputs["url"].Value = "$$https://example.com/{value}"; loop.Then = [extract,open];
        var program = Program(loop); program.Variables.Add(new() { Name = "index",Type = ActionValueType.Integer });
        var opened = new List<string>(); var result = ActionFlowRunner.Run(program,new() { OpenUrl = opened.Add });
        Assert.True(result.Completed); Assert.Equal(new[] { "https://example.com/a","https://example.com/b" },opened);
    }

    [Fact]
    public void Json_selection_flows_through_arrays_each_nested_extraction_integer_if_and_url()
    {
        var read = ActionModules.Create("sys:getSelectedText"); read.Outputs["output"] = "json";
        var extract = ActionModules.Create(ActionJsonExtract.Key); extract.Inputs["data"].Variable = "json"; extract.Inputs["p0"].Value = "items"; extract.Outputs["v0"] = "items";
        var each = ActionModules.Create("sys:each"); each.Inputs["input"].Variable = "items"; each.Outputs["item"] = "item";
        var child = ActionModules.Create(ActionJsonExtract.Key); child.Inputs["data"].Variable = "item"; child.Inputs["p0"].Value = "id"; child.Inputs["p1"].Value = "name";
        child.Outputs = new() { ["v0"] = "id",["v1"] = "name" };
        var branch = ActionModules.Create("sys:if"); branch.Inputs["condition"].Value = "$= {id} > 1";
        var open = ActionModules.Create("sys:openUrl"); open.Inputs["url"].Value = "$$https://example.com/{id}/{name}"; branch.Then.Add(open); each.Then = [child,branch];
        var program = new ActionProgram { Variables = [new() { Name = "json" },new() { Name = "items",Type = ActionValueType.List },
            new() { Name = "item",Type = ActionValueType.Any },new() { Name = "id",Type = ActionValueType.Integer },new() { Name = "name" }],Steps = [read,extract,each] };
        var opened = new List<string>(); var result = new ActionRuntime().Run(new() { Name = "JSON pipeline",Content = program },new() { OpenUrl = opened.Add,
            ReadSelectedText = (_, _) => new(true,"{\"items\":[{\"id\":1,\"name\":\"A\"},{\"id\":2,\"name\":\"B\"}]}") });
        Assert.True(result.Completed,result.Events.LastOrDefault()?.Error); Assert.Equal("https://example.com/2/B",Assert.Single(opened));
    }

    [Fact]
    public void Cancellation_interrupts_parsing_and_query_enumeration_and_regex_queries_time_out()
    {
        int checks = 0;
        Assert.Throws<OperationCanceledException>(() => Extract("["+string.Join(',',Enumerable.Repeat("12345",10000))+"]",cancelled:() => ++checks>=5));
        checks = 0;
        Assert.Throws<OperationCanceledException>(() => Extract(JArray.FromObject(Enumerable.Range(0,100)),["list:$[*]"],cancelled:() => ++checks>=8));
        var data = new JArray(new JObject { ["s"] = new string('a',20000)+"!" });
        Assert.False(Extract(data,["$[?(@.s =~ /^(a+)+$/)].s"]).Success);
    }

    [Fact]
    public void Type_metadata_is_only_data_and_license_is_embedded_in_the_application()
    {
        var result = Extract("{\"$type\":\"Missing.Type, Missing.Assembly\",\"x\":1}",["['$type']","x"]);
        Assert.True(result.Success); Assert.Equal("Missing.Type, Missing.Assembly",result.Outputs["v0"]); Assert.Equal(1L,result.Outputs["v1"]);
        using var stream = typeof(ActionJsonExtract).Assembly.GetManifestResourceStream("Clockwork.Newtonsoft.Json.License.txt"); Assert.NotNull(stream);
        using var reader = new StreamReader(stream); Assert.Contains("James Newton-King",reader.ReadToEnd());
    }
}
