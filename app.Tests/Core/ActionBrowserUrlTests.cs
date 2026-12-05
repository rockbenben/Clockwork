using System.IO;
using System.Text.Json;
using Clockwork.Core;

namespace Clockwork.Tests.Core;

public class ActionBrowserUrlTests
{
    internal static ActionProgram Body()
    {
        var step=ActionModules.Create(ActionBrowserUrl.Key);step.Inputs["stopIfFail"].Value="false";
        step.Outputs=new(){["isSuccess"]="ok",["output"]="url"};
        return new(){Variables=[new(){Name="ok",Type=ActionValueType.Boolean,DefaultValue="true"},new(){Name="url",DefaultValue="old"}],Steps=[step]};
    }
    [Fact]
    public void Ports_and_defaults_match_the_independent_target_snapshot()
    {
        var directory=new DirectoryInfo(AppContext.BaseDirectory);while(directory!=null&&!File.Exists(Path.Combine(directory.FullName,"app.Tests/Fixtures/QuickerBrowserUrlContract.json")))directory=directory.Parent;
        Assert.NotNull(directory);using var json=JsonDocument.Parse(File.ReadAllText(Path.Combine(directory.FullName,"app.Tests/Fixtures/QuickerBrowserUrlContract.json")));
        var module=ActionModules.Get(ActionBrowserUrl.Key);
        foreach(string direction in new[]{"inputs","outputs"}){
            var ports=direction=="inputs"?module.Inputs:module.Outputs;var entries=json.RootElement.GetProperty(direction).EnumerateArray().ToArray();
            Assert.Equal(entries.Select(e=>e.GetProperty("key").GetString()),ports.Select(p=>p.Key));
            foreach(var port in ports){var entry=entries.Single(e=>e.GetProperty("key").GetString()==port.Key);Assert.Equal(entry.GetProperty("type").GetString()=="Boolean"?ActionValueType.Boolean:ActionValueType.Text,port.Type);
                if(direction=="inputs")Assert.Equal(entry.GetProperty("defaultValue").GetString(),port.DefaultValue);}
        }
        Assert.Equal("true",ActionModules.Create(ActionBrowserUrl.Key).Inputs["stopIfFail"].Value);
    }
    [Theory] [InlineData("https://example.com/a%20b?q=%E4%B8%AD#part")] [InlineData("about:blank")] [InlineData("file:///C:/Example/test.html")] [InlineData("chrome://settings/")]
    public void Read_preserves_the_original_address_without_legacy_scheme_normalization(string url)
    {
        var result=ActionFlowRunner.Run(Body(),new(){OpenUrl=_=>{},ReadBrowserUrl=cancel=>{Assert.False(cancel());return new(true,url);}});
        Assert.True(result.Completed,result.Failure?.Error);Assert.Equal(true,result.Variables["ok"]);Assert.Equal(url,result.Variables["url"]);
    }
    [Theory] [InlineData(true)] [InlineData(false)]
    public void Success_or_failure_outputs_drive_a_following_if(bool success)
    {
        var body=Body();var branch=ActionModules.Create("sys:if");branch.Inputs["condition"]=new(){Variable="ok"};
        branch.Then=[ActionStepGroupTests.Open("search")];branch.Else=[ActionStepGroupTests.Open("home")];body.Steps.Add(branch);var urls=new List<string>();
        var result=ActionFlowRunner.Run(body,new(){OpenUrl=urls.Add,ReadBrowserUrl=_=>new(success,"https://example.com/source","unavailable")});
        Assert.True(result.Completed);Assert.Equal(new[]{"https://example.com/"+(success?"search":"home")},urls);Assert.Equal(success?"https://example.com/source":"",result.Variables["url"]);
    }
    [Fact]
    public void Failure_policy_is_resolved_before_outputs_overwrite_its_source_variable()
    {
        var body=Body();body.Steps[0].Inputs["stopIfFail"]=new(){Variable="ok"};body.Steps.Add(ActionStepGroupTests.Open("after"));
        var result=ActionFlowRunner.Run(body,new(){OpenUrl=_=>throw new Exception("must stop"),ReadBrowserUrl=_=>new(false,"stale","native failure")});
        Assert.False(result.Completed);Assert.Equal(false,result.Variables["ok"]);Assert.Equal("",result.Variables["url"]);Assert.Equal("native failure",result.Failure!.Error);
    }
    [Fact]
    public void Invalid_dynamic_policy_reports_the_field_before_the_host_is_called()
    {
        var body=Body();body.Steps[0].Inputs["stopIfFail"].Value="$= bool.Parse(\"invalid\")";bool called=false;
        var result=ActionFlowRunner.Run(body,new(){OpenUrl=_=>{},ReadBrowserUrl=_=>{called=true;return new(true,"value");}});
        Assert.False(result.Completed);Assert.False(called);Assert.Equal("stopIfFail",result.Failure!.ExpressionError!.Field);Assert.Equal("old",result.Variables["url"]);
    }
    [Theory] [InlineData(true)] [InlineData(false)]
    public void A_missing_or_throwing_host_never_fabricates_a_successful_result(bool missing)
    {
        var body=Body();body.Steps[0].Inputs["stopIfFail"].Value="$= true";
        var result=ActionFlowRunner.Run(body,new(){OpenUrl=_=>{},ReadBrowserUrl=missing?null:_=>throw new IOException("copy denied")});
        Assert.False(result.Completed);Assert.Equal(false,result.Variables["ok"]);Assert.Equal("",result.Variables["url"]);Assert.NotEmpty(result.Failure!.Error!);
    }
    [Theory] [InlineData("")] [InlineData(" \t")] [InlineData("bad\0value")]
    public void An_empty_or_invalid_success_receipt_is_a_failure_and_clears_the_previous_address(string value)
    {
        var result=ActionFlowRunner.Run(Body(),new(){OpenUrl=_=>{},ReadBrowserUrl=_=>new(true,value)});
        Assert.True(result.Completed);Assert.False(Assert.Single(result.Events).Success);Assert.Equal(false,result.Variables["ok"]);Assert.Equal("",result.Variables["url"]);
    }
    [Fact]
    public void Stopping_after_the_native_read_does_not_commit_either_output()
    {
        bool stop=false;var result=ActionFlowRunner.Run(Body(),new(){OpenUrl=_=>{},IsCancelled=()=>stop,ReadBrowserUrl=_=>{stop=true;return new(true,"new");}});
        Assert.True(result.Cancelled);Assert.Equal(true,result.Variables["ok"]);Assert.Equal("old",result.Variables["url"]);
    }
    [Fact]
    public void Unbound_output_is_not_written_and_excessive_receipts_fail_as_a_whole()
    {
        var body=Body();body.Steps[0].Outputs.Remove("output");var result=ActionFlowRunner.Run(body,new(){OpenUrl=_=>{},ReadBrowserUrl=_=>new(true,"new")});Assert.Equal("old",result.Variables["url"]);
        result=ActionFlowRunner.Run(Body(),new(){OpenUrl=_=>{},ReadBrowserUrl=_=>new(true,new string('x',262145))});Assert.Equal(false,result.Variables["ok"]);Assert.Equal("",result.Variables["url"]);
    }
}
