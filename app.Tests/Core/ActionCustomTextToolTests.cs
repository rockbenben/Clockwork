using System.IO;
using Clockwork.Core;

namespace Clockwork.Tests.Core;

public class ActionCustomTextToolTests
{
    internal static ActionSubprogram Tool(string name = "Fill", string? expression = "$= {text} + {selected} + {count}.ToString() + ({parent} != null).ToString()")
    {
        var assign = ActionModules.Create(ActionAssignment.Key); assign.Inputs["input"].Value = expression ?? ""; assign.Outputs["output"] = "output";
        return new() { Name = name, Variables = [new() { Name="text", IsInput=true }, new() { Name="selected", IsInput=true },
            new() { Name="parent", Type=ActionValueType.Any }, new() { Name="count", Type=ActionValueType.Integer, IsInput=true },
            new() { Name="output", IsOutput=true, DefaultValue="untouched" }], Steps=expression == null ? [] : [assign] };
    }
    internal static ActionProgram Body(ActionSubprogram tool, string extra = "texttool:Fill(help)|operation=sp&spname=Fill&count=3")
    {
        var body=ActionUserInputTests.Program(); body.Subprograms=[tool]; body.Steps[0].Inputs["extraSettings"].Value=extra; return body;
    }
    [Fact]
    public void Parser_keeps_custom_titles_tooltips_and_strict_URL_decoded_typed_arguments()
    {
        var options=ActionTextTools.Parse("Custom,SelectSingleFile", "texttool:[fa:Solid_Check]Fill(hint)|operation=sp&spname=%E5%A1%AB%E5%86%99&value=a%26b%7Cc%2Bd+e\r\nttmode:selected");
        Assert.Equal("selected",options.Replace); var tool=options.Tools[1]; Assert.Equal("填写",tool.Subprogram); Assert.Equal("Fill",tool.Title);
        Assert.Equal("hint",tool.Tooltip); Assert.Equal("a&b|c+d e",tool.Arguments!["value"]); Assert.Equal("custom:1",tool.Key);
    }
    [Theory]
    [InlineData("texttool:Fill|operation=sp&spname=Fill&text=x")]
    [InlineData("texttool:Fill|operation=sp&spname=Fill&selected=x")]
    [InlineData("texttool:Fill|operation=sp&spname=Fill&parent=x")]
    [InlineData("texttool:Fill|operation=sp&spname=Fill&output=x")]
    [InlineData("texttool:Fill|operation=sp&spname=Fill&count=1&count=2")]
    [InlineData("texttool:Fill|operation=sp&spname=%q0")]
    [InlineData("texttool:Fill|operation=sp&spname=%ff")]
    [InlineData("texttool:Fill|operation=wrong&spname=Fill")]
    public void Malformed_or_reserved_parameters_fail_before_host_admission(string source)
    {
        var body=Body(Tool(),source); bool called=false;
        var result=ActionFlowRunner.Run(body,new(){OpenUrl=_=>{},ReadUserInput=(_,_)=>{called=true;return new(true,"bad");}});
        Assert.False(result.Completed); Assert.False(called); Assert.Equal("extraSettings",result.Failure!.ExpressionError!.Field);
    }
    [Fact]
    public void Worker_callback_preserves_input_trace_ancestry_and_isolates_the_variable_frame()
    {
        var tool=Tool();var body=Body(tool);var trace=new ActionTraceSession();var parent=new object();
        var result=ActionFlowRunner.Run(body,new(){OpenUrl=_=>{},Trace=trace,ReadUserInput=(request,_)=>{
            var custom=Assert.Single(ActionTextTools.Parse(request.TextTools,request.ExtraSettings).Tools);
            var reply=Task.Run(()=>request.RunTool!(new(custom,"whole","selection",parent),()=>false)).GetAwaiter().GetResult();
            Assert.Null(reply.Failure);Assert.Equal("wholeselection3True",reply.Output);return new(true,reply.Output!);
        }});
        Assert.True(result.Completed,result.Failure?.Error);Assert.Equal("wholeselection3True",result.Variables["text"]);Assert.DoesNotContain("count",result.Variables.Keys);
        var receipt=Assert.Single(result.Events,e=>e.StepId==tool.Steps[0].Id);Assert.Equal(tool.Id,receipt.SubprogramId);Assert.True(receipt.SuppressDebug);
        var records=trace.Snapshot();var input=Assert.Single(records,r=>r.Kind==ActionTraceKind.StepStarted&&r.Context.StepId==body.Steps[0].Id);
        Assert.Contains(records,r=>r.Kind==ActionTraceKind.StepStarted&&r.Context.StepId==tool.Steps[0].Id&&r.ParentId==input.ExecutionId);
    }
    [Theory] [InlineData(null,null)] [InlineData("","")]
    public void Unwritten_output_keeps_text_but_explicit_empty_is_a_replacement(string? expression,string? expected)
    {
        var body=Body(Tool(expression:expression));
        var result=ActionFlowRunner.Run(body,new(){OpenUrl=_=>{},ReadUserInput=(request,_)=>{
            var reply=request.RunTool!(new(ActionTextTools.Parse("",request.ExtraSettings).Tools[0],"old","",new object()),()=>false);
            Assert.Equal(expected,reply.Output); return new(true,reply.Output??"old");
        }}); Assert.True(result.Completed,result.Failure?.Error);Assert.Equal(expected??"old",result.Variables["text"]);
    }
    [Fact]
    public void Failing_expression_keeps_callee_step_and_field_and_does_not_return_text()
    {
        var tool=Tool(expression:"$= int.Parse(\"tool failure\")");var body=Body(tool);
        var result=ActionFlowRunner.Run(body,new(){OpenUrl=_=>{},ReadUserInput=(request,_)=>{
            var reply=request.RunTool!(new(ActionTextTools.Parse("",request.ExtraSettings).Tools[0],"old","",new object()),()=>false);
            Assert.Null(reply.Output);Assert.NotNull(reply.Failure);Assert.Equal(tool.Steps[0].Id,reply.Failure.StepId);
            Assert.Equal("input",reply.Failure.ExpressionError!.Field);Assert.Equal(tool.Id,reply.Failure.ExpressionError.SubprogramId);return new(true,"old");
        }});Assert.True(result.Completed,result.Failure?.Error);Assert.Equal("old",result.Variables["text"]);
    }
    [Fact]
    public void Local_name_shadows_public_and_ambiguous_names_are_rejected()
    {
        var tool=Tool(expression:"local");var body=Body(tool);var action=new ActionDefinition{Name="owner",Content=body};
        var document=new ActionLibraryDocument{Actions=[action],PublicSubprograms=[Tool(expression:"public")]};
        var runtime=new ActionRuntime();
        ActionFlowHost Host(bool duplicate)=>new(){OpenUrl=_=>{},ReadUserInput=(request,_)=>{
            var call=new ActionTextToolCall(ActionTextTools.Parse("",request.ExtraSettings).Tools[0],"","",new object());
            if(duplicate)Assert.Equal("extraSettings",Assert.Throws<ActionExpressionException>(()=>request.RunTool!(call,()=>false)).Field);
            else Assert.Equal("local",request.RunTool!(call,()=>false).Output);return new(true,"");
        }};
        Assert.True(runtime.Run(action,Host(false),document).Completed);body.Subprograms.Add(Tool(expression:"duplicate"));Assert.True(runtime.Run(action,Host(true),document).Completed);
        body.Subprograms.Clear();Assert.True(runtime.Run(action,new(){OpenUrl=_=>{},ReadUserInput=(request,_)=>{
            Assert.Equal("public",request.RunTool!(new(ActionTextTools.Parse("",request.ExtraSettings).Tools[0],"","",new object()),()=>false).Output);return new(true,"");
        }},document).Completed);
    }
    [Fact]
    public void References_cover_static_dynamic_ambiguous_scopes_and_inactive_fields()
    {
        var local=Tool();var shared=Tool();var body=Body(local);var action=new ActionDefinition{Name="owner",Content=body};
        var document=new ActionLibraryDocument{Actions=[action],PublicSubprograms=[shared]};
        var index=new ActionReferenceIndex(document);Assert.Single(index.ForSubprogram(local.Id,ActionSubprogramScope.Local,action.Id));Assert.Empty(index.ForSubprogram(shared.Id,ActionSubprogramScope.Public));
        body.Subprograms.Clear();index=new(document);Assert.Single(index.ForSubprogram(shared.Id,ActionSubprogramScope.Public));
        body.Subprograms.Add(local);body.Steps[0].Inputs["extraSettings"].Value="$= \"texttool:Fill|Fill\"";index=new(document);
        Assert.Equal(ActionReferenceConfidence.Dynamic,Assert.Single(index.ForSubprogram(local.Id,ActionSubprogramScope.Local,action.Id)).Confidence);
        Assert.Equal(ActionReferenceConfidence.Dynamic,Assert.Single(index.ForSubprogram(shared.Id,ActionSubprogramScope.Public)).Confidence);
        body.Steps[0].Inputs["extraSettings"].Value="texttool:Fill|Fill";body.Subprograms.Add(Tool());index=new(document);
        Assert.Equal(ActionReferenceConfidence.Ambiguous,Assert.Single(index.ForSubprogram(local.Id,ActionSubprogramScope.Local,action.Id)).Confidence);
        body.Steps[0].Inputs["type"].Value="number";Assert.Empty(new ActionReferenceIndex(document).ForSubprogram(local.Id,ActionSubprogramScope.Local,action.Id));
    }
    [Fact]
    public void Promotion_rejects_local_tool_dependencies_without_mutating_either_list()
    {
        var dependency=Tool();var source=new ActionSubprogram{Name="caller",Steps=Body(dependency).Steps};var owner=new ActionProgram{Subprograms=[source,dependency]};var shared=new List<ActionSubprogram>();
        Assert.Throws<InvalidOperationException>(()=>ActionSubprogramTransfers.PromoteToPublic(owner,source,shared));Assert.Equal(2,owner.Subprograms.Count);Assert.Empty(shared);
    }
    [Fact]
    public void Tool_lifetime_joins_WaitAny_descendants_and_reads_their_committed_output()
    {
        using var entered=new ManualResetEventSlim();using var release=new ManualResetEventSlim();
        var tool=Tool(expression:"finished");var sequence=ActionModules.Create(ActionStepGroup.Key);
        sequence.Then=[ActionStepGroupTests.Open("slow"),tool.Steps[0]];
        var group=ActionModules.Create(ActionStepGroup.Key);group.Inputs["useMultiThread"].Value="true";group.Inputs["waitAny"].Value="true";
        group.Then=[ActionStepGroupTests.Open("fast"),sequence];tool.Steps=[group];
        var result=ActionFlowRunner.Run(Body(tool),new(){OpenUrl=url=>{if(url.EndsWith("/slow",StringComparison.Ordinal)){entered.Set();release.Wait(TimeSpan.FromSeconds(8));}},ReadUserInput=(request,_)=>{
            var pending=Task.Run(()=>request.RunTool!(new(ActionTextTools.Parse("",request.ExtraSettings).Tools[0],"","",new object()),()=>false));
            try {Assert.True(entered.Wait(TimeSpan.FromSeconds(8)));Assert.False(pending.IsCompleted);}
            finally {release.Set();}
            var reply=pending.GetAwaiter().GetResult();Assert.Null(reply.Failure);Assert.Equal("finished",reply.Output);return new(true,reply.Output!);
        }});Assert.True(result.Completed,result.Failure?.Error);Assert.Equal("finished",result.Variables["text"]);
    }
    [Fact]
    public void Forced_stop_in_a_tool_ends_the_whole_flow_without_committing_input()
    {
        var tool=Tool(expression:null);tool.Steps=[ActionStepGroupTests.Stop(force:true)];var body=Body(tool);bool opened=false;
        body.Steps.Add(ActionStepGroupTests.Open("after"));var result=ActionFlowRunner.Run(body,new(){OpenUrl=_=>opened=true,ReadUserInput=(request,_)=>{
            request.RunTool!(new(ActionTextTools.Parse("",request.ExtraSettings).Tools[0],"","",new object()),()=>false);return new(true,"unexpected");
        }});
        Assert.True(result.Completed,result.Failure?.Error);Assert.True(result.ForceStopped);Assert.False(opened);Assert.Equal("previous",result.Variables["text"]);
    }
    [Theory] [InlineData("count=bad")] [InlineData("unknown=3")]
    public void Bad_tool_arguments_point_to_the_callers_settings(string argument)
    {
        var body=Body(Tool(),"texttool:Fill|operation=sp&spname=Fill&"+argument);
        var result=ActionFlowRunner.Run(body,new(){OpenUrl=_=>{},ReadUserInput=(request,_)=>{
            var error=Assert.Throws<ActionExpressionException>(()=>request.RunTool!(new(ActionTextTools.Parse("",request.ExtraSettings).Tools[0],"","",new object()),()=>false));
            Assert.Equal(body.Steps[0].Id,error.StepId);Assert.Equal("extraSettings",error.Field);return new(true,"");
        }});Assert.True(result.Completed,result.Failure?.Error);
    }
    [Fact]
    public void Copy_rejects_new_local_shadowing_and_promotion_rejects_new_public_ambiguity()
    {
        var target=Tool();var source=new ActionSubprogram{Name="caller",Steps=Body(target).Steps};var owner=new ActionProgram{Subprograms=[target]};
        Assert.Throws<InvalidOperationException>(()=>ActionSubprogramTransfers.CopyToLocal(source,owner));Assert.Same(target,Assert.Single(owner.Subprograms));
        owner.Steps=Body(target).Steps;var shared=new List<ActionSubprogram>{Tool()};
        Assert.Throws<InvalidOperationException>(()=>ActionSubprogramTransfers.PromoteToPublic(owner,target,shared));Assert.Same(target,Assert.Single(owner.Subprograms));Assert.Single(shared);
    }
    [Fact]
    public void Modal_callbacks_retain_trace_but_skip_even_explicit_breakpoints()
    {
        var tool=Tool();var body=Body(tool);var points=new ActionBreakpointSet();points.Set(new(null,tool.Steps[0].Id,tool.Id,ActionSubprogramScope.Local),true);
        var debug=new ActionDebugSession(points);var paused=new List<string>();debug.Changed+=()=>{
            if(debug.State.Pause is { } pause){paused.Add(pause.Context.StepId);debug.Resume(ActionDebugCommand.Continue);}
        };
        var result=ActionFlowRunner.Run(body,new(){OpenUrl=_=>{},Debug=debug,ReadUserInput=(request,_)=>{
            var reply=Task.Run(()=>request.RunTool!(new(ActionTextTools.Parse("",request.ExtraSettings).Tools[0],"","",new object()),()=>false)).GetAwaiter().GetResult();return new(true,reply.Output!);
        }});
        Assert.True(result.Completed,result.Failure?.Error);Assert.Equal(new[]{body.Steps[0].Id},paused);Assert.True(debug.State.HasExcludedRegions);
        Assert.Contains(result.Trace!.Snapshot(),r=>r.Context.StepId==tool.Steps[0].Id&&r.Kind==ActionTraceKind.StepEnded);
    }
}
