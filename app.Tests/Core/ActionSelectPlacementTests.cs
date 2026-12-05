using System.IO;
using System.Text.Json;
using Clockwork.Core;

namespace Clockwork.Tests.Core;

public class ActionSelectPlacementTests
{
    [Theory]
    [InlineData("0",false,false,false,false)] [InlineData("1",false,true,true,false)] [InlineData("2",true,true,true,false)]
    [InlineData("3",false,true,false,false)] [InlineData("4",true,true,false,false)] [InlineData("5",false,true,true,true)]
    [InlineData("6",true,true,true,true)] [InlineData("7",false,false,true,true)] [InlineData("8",true,false,true,true)]
    public void All_target_memory_modes_have_their_documented_duration_and_components(string mode,bool persistent,bool position,bool width,bool height)
    {
        Assert.Equal(mode,ActionSelect.Keep(mode));Assert.Equal(persistent,ActionSelect.Persistent(mode));Assert.Equal(position,ActionSelect.KeepsPosition(mode));Assert.Equal(width,ActionSelect.KeepsWidth(mode));Assert.Equal(height,ActionSelect.KeepsHeight(mode));
    }
    [Theory] [InlineData("0,0,560,420")] [InlineData(" -10.5, 20, 300, 400.5 ")] [InlineData("1e2,0,600,500")]
    public void Manual_bounds_accept_invariant_logical_coordinates(string text)
    { Assert.Equal("Manual",ActionSelect.Location("Manual"));Assert.Equal(text,ActionSelect.Size(text,true));var rect=ActionSelect.ManualBounds(text);Assert.True(rect.Right>rect.Left);Assert.True(rect.Bottom>rect.Top); }
    [Theory] [InlineData("")] [InlineData("100,200")] [InlineData("0,0,0,100")] [InlineData("100,0,50,100")] [InlineData("0,0,100,0")]
    [InlineData("0,0,100%,100")] [InlineData("!0,0,100,100")] [InlineData("NaN,0,100,100")] [InlineData("0,0,Infinity,100")] [InlineData("0,0,40001,100")]
    public void Malformed_or_empty_manual_bounds_fail_at_the_size_field_before_the_presenter(string value)
    {
        var body=ActionSelectTests.Body();body.Steps[0].Inputs["winLocation"].Value="Manual";body.Steps[0].Inputs["maxWinSize"].Value=value;bool shown=false;
        var result=ActionFlowRunner.Run(body,new(){OpenUrl=_=>{},ReadSelection=(_,_)=>{shown=true;return new(true,[0]);}});Assert.False(shown);Assert.Equal("maxWinSize",result.Failure?.ExpressionError?.Field);
    }
    private static (ActionDefinition Action,ActionProgram Body) Definition(string mode="6")
    { var body=ActionSelectTests.Body();body.Steps[0].Inputs["keepLastPos"].Value=mode;return(new(){Id="select-position",Name="Select position",Content=body},body); }
    private static ActionFlowHost Host(ActionDefinition action,Func<ActionSelectRequest,ActionSelectReply> show,bool saved=true)
        =>new(){OpenUrl=_=>{},SavedActionIds=saved?new HashSet<string>{action.Id}:new HashSet<string>(),ReadSelection=(request,_)=>show(request)};
    [Theory] [InlineData("2")] [InlineData("4")] [InlineData("6")] [InlineData("8")]
    public void Saved_positions_survive_new_runs_and_a_new_runtime_with_the_same_new_format_definition(string mode)
    {
        string directory=Path.Combine(Path.GetTempPath(),"cw-select-position-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(directory);var first=new ActionRuntime();var second=new ActionRuntime();
        try
        {
            var (action,body)=Definition(mode);string path=Path.Combine(directory,ActionStateValues.FileName);first.StateValues.Load(path);var value=new ActionSelectPlacement(-1800,60,610,390);
            var result=first.Run(action,Host(action,request=>{Assert.Null(request.Memory.Get(request.MemoryKey));request.Memory.Set(request.MemoryKey,value);return new(true,[1]);}));Assert.True(result.Completed,result.Failure?.Error);first.StateValues.Flush();
            second.StateValues.Load(path);var again=second.Run(action,Host(action,request=>{Assert.Equal(value,request.Memory.Get(request.MemoryKey));return new(true,[0]);}));Assert.True(again.Completed,again.Failure?.Error);
            string key=ActionSelectPositionState.Key(ActionSelectPositionState.Identity(null,body.Steps[0].Id));Assert.Equal(-1800,JsonDocument.Parse(second.StateValues.Get(action.Id,key)!).RootElement.GetProperty("x").GetInt32());
        }
        finally {first.StateValues.Retire();second.StateValues.Retire();foreach(string file in Directory.GetFiles(directory))File.Delete(file);Directory.Delete(directory);}
    }
    [Fact]
    public void Drafts_keep_overlay_memory_within_one_run_and_do_not_overwrite_the_saved_action()
    {
        var (action,body)=Definition();var repeat=ActionModules.Create("sys:repeat");repeat.Inputs["count"].Value="2";repeat.Then=body.Steps;body.Steps=[repeat];var runtime=new ActionRuntime();int calls=0;
        var result=runtime.Run(action,Host(action,request=>{if(calls++==0)Assert.Null(request.Memory.Get(request.MemoryKey));else Assert.Equal(120,request.Memory.Get(request.MemoryKey)!.X);request.Memory.Set(request.MemoryKey,new(120,40,560,420));return new(true,[0]);},saved:false));
        Assert.True(result.Completed,result.Failure?.Error);Assert.Empty(runtime.StateValues.Snapshot(action.Id));
        Assert.True(runtime.Run(action,Host(action,request=>{Assert.Null(request.Memory.Get(request.MemoryKey));return new(true,[0]);},saved:false)).Completed);
    }
    [Fact]
    public void Position_keys_separate_actions_subprograms_and_steps_without_separator_collisions()
    {
        Assert.NotEqual(ActionSelectPositionState.Key(ActionSelectPositionState.Identity("a:b","c")),ActionSelectPositionState.Key(ActionSelectPositionState.Identity("a","b:c")));
        Assert.NotEqual(ActionSelectPositionState.Key(ActionSelectPositionState.Identity("same","step",ActionSubprogramScope.Local)),ActionSelectPositionState.Key(ActionSelectPositionState.Identity("same","step",ActionSubprogramScope.Public)));
        var (action,body)=Definition();var runtime=new ActionRuntime();Assert.True(runtime.Run(action,Host(action,request=>{request.Memory.Set(request.MemoryKey,new(11,22,560,420));return new(true,[0]);})).Completed);
        var other=ConfigStore.DeepClone(action);other.Id="other-action";Assert.True(runtime.Run(other,Host(other,request=>{Assert.Null(request.Memory.Get(request.MemoryKey));return new(true,[0]);})).Completed);
        var changed=ConfigStore.DeepClone(action);((ActionProgram)changed.Content).Steps[0].Id="another-step";Assert.True(runtime.Run(changed,Host(changed,request=>{Assert.Null(request.Memory.Get(request.MemoryKey));return new(true,[0]);})).Completed);
    }
    [Theory] [InlineData(true)] [InlineData(false)]
    public void User_cancel_records_a_closed_window_but_stopping_the_action_does_not_persist(bool stop)
    {
        var (action,body)=Definition();var runtime=new ActionRuntime();bool cancelled=false;var host=Host(action,request=>{request.Memory.Set(request.MemoryKey,new(1,2,560,420));cancelled=stop;return new(false,[]);}) with{IsCancelled=()=>cancelled};
        var result=runtime.Run(action,host);Assert.Equal(stop,result.Cancelled);Assert.Equal(stop?0:1,runtime.StateValues.Snapshot(action.Id).Count);
    }
    [Fact]
    public void A_presenter_that_did_not_capture_a_window_does_not_create_state_and_run_local_modes_do_not_use_storage()
    {
        var (action,_)=Definition();var runtime=new ActionRuntime();Assert.True(runtime.Run(action,Host(action,_=>new(true,[0]))).Completed);Assert.Empty(runtime.StateValues.Snapshot(action.Id));
        var (local,_body)=Definition("1");runtime.StateValues.Load(Path.Combine(Path.GetTempPath(),"cw-missing-select-"+Guid.NewGuid().ToString("N"),"missing-parent","values.json"));
        Assert.True(runtime.Run(local,Host(local,request=>{request.Memory.Set(request.MemoryKey,new(0,0,560,420));return new(true,[0]);})).Completed);Assert.Empty(runtime.StateValues.Snapshot(local.Id));runtime.StateValues.Retire();
    }
    [Theory] [InlineData("null")] [InlineData("{}")] [InlineData("{\"x\":0,\"y\":0,\"width\":-1,\"height\":200}")]
    [InlineData("{\"x\":0,\"y\":0,\"width\":500,\"height\":400,\"extra\":1}")]
    public void Corrupt_saved_geometry_is_reported_at_keepLastPos_without_opening_a_window(string stored)
    {
        var (action,body)=Definition();var runtime=new ActionRuntime();string key=ActionSelectPositionState.Key(ActionSelectPositionState.Identity(null,body.Steps[0].Id));runtime.StateValues.Set(action.Id,key,stored);bool shown=false;
        var result=runtime.Run(action,Host(action,_=>{shown=true;return new(true,[0]);}));Assert.False(shown);Assert.Equal("keepLastPos",result.Failure?.ExpressionError?.Field);Assert.Equal(stored,runtime.StateValues.Get(action.Id,key));
    }
    [Fact]
    public void Unavailable_state_and_a_missing_runtime_fail_before_presentation()
    {
        var (action,body)=Definition();var runtime=new ActionRuntime();runtime.StateValues.Retire();bool shown=false;
        var failed=runtime.Run(action,Host(action,_=>{shown=true;return new(true,[0]);}));Assert.False(failed.Completed);Assert.False(shown);
        var result=ActionFlowRunner.Run(body,Host(action,_=>{shown=true;return new(true,[0]);}));Assert.False(shown);Assert.Equal("keepLastPos",result.Failure?.ExpressionError?.Field);
    }
    [Fact]
    public void A_capture_write_failure_is_reported_without_committing_selection_outputs()
    {
        var (action,_)=Definition();var runtime=new ActionRuntime();var result=runtime.Run(action,Host(action,request=>{request.Memory.Set(request.MemoryKey,new(0,0,double.NaN,420));return new(true,[1]);}));
        Assert.False(result.Completed);Assert.Equal("keepLastPos",result.Failure?.ExpressionError?.Field);Assert.Equal("old",result.Variables["text"]);Assert.Empty(runtime.StateValues.Snapshot(action.Id));
    }
}
