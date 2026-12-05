using System.IO;
using System.Text.Json;
using Clockwork.Core;

namespace Clockwork.Tests.Core;

public class ActionNotificationTests
{
    internal static ActionProgramStep Step(string type="Info")
    { var step=ActionModules.Create(ActionNotification.Key);step.Inputs["type"].Value=type;step.Inputs["msg"].Value="message";return step; }
    internal static ActionNotificationRequest Request(string duplicate="",string click="",string title="Title",string type="Info",int duration=-1)
        => new(type,"first\r\nsecond\nthird",title,"BottomCenter",0,duration,true,duplicate,ActionNotification.Click(click,"first\r\nsecond\nthird"),"source");
    [Fact]
    public void Full_catalog_matches_the_independent_target_snapshot()
    {
        var directory=new DirectoryInfo(AppContext.BaseDirectory);while(directory!=null&&!File.Exists(Path.Combine(directory.FullName,"app.Tests/Fixtures/QuickerNotifyContract.json")))directory=directory.Parent;
        Assert.NotNull(directory);using var json=JsonDocument.Parse(File.ReadAllText(Path.Combine(directory.FullName,"app.Tests/Fixtures/QuickerNotifyContract.json")));var root=json.RootElement;var module=ActionModules.Get(ActionNotification.Key);
        Assert.Equal(root.GetProperty("key").GetString(),module.Key);Assert.Empty(module.Outputs);
        Assert.Equal(root.GetProperty("inputs").EnumerateArray().Select(i=>i.GetProperty("key").GetString()),module.Inputs.Select(p=>p.Key));
        foreach(var port in module.Inputs)
        {
            var target=root.GetProperty("inputs").EnumerateArray().Single(i=>i.GetProperty("key").GetString()==port.Key);
            Assert.Equal(target.GetProperty("defaultValue").GetString(),port.DefaultValue);
            Assert.Equal(target.TryGetProperty("required",out var required)&&required.GetBoolean(),port.Required);
            Assert.Equal(target.GetProperty("type").GetString() switch{"Integer"=>ActionValueType.Integer,"Boolean"=>ActionValueType.Boolean,_=>ActionValueType.Text},port.Type);
            foreach(string type in ActionNotification.Types)Assert.Equal(!target.TryGetProperty("validForList",out var modes)||modes.EnumerateArray().Any(m=>m.GetString()==type),ActionModules.UsesInput(Step(type),port.Key));
        }
        foreach(var selection in root.GetProperty("selections").EnumerateObject())
            Assert.Equal(selection.Value.GetProperty("items").EnumerateArray().Select(i=>i.GetProperty("value").GetString()),ActionModules.Choices(ActionNotification.Key,selection.Name).Select(p=>p.Key));
    }
    [Theory] [InlineData("Info")] [InlineData("Success")] [InlineData("Warning")] [InlineData("Error")]
    public void Notifications_resolve_dynamic_values_once_and_continue_without_waiting_for_a_click(string type)
    {
        var step=Step(type);step.Inputs["msg"].Value="$= {message} + \"!\"";step.Inputs["placement"].Value="$= \"TopRight\"";
        step.Inputs["maxLines"].Value="$= 2L";step.Inputs["durationSeconds"].Value="$= 1L";step.Inputs["duplicate"].Value="$= \"count:progress\"";
        step.Inputs["showTime"].Value="$= true";step.Inputs["clickAction"].Value="$= \"@button\\nOK|operation=none\"";
        var body=new ActionProgram{Variables=[new(){Name="message",DefaultValue="body"}],Steps=[step,ActionStepGroupTests.Open("after")]};
        var action=new ActionDefinition{Name="Action title",Content=body};var calls=new List<string>();
        var result=new ActionRuntime().Run(action,new(){OpenUrl=calls.Add,ShowNotification=(request,cancelled)=>{
            Assert.False(cancelled());Assert.Equal(type,request.Type);Assert.Equal("body!",request.Message);Assert.Equal("Action title",request.Title);
            Assert.Equal(action.Id,request.SourceActionId);Assert.Equal("TopRight",request.Placement);Assert.Equal(2,request.MaxLines);Assert.Equal(1,request.DurationSeconds);Assert.True(request.ShowTime);
            Assert.Equal("count:progress",request.Duplicate);Assert.Empty(request.Click.Card);Assert.Single(request.Click.Buttons);calls.Add("notice");
        }},new(){Actions=[action]});
        Assert.True(result.Completed,result.Failure?.Error);Assert.Equal(new[]{"notice","https://example.com/after"},calls);
        Assert.Equal("body",result.Variables["message"]);Assert.DoesNotContain(result.Trace!.Snapshot(),r=>r.Context.StepId==step.Id&&r.Kind==ActionTraceKind.Output);
    }
    [Theory] [InlineData("-","")] [InlineData("Explicit","Explicit")]
    public void Title_hiding_and_explicit_titles_do_not_copy_old_card_defaults(string title,string expected)
    {
        var step=Step();step.Inputs["title"].Value=title;var result=ActionFlowRunner.Run(new ActionProgram{Steps=[step]},new(){OpenUrl=_=>{},ShowNotification=(request,_)=>Assert.Equal(expected,request.Title)});
        Assert.True(result.Completed,result.Failure?.Error);
    }
    [Theory]
    [InlineData("type","$= \"bad\"")][InlineData("type","$= \"WindowsToast\"")]
    [InlineData("placement","$= \"Center\"")][InlineData("maxLines","$= -1L")]
    [InlineData("durationSeconds","$= 31L")][InlineData("duplicate","$= \"count:\"")]
    [InlineData("clickAction","$= \"@button\\nInput|operation=inputscript&data=x\"")]
    public void Bad_or_unavailable_values_have_a_calling_step_and_field_before_host_admission(string field,string expression)
    {
        var step=Step();step.Inputs[field].Value=expression;bool shown=false;
        var result=ActionFlowRunner.Run(new ActionProgram{Steps=[step]},new(){OpenUrl=_=>{},ShowNotification=(_,_)=>shown=true});
        Assert.False(result.Completed);Assert.False(shown);Assert.Equal(step.Id,result.Failure!.ExpressionError!.StepId);Assert.Equal(field,result.Failure.ExpressionError.Field);
    }
    [Fact]
    public void Missing_host_and_host_failure_are_reported_and_cancellation_stops_following_steps()
    {
        foreach(string mode in new[]{"missing","failure","cancel"})
        {
            bool stopped=false,opened=false;var host=new ActionFlowHost{OpenUrl=_=>opened=true,IsCancelled=()=>stopped};
            if(mode!="missing")host=host with{ShowNotification=(_,_)=>{if(mode=="cancel")stopped=true;else throw new IOException("display failure");}};
            var result=ActionFlowRunner.Run(new ActionProgram{Steps=[Step(),ActionStepGroupTests.Open("after")]},host);
            Assert.False(result.Completed);Assert.False(opened);Assert.Equal(mode=="cancel",result.Cancelled);
        }
    }
    [Theory] [InlineData("a\r\nb\nc",1,"a")][InlineData("a\rb\nc",2,"a\rb")][InlineData("a\r\nb\nc",0,"a\r\nb\nc")]
    public void Max_lines_counts_explicit_line_breaks_without_changing_the_copy_payload(string text,int count,string visible)
    {Assert.Equal(visible,ActionNotification.VisibleMessage(text,count));Assert.Equal(text,Assert.Single(ActionNotification.Click("",text).Card).Data);}
    [Fact]
    public void Duration_preserves_explicit_one_second_and_persistent_values_and_only_extends_default_button_time()
    {
        Assert.Equal(0,ActionNotification.Milliseconds(Request(),0));Assert.Equal(1000,ActionNotification.Milliseconds(Request(duration:1),30));
        var buttons=Request(click:"@button\nClose|operation=none",duration:0);
        Assert.Equal(10000,ActionNotification.Milliseconds(buttons,1));Assert.Equal(30000,ActionNotification.Milliseconds(buttons,30));
        Assert.Equal(1000,ActionNotification.Milliseconds(buttons with{DurationSeconds=1},0));
        Assert.Equal(3000,ActionNotification.Milliseconds(Request(duration:0),0));
    }
    [Theory] [InlineData("", "new", "")][InlineData("key","replace","key")][InlineData("count:k","count","k")][InlineData("ignore:k","ignore","k")][InlineData("replace:k","replace","k")][InlineData("namespace:key","replace","namespace:key")]
    public void Duplicate_modes_are_explicit(string value,string mode,string id)=>Assert.Equal((mode,id),ActionNotification.Duplicate(value));
    [Fact]
    public void Button_queries_JSON_and_card_commands_keep_encoded_payloads_and_distinct_click_modes()
    {
        var buttons=ActionNotification.Click("@buttons\nCopy|operation=copy&data=a%26b%3Dc%2Bd+e\nRun|operation=action&action=target","");
        Assert.Empty(buttons.Card);Assert.Equal("a&b=c+d e",buttons.Buttons[0].Command.Data);Assert.Equal("target",buttons.Buttons[1].Command.Action);
        var json=ActionNotification.Click("@button\n[{\"Title\":\"Again\",\"Operation\":\"action\",\"Action\":\"_this_\"}]","");Assert.Equal("_this_",Assert.Single(json.Buttons).Command.Action);
        var card=ActionNotification.Click("notepad.exe\n\nhttps://example.com","");Assert.Empty(card.Buttons);Assert.Equal(2,card.Card.Count);Assert.All(card.Card,c=>Assert.Equal("run",c.Operation));
    }
    [Theory]
    [InlineData("@buttons")][InlineData("@button\nA|operation=none\nB|operation=none\nC|operation=none")]
    [InlineData("@button\nA|operation=sp&data=x")][InlineData("@button\nA|operation=copy&data=%ff")]
    [InlineData("@button\nA|operation=copy&data=x&data=y")][InlineData("@button\n[]")]
    public void Invalid_buttons_never_fall_back_to_copy_or_card_commands(string value)=>Assert.ThrowsAny<Exception>(()=>ActionNotification.Click(value,"body"));
    [Fact]
    public void References_include_static_current_ambiguous_and_dynamic_action_buttons()
    {
        var target=new ActionDefinition{Name="target",Content=new ActionProgram()};var step=Step();step.Inputs["clickAction"].Value="@button\nRun|operation=action&action=target";
        var owner=new ActionDefinition{Name="owner",Content=new ActionProgram{Steps=[step]}};var document=new ActionLibraryDocument{Actions=[owner,target]};
        Assert.Single(new ActionReferenceIndex(document).ForAction(target.Id));document.Actions.Add(new(){Name="target"});
        Assert.Equal(ActionReferenceConfidence.Ambiguous,Assert.Single(new ActionReferenceIndex(document).ForAction(target.Id)).Confidence);
        step.Inputs["clickAction"].Value="$= \"\"";Assert.Equal(ActionReferenceConfidence.Dynamic,Assert.Single(new ActionReferenceIndex(document).ForAction(target.Id)).Confidence);
        step.Inputs["clickAction"].Value="@button\nAgain|operation=action&action=_this_";Assert.Single(new ActionReferenceIndex(document).ForAction(owner.Id));
    }
    [Fact]
    public void A_private_notification_source_creates_no_call_to_a_library_action_named_after_its_id()
    {
        var step = Step();
        step.Inputs["clickAction"].Value = "@button\nAgain|operation=action&action=_this_";
        var source = new ActionDefinition { Name = "Private reminder", Content = new ActionProgram { Steps = [step] } };
        var other = new ActionDefinition { Name = source.Id, Content = new ActionProgram() };
        var document = new ActionLibraryDocument { Actions = [other] };
        var reminder = new Reminder { LibraryAction = new() { Snapshot = source } };
        Assert.Empty(new ActionReferenceIndex(document, [reminder]).ForAction(other.Id));
    }
    [Fact]
    public void Global_defaults_roundtrip_in_snapshots_and_invalid_values_are_normalized()
    {
        var config=RootConfig.Default();Assert.Equal("FixedBottomCenter",config.Settings.ActionNotifyPlacement);Assert.Equal(0,config.Settings.ActionNotifyDurationSeconds);
        config.Settings.ActionNotifyPlacement="TopLeft";config.Settings.ActionNotifyDurationSeconds=1;
        var snapshot=ConfigStore.DeepClone(config);Assert.Equal("TopLeft",snapshot.Settings.ActionNotifyPlacement);Assert.Equal(1,snapshot.Settings.ActionNotifyDurationSeconds);
        snapshot.Settings.ActionNotifyPlacement="BottomCenter";snapshot.Settings.ActionNotifyDurationSeconds=-1;Assert.True(ConfigStore.Normalize(snapshot));Assert.Equal("",snapshot.Settings.ActionNotifyPlacement);Assert.Equal(0,snapshot.Settings.ActionNotifyDurationSeconds);
    }
}
