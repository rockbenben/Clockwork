using Clockwork.Core;
using Clockwork.Services;

namespace Clockwork.Tests.Core;

public class ActionNotificationHistoryTests
{
    private static readonly DateTime Time = new(2026,11,12,9,42,0);
    [Fact]
    public void Snapshot_copies_command_containers_and_keeps_effective_display_values()
    {
        var commands=new[]{new ActionNotificationCommand("copy","original")};var buttons=new[]{new ActionNotificationButton("Close",new("none"))};
        var request=ActionNotificationTests.Request("count:key",type:"Error") with{Click=new(commands,buttons)};
        var snapshot=ActionNotificationSnapshot.Capture(request,Time,1000,"TopLeft",3);
        commands[0]=new("copy","changed");buttons[0]=new("Changed",new("copy","changed"));
        Assert.Equal("original",Assert.Single(snapshot.Request.Click.Card).Data);Assert.Equal("Close",Assert.Single(snapshot.Request.Click.Buttons).Title);
        var entry=snapshot.Entry();Assert.Equal(Time,entry.At);Assert.Equal(1000,entry.DurationMs);Assert.True(entry.Warn);Assert.Equal("key",entry.Key);Assert.Same(snapshot,entry.ActionNotification);
        Assert.Equal("TopLeft",snapshot.Placement);Assert.Equal(3,snapshot.Count);
    }
    [Fact]
    public void Action_and_reminder_keys_do_not_collapse_each_others_history()
    {
        var log=new NotificationLog();var reminder=new NotificationEntry(Time,"Reminder","keep",true,"same",0);log.Add(reminder);
        var request=ActionNotificationTests.Request("same");log.Add(ActionNotificationSnapshot.Capture(request,Time,0,"TopLeft",1).Entry());
        var latest=ActionNotificationSnapshot.Capture(request with{Message="latest"},Time.AddMinutes(1),1000,"TopRight",2).Entry();log.Add(latest);
        Assert.Equal(2,log.Recent.Count);Assert.Same(latest,log.Recent[0]);Assert.Same(reminder,log.Recent[1]);
    }
    [Fact]
    public void Diagnostics_replay_routes_the_structured_snapshot_without_recording_or_executing_it()
    {
        var errors=new List<Exception>();var diagnostics=new AppDiagnostics(()=>throw new Exception("no disk access"),errors.Add);
        var snapshot=ActionNotificationSnapshot.Capture(ActionNotificationTests.Request(click:"@button\nAgain|operation=action&action=_this_"),Time,10000,"TopLeft",4);
        var entry=snapshot.Entry();diagnostics.AddNotificationTrace(entry);int replays=0;
        diagnostics.ReplayActionNotification=value=>{Assert.Same(snapshot,value);replays++;};
        diagnostics.ReplayNotification(entry);diagnostics.ReplayNotification(entry);
        Assert.Equal(2,replays);Assert.Empty(errors);Assert.Same(entry,Assert.Single(diagnostics.RecentNotifications));
    }
    [Theory] [InlineData(false)] [InlineData(true)]
    public void Replay_failure_is_reported_without_a_phantom_entry_or_legacy_fallback(bool missingHost)
    {
        var errors=new List<Exception>();var diagnostics=new AppDiagnostics(()=>"unused",errors.Add);
        var entry=ActionNotificationSnapshot.Capture(ActionNotificationTests.Request(),Time,0,"TopLeft",1).Entry();diagnostics.AddNotificationTrace(entry);
        if(!missingHost)diagnostics.ReplayActionNotification=_=>throw new InvalidOperationException("full");
        diagnostics.ReplayNotification(entry);Assert.IsType<InvalidOperationException>(Assert.Single(errors));Assert.Same(entry,Assert.Single(diagnostics.RecentNotifications));
    }
}
