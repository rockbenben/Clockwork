using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Clockwork.Core;
using Clockwork.Native;
using Clockwork.Tests.Core;
using Clockwork.Views;
using Button = System.Windows.Controls.Button;
using TextBox = System.Windows.Controls.TextBox;
using MenuItem = System.Windows.Controls.MenuItem;

namespace Clockwork.Tests.Views;

[Collection("WPF")]
public class ActionTextToolsWindowTests(WpfHost host)
{
    [Theory]
    [InlineData("SelectActionId","ttmode:all",false)]
    [InlineData("SelectActionName","ttmode:selected",false)]
    [InlineData("SelectActionName",@"ttmode:\n",false)]
    [InlineData("SelectActionId","ttmode:all",true)]
    public void Owned_action_picker_filters_duplicate_names_and_applies_or_cancels_the_actual_receipt(string tool,string mode,bool cancel)=>host.Invoke(()=>
    {
        var first=new ActionDefinition{Name="same | {literal}"};var second=new ActionDefinition{Name=first.Name};
        var items=ActionTextTools.ActionItems(new(){Actions=[first,second]});
        var request=ActionUserInputTests.Request() with{TextTools=tool,ExtraSettings=mode,DefaultValue="before selected after",SelectableActions=()=>items};
        ActionUserInputWindow? window=null;Exception? failure=null;nint foreground=Win32.GetForegroundWindow();
        window=Window(request,(selection,stop)=>{
            var pending=host.Dispatcher.BeginInvoke(()=>{
                try{var child=System.Windows.Application.Current.Windows.OfType<ActionSelectWindow>().Single(w=>w.IsVisible&&w.Owner==window);
                    Assert.Equal(2,((System.Windows.Controls.ListBox)child.FindName("ItemsList")).Items.Count);
                    if(cancel)child.Close();else{child.SetFilter(second.Id);Assert.Single(((System.Windows.Controls.ListBox)child.FindName("ItemsList")).Items);child.ChooseVisible(0);}}
                catch(Exception error){failure=error;foreach(Window child in window!.OwnedWindows)child.Close();}
            },DispatcherPriority.ContextIdle);
            try{return ActionTextToolPicker.PickAction(window!,selection.Tool,items,stop,manageForeground:false);}
            finally{pending.Abort();}
        });
        try
        {
            window.Show();Value(window).Select(7,8);Click(Tool(window,tool));if(failure!=null)throw failure;
            string picked=tool=="SelectActionId"?second.Id:second.Name;
            string expected=cancel?"before selected after":mode=="ttmode:selected"?"before "+picked+" after":mode==@"ttmode:\n"?"before selected after\r\n"+picked:picked;
            Assert.Equal(expected,Value(window).Text);Assert.True(window.IsVisible);Assert.Empty(window.OwnedWindows.Cast<Window>());
            Click((Button)window.FindName("AcceptButton"));Assert.True(window.Reply.Accepted);Assert.Equal(expected,window.Reply.Text);
            DesktopForegroundChecks.AssertUnchanged(foreground,Win32.GetForegroundWindow());
        }
        finally{if(window.IsVisible)window.Close();}
    });
    private static ActionUserInputWindow Window(ActionUserInputRequest request, Func<ActionTextToolSelection, Func<bool>, string?> picker, Func<bool>? cancelled = null)
        => new(request,cancelled ?? (() => false),placeWindow:false,pickTool:picker) { ShowActivated=false, Left=-10000, Top=-10000, WindowStartupLocation=WindowStartupLocation.Manual };
    private static TextBox Value(ActionUserInputWindow window) => (TextBox)window.FindName("ValueBox");
    private static Button Tool(ActionUserInputWindow window, string key) => ((WrapPanel)window.FindName("ToolBar")).Children.OfType<Button>().Single(b => Equals(b.Tag,key));
    private static void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    [Theory] [InlineData("ttmode:all","C:\\chosen.txt")] [InlineData("ttmode:selected","old C:\\chosen.txt end")] [InlineData(@"ttmode:\n","old selected end\r\nC:\\chosen.txt")]
    public void Toolbar_captures_selection_and_applies_the_configured_replacement(string setting,string expected) => host.Invoke(() =>
    {
        var request = ActionUserInputTests.Request() with { TextTools="SelectSingleFile", ExtraSettings=setting, DefaultValue="old selected end" };
        var window = Window(request,(selection,cancelled) => { Assert.Equal("SelectSingleFile",selection.Tool); Assert.Equal(4,selection.SelectionStart); Assert.Equal(8,selection.SelectionLength); Assert.False(cancelled()); return @"C:\chosen.txt"; });
        try
        {
            window.Show(); Value(window).Select(4,8); ((WrapPanel)window.FindName("ToolBar")).Visibility=Visibility.Visible; window.UpdateLayout();
            Assert.True(Tool(window,"SelectSingleFile").ActualWidth>0); Assert.NotNull(System.Windows.Media.VisualTreeHelper.GetParent(Tool(window,"SelectSingleFile").Content as System.Windows.Media.Visual));
            Click(Tool(window,"SelectSingleFile")); Assert.Equal(expected,Value(window).Text);
        }
        finally { window.Close(); }
    });
    [Fact]
    public void Multi_file_results_remain_text_even_in_a_single_line_control_and_can_be_confirmed() => host.Invoke(() =>
    {
        var request=ActionUserInputTests.Request() with { TextTools="SelectMultiFile" }; var window=Window(request,(_,_) => "C:\\a\r\nC:\\b");
        try
        {
            window.Show(); Assert.False(Value(window).AcceptsReturn); Click(Tool(window,"SelectMultiFile")); Click((Button)window.FindName("AcceptButton"));
            Assert.True(window.Reply.Accepted); var outputs=ActionUserInput.Outputs(request,window.Reply); Assert.Equal("C:\\a\r\nC:\\b",outputs["textValue"]);
        }
        finally { if(window.IsVisible)window.Close(); }
    });
    [Fact]
    public void Picker_cancel_keeps_the_text_and_a_closed_or_stopped_parent_drops_late_results() => host.Invoke(() =>
    {
        foreach(string scenario in new[]{"cancel","close","stop"})
        {
            bool stopped=false; ActionUserInputWindow? window=null;
            window=Window(ActionUserInputTests.Request() with {TextTools="SelectSingleFolder",DefaultValue="original"},(_,_) => {
                if(scenario=="close")window!.Close(); if(scenario=="stop")stopped=true; return scenario=="cancel"?null:@"C:\new";
            },()=>stopped);
            try { window.Show(); Click(Tool(window,"SelectSingleFolder")); Assert.Equal("original",Value(window).Text); Assert.False(window.Reply.Accepted); }
            finally { if(window.IsVisible)window.Close(); }
        }
    });
    [Fact]
    public void Changed_input_and_oversized_results_are_reported_without_overwriting_the_field() => host.Invoke(() =>
    {
        foreach(bool changed in new[]{false,true})
        {
            ActionUserInputWindow? window=null;
            window=Window(ActionUserInputTests.Request() with {TextTools="SelectSavePath",DefaultValue="original"},(_,_) => {
                if(changed)Value(window!).Text="new edit"; return changed?"stale":new string('x',262145);
            });
            try { window.Show(); Click(Tool(window,"SelectSavePath")); Assert.Equal(changed?"new edit":"original",Value(window).Text); Assert.NotEmpty(((TextBlock)window.FindName("ErrorText")).Text); }
            finally { window.Close(); }
        }
    });
    [Theory] [InlineData("all","before selected after")] [InlineData("selected","selected")] [InlineData(",","")]
    public void Editor_seed_matches_the_replacement_mode(string mode,string seed) => host.Invoke(() =>
    {
        var window=Window(ActionUserInputTests.Request() with {TextTools="EditInCodeWindow",DefaultValue="before selected after",ExtraSettings="ttmode:"+mode},(selection,_) => {Assert.Equal(seed,selection.Text);return null;});
        try {window.Show();Value(window).Select(7,8);Click(Tool(window,"EditInCodeWindow"));Assert.Equal("before selected after",Value(window).Text);}
        finally {window.Close();}
    });
    [Fact]
    public void More_menu_lists_only_real_supported_tools_and_routes_the_choice() => host.Invoke(() =>
    {
        string? picked=null; var window=Window(ActionUserInputTests.Request() with {TextTools="ExtraSelectMenu"},(selection,_)=>{picked=selection.Tool;return "result";});
        try
        {
            window.Show();var more=Tool(window,"ExtraSelectMenu");var menu=window.CreateToolMenu(more);
            Assert.Equal(ActionTextTools.Supported.Length-1,menu.Items.Count);
            ((MenuItem)menu.Items[0]).RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            Assert.Equal("EditInCodeWindow",picked);Assert.Equal("result",Value(window).Text);Assert.False(menu.IsOpen);
        }
        finally {window.Close();}
    });
    [Fact]
    public void Owned_editor_accepts_empty_without_touching_foreground_or_configuration() => host.Invoke(() =>
    {
        var owner=new System.Windows.Window{ShowActivated=false,Left=-10000,Top=-10000,Width=100,Height=100};nint foreground=Win32.GetForegroundWindow();owner.Show();Exception?failure=null;
        var pending=owner.Dispatcher.BeginInvoke(()=>{
            try {var edit=System.Windows.Application.Current.Windows.OfType<ActionUserInputWindow>().Single(w=>w.IsVisible&&w.Owner==owner);Value(edit).Text="";Click((Button)edit.FindName("AcceptButton"));}
            catch(Exception error){failure=error;foreach(var child in owner.OwnedWindows.Cast<Window>().ToArray())child.Close();}
        },DispatcherPriority.ContextIdle);
        try {Assert.Equal("",ActionTextToolPicker.Edit(owner,"original",()=>false,manageForeground:false));Assert.Null(failure);DesktopForegroundChecks.AssertUnchanged(foreground, Win32.GetForegroundWindow());}
        finally {pending.Abort();owner.Close();}
    });
}
