using System.IO;
using Clockwork.Core;

namespace Clockwork.Tests.Core;

public class ActionSiteMapTests
{
    internal static ActionProgram Body(string mode="none")
    {
        var step=ActionModules.Create(ActionSiteMap.Key);step.Inputs["url"]=new(){Variable="url"};step.Inputs["mode"].Value=mode;step.Inputs["stopIfFail"].Value="false";
        step.Outputs=new(){["isSuccess"]="ok",["path"]="path"};
        return new(){Variables=[new(){Name="url",DefaultValue="https://example.com/posts/topic.html"},new(){Name="ok",Type=ActionValueType.Boolean,DefaultValue="true"},new(){Name="path",DefaultValue="old"}],Steps=[step]};
    }
    internal static string LocalPath=>Path.Combine(Path.GetTempPath(),"cw-mapped-source.md");
    [Theory] [InlineData("open")] [InlineData("reveal")] [InlineData("none")]
    public void Local_module_uses_explicit_bound_url_and_dynamic_modes_without_reading_the_browser(string mode)
    {
        var body=Body();body.Steps[0].Inputs["mode"].Value="$= \""+mode+"\"";
        var result=ActionFlowRunner.Run(body,new(){OpenUrl=_=>{},ReadBrowserUrl=_=>throw new Exception("must not read"),MapSiteSource=(request,cancel)=>{
            Assert.False(cancel());Assert.Equal(new("https://example.com/posts/topic.html",mode),request);return new(true,LocalPath);
        }});
        Assert.True(result.Completed,result.Failure?.Error);Assert.Equal(true,result.Variables["ok"]);Assert.Equal(LocalPath,result.Variables["path"]);
    }
    [Theory] [InlineData("open",true)] [InlineData("reveal",false)]
    public void Browser_output_mapping_result_and_if_share_one_data_flow(string mode,bool success)
    {
        var body=Body(mode);var read=ActionModules.Create(ActionBrowserUrl.Key);read.Outputs["output"]="url";body.Steps.Insert(0,read);
        var branch=ActionModules.Create("sys:if");branch.Inputs["condition"]=new(){Variable="ok"};branch.Then=[ActionStepGroupTests.Open("found")];branch.Else=[ActionStepGroupTests.Open("missing")];body.Steps.Add(branch);var opened=new List<string>();
        var result=ActionFlowRunner.Run(body,new(){OpenUrl=opened.Add,ReadBrowserUrl=_=>new(true,"https://example.com/current.html"),MapSiteSource=(request,_)=>{Assert.Equal("https://example.com/current.html",request.Url);return new(success,LocalPath,"not found");}});
        Assert.True(result.Completed);Assert.Equal(new[]{"https://example.com/"+(success?"found":"missing")},opened);Assert.Equal(LocalPath,result.Variables["path"]);
    }
    [Fact]
    public void Stop_policy_is_captured_before_the_success_output_overwrites_its_variable()
    {
        var body=Body();body.Steps[0].Inputs["stopIfFail"]=new(){Variable="ok"};body.Steps.Add(ActionStepGroupTests.Open("after"));
        var result=ActionFlowRunner.Run(body,new(){OpenUrl=_=>throw new Exception("must stop"),MapSiteSource=(_,_)=>new(false,LocalPath,"open failed")});
        Assert.False(result.Completed);Assert.Equal(false,result.Variables["ok"]);Assert.Equal(LocalPath,result.Variables["path"]);Assert.Equal("open failed",result.Failure!.Error);
    }
    [Fact]
    public void Invalid_dynamic_mode_is_located_before_mapping_or_opening()
    {
        var body=Body();body.Steps[0].Inputs["mode"].Value="$= \"OPEN\"";bool called=false;
        var result=ActionFlowRunner.Run(body,new(){OpenUrl=_=>{},MapSiteSource=(_,_)=>{called=true;return new(true,LocalPath);}});
        Assert.False(result.Completed);Assert.False(called);Assert.Equal("mode",result.Failure!.ExpressionError!.Field);Assert.Equal("old",result.Variables["path"]);
    }
    [Theory] [InlineData(true)] [InlineData(false)]
    public void Missing_or_throwing_hosts_report_failure_and_clear_unconfirmed_paths(bool missing)
    {
        var result=ActionFlowRunner.Run(Body(),new(){OpenUrl=_=>{},MapSiteSource=missing?null:(_,_)=>throw new IOException("denied")});
        Assert.True(result.Completed);Assert.Equal(false,result.Variables["ok"]);Assert.Equal("",result.Variables["path"]);Assert.False(Assert.Single(result.Events).Success);
    }
    [Theory] [InlineData("")] [InlineData("relative.md")] [InlineData("file:///C:/source.md")] [InlineData("C:\\bad\npath.md")]
    public void Invalid_success_receipts_do_not_become_a_successful_path(string path)
    {
        var result=ActionFlowRunner.Run(Body(),new(){OpenUrl=_=>{},MapSiteSource=(_,_)=>new(true,path)});
        Assert.Equal(false,result.Variables["ok"]);Assert.Equal("",result.Variables["path"]);
    }
    [Fact]
    public void Invocation_stop_prevents_late_outputs_after_an_open_was_already_admitted()
    {
        bool stop=false;var result=ActionFlowRunner.Run(Body(),new(){OpenUrl=_=>{},IsCancelled=()=>stop,MapSiteSource=(_,_)=>{stop=true;return new(true,LocalPath);}});
        Assert.True(result.Cancelled);Assert.Equal("old",result.Variables["path"]);Assert.Equal(true,result.Variables["ok"]);
    }
}
