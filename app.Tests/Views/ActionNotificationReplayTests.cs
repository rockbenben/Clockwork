using System.Windows;
using System.Windows.Controls;
using Clockwork.Core;
using Clockwork.Services;
using Clockwork.Tests.Core;
using Clockwork.Views;

namespace Clockwork.Tests.Views;

[Collection("WPF")]
public class ActionNotificationReplayTests(WpfHost host)
{
    private static readonly DateTime Time = new(2026,11,12,9,42,0);
    private static ActionNotificationCenter Center(Func<DateTime>? now=null,int height=1600)=>new(false,()=>new(0,0,1600,height),now??(()=>Time));
    [Theory] [InlineData(-1,0)] [InlineData(0,10000)] [InlineData(1,1000)]
    public void Closed_notification_replays_with_its_original_time_duration_position_count_and_click_payload(int seconds,int expected)=>host.Invoke(()=>
    {
        using var center=Center();int clicked=0;var request=ActionNotificationTests.Request("count:key","@button\nAgain|operation=action&action=_this_",type:"Success",duration:seconds);
        var first=center.Show(request,"TopRight",1,(_,_)=>clicked++);Assert.NotNull(first);
        center.Show(request,"TopLeft",30,(_,_)=>{});var snapshot=first.Snapshot();Assert.Equal(2,snapshot.Count);
        Assert.Equal(seconds==0?30000:expected,snapshot.DurationMs);first.Close();
        var replay=center.Replay(snapshot,(_,command)=>{Assert.Equal("_this_",command.Action);clicked++;});
        Assert.Equal(0,clicked);Assert.Equal(Time,replay.IssuedAt);Assert.Equal(snapshot.DurationMs,replay.DurationMilliseconds);Assert.Equal(2,replay.Count);
        Assert.Equal("TopRight",replay.ResolvedPlacement);Assert.Equal("Success",replay.Request.Type);Assert.Equal(Time.ToString("HH:mm"),((TextBlock)replay.FindName("TimeText")).Text);
        replay.Execute([replay.Request.Click.Buttons[0].Command]);Assert.Equal(1,clicked);Assert.Empty(center.Windows);
    });
    [Fact]
    public void Replaying_an_existing_count_or_ignore_card_does_not_increment_or_execute_it()=>host.Invoke(()=>
    {
        using var center=Center();int clicked=0;var request=ActionNotificationTests.Request("count:key");var window=center.Show(request,"TopLeft",0,(_,_)=>clicked++);
        center.Show(request,"TopLeft",0,(_,_)=>{});var snapshot=window!.Snapshot();
        Assert.Same(window,center.Replay(snapshot,(_,_)=>Assert.Fail("retain routing wrapper")));Assert.Equal(2,window.Count);Assert.Equal(0,clicked);
        var ignored=request with{Duplicate="ignore:key"};var restored=center.Replay(snapshot with{Request=ignored},(_,_)=>{});
        Assert.Same(window,restored);Assert.Equal(2,window.Count);Assert.Equal(Time,window.IssuedAt);Assert.Equal(0,clicked);
    });
    [Fact]
    public void Completed_flow_records_admitted_cards_and_replay_does_not_grow_history_or_reevaluate_inputs()=>host.Invoke(()=>
    {
        using var center=Center();var errors=new List<Exception>();var diagnostics=new AppDiagnostics(()=>"unused",errors.Add);int clicks=0,shows=0;
        string placement="TopRight";int duration=7;
        diagnostics.ReplayActionNotification=snapshot=>center.Replay(snapshot,(_,_)=>clicks++);
        var step=ActionNotificationTests.Step();step.Inputs["durationSeconds"].Value="0";step.Inputs["msg"].Value="$= {text} + \"!\"";
        step.Inputs["duplicate"].Value="ignore:key";var body=new ActionProgram{Variables=[new(){Name="text",DefaultValue="original"}],Steps=[step,step]};
        body.Steps[1]=ConfigStore.DeepClone(step);body.Steps[1].Id=Guid.NewGuid().ToString();
        var result=ActionFlowRunner.Run(body,new(){OpenUrl=_=>{},ShowNotification=(request,_)=>{
            shows++;var admitted=center.Show(request,placement,duration,(_,_)=>clicks++);if(admitted!=null)diagnostics.AddNotificationTrace(admitted.Snapshot().Entry());
        }});
        Assert.True(result.Completed,result.Failure?.Error);Assert.Equal(2,shows);var entry=Assert.Single(diagnostics.RecentNotifications);Assert.Equal("original!",entry.Message);Assert.Equal(7000,entry.DurationMs);
        Assert.Single(center.Windows).Close();placement="BottomLeft";duration=1;diagnostics.ReplayNotification(entry);
        var replay=Assert.Single(center.Windows);Assert.Equal("TopRight",replay.ResolvedPlacement);Assert.Equal(7000,replay.DurationMilliseconds);Assert.Equal("original!",replay.Request.Message);
        Assert.Equal(2,shows);Assert.Equal(0,clicks);Assert.Same(entry,Assert.Single(diagnostics.RecentNotifications));Assert.Empty(errors);
    });
    [Fact]
    public void Failed_admission_is_not_logged_and_failed_replay_preserves_the_history_entry()=>host.Invoke(()=>
    {
        using var center=Center(height:464);var errors=new List<Exception>();var diagnostics=new AppDiagnostics(()=>"unused",errors.Add);
        var request=ActionNotificationTests.Request("old-key");var original=center.Show(request,"TopLeft",0,(_,_)=>{});Assert.NotNull(original);
        var entry=original.Snapshot().Entry();diagnostics.AddNotificationTrace(entry);original.Close();
        int admitted=0;for(int i=0;i<10;i++)
        {
            try{center.Show(request with{Duplicate=""},"TopLeft",0,(_,_)=>{});admitted++;}catch(InvalidOperationException){break;}
        }
        diagnostics.ReplayActionNotification=snapshot=>center.Replay(snapshot,(_,_)=>{});diagnostics.ReplayNotification(entry);
        Assert.Single(errors);Assert.Equal(admitted,center.Windows.Count);Assert.Same(entry,Assert.Single(diagnostics.RecentNotifications));
    });
}
