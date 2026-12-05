using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Clockwork.Core;
using Clockwork.Native;
using Clockwork.Tests.Core;
using Clockwork.Views;
using Button = System.Windows.Controls.Button;
using TextBox = System.Windows.Controls.TextBox;

namespace Clockwork.Tests.Views;

[Collection("WPF")]
public class ActionCustomTextToolsWindowTests(WpfHost host)
{
    private static TextBox Value(ActionUserInputWindow window) => (TextBox)window.FindName("ValueBox");
    private static Button Accept(ActionUserInputWindow window) => (Button)window.FindName("AcceptButton");
    private static void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    private static void Tool(ActionUserInputWindow window) => Click(((WrapPanel)window.FindName("ToolBar")).Children.OfType<Button>().Single());
    private static ActionUserInputWindow Window(ActionUserInputRequest request, Func<bool>? cancelled = null)
        => new(request,cancelled ?? (()=>false),placeWindow:false) { ShowActivated=false,Left=-10000,Top=-10000,WindowStartupLocation=WindowStartupLocation.Manual };
    private async Task Until(Func<bool> condition)
    {
        var deadline=DateTime.UtcNow.AddSeconds(8);bool ready=false;
        while(DateTime.UtcNow<deadline) {host.Invoke(()=>ready=condition());if(ready)return;await Task.Delay(10);}
        Assert.True(ready,"Owned input window did not reach the expected state.");
    }
    [Fact]
    public async Task Custom_tool_runs_off_dispatcher_and_returns_selection_to_the_owned_window()
    {
        ActionUserInputWindow? window=null;var entered=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);using var release=new ManualResetEventSlim();
        nint foreground=Win32.GetForegroundWindow();var request=ActionUserInputTests.Request() with {DefaultValue="old selected end",ExtraSettings="texttool:Fill(help)|Fill\nttmode:selected",RunTool=(call,cancelled)=>{
            Assert.False(host.Dispatcher.CheckAccess());Assert.Same(window,call.Parent);Assert.Equal("old selected end",call.Text);Assert.Equal("selected",call.Selected);
            entered.TrySetResult();release.Wait(TimeSpan.FromSeconds(8));return new("new");
        }};
        host.Invoke(()=>{window=Window(request);window.Show();Value(window).Select(4,8);Tool(window);Assert.False(Accept(window).IsEnabled);Assert.False(Value(window).IsEnabled);});
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(8));release.Set();await Until(()=>Accept(window!).IsEnabled);
            host.Invoke(()=>{Assert.Equal("old new end",Value(window!).Text);DesktopForegroundChecks.AssertUnchanged(foreground, Win32.GetForegroundWindow());Click(Accept(window!));Assert.True(window!.Reply.Accepted);});
        }
        finally {release.Set();await Until(()=>Accept(window!).IsEnabled);host.Invoke(()=>{if(window!.IsVisible)window.Close();});}
    }
    [Fact]
    public async Task Closing_waits_for_cooperative_tool_exit_and_discards_its_late_result()
    {
        ActionUserInputWindow? window=null;using var entered=new ManualResetEventSlim();using var release=new ManualResetEventSlim();bool observed=false;
        var request=ActionUserInputTests.Request() with {DefaultValue="original",ExtraSettings="texttool:Fill|Fill",RunTool=(_,cancelled)=>{
            entered.Set();release.Wait(TimeSpan.FromSeconds(8));observed=cancelled();return new("late");
        }};
        host.Invoke(()=>{window=Window(request);window.Show();Tool(window);});
        try
        {
            Assert.True(await Task.Run(()=>entered.Wait(TimeSpan.FromSeconds(8))));host.Invoke(()=>{window!.Close();Assert.True(window.IsVisible);Assert.False(window.Reply.Accepted);});
            release.Set();await Until(()=>!window!.IsVisible);host.Invoke(()=>{Assert.Equal("original",Value(window!).Text);Assert.True(observed);Assert.False(window!.Reply.Accepted);});
        }
        finally {release.Set();await Until(()=>!window!.IsVisible);}
    }
    [Theory] [InlineData(false)] [InlineData(true)]
    public async Task Errors_are_visible_without_changing_text_and_stopped_instances_close_after_join(bool stop)
    {
        ActionUserInputWindow? window=null;using var entered=new ManualResetEventSlim();using var release=new ManualResetEventSlim();bool stopped=false;
        var request=ActionUserInputTests.Request() with {DefaultValue="original",ExtraSettings="texttool:Fill|Fill",RunTool=(_,cancelled)=>{
            entered.Set();release.Wait(TimeSpan.FromSeconds(8));if(stop)throw new OperationCanceledException();return new(null,new("child-step",ActionAssignment.Key,false,"tool failure"));
        }};
        host.Invoke(()=>{window=Window(request,()=>Volatile.Read(ref stopped));window.Show();Tool(window);});
        try
        {
            Assert.True(await Task.Run(()=>entered.Wait(TimeSpan.FromSeconds(8))));if(stop)Volatile.Write(ref stopped,true);release.Set();
            await Until(()=>stop?!window!.IsVisible:Accept(window!).IsEnabled);
            host.Invoke(()=>{Assert.Equal("original",Value(window!).Text);if(!stop){Assert.Contains("child-step",((TextBlock)window!.FindName("ErrorText")).Text);Assert.Contains("tool failure",((TextBlock)window.FindName("ErrorText")).Text);}});
        }
        finally {release.Set();await Until(()=>!window!.IsVisible||Accept(window).IsEnabled);host.Invoke(()=>{if(window!.IsVisible)window.Close();});}
    }
    [Fact]
    public async Task Real_flow_owns_the_nested_input_and_commits_its_output_after_both_dialogs_confirm()
    {
        var sub=ActionCustomTextToolTests.Tool(expression:null);var nested=ActionModules.Create(ActionUserInput.Key);
        nested.Outputs["textValue"]="output";sub.Steps=[nested];var body=ActionCustomTextToolTests.Body(sub);
        var seen=new List<ActionUserInputWindow>();Exception? uiError=null;bool stopped=false;
        var result=await Task.Run(()=>ActionFlowRunner.Run(body,new(){OpenUrl=_=>{},IsCancelled=()=>Volatile.Read(ref stopped),ReadUserInput=(request,cancelled)=>host.Dispatcher.Invoke(()=>{
            ActionUserInputWindow? current=null;bool started=false;var deadline=DateTime.UtcNow.AddSeconds(8);
            var timer=new DispatcherTimer(DispatcherPriority.Background,host.Dispatcher){Interval=TimeSpan.FromMilliseconds(10)};
            timer.Tick+=(_,_)=>{
                try
                {
                    if(DateTime.UtcNow>deadline)throw new TimeoutException("Owned nested flow did not finish.");
                    current??=System.Windows.Application.Current.Windows.OfType<ActionUserInputWindow>().FirstOrDefault(w=>w.IsVisible&&!seen.Contains(w));
                    if(current==null)return;
                    if(!started)
                    {
                        started=true;seen.Add(current);
                        if(request.Owner is ActionUserInputWindow parent){Assert.Same(parent,current.Owner);Value(current).Text="nested result";Click(Accept(current));}
                        else {Value(current).Text="before";Tool(current);}
                    }
                    else if(request.Owner==null&&Accept(current).IsEnabled){Assert.Equal("nested result",Value(current).Text);Click(Accept(current));}
                }
                catch(Exception error){uiError=error;Volatile.Write(ref stopped,true);}
            };
            timer.Start();try{return ActionUserInputWindow.Prompt(request,cancelled,request.Owner as Window,manageForeground:false);}finally{timer.Stop();}
        })})).WaitAsync(TimeSpan.FromSeconds(20));
        Assert.Null(uiError);Assert.True(result.Completed,result.Failure?.Error);Assert.Equal(2,seen.Count);Assert.Equal("nested result",result.Variables["text"]);
    }
    [Fact]
    public void Modal_cancel_button_joins_the_tool_and_returns_an_unaccepted_reply() => host.Invoke(()=>
    {
        bool entered=false,exited=false,stop=false;ActionUserInputWindow? window=null;Exception? failure=null;int phase=0;
        var request=ActionUserInputTests.Request() with {ExtraSettings="texttool:Fill|Fill",RunTool=(_,cancelled)=>{
            Volatile.Write(ref entered,true);var deadline=DateTime.UtcNow.AddSeconds(6);
            while(!cancelled()&&DateTime.UtcNow<deadline)Thread.Sleep(5);
            Volatile.Write(ref exited,true);return new("late");
        }};
        var timer=new DispatcherTimer(DispatcherPriority.Background,host.Dispatcher){Interval=TimeSpan.FromMilliseconds(10)};var deadline=DateTime.UtcNow.AddSeconds(8);
        timer.Tick+=(_,_)=>{
            try
            {
                if(DateTime.UtcNow>deadline)throw new TimeoutException("Modal tool did not cancel.");
                window??=System.Windows.Application.Current.Windows.OfType<ActionUserInputWindow>().SingleOrDefault(w=>w.IsVisible);
                if(window==null)return;
                if(phase==0){phase=1;Tool(window);}
                else if(phase==1&&Volatile.Read(ref entered))
                {
                    phase=2;
                    var peer=new System.Windows.Automation.Peers.ButtonAutomationPeer((Button)window.FindName("CancelButton"));
                    ((System.Windows.Automation.Provider.IInvokeProvider)peer.GetPattern(System.Windows.Automation.Peers.PatternInterface.Invoke)).Invoke();
                }
            }
            catch(Exception error){failure=error;stop=true;window?.Close();}
        };
        timer.Start();try
        {
            var reply=ActionUserInputWindow.Prompt(request,()=>stop,manageForeground:false);
            Assert.Null(failure);Assert.False(reply.Accepted);Assert.True(Volatile.Read(ref exited));Assert.Equal(2,phase);
        }
        finally{timer.Stop();if(window?.IsVisible==true)window.Close();}
    });
}
