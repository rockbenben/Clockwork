using System.IO;
using System.Text.Json;
using Clockwork.Core;

namespace Clockwork.Tests.Core;

public class ActionSelectTests
{
    internal static ActionProgram Body(string type="single",bool stop=false)
    {
        var step=ActionModules.Create(ActionSelect.Key);step.Inputs["type"].Value=type;step.Inputs["items"].Value="Alpha|a\nBeta|b\nGamma|g";step.Inputs["stopIfCancel"].Value=stop.ToString();
        step.Outputs=new(){["isSuccess"]="ok",["textValue"]="text",["selectedIndex"]="index",["selectedIndexList"]="indices",["multiSelected"]="values",["extraOperation"]="operation",["selectedFullItems"]="full",["selectedItemTitle"]="title",["filterContent"]="query"};
        return new(){Variables=[new(){Name="ok",Type=ActionValueType.Boolean},new(){Name="text",DefaultValue="old"},new(){Name="index",Type=ActionValueType.Integer,DefaultValue="99"},new(){Name="indices",Type=ActionValueType.List,DefaultValue="[99]"},new(){Name="values",Type=ActionValueType.List,DefaultValue="[\"old\"]"},new(){Name="operation",DefaultValue="old"},new(){Name="full",Type=ActionValueType.Any,DefaultValue="old"},new(){Name="title",DefaultValue="old"},new(){Name="query",DefaultValue="old"}],Steps=[step]};
    }
    internal static ActionSelectRequest Request(string type="single",string items="Alpha|a\nBeta|b\nGamma|g",object? defaults=null,string operations="")
    {
        var entries=ActionSelect.Items(items);
        return new(type,"Choose","",entries,ActionSelect.Defaults(entries,type,defaults??""),"WithMouse1","","1",0,false,false,"auto","","NO_CONTROL",false,false,true,true,ActionSelect.Operations(operations),12,"",16,"");
    }
    [Fact]
    public void Full_port_contract_and_all_choices_match_the_independent_target_snapshot()
    {
        var dir=new DirectoryInfo(AppContext.BaseDirectory);while(dir!=null&&!File.Exists(Path.Combine(dir.FullName,"app.Tests/Fixtures/QuickerSelectContract.json")))dir=dir.Parent;Assert.NotNull(dir);
        using var json=JsonDocument.Parse(File.ReadAllText(Path.Combine(dir.FullName,"app.Tests/Fixtures/QuickerSelectContract.json")));var root=json.RootElement;var module=ActionModules.Get(ActionSelect.Key);
        foreach(string direction in new[]{"inputs","outputs"})
        {
            var ports=direction=="inputs"?module.Inputs:module.Outputs;Assert.Equal(root.GetProperty(direction).EnumerateArray().Select(p=>p.GetProperty("key").GetString()),ports.Select(p=>p.Key));
            foreach(var port in ports)
            {
                var item=root.GetProperty(direction).EnumerateArray().Single(p=>p.GetProperty("key").GetString()==port.Key);
                Assert.Equal(item.GetProperty("type").GetString() switch{"Boolean"=>ActionValueType.Boolean,"Number"=>ActionValueType.Number,"Integer"=>ActionValueType.Integer,"List"=>ActionValueType.List,"Any"=>ActionValueType.Any,_=>ActionValueType.Text},port.Type);
                if(direction=="inputs"){Assert.Equal(item.GetProperty("defaultValue").GetString(),port.DefaultValue);Assert.Equal(item.TryGetProperty("required",out var required)&&required.GetBoolean(),port.Required);}
                foreach(string type in ActionSelect.Types)Assert.Equal(!item.TryGetProperty("validForList",out var modes)||modes.EnumerateArray().Any(v=>v.GetString()==type),direction=="inputs"?ActionModules.UsesInput(Body(type).Steps[0],port.Key):ActionModules.UsesOutput(Body(type).Steps[0],port.Key));
            }
        }
        foreach(var selection in root.GetProperty("selections").EnumerateObject())Assert.Equal(selection.Value.GetProperty("items").EnumerateArray().Select(i=>i.GetProperty("value").GetString()),ActionSelect.Choices(selection.Name).Select(i=>i.Key));
    }
    [Fact]
    public void Items_preserve_original_definitions_custom_separators_values_icons_and_long_tooltips()
    {
        var items=ActionSelect.Items("|=&&\r\n[fa:Solid_Pen]Title(tooltip text)&&a|b\n\nOther&&");
        Assert.Equal(2,items.Count);Assert.Equal(0,items[0].Index);Assert.Equal("Title",items[0].Title);Assert.Equal("a|b",items[0].Value);Assert.Equal("fa:Solid_Pen",items[0].Icon);Assert.Equal("tooltip text",items[0].Tooltip);
        Assert.Equal("[fa:Solid_Pen]Title(tooltip text)&&a|b",items[0].Full);Assert.Equal("",items[1].Value);
        Assert.Equal("A(x)",ActionSelect.Items("A(x)|v")[0].Title);Assert.Equal("A(tooltip)",ActionSelect.Items("A(tooltip)")[0].Title);
    }
    [Fact]
    public void Value_defaults_take_priority_over_numeric_indices_and_multi_indices_are_explicit()
    {
        var items=ActionSelect.Items("first|x\nsecond|0\nthird|0");
        Assert.Equal(new[]{1},ActionSelect.Defaults(items,"single","0"));Assert.Equal(new[]{2},ActionSelect.Defaults(items,"single","2"));Assert.Empty(ActionSelect.Defaults(items,"single","missing"));
        Assert.Equal(new[]{1,2},ActionSelect.Defaults(items,"multi","0"));Assert.Equal(new[]{0,2},ActionSelect.Defaults(items,"multi","//byIndex\n2\n0\n99\n-1"));
    }
    [Theory] [InlineData("xcq",true)] [InlineData("城区",true)] [InlineData("西区",true)] [InlineData("!西区",false)] [InlineData("!城区",true)]
    public void Filtering_supports_pinyin_noncontiguous_text_and_strict_contains(string query,bool expected)=>Assert.Equal(expected,ActionSelect.Match("110102 西城区",query));
    [Fact]
    public void Dictionary_binding_remains_typed_until_items_are_snapshotted_and_returns_the_original_key()
    {
        var body=Body();body.Variables.Add(new(){Name="choices",Type=ActionValueType.Dictionary,DefaultValue="{\"First\":\"https://example.com/first\",\"Second\":\"https://example.com/second\"}"});body.Steps[0].Inputs["items"]=new(){Variable="choices"};
        body.Steps[0].Inputs["defaultValue"].Value="$= \"https://example.com/second\"";
        var result=ActionFlowRunner.Run(body,new(){OpenUrl=_=>{},ReadSelection=(request,_)=>{Assert.Equal(new[]{1},request.Defaults);Assert.Equal("Second",request.Items[1].Full);return new(true,[1]);}});
        Assert.True(result.Completed,result.Failure?.Error);Assert.Equal("https://example.com/second",result.Variables["text"]);Assert.Equal("Second",result.Variables["title"]);Assert.Equal("Second",result.Variables["full"]);Assert.Equal(1L,result.Variables["index"]);
    }
    [Fact]
    public void Multi_outputs_keep_original_order_and_inactive_single_outputs_are_untouched()
    {
        var result=ActionFlowRunner.Run(Body("multi"),new(){OpenUrl=_=>{},ReadSelection=(_,_)=>new(true,[2,0],"query")});
        Assert.True(result.Completed,result.Failure?.Error);Assert.Equal(new object[]{"a","g"},(IReadOnlyList<object>)result.Variables["values"]);Assert.Equal(new object[]{0L,2L},(IReadOnlyList<object>)result.Variables["indices"]);
        Assert.Equal(new object[]{"Alpha|a","Gamma|g"},(IReadOnlyList<object>)result.Variables["full"]);Assert.Equal("old",result.Variables["text"]);Assert.Equal(99L,result.Variables["index"]);Assert.Equal("query",result.Variables["query"]);
    }
    [Theory] [InlineData(true)] [InlineData(false)]
    public void Accepted_or_cancelled_choice_drives_the_next_if_branch(bool accepted)
    {
        var body=Body();var branch=ActionModules.Create("sys:if");branch.Inputs["condition"]=new(){Variable="ok"};branch.Then=[ActionStepGroupTests.Open("search")];branch.Else=[ActionStepGroupTests.Open("home")];body.Steps.Add(branch);var opened=new List<string>();
        var result=ActionFlowRunner.Run(body,new(){OpenUrl=opened.Add,ReadSelection=(_,_)=>new(accepted,accepted?[1]:[],"b")});Assert.True(result.Completed,result.Failure?.Error);Assert.Equal(new[]{"https://example.com/"+(accepted?"search":"home")},opened);
        Assert.Equal(accepted?"b":"",result.Variables["text"]);Assert.Equal(accepted?1L:-1L,result.Variables["index"]);
    }
    [Fact]
    public void Menus_return_a_value_and_global_operations_can_confirm_without_a_selection()
    {
        var body=Body();body.Steps[0].Inputs["operations"].Value="[=]!Create|create\n[=][fa:Solid_Pen]!Edit(tooltip text)|edit\nInspect|inspect";
        var result=ActionFlowRunner.Run(body,new(){OpenUrl=_=>{},ReadSelection=(request,_)=>{Assert.True(request.Operations[1].Button);Assert.Equal("edit",request.Operations[1].Value);return new(true,[],Operation:0);}});
        Assert.True(result.Completed,result.Failure?.Error);Assert.Equal("create",result.Variables["operation"]);Assert.Equal(-1L,result.Variables["index"]);Assert.Equal(true,result.Variables["ok"]);
    }
    [Fact]
    public void Cancel_stop_is_graceful_and_instance_stop_commits_no_outputs()
    {
        var body=Body(stop:true);bool opened=false;body.Steps.Add(ActionStepGroupTests.Open("after"));var result=ActionFlowRunner.Run(body,new(){OpenUrl=_=>opened=true,ReadSelection=(_,_)=>new(false,[])});
        Assert.True(result.Completed);Assert.True(result.ForceStopped);Assert.False(opened);Assert.Equal("",result.Variables["text"]);
        bool stop=false;result=ActionFlowRunner.Run(Body(),new(){OpenUrl=_=>{},IsCancelled=()=>stop,ReadSelection=(_,_)=>{stop=true;return new(true,[1]);}});Assert.True(result.Cancelled);Assert.Equal("old",result.Variables["text"]);
    }
    [Theory] [InlineData("winLocation","unknown")][InlineData("keepLastPos","unknown")][InlineData("maxWinSize","bad")][InlineData("autoCloseSeconds","-1")][InlineData("iconsize","0")]
    public void Invalid_or_not_yet_connected_settings_report_the_exact_calling_field(string field,string value)
    {
        var body=Body();body.Steps[0].Inputs[field].Value="$= "+(field is "autoCloseSeconds" or "iconsize"?value:"\""+value+"\"");bool shown=false;
        var result=ActionFlowRunner.Run(body,new(){OpenUrl=_=>{},ReadSelection=(_,_)=>{shown=true;return new(true,[0]);}});Assert.False(result.Completed);Assert.False(shown);Assert.Equal(field,result.Failure!.ExpressionError!.Field);
    }
    [Theory] [InlineData("")] [InlineData("shared")] [InlineData("  中文.Key  ")]
    public void Dynamic_window_identifiers_survive_save_reload_and_reach_the_selection_host(string key)
    {
        var body=Body();body.Variables.Add(new(){Name="key",DefaultValue=key});body.Steps[0].Inputs["windowKey"].Value="$= {key}";
        body=JsonSerializer.Deserialize<ActionProgram>(JsonSerializer.Serialize(body))!;
        var result=ActionFlowRunner.Run(body,new(){OpenUrl=_=>{},ReadSelection=(request,_)=>{Assert.Equal(key,request.WindowKey);return new(true,[1]);}});
        Assert.True(result.Completed,result.Failure?.Error);Assert.Equal("b",result.Variables["text"]);
    }
    [Theory] [InlineData(false)] [InlineData(true)]
    public void Invalid_bound_window_identifiers_fail_at_the_field_before_host_admission(bool oversized)
    {
        var body=Body();body.Variables.Add(new(){Name="key",DefaultValue=oversized?new string('k',262145):"bad\0key"});body.Steps[0].Inputs["windowKey"].Variable="key";
        var result=ActionFlowRunner.Run(body,new(){OpenUrl=_=>{},ReadSelection=(_,_)=>throw new Exception("host must not run")});
        Assert.False(result.Completed);Assert.Equal("windowKey",result.Failure!.ExpressionError!.Field);Assert.Equal("old",result.Variables["text"]);
    }
    [Fact]
    public void No_keyboard_does_not_evaluate_inactive_filter_IME_or_deactivation_fields()
    {
        var body=Body();body.Steps[0].Inputs["noKeyboard"].Value="true";
        foreach(string field in new[]{"showFilter","filterContent","imeState","closeOnDeactivated"})body.Steps[0].Inputs[field].Value="$= int.Parse(\"unused\")";
        var result=ActionFlowRunner.Run(body,new(){OpenUrl=_=>{},ReadSelection=(request,_)=>{Assert.True(request.NoKeyboard);Assert.False(request.CloseOnDeactivated);Assert.Equal("",request.Filter);return new(true,[0]);}});Assert.True(result.Completed,result.Failure?.Error);
    }
    [Theory] [InlineData("single",false)] [InlineData("single",true)] [InlineData("multi",false)] [InlineData("multi",true)]
    public void Mouse_only_global_buttons_return_dynamic_values_and_drive_the_next_branch(string type,bool selected)
    {
        var body=Body(type);var step=body.Steps[0];step.Inputs["noKeyboard"].Value="$= true";
        body.Variables.Add(new(){Name="buttonValue",DefaultValue="create"});
        step.Inputs["operations"].Value="$$[=][fa:Solid_Pen]!Create(tooltip text)|{buttonValue}";
        var branch=ActionModules.Create("sys:if");branch.Inputs["condition"].Value="$= {ok} && {operation} == \"create\"";
        branch.Then=[ActionStepGroupTests.Open("create")];branch.Else=[ActionStepGroupTests.Open("unexpected")];body.Steps.Add(branch);
        body=JsonSerializer.Deserialize<ActionProgram>(JsonSerializer.Serialize(body))!;var opened=new List<string>();
        var result=ActionFlowRunner.Run(body,new(){OpenUrl=opened.Add,ReadSelection=(request,_)=>{
            Assert.True(request.NoKeyboard);Assert.False(request.AllowEmpty);Assert.Equal("0",request.ShowFilter);
            var button=Assert.Single(request.Operations);Assert.True(button.Global);Assert.True(button.Button);Assert.Equal("create",button.Value);
            return new(true,selected?[1]:[],Operation:button.Index);
        }});
        Assert.True(result.Completed,result.Failure?.Error);Assert.Equal(new[]{"https://example.com/create"},opened);
        Assert.Equal("create",result.Variables["operation"]);Assert.Equal(true,result.Variables["ok"]);
        if(type=="single"){Assert.Equal(selected?"b":"",result.Variables["text"]);Assert.Equal(selected?1L:-1L,result.Variables["index"]);}
        else Assert.Equal(selected?new object[]{"b"}:[],(IReadOnlyList<object>)result.Variables["values"]);
    }
    [Theory] [InlineData("Inspect|inspect")] [InlineData("[=]More|more")] [InlineData("[=]!Create|create\n[=]More|more")]
    public void Mouse_only_popup_menus_return_the_original_operation_value(string operations)
    {
        var body=Body();body.Steps[0].Inputs["noKeyboard"].Value="$= true";body.Steps[0].Inputs["operations"].Value="$$"+operations;
        string? expected=null;var result=ActionFlowRunner.Run(body,new(){OpenUrl=_=>{},ReadSelection=(request,_)=>{
            Assert.True(request.NoKeyboard);expected=request.Operations[^1].Value;return new(true,[0],Operation:request.Operations[^1].Index);
        }});
        Assert.True(result.Completed,result.Failure?.Error);Assert.NotNull(expected);Assert.Equal(expected,result.Variables["operation"]);Assert.Equal("a",result.Variables["text"]);
    }
    [Fact]
    public void Bad_host_receipts_do_not_partially_overwrite_outputs()
    {
        foreach(var reply in new[]{new ActionSelectReply(true,[99]),new(true,[0,0]),new(true,[]),new(true,[0],Operation:99)})
        {var result=ActionFlowRunner.Run(Body(),new(){OpenUrl=_=>{},ReadSelection=(_,_)=>reply});Assert.False(result.Completed);Assert.Equal("old",result.Variables["text"]);Assert.Equal(99L,result.Variables["index"]);}
    }
    [Theory] [InlineData("single","defaultValue")] [InlineData("multi","defaultValueMulti")]
    public void Excessive_defaults_fail_at_the_active_field_before_showing_a_window(string type,string field)
    {
        var body=Body(type);body.Steps[0].Inputs[field].Value=new string('x',262145);bool shown=false;
        var result=ActionFlowRunner.Run(body,new(){OpenUrl=_=>{},ReadSelection=(_,_)=>{shown=true;return new(true,[0]);}});
        Assert.False(result.Completed);Assert.False(shown);Assert.Equal(field,result.Failure!.ExpressionError!.Field);
    }
    [Fact]
    public void Run_local_position_memory_is_shared_by_repeated_steps_and_not_by_separate_runs()
    {
        var body=Body();var repeat=ActionModules.Create("sys:repeat");repeat.Inputs["count"].Value="2";repeat.Then=body.Steps;body.Steps=[repeat];var memories=new List<ActionSelectMemory>();int calls=0;
        var host=new ActionFlowHost{OpenUrl=_=>{},ReadSelection=(request,_)=>{memories.Add(request.Memory);if(calls++%2==1)Assert.Equal(123,request.Memory.Get(request.MemoryKey)!.X);request.Memory.Set(request.MemoryKey,new(123,45,560,420));return new(true,[0]);}};
        Assert.True(ActionFlowRunner.Run(body,host).Completed);Assert.True(ActionFlowRunner.Run(body,host).Completed);Assert.Same(memories[0],memories[1]);Assert.NotSame(memories[1],memories[2]);
    }
}
