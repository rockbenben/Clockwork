using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using Clockwork.Core;
using Clockwork.Engine;
using Clockwork.Native;
using Clockwork.Tests.Core;
using Clockwork.Views;
using Button = System.Windows.Controls.Button;
using ComboBox = System.Windows.Controls.ComboBox;
using TextBox = System.Windows.Controls.TextBox;
using TreeView = System.Windows.Controls.TreeView;
using TabControl = System.Windows.Controls.TabControl;

namespace Clockwork.Tests.Views;

[Collection("WPF")]
public class ActionNotificationWindowTests(WpfHost host)
{
    private static ActionNotificationCenter Center(int height=1600)=>new(placeWindows:false,workArea:()=>new(0,0,1600,height));
    [Fact]
    public async Task Action_button_replay_delivers_its_raw_parameter_to_a_fresh_runtime_invocation()
    {
        const string data="  +%20&=\r\n$= literal 中文🙂  ";Task<ActionFlowResult>? pending=null;
        host.Invoke(()=>{
            using var center=Center();var target=ActionNotificationActionTests.Script();var document=new ActionLibraryDocument{Actions=[target]};
            var request=ActionNotificationTests.Request() with{SourceActionId=target.Id,Click=new([], [new("Run",ActionNotificationActionTests.Command("_this_",data,true))])};
            void Execute(ActionNotificationRequest current,ActionNotificationCommand command)=>ActionNotificationAction.Execute(current,command,document,
                (id,invocation,input)=>pending=new ActionRuntime().RunAsync(document.Resolve(id),new(){OpenUrl=_=>Assert.Fail("no browser"),Invocation=invocation,
                    ReadScriptParameters=(_,_)=>throw new Exception("no form")},document,input));
            var first=center.Show(request,"TopLeft",0,Execute)!;var snapshot=first.Snapshot();first.Close();var replay=center.Replay(snapshot,Execute);Assert.Null(pending);
            ((Button)((WrapPanel)replay.FindName("Buttons")).Children[0]).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));Assert.NotNull(pending);Assert.Empty(center.Windows);
        });
        Assert.NotNull(pending);var result=await pending.WaitAsync(TimeSpan.FromSeconds(10));Assert.True(result.Completed,result.Failure?.Error);Assert.Equal(data+"|"+data+"|7|<null>|other",result.ReturnValue);
        Assert.Equal(ActionEntrySource.Notification,result.Invocation!.Source);
    }
    [Fact]
    public void An_action_added_after_a_failed_click_can_be_resolved_and_retried_with_the_same_data()=>host.Invoke(()=>
    {
        using var center=Center();var target=ActionNotificationActionTests.Script();var document=new ActionLibraryDocument();int dispatched=0;
        document.Actions.Add(new() { Name = target.Id, Content = new ActionProgram() });
        var request=ActionNotificationTests.Request() with{SourceActionId=target.Id,Click=new([], [new("Run",ActionNotificationActionTests.Command("_this_","$=raw"))])};
        var window=center.Show(request,"TopLeft",0,(current,command)=>ActionNotificationAction.Execute(current,command,document,
            (id,invocation,input)=>{dispatched++;Assert.Equal(target.Id,id);Assert.Equal("$=raw",input);Assert.Equal(target.Id,invocation.SourceId);}))!;
        var button=(Button)((WrapPanel)window.FindName("Buttons")).Children[0];button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.Equal(0,dispatched);Assert.True(window.IsVisible);Assert.NotEmpty(((TextBlock)window.FindName("ErrorText")).Text);Assert.Equal(request.Message,((TextBlock)window.FindName("MessageText")).Text);
        document.Actions.Add(target);button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));Assert.Equal(1,dispatched);Assert.Empty(center.Windows);
    });
    [Theory] [InlineData("pastefile")] [InlineData("pasteimage")]
    public void Replayed_file_buttons_load_only_on_click_and_can_retry_after_the_file_is_created(string operation)=>host.Invoke(()=>
    {
        string path=System.IO.Path.Combine(System.IO.Path.GetTempPath(),"cw-notify-button-"+Guid.NewGuid().ToString("N")+".png");
        try
        {
            using var center=Center();int prepared=0,written=0;var request=ActionNotificationTests.Request(click:"@button\nPaste|operation="+operation+"&data="+Uri.EscapeDataString(path));
            void Execute(ActionNotificationRequest _,ActionNotificationCommand command)=>ActionNotificationInput.Execute(command,()=>new ActionOutputTextTests.Session([]),
                (value,_)=>{written++;Assert.Equal(operation=="pastefile"?"files":"image",value.Type);},null,_=>true,()=>false,
                (value,cancelled)=>{prepared++;return ActionNotificationFiles.Prepare(value,cancelled);});
            var first=center.Show(request,"TopLeft",0,Execute)!;var snapshot=first.Snapshot();first.Close();
            var replay=center.Replay(snapshot,Execute);Assert.Equal(0,prepared);
            var button=(Button)((WrapPanel)replay.FindName("Buttons")).Children[0];button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.True(replay.IsVisible);Assert.Equal(1,prepared);Assert.Equal(0,written);Assert.NotEmpty(((TextBlock)replay.FindName("ErrorText")).Text);Assert.Equal(request.Message,((TextBlock)replay.FindName("MessageText")).Text);
            var bitmap=System.Windows.Media.Imaging.BitmapSource.Create(1,1,96,96,System.Windows.Media.PixelFormats.Bgra32,null,new byte[]{0,0,0,255},4);
            var encoder=new System.Windows.Media.Imaging.PngBitmapEncoder();encoder.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bitmap));
            using(var stream=System.IO.File.Create(path))encoder.Save(stream);
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));Assert.Equal(2,prepared);Assert.Equal(1,written);Assert.Empty(center.Windows);
        }
        finally{System.IO.File.Delete(path);}
    });
    [Fact]
    public void Reveal_button_routes_one_complete_path_through_the_existing_Shell_preparation()=>host.Invoke(()=>
    {
        string path=System.IO.Path.Combine(System.IO.Path.GetTempPath(),"cw-notify-reveal-"+Guid.NewGuid().ToString("N")+" &+.txt");
        try
        {
            System.IO.File.WriteAllText(path,"owned");using var center=Center();int requested=0;
            var request=ActionNotificationTests.Request(click:"@button\nReveal|operation=selectfile&data="+Uri.EscapeDataString(path));
            var window=center.Show(request,"TopLeft",0,(_,command)=>{Assert.Equal("selectfile",command.Operation);var info=ActionSiteMapHost.PrepareReveal(ActionNotification.FilePath(command.Data));Assert.Equal("/select,\""+path+"\"",info.Arguments);requested++;})!;
            Assert.Equal(0,requested);((Button)((WrapPanel)window.FindName("Buttons")).Children[0]).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));Assert.Equal(1,requested);Assert.Empty(center.Windows);
        }
        finally{System.IO.File.Delete(path);}
    });
    [Theory] [InlineData("paste")] [InlineData("inputtext")] [InlineData("sendkeys")]
    public void Input_buttons_dispatch_only_on_click_and_close_after_success(string operation)=>host.Invoke(()=>
    {
        nint foreground=Win32.GetForegroundWindow();using var center=Center();var calls=new List<string>();
        var request=ActionNotificationTests.Request(click:"@button\nInput|operation="+operation+"&data=%5Es");
        center.Show(request,"TopLeft",0,(_,command)=>ActionNotificationInput.Execute(command,()=>new ActionOutputTextTests.Session(calls),
            (value,_)=>calls.Add("write:"+value.Text),(value,_)=>calls.Add("send:"+value),_=>true,()=>false));
        var window=Assert.Single(center.Windows);Assert.Empty(calls);
        var snapshot=window.Snapshot();window.Close();var replay=center.Replay(snapshot,(_,command)=>ActionNotificationInput.Execute(command,
            ()=>new ActionOutputTextTests.Session(calls),(value,_)=>calls.Add("write:"+value.Text),(value,_)=>calls.Add("send:"+value),_=>true,()=>false));
        Assert.Empty(calls);((Button)((WrapPanel)replay.FindName("Buttons")).Children[0]).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.Empty(center.Windows);Assert.Contains(operation=="sendkeys"?"send:^s":operation=="paste"?"write:^s":"text:^",calls);
        DesktopForegroundChecks.AssertUnchanged(foreground,Win32.GetForegroundWindow());
    });
    [Fact]
    public void Failed_input_keeps_its_message_and_stops_the_timer_until_a_successful_retry()=>host.Invoke(()=>
    {
        using var center=Center();var calls=new List<string>();bool fail=true;int attempts=0;
        var request=ActionNotificationTests.Request(click:"@button\nInput|operation=inputtext&data=text",duration:1);
        ActionNotificationWindow? window=null;
        window=center.Show(request,"TopLeft",0,(_,command)=>{
            attempts++;var timer=(System.Windows.Threading.DispatcherTimer)typeof(ActionNotificationWindow).GetField("_timer",System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic)!.GetValue(window)!;
            Assert.False(timer.IsEnabled);window!.Execute([command]);
            ActionNotificationInput.Execute(command,()=>new ActionOutputTextTests.Session(calls){Fail=fail},(_,_)=>Assert.Fail("no clipboard"),null,_=>true,()=>false);
        });
        Assert.NotNull(window);var button=(Button)((WrapPanel)window.FindName("Buttons")).Children[0];
        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));Assert.Equal(1,attempts);Assert.True(window.IsVisible);
        Assert.Contains("target changed",((TextBlock)window.FindName("ErrorText")).Text);Assert.Equal(request.Message,((TextBlock)window.FindName("MessageText")).Text);
        fail=false;button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));Assert.Equal(2,attempts);Assert.Empty(center.Windows);
    });
    [Fact]
    public void Center_is_nonactivating_and_applies_defaults_without_reusing_legacy_toast_minimums()=>host.Invoke(()=>
    {
        nint foreground=Win32.GetForegroundWindow();using var center=Center();var request=ActionNotificationTests.Request(duration:0);
        center.Show(request,"TopLeft",1,(_,_)=>{});var window=Assert.Single(center.Windows);
        Assert.False(window.ShowActivated);Assert.False(window.ShowInTaskbar);Assert.Equal(1000,window.DurationMilliseconds);
        Assert.Equal(0x08000000,Win32.GetWindowLong(new WindowInteropHelper(window).Handle,-20)&0x08000000);
        DesktopForegroundChecks.AssertUnchanged(foreground, Win32.GetForegroundWindow());
    });
    [Fact]
    public void Duplicate_replace_count_and_ignore_keep_one_window_and_latest_source_for_clicks()=>host.Invoke(()=>
    {
        using var center=Center();var executed=new List<string>();var request=ActionNotificationTests.Request("replace:key");
        center.Show(request,"FixedBottomCenter",0,(current,command)=>executed.Add(current.SourceActionId+":"+command.Data));var window=Assert.Single(center.Windows);
        center.Show(request with{Message="replacement",SourceActionId="new",Click=ActionNotification.Click("","replacement")},"TopRight",1,(_,_)=>Assert.Fail("existing routing wrapper must be retained"));
        Assert.Same(window,Assert.Single(center.Windows));Assert.Equal("replacement",((TextBlock)window.FindName("MessageText")).Text);Assert.Equal(1,window.Count);
        center.Show(request with{Duplicate="count:key",SourceActionId="latest",Click=ActionNotification.Click("","latest")},"TopRight",0,(_,_)=>{});Assert.Equal(2,window.Count);
        center.Show(request with{Duplicate="ignore:key",Message="ignored",SourceActionId="ignored"},"TopRight",0,(_,_)=>{});Assert.Equal(2,window.Count);Assert.Equal("latest",window.Request.SourceActionId);
        window.Execute(window.Request.Click.Card);Assert.Equal(new[]{"latest:latest"},executed);Assert.Empty(center.Windows);
    });
    [Fact]
    public void Empty_keys_create_distinct_cards_and_capacity_failure_preserves_existing_persistent_notifications()=>host.Invoke(()=>
    {
        using var center=Center(700);var request=ActionNotificationTests.Request();int accepted=0;
        for(int i=0;i<10;i++)
        {
            try{center.Show(request,"TopLeft",0,(_,_)=>{});accepted++;}
            catch(InvalidOperationException){break;}
        }
        Assert.InRange(accepted,1,3);Assert.Equal(accepted,center.Windows.Count);Assert.All(center.Windows,w=>{Assert.True(w.IsVisible);Assert.Equal(0,w.DurationMilliseconds);});
        Assert.Throws<InvalidOperationException>(()=>center.Show(request,"TopLeft",0,(_,_)=>{}));Assert.Equal(accepted,center.Windows.Count);
    });
    [Fact]
    public void Max_lines_only_limits_display_and_time_is_hidden_without_a_title()=>host.Invoke(()=>
    {
        using var center=Center();var request=ActionNotificationTests.Request(title:"") with{MaxLines=1};var data=new List<string>();
        center.Show(request,"FixedBottomCenter",0,(_,command)=>data.Add(command.Data));var window=Assert.Single(center.Windows);
        Assert.Equal(Visibility.Collapsed,((Grid)window.FindName("Header")).Visibility);Assert.Equal(Visibility.Collapsed,((TextBlock)window.FindName("TimeText")).Visibility);
        Assert.Equal("first",((TextBlock)window.FindName("MessageText")).Text);window.Execute(request.Click.Card);Assert.Equal(new[]{request.Message},data);
    });
    [Fact]
    public void Button_cards_have_no_copy_handler_and_errors_keep_the_original_message_visible()=>host.Invoke(()=>
    {
        using var center=Center();var request=ActionNotificationTests.Request(click:"@buttons\nOpen|operation=open&data=https://example.com\nClose|operation=none");int attempts=0;
        center.Show(request,"FixedBottomCenter",0,(_,command)=>{attempts++;if(command.Operation=="open")throw new InvalidOperationException("launch failed");});var window=Assert.Single(center.Windows);
        Assert.Empty(request.Click.Card);window.Execute(request.Click.Card);Assert.Equal(0,attempts);Assert.True(window.IsVisible);
        var buttons=((WrapPanel)window.FindName("Buttons")).Children.OfType<Button>().ToArray();Assert.Equal(2,buttons.Length);
        buttons[0].RaiseEvent(new RoutedEventArgs(Button.ClickEvent));Assert.Equal(1,attempts);Assert.True(window.IsVisible);Assert.Equal(request.Message,((TextBlock)window.FindName("MessageText")).Text);
        Assert.Equal("launch failed",((TextBlock)window.FindName("ErrorText")).Text);buttons[1].RaiseEvent(new RoutedEventArgs(Button.ClickEvent));Assert.Empty(center.Windows);
    });
    [Fact]
    public void Compact_card_can_always_be_closed_after_a_click_failure_without_repeating_the_operation()=>host.Invoke(()=>
    {
        using var center=Center();int attempts=0;var request=ActionNotificationTests.Request(title:"");
        center.Show(request,"FixedBottomCenter",0,(_,_)=>{attempts++;throw new InvalidOperationException("clipboard unavailable");});var window=Assert.Single(center.Windows);
        window.Execute(request.Click.Card);Assert.True(window.IsVisible);Assert.Equal(1,attempts);
        ((Button)window.FindName("CloseButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));Assert.Empty(center.Windows);Assert.Equal(1,attempts);
    });
    [Fact]
    public void Body_and_two_long_buttons_fit_the_small_work_area_without_hiding_the_footer()=>host.Invoke(()=>
    {
        var request=ActionNotificationTests.Request(click:"@buttons\n"+new string('x',120)+"|operation=none\n"+new string('y',120)+"|operation=none") with{Message=new string('x',10000),Title=new string('t',200)};
        var window=new ActionNotificationWindow(request,_=>{},0){ShowActivated=false,Left=-10000,Top=-10000};
        try
        {
            window.Fit(new(0,0,820,464),432);window.Show();window.Width=280;window.UpdateLayout();
            var body=(ScrollViewer)window.FindName("MessageScroll");Assert.True(body.ScrollableHeight>0);
            foreach(Button button in ((WrapPanel)window.FindName("Buttons")).Children)
            {
                var bounds=button.TransformToAncestor(window).TransformBounds(new System.Windows.Rect(0,0,button.ActualWidth,button.ActualHeight));
                Assert.InRange(bounds.Bottom,0,window.ActualHeight+1);Assert.InRange(bounds.Right,0,window.ActualWidth+1);Assert.True(button.ActualHeight>0);
            }
            Assert.True(window.ActualHeight<=window.MaxHeight);
        }
        finally{window.Close();}
    });
    [Theory] [InlineData("TopLeft",-988,32)][InlineData("TopCenter",-700,32)][InlineData("TopRight",-412,32)]
    [InlineData("BottomLeft",-988,508)][InlineData("FixedBottomCenter",-700,508)][InlineData("BottomRight",-412,508)]
    public void Placement_uses_physical_work_area_coordinates_and_supports_negative_monitors(string placement,int x,int y)
    {Assert.Equal(new System.Drawing.Point(x,y),ActionNotificationWindow.Position(new(-1000,20,800,600),new(200,100),placement,0));}
    [Fact]
    public async Task One_second_notifications_close_without_the_old_two_and_a_half_second_floor()
    {
        ActionNotificationCenter? center = null;
        var closed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        try
        {
            host.Invoke(() =>
            {
                center = Center();
                center.Show(ActionNotificationTests.Request(duration: 1), "TopLeft", 0, (_, _) => { });
                var window = Assert.Single(center.Windows);
                var timerField = typeof(ActionNotificationWindow).GetField("_timer",
                    System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
                var timer = Assert.IsType<System.Windows.Threading.DispatcherTimer>(timerField?.GetValue(window));
                Assert.Equal(TimeSpan.FromSeconds(1), timer.Interval);
                Assert.True(timer.IsEnabled);
                window.Closed += (_, _) => closed.TrySetResult();
            });
            // Dispatcher load can delay the close event even when the timer is correctly armed.
            await closed.Task.WaitAsync(TimeSpan.FromSeconds(20));
            host.Invoke(() => Assert.Empty(center!.Windows));
        }
        finally { host.Invoke(() => center?.Dispose()); }
    }
    [Fact]
    public void Settings_edit_global_notification_defaults_without_writing_user_configuration()=>host.Invoke(()=>
    {
        var config=RootConfig.Default();int saves=0;var window=new MainWindow(config,()=>saves++){AllowClose=true};
        try
        {
            var placement=(ComboBox)window.FindName("NotifyPlacementCombo");var duration=(TextBox)window.FindName("NotifyDurationBox");
            Assert.Equal("FixedBottomCenter",placement.SelectedValue);Assert.Equal("0",duration.Text);duration.Text="1";placement.SelectedValue="TopLeft";
            Assert.Equal("TopLeft",config.Settings.ActionNotifyPlacement);Assert.Equal(0,config.Settings.ActionNotifyDurationSeconds);
            duration.RaiseEvent(new RoutedEventArgs(UIElement.LostFocusEvent));
            Assert.Equal(1,config.Settings.ActionNotifyDurationSeconds);Assert.Equal(2,saves);
            duration.Text="-1";duration.RaiseEvent(new RoutedEventArgs(UIElement.LostFocusEvent));Assert.Equal("1",duration.Text);Assert.Equal(1,config.Settings.ActionNotifyDurationSeconds);
        }
        finally{window.Close();}
    });
    [Fact]
    public void Global_duration_field_can_be_scrolled_into_a_small_settings_viewport()=>host.Invoke(()=>
    {
        var window=new MainWindow(RootConfig.Default(),()=>{}){AllowClose=true,ShowActivated=false,Left=-10000,Top=-10000,Width=820,Height=432};
        try
        {
            window.Show();var tabs=(TabControl)window.FindName("Tabs");tabs.SelectedIndex=tabs.Items.Count-1;window.UpdateLayout();
            var duration=(TextBox)window.FindName("NotifyDurationBox");duration.BringIntoView();window.UpdateLayout();
            var scroll=(ScrollViewer)window.FindName("SettingsScroll");var bounds=duration.TransformToAncestor(scroll).TransformBounds(new System.Windows.Rect(0,0,duration.ActualWidth,duration.ActualHeight));
            Assert.True(scroll.ViewportHeight>0);Assert.InRange(bounds.Top,0,scroll.ActualHeight);Assert.InRange(bounds.Bottom,0,scroll.ActualHeight+1);
        }
        finally{window.Close();}
    });
    [Fact]
    public void Editor_keeps_dynamic_bindings_and_only_removes_inactive_fields_on_confirmation()=>host.Invoke(()=>
    {
        var step=ActionNotificationTests.Step();step.Inputs["durationSeconds"].Value="$= 1L";step.Inputs["placement"].Value="TopLeft";
        var editor=new ActionProgramWindow(new(){Steps=[step]}){ShowActivated=false,Left=-10000,Top=-10000};
        try
        {
            editor.Show();((TreeViewItem)((TreeView)editor.FindName("StepTree")).Items[0]).IsSelected=true;
            StackPanel Fields()=>(StackPanel)editor.FindName("ParameterPanel");ComboBox Mode()=>Fields().Children.OfType<ComboBox>().Single(c=>Equals(c.Tag,"select:type"));
            Assert.Equal("$= 1L",Fields().Children.OfType<TextBox>().Single(t=>Equals(t.Tag,"durationSeconds")).Text);
            Mode().SelectedValue="WindowsToast";Assert.DoesNotContain(Fields().Children.OfType<TextBox>(),t=>Equals(t.Tag,"durationSeconds"));
            Assert.True(editor.Program.Steps[0].Inputs.ContainsKey("durationSeconds"));Mode().SelectedValue="Info";
            Assert.Equal("$= 1L",Fields().Children.OfType<TextBox>().Single(t=>Equals(t.Tag,"durationSeconds")).Text);
            Mode().SelectedValue="WindowsToast";typeof(ActionProgramWindow).GetMethod("PrepareSave",System.Reflection.BindingFlags.NonPublic|System.Reflection.BindingFlags.Instance)!.Invoke(editor,null);
            Assert.False(editor.Program.Steps[0].Inputs.ContainsKey("durationSeconds"));Assert.False(editor.Program.Steps[0].Inputs.ContainsKey("placement"));Assert.True(editor.Program.Steps[0].Inputs.ContainsKey("maxLines"));
        }
        finally{editor.Close();}
    });
}
