using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Threading;
using System.IO;
using System.Reflection;
using Clockwork.Core;
using Clockwork.Native;
using Clockwork.Tests.Core;
using Clockwork.Views;
using Button = System.Windows.Controls.Button;
using ListBox = System.Windows.Controls.ListBox;
using MenuItem = System.Windows.Controls.MenuItem;
using TextBox = System.Windows.Controls.TextBox;

namespace Clockwork.Tests.Views;

[Collection("WPF")]
public class ActionSelectWindowTests(WpfHost host)
{
    private static ActionSelectWindow Window(ActionSelectRequest request,Func<bool>? cancelled=null)
        => new(request,cancelled??(()=>false),placeWindow:false){ShowActivated=false,Left=-10000,Top=-10000,WindowStartupLocation=WindowStartupLocation.Manual};
    private static ListBox List(ActionSelectWindow window)=>(ListBox)window.FindName("ItemsList");
    private static void Click(Button button)=>button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    [Theory]
    [InlineData(0, true)]
    [InlineData(1, true)]
    [InlineData(2, false)]
    [InlineData(3, false)]
    public void Foreground_retry_neither_reactivates_the_dialog_nor_takes_focus_from_a_new_window(int foreground, bool expected)
        => Assert.Equal(expected, DialogForeground.StillAtOriginalForeground(dialog: 2, previous: 1, current: foreground));

    [Theory]
    [InlineData("0", false, "ItemsList")]
    [InlineData("1", false, "FilterBox")]
    [InlineData("1", true, null)]
    public void Initial_focus_is_set_before_activation_and_mouse_only_mode_has_none(string filter, bool noKeyboard, string? field)
        => host.Invoke(() =>
        {
            var window = Window(ActionSelectTests.Request() with { ShowFilter = filter, NoKeyboard = noKeyboard });
            try
            {
                var focused = System.Windows.Input.FocusManager.GetFocusedElement(window);
                if (field == null) Assert.Null(focused);
                else Assert.Same(window.FindName(field), focused);
            }
            finally { window.Close(); }
        });

    [Fact]
    public void Filter_keeps_original_indices_and_hidden_multi_selection_and_icon_rows_can_be_rebuilt()=>host.Invoke(()=>
    {
        var request=ActionSelectTests.Request("multi","[fa:Solid_Pen]西城区|a\n[fa:Solid_Gear]New City|b\nOther|c");var window=Window(request);
        try
        {
            window.Show();window.Select(0,2);window.SetFilter("xcq");Assert.Single(List(window).Items);Assert.Equal(new[]{0,2},window.Selection);
            window.SetFilter("!New City");Assert.Single(List(window).Items);window.ChooseVisible(0);Assert.Equal(new[]{0,1,2},window.Selection);
            window.SetFilter("");window.UpdateLayout();Assert.Equal(3,List(window).Items.Count);window.Confirm();
            Assert.True(window.Reply.Accepted);Assert.Equal(new[]{0,1,2},window.Reply.Indices);
        }
        finally{if(window.IsVisible)window.Close();}
    });
    [Fact]
    public void Single_defaults_are_not_quick_confirmed_and_keyboard_choice_uses_the_filtered_row_index()=>host.Invoke(()=>
    {
        var window=Window(ActionSelectTests.Request(defaults:"b"));
        try
        {
            window.Show();Assert.True(window.IsVisible);Assert.Equal(new[]{1},window.Selection);
            window.SetFilter("Gamma");window.ChooseVisible(0);Assert.True(window.Reply.Accepted);Assert.Equal(new[]{2},window.Reply.Indices);Assert.Equal("Gamma",window.Reply.Filter);
        }
        finally{if(window.IsVisible)window.Close();}
    });
    [Fact]
    public void Selection_changed_by_the_list_control_is_committed_and_empty_accept_is_disabled()=>host.Invoke(()=>
    {
        var window=Window(ActionSelectTests.Request() with{QuickConfirm=false});
        try
        {
            window.Show();var accept=(Button)window.FindName("AcceptButton");Assert.False(accept.IsEnabled);
            List(window).SelectedIndex=1;Assert.True(accept.IsEnabled);Assert.True(window.IsVisible);Click(accept);Assert.Equal(new[]{1},window.Reply.Indices);
        }
        finally{if(window.IsVisible)window.Close();}
    });
    [Fact]
    public void Global_buttons_and_unopened_context_menus_return_values_without_executing_commands()=>host.Invoke(()=>
    {
        var request=ActionSelectTests.Request(operations:"[=][fa:Solid_Pen]!Create|operation=sp&spname=example\nInspect|inspect");var window=Window(request);
        try
        {
            window.Show();var menu=window.CreateMenu(false);Assert.False(menu.IsOpen);Assert.Single(menu.Items);window.Select(2);
            ((MenuItem)menu.Items[0]).RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));Assert.True(window.Reply.Accepted);Assert.Equal(1,window.Reply.Operation);Assert.Equal(new[]{2},window.Reply.Indices);
        }
        finally{if(window.IsVisible)window.Close();}
        window=Window(request);try{window.Show();var button=((WrapPanel)window.FindName("OperationButtons")).Children.OfType<Button>().Single();
            Assert.True(button.Focusable);Assert.True(button.IsTabStop);Assert.Null(button.ContentTemplate);Assert.Equal("Create",Assert.IsType<StackPanel>(button.Content).Children.OfType<TextBlock>().Single().Text);
            Click(button);Assert.Equal(0,window.Reply.Operation);Assert.Empty(window.Reply.Indices);}
        finally{if(window.IsVisible)window.Close();}
    });
    [Theory] [InlineData(true)] [InlineData(false)]
    public void Auto_close_confirms_preselection_and_cancels_empty_even_if_empty_confirmation_is_allowed(bool selected)=>host.Invoke(()=>
    {
        var window=Window(ActionSelectTests.Request() with{AllowEmpty=true});
        try{window.Show();if(selected)window.Select(1);window.AutoClose();Assert.Equal(selected,window.Reply.Accepted);}
        finally{if(window.IsVisible)window.Close();}
    });
    [Fact]
    public void Position_is_saved_before_HWND_destruction_and_no_focus_mode_is_nonactivating()=>host.Invoke(()=>
    {
        var request=ActionSelectTests.Request() with{NoKeyboard=true,MemoryKey="step"};var window=Window(request);nint foreground=Win32.GetForegroundWindow();
        try
        {
            window.Show();Assert.Equal(Visibility.Collapsed,((TextBox)window.FindName("FilterBox")).Visibility);Assert.Equal(0x08000000,Win32.GetWindowLong(new WindowInteropHelper(window).Handle,-20)&0x08000000);
            window.CloseIfDeactivated();Assert.True(window.IsVisible);window.Close();Assert.NotNull(request.Memory.Get("step"));Assert.True(request.Memory.Get("step")!.Width>0);DesktopForegroundChecks.AssertUnchanged(foreground, Win32.GetForegroundWindow());
        }
        finally{if(window.IsVisible)window.Close();}
    });
    [Theory] [InlineData(false)] [InlineData(true)]
    public void Mouse_only_global_button_is_not_focusable_and_returns_the_current_selection(bool selected)=>host.Invoke(()=>
    {
        var request=ActionSelectTests.Request(operations:"[=][fa:Solid_Pen]!Create(tooltip text)|create") with{NoKeyboard=true};
        var window=Window(request);nint foreground=Win32.GetForegroundWindow();
        try
        {
            window.Show();if(selected)window.Select(1);
            var button=((WrapPanel)window.FindName("OperationButtons")).Children.OfType<Button>().Single();
            Assert.False(button.Focusable);Assert.False(button.IsTabStop);Assert.Equal("tooltip text",button.ToolTip);
            Assert.Equal(Visibility.Collapsed,((Button)window.FindName("MoreButton")).Visibility);Assert.Null(List(window).ContextMenu);
            Assert.Equal(0x08000000,Win32.GetWindowLong(new WindowInteropHelper(window).Handle,-20)&0x08000000);
            window.CloseIfDeactivated();Assert.True(window.IsVisible);Click(button);
            Assert.False(window.IsVisible);Assert.True(window.Reply.Accepted);Assert.Equal(0,window.Reply.Operation);
            Assert.Equal(selected?new[]{1}:[],window.Reply.Indices);DesktopForegroundChecks.AssertUnchanged(foreground,Win32.GetForegroundWindow());
        }
        finally{if(window.IsVisible)window.Close();}
    });
    [Theory] [InlineData(false)] [InlineData(true)]
    public void Mouse_only_popup_items_keep_original_operation_indices_and_selection(bool global)=>host.Invoke(()=>
    {
        var request=ActionSelectTests.Request(operations:"[=]!Create|create\n[fa:Solid_Pen]Inspect(tooltip text)|inspect\n[=]More(tooltip text)|more") with{NoKeyboard=true};
        var window=Window(request);window.FlowDirection=System.Windows.FlowDirection.RightToLeft;
        try
        {
            window.Show();window.UpdateLayout();window.Select(1);
            Assert.False(List(window).Focusable);Assert.False(List(window).ItemContainerGenerator.ContainerFromIndex(0) is ListBoxItem item&&item.Focusable);
            foreach(string name in new[]{"MoreButton","HelpButton","AcceptButton","CancelButton"})Assert.False(((Button)window.FindName(name)).Focusable);
            var popup=window.CreateMouseMenu(global);Assert.False(popup.IsOpen);Assert.False(popup.StaysOpen);Assert.False(popup.Focusable);
            Assert.Equal(window.FlowDirection,popup.FlowDirection);
            var surface=Assert.IsType<Border>(popup.Child);Assert.Equal(window.FlowDirection,surface.FlowDirection);var scroll=Assert.IsType<ScrollViewer>(surface.Child);
            Assert.True(double.IsFinite(scroll.MaxHeight));Assert.False(scroll.Focusable);
            var button=Assert.Single(Assert.IsType<StackPanel>(scroll.Content).Children.OfType<Button>());
            Assert.False(button.Focusable);Assert.False(button.IsTabStop);Assert.Equal("tooltip text",button.ToolTip);
            Assert.Equal(global?2:1,button.Tag);Assert.Null(button.ContentTemplate);Click(button);
            Assert.True(window.Reply.Accepted);Assert.Equal(global?2:1,window.Reply.Operation);Assert.Equal(new[]{1},window.Reply.Indices);
            Assert.Equal(global?"more":"inspect",ActionSelect.Outputs(request,window.Reply)["extraOperation"]);
        }
        finally{if(window.IsVisible)window.Close();}
    });
    [Theory] [InlineData("single",true)] [InlineData("single",false)] [InlineData("multi",false)]
    public void Mouse_only_rows_select_without_keyboard_focus(string type,bool quick)=>host.Invoke(()=>
    {
        var window=Window(ActionSelectTests.Request(type) with{NoKeyboard=true,QuickConfirm=quick});
        try
        {
            window.Show();window.UpdateLayout();var list=List(window);
            void Press(int index)
            {
                var row=Assert.IsType<ListBoxItem>(list.ItemContainerGenerator.ContainerFromIndex(index));Assert.False(row.Focusable);
                list.RaiseEvent(new System.Windows.Input.MouseButtonEventArgs(System.Windows.Input.Mouse.PrimaryDevice,0,System.Windows.Input.MouseButton.Left){RoutedEvent=UIElement.PreviewMouseLeftButtonDownEvent,Source=row});window.UpdateLayout();
            }
            Press(1);Assert.Equal(new[]{1},window.Selection);
            if(type=="multi"){Press(1);Assert.Empty(window.Selection);Press(1);}
            if(quick)list.RaiseEvent(new System.Windows.Input.MouseButtonEventArgs(System.Windows.Input.Mouse.PrimaryDevice,0,System.Windows.Input.MouseButton.Left){RoutedEvent=UIElement.PreviewMouseLeftButtonUpEvent,Source=list.ItemContainerGenerator.ContainerFromIndex(1)});
            else{Assert.True(window.IsVisible);Click((Button)window.FindName("AcceptButton"));}
            Assert.True(window.Reply.Accepted);Assert.Equal(new[]{1},window.Reply.Indices);
        }
        finally{if(window.IsVisible)window.Close();}
    });
    internal void Mouse_only_popup_lifetime_is_nonactivating_and_closes_with_its_window()=>host.Invoke(()=>
    {
        foreach(bool global in new[]{false,true})
        {
            var window=Window(ActionSelectTests.Request(operations:"Inspect|inspect\n[=]More|more") with{NoKeyboard=true});
            window.FlowDirection=System.Windows.FlowDirection.RightToLeft;
            nint foreground=Win32.GetForegroundWindow();
            try
            {
                window.Show();window.Select(1);window.ShowMenu(global,global?(FrameworkElement)window.FindName("MoreButton"):List(window));
                var popup=Assert.IsType<System.Windows.Controls.Primitives.Popup>(window.MouseMenu);Assert.True(popup.IsOpen);
                var source=Assert.IsType<System.Windows.Interop.HwndSource>(PresentationSource.FromVisual(popup.Child));
                Assert.Equal(window.FlowDirection,((FrameworkElement)popup.Child).FlowDirection);
                Assert.Equal(0x08000000,Win32.GetWindowLong(source.Handle,-20)&0x08000000);
                Assert.False(popup.Child.IsKeyboardFocusWithin);DesktopForegroundChecks.AssertUnchanged(foreground,Win32.GetForegroundWindow());
                window.Close();Assert.False(popup.IsOpen);Assert.Null(window.MouseMenu);Assert.False(window.Reply.Accepted);
                DesktopForegroundChecks.AssertUnchanged(foreground,Win32.GetForegroundWindow());
            }
            finally{if(window.IsVisible)window.Close();}
        }
    });
    [Fact]
    public async Task Instance_stop_closes_the_owned_window_without_confirming_defaults()
    {
        ActionSelectWindow? window=null;bool stopped=false;host.Invoke(()=>{window=Window(ActionSelectTests.Request(defaults:"a"),()=>Volatile.Read(ref stopped));window.Show();});
        try
        {
            Volatile.Write(ref stopped,true);var deadline=DateTime.UtcNow.AddSeconds(5);bool visible=true;
            while(DateTime.UtcNow<deadline){host.Invoke(()=>visible=window!.IsVisible);if(!visible)break;await Task.Delay(20);}
            Assert.False(visible);Assert.False(window!.Reply.Accepted);
        }
        finally{host.Invoke(()=>{if(window!.IsVisible)window.Close();});}
    }
    [Fact]
    public void Owned_modal_prompt_returns_selection_and_refuses_production_focus_in_tests()=>host.Invoke(()=>
    {
        var owner=new Window{ShowActivated=false,Left=-10000,Top=-10000,Width=100,Height=100};owner.Show();Exception? failure=null;
        var pending=host.Dispatcher.BeginInvoke(()=>{try{var child=System.Windows.Application.Current.Windows.OfType<ActionSelectWindow>().Single(w=>w.IsVisible&&w.Owner==owner);child.Select(1);child.Confirm();}catch(Exception error){failure=error;foreach(Window child in owner.OwnedWindows)child.Close();}},DispatcherPriority.ContextIdle);
        try{var reply=ActionSelectWindow.Prompt(ActionSelectTests.Request(),()=>false,owner,manageForeground:false);Assert.Null(failure);Assert.True(reply.Accepted);Assert.Equal(new[]{1},reply.Indices);Assert.Throws<InvalidOperationException>(()=>ActionSelectWindow.Prompt(ActionSelectTests.Request(),()=>false));}
        finally{pending.Abort();owner.Close();}
    });
    [Fact]
    public void Matching_identifier_replaces_only_the_live_selection_without_confirming_it()=>host.Invoke(()=>
    {
        string key=Guid.NewGuid().ToString("N");var request=ActionSelectTests.Request() with{WindowKey=key,NoKeyboard=true};
        var owner=new Window{ShowActivated=false,Left=-10000,Top=-10000,Width=100,Height=100};owner.Show();
        var previous=Window(request);previous.Owner=owner;var other=Window(request with{WindowKey=key+"other"});other.Owner=owner;
        previous.Show();previous.Select(2);other.Show();Exception? failure=null;nint foreground=Win32.GetForegroundWindow();
        var pending=host.Dispatcher.BeginInvoke(()=>{
            try{Assert.False(previous.IsVisible);Assert.False(previous.Reply.Accepted);Assert.True(other.IsVisible);
                var child=System.Windows.Application.Current.Windows.OfType<ActionSelectWindow>().Single(w=>w.IsVisible&&w.Title=="Replacement");child.Select(1);child.Confirm();}
            catch(Exception error){failure=error;foreach(Window child in owner.OwnedWindows)child.Close();}
        },DispatcherPriority.ContextIdle);
        try{var reply=ActionSelectWindow.Prompt(request with{Title="Replacement"},()=>false,owner,manageForeground:false);
            if(failure!=null)throw failure;Assert.True(reply.Accepted);Assert.Equal(new[]{1},reply.Indices);Assert.True(other.IsVisible);
            DesktopForegroundChecks.AssertUnchanged(foreground,Win32.GetForegroundWindow());}
        finally{pending.Abort();if(previous.IsVisible)previous.Close();if(other.IsVisible)other.Close();owner.Close();}
    });
    [Theory] [InlineData("")] [InlineData("CASE")]
    public void Empty_or_different_case_identifier_keeps_the_other_selection_open(string key)=>host.Invoke(()=>
    {
        var previous=Window(ActionSelectTests.Request() with{WindowKey="case"});previous.Show();Exception? failure=null;
        var pending=host.Dispatcher.BeginInvoke(()=>{
            try{Assert.True(previous.IsVisible);var child=System.Windows.Application.Current.Windows.OfType<ActionSelectWindow>().Single(w=>w.IsVisible&&w.Title=="Replacement");child.Select(0);child.Confirm();}
            catch(Exception error){failure=error;foreach(var child in System.Windows.Application.Current.Windows.OfType<ActionSelectWindow>().Where(w=>w!=previous).ToArray())child.Close();}
        },DispatcherPriority.ContextIdle);
        try{var reply=ActionSelectWindow.Prompt(ActionSelectTests.Request() with{WindowKey=key,Title="Replacement"},()=>false,manageForeground:false);
            if(failure!=null)throw failure;Assert.True(reply.Accepted);Assert.True(previous.IsVisible);}
        finally{pending.Abort();if(previous.IsVisible)previous.Close();}
    });
    [Theory] [InlineData(1)] [InlineData(3)]
    public void Cancellation_before_key_replacement_leaves_the_existing_window_usable(int cancelOnRead)=>host.Invoke(()=>
    {
        var request=ActionSelectTests.Request() with{WindowKey=Guid.NewGuid().ToString("N")};var previous=Window(request);previous.Show();int reads=0;
        try{Assert.Throws<OperationCanceledException>(()=>ActionSelectWindow.Prompt(request,()=>++reads>=cancelOnRead,manageForeground:false));
            Assert.True(previous.IsVisible);previous.Select(1);previous.Confirm();Assert.True(previous.Reply.Accepted);}
        finally{if(previous.IsVisible)previous.Close();}
    });
    [Fact]
    public void Refused_close_does_not_retire_the_previous_window_or_leave_a_new_window()=>host.Invoke(()=>
    {
        var request=ActionSelectTests.Request() with{WindowKey=Guid.NewGuid().ToString("N"),MemoryKey="previous"};var previous=Window(request);previous.Show();previous.Select(1);
        System.ComponentModel.CancelEventHandler refuse=(_,e)=>e.Cancel=true;previous.Closing+=refuse;
        try
        {
            previous.Confirm();Assert.True(previous.IsVisible);Assert.False(previous.Reply.Accepted);Assert.Null(request.Memory.Get("previous"));
            var error=Assert.Throws<InvalidOperationException>(()=>ActionSelectWindow.Prompt(request,()=>false,manageForeground:false));
            Assert.Equal(Clockwork.I18n.Strings.Get("Flow_SelectReplaceBlocked"),error.Message);Assert.True(previous.IsVisible);Assert.Null(request.Memory.Get("previous"));
            Assert.Single(System.Windows.Application.Current.Windows.OfType<ActionSelectWindow>());
            previous.Closing-=refuse;previous.Confirm();Assert.True(previous.Reply.Accepted);Assert.False(previous.IsVisible);Assert.NotNull(request.Memory.Get("previous"));
        }
        finally{previous.Closing-=refuse;if(previous.IsVisible)previous.Close();}
    });
    [Theory] [InlineData(false)] [InlineData(true)]
    public async Task Replacement_releases_the_old_action_or_reports_refusal_without_retiring_it(bool refuseClose)
    {
        string key=Guid.NewGuid().ToString("N");
        ActionProgram Body(string title)
        {
            var body=ActionSelectTests.Body(stop:true);body.Steps[0].Inputs["windowKey"].Value=key;
            body.Steps[0].Inputs["prompt"].Value=title;body.Steps[0].Inputs["noKeyboard"].Value="true";return body;
        }
        ActionFlowHost Presenter()=>new(){OpenUrl=_=>{},ReadSelection=(request,cancelled)=>ActionSelectWindow.Read(request,cancelled,host.Dispatcher,manageForeground:false)};
        async Task UntilVisible(string title)
        {
            long deadline=Environment.TickCount64+8000;bool found=false;
            while(Environment.TickCount64<deadline){host.Invoke(()=>found=System.Windows.Application.Current.Windows.OfType<ActionSelectWindow>().Any(w=>w.IsVisible&&w.Title==title));if(found)return;await Task.Delay(20);}
            Assert.Fail("Selection window did not open: "+title);
        }
        var first=Task.Run(()=>ActionFlowRunner.Run(Body("first-"+key),Presenter()));Task<ActionFlowResult>? second=null,third=null;
        ActionSelectWindow? previous=null;System.ComponentModel.CancelEventHandler refuse=(_,e)=>e.Cancel=true;
        try
        {
            await UntilVisible("first-"+key);
            if(refuseClose)host.Invoke(()=>{previous=System.Windows.Application.Current.Windows.OfType<ActionSelectWindow>().Single(w=>w.IsVisible&&w.Title=="first-"+key);previous.Closing+=refuse;});
            second=Task.Run(()=>ActionFlowRunner.Run(Body("second-"+key),Presenter()));
            if(refuseClose)
            {
                var rejected=await second.WaitAsync(TimeSpan.FromSeconds(8));Assert.False(rejected.Completed);Assert.Contains(Clockwork.I18n.Strings.Get("Flow_SelectReplaceBlocked"),rejected.Failure!.Error);
                Assert.False(first.IsCompleted);host.Invoke(()=>{Assert.True(previous!.IsVisible);previous.Closing-=refuse;previous.Select(1);previous.Confirm();});
                var original=await first.WaitAsync(TimeSpan.FromSeconds(8));Assert.True(original.Completed);Assert.False(original.ForceStopped);Assert.Equal("b",original.Variables["text"]);return;
            }
            await UntilVisible("second-"+key);
            var cancelled=await first.WaitAsync(TimeSpan.FromSeconds(2));Assert.True(cancelled.Completed);Assert.True(cancelled.ForceStopped);Assert.Equal(false,cancelled.Variables["ok"]);
            Assert.False(second.IsCompleted);third=Task.Run(()=>ActionFlowRunner.Run(Body("third-"+key),Presenter()));await UntilVisible("third-"+key);
            var replaced=await second.WaitAsync(TimeSpan.FromSeconds(2));Assert.True(replaced.Completed);Assert.True(replaced.ForceStopped);Assert.False(third.IsCompleted);
            host.Invoke(()=>{var window=System.Windows.Application.Current.Windows.OfType<ActionSelectWindow>().Single(w=>w.IsVisible&&w.Title=="third-"+key);window.Select(1);window.Confirm();});
            var accepted=await third.WaitAsync(TimeSpan.FromSeconds(8));Assert.True(accepted.Completed);Assert.False(accepted.ForceStopped);Assert.Equal("b",accepted.Variables["text"]);
        }
        finally
        {
            host.Invoke(()=>{if(previous!=null)previous.Closing-=refuse;foreach(var window in System.Windows.Application.Current.Windows.OfType<ActionSelectWindow>().Where(w=>w.Title.EndsWith(key,StringComparison.Ordinal)).ToArray())window.Close();});
            var pending=new List<Task<ActionFlowResult>>{first};if(second!=null)pending.Add(second);if(third!=null)pending.Add(third);
            await Task.WhenAll(pending).WaitAsync(TimeSpan.FromSeconds(8));
        }
    }
    [Fact]
    public async Task Read_guard_refuses_native_presentation_before_replacing_a_test_window()
    {
        var request=ActionSelectTests.Request() with{WindowKey=Guid.NewGuid().ToString("N")};ActionSelectWindow? previous=null;
        host.Invoke(()=>{previous=Window(request);previous.Show();});
        try{await Assert.ThrowsAsync<InvalidOperationException>(()=>Task.Run(()=>ActionSelectWindow.Read(request,()=>false,host.Dispatcher)));
            host.Invoke(()=>Assert.True(previous!.IsVisible));}
        finally{host.Invoke(()=>{if(previous!.IsVisible)previous.Close();});}
    }
    [Fact]
    public async Task Queued_read_on_a_shutdown_dispatcher_reports_cancellation()
    {
        Dispatcher? stopped=null;var thread=new System.Threading.Thread(()=>{stopped=Dispatcher.CurrentDispatcher;stopped.InvokeShutdown();});thread.Start();
        Assert.True(thread.Join(TimeSpan.FromSeconds(3)));Assert.NotNull(stopped);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async()=>await Task.Run(()=>ActionSelectWindow.Read(ActionSelectTests.Request(),()=>false,stopped,manageForeground:false)).WaitAsync(TimeSpan.FromSeconds(3)));
    }
    [Fact]
    public void Long_notes_many_operations_and_large_items_keep_the_footer_within_a_small_window()=>host.Invoke(()=>
    {
        var request=ActionSelectTests.Request(operations:string.Join('\n',Enumerable.Range(0,32).Select(i=>"[=]!Button "+i+"|"+i))) with{Note=new string('n',10000),FontSize=100,FontFamily="Consolas",Help="help"};var window=Window(request);
        try
        {
            window.Show();window.Width=360;window.Height=432;window.UpdateLayout();var button=(Button)window.FindName("AcceptButton");
            IEnumerable<DependencyObject> Walk(DependencyObject node){yield return node;for(int i=0;i<System.Windows.Media.VisualTreeHelper.GetChildrenCount(node);i++)foreach(var child in Walk(System.Windows.Media.VisualTreeHelper.GetChild(node,i)))yield return child;}
            var title=Walk(List(window)).OfType<TextBlock>().First(t=>t.Text=="Alpha");Assert.Equal(100,title.FontSize);Assert.Equal("Consolas",title.FontFamily.Source);
            var bounds=button.TransformToAncestor(window).TransformBounds(new System.Windows.Rect(0,0,button.ActualWidth,button.ActualHeight));Assert.InRange(bounds.Bottom,0,window.ActualHeight+1);Assert.InRange(bounds.Right,0,window.ActualWidth+1);Assert.True(List(window).ActualHeight>0);
        }
        finally{window.Close();}
    });
    [Theory] [InlineData("single")] [InlineData("multi")]
    public void Dictionary_source_and_dynamic_defaults_survive_editor_save_reload_and_typed_execution(string type)=>host.Invoke(()=>
    {
        var original=ActionSelectTests.Body();original.Variables.Add(new(){Name="choices",Type=ActionValueType.Dictionary,DefaultValue="{\"First\":\"a\",\"Second\":\"b\"}"});
        var editor=new ActionProgramWindow(original){ShowActivated=false,Left=-10000,Top=-10000,FlowDirection=System.Windows.FlowDirection.RightToLeft};Exception? failure=null;
        editor.Dispatcher.BeginInvoke(()=>{
            try{
                ((TreeViewItem)((System.Windows.Controls.TreeView)editor.FindName("StepTree")).Items[0]).IsSelected=true;
                StackPanel Fields()=>(StackPanel)editor.FindName("ParameterPanel");
                System.Windows.Controls.ComboBox Pick(string key)=>Fields().Children.OfType<System.Windows.Controls.ComboBox>().Single(c=>Equals(c.Tag,key));
                TextBox Value(string key)=>Fields().Children.OfType<TextBox>().Single(c=>Equals(c.Tag,key));
                Pick("items").SelectedValue="choices";Pick("select:type").SelectedValue=type;
                Value(type=="single"?"defaultValue":"defaultValueMulti").Text=type=="single"?"$= \"b\"":"//byIndex\n1\n0";
                Value("maxWinSize").Text="!80%,60%";Assert.Equal(System.Windows.FlowDirection.LeftToRight,Value("maxWinSize").FlowDirection);
                Value("windowKey").Text="$$shared-{text}";
                Assert.DoesNotContain(Fields().Children.OfType<TextBox>(),c=>Equals(c.Tag,type=="single"?"defaultValueMulti":"defaultValue"));
                typeof(ActionProgramWindow).GetMethod("SaveProgram",BindingFlags.NonPublic|BindingFlags.Instance)!.Invoke(editor,[editor,new RoutedEventArgs()]);
            }catch(Exception error){failure=error;editor.Close();}
        },DispatcherPriority.ApplicationIdle);
        Assert.True(editor.ShowDialog());if(failure!=null)throw failure;
        string directory=Path.Combine(Path.GetTempPath(),"cw-select-editor-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(directory);
        var library=new ActionLibrary(Path.Combine(directory,ActionLibrary.FileName));var definition=new ActionDefinition{Name="select",Content=editor.Program};library.Save(new(){Actions=[definition]});
        var saved=new ActionLibrary(Path.Combine(directory,ActionLibrary.FileName)).Document;
        var result=new ActionRuntime().Run(saved.Resolve(definition.Id),new(){OpenUrl=_=>{},ReadSelection=(request,_)=>{
            Assert.Equal(type,request.Type);Assert.Equal(type=="single"?new[]{1}:new[]{0,1},request.Defaults);Assert.Equal("Second",request.Items[1].Full);Assert.Equal("!80%,60%",request.MaxSize);Assert.Equal("shared-old",request.WindowKey);return new(true,[1]);
        }},saved);
        Assert.True(result.Completed,result.Failure?.Error);Assert.Equal(type=="single"?"b":"old",result.Variables["text"]);
        Assert.Equal("single",original.Steps[0].Inputs["type"].Value);Assert.Equal("",original.Steps[0].Inputs["items"].Variable);
    });
}
