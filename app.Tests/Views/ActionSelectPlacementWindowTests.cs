using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows.Interop;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using System.Windows.Media;
using Clockwork.Core;
using Clockwork.Tests.Core;
using Clockwork.Views;
using TextBox = System.Windows.Controls.TextBox;

namespace Clockwork.Tests.Views;

[Collection("WPF")]
public class ActionSelectPlacementWindowTests(WpfHost host)
{
    [StructLayout(LayoutKind.Sequential)] private struct Rect { internal int Left,Top,Right,Bottom; }
    [DllImport("user32.dll")] private static extern bool GetWindowRect(nint window,out Rect rect);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(nint window);
    private static void Place(ActionSelectWindow window,bool force=false)
        =>typeof(ActionSelectWindow).GetMethod("Place",BindingFlags.Instance|BindingFlags.NonPublic)!.Invoke(window,[force]);
    [Fact]
    public void A_hidden_owned_hwnd_uses_manual_monitor_relative_dips_without_showing_a_window()=>host.Invoke(()=>
    {
        var request=ActionSelectTests.Request() with{Location="Manual",MaxSize="20,30,520,350",KeepPosition="0",TopMost=false,NoKeyboard=true};
        var window=new ActionSelectWindow(request,()=>false);nint hwnd=new WindowInteropHelper(window).EnsureHandle();
        try
        {
            Assert.False(IsWindowVisible(hwnd));Place(window);Assert.True(GetWindowRect(hwnd,out var rect));
            var cursor=(System.Drawing.Point)typeof(ActionSelectWindow).GetField("_cursor",BindingFlags.Instance|BindingFlags.NonPublic)!.GetValue(window)!;
            var work=System.Windows.Forms.Screen.FromPoint(cursor).WorkingArea;var dpi=VisualTreeHelper.GetDpi(window);
            int x=work.Left+(int)Math.Round(20*dpi.DpiScaleX),y=work.Top+(int)Math.Round(30*dpi.DpiScaleY);
            Assert.Equal(Math.Clamp(x,work.Left,Math.Max(work.Left,work.Right-(rect.Right-rect.Left))),rect.Left);
            Assert.Equal(Math.Clamp(y,work.Top,Math.Max(work.Top,work.Bottom-(rect.Bottom-rect.Top))),rect.Top);
            Assert.InRange(rect.Right,work.Left,work.Right);Assert.InRange(rect.Bottom,work.Top,work.Bottom);Assert.False(IsWindowVisible(hwnd));
        }
        finally {window.Close();}
    });
    [Theory] [InlineData("2")] [InlineData("6")]
    public void Remembered_origin_overrides_manual_origin_and_dpi_reflow_preserves_the_current_physical_position(string mode)=>host.Invoke(()=>
    {
        var mouse=Clockwork.Native.Win32.CursorPos();var work=System.Windows.Forms.Screen.FromPoint(new(mouse.X,mouse.Y)).WorkingArea;
        var request=ActionSelectTests.Request() with{Location="Manual",MaxSize="100,120,600,520",KeepPosition=mode,MemoryKey="saved",TopMost=false,NoKeyboard=true};
        request.Memory.Set("saved",new(work.Left+40,work.Top+50,620,350));var window=new ActionSelectWindow(request,()=>false);nint hwnd=new WindowInteropHelper(window).EnsureHandle();
        try
        {
            Place(window);Assert.True(GetWindowRect(hwnd,out var before));Assert.Equal(work.Left+40,before.Left);Assert.Equal(work.Top+50,before.Top);Assert.False(IsWindowVisible(hwnd));
            Place(window,true);Assert.True(GetWindowRect(hwnd,out var after));Assert.Equal(before.Left,after.Left);Assert.Equal(before.Top,after.Top);Assert.Equal(before.Right,after.Right);Assert.Equal(before.Bottom,after.Bottom);
        }
        finally {window.Close();}
        Assert.True(request.Memory.Get("saved")!.Width>0);
    });
    [Fact]
    public void Manual_and_persistent_parameters_edit_save_reload_and_execute_without_old_format_fields()=>host.Invoke(()=>
    {
        var original=ActionSelectTests.Body();var editor=new ActionProgramWindow(original){ShowActivated=false,Left=-10000,Top=-10000,FlowDirection=System.Windows.FlowDirection.RightToLeft};Exception? failure=null;
        editor.Dispatcher.BeginInvoke(()=>{
            try
            {
                ((TreeViewItem)((System.Windows.Controls.TreeView)editor.FindName("StepTree")).Items[0]).IsSelected=true;
                StackPanel Fields()=>(StackPanel)editor.FindName("ParameterPanel");
                System.Windows.Controls.ComboBox Pick(string key)=>Fields().Children.OfType<System.Windows.Controls.ComboBox>().Single(control=>Equals(control.Tag,key));
                Pick("select:winLocation").SelectedValue="Manual";Pick("select:keepLastPos").SelectedValue="6";
                var size=Fields().Children.OfType<TextBox>().Single(control=>Equals(control.Tag,"maxWinSize"));size.Text="$= \"20,30,520,350\"";Assert.Equal(System.Windows.FlowDirection.LeftToRight,size.FlowDirection);
                typeof(ActionProgramWindow).GetMethod("SaveProgram",BindingFlags.Instance|BindingFlags.NonPublic)!.Invoke(editor,[editor,new RoutedEventArgs()]);
            }
            catch(Exception error){failure=error;editor.Close();}
        },DispatcherPriority.ApplicationIdle);
        Assert.True(editor.ShowDialog());if(failure!=null)throw failure;Assert.Equal("WithMouse1",original.Steps[0].Inputs["winLocation"].Value);
        string directory=System.IO.Path.Combine(System.IO.Path.GetTempPath(),"cw-select-placement-editor-"+Guid.NewGuid().ToString("N"));System.IO.Directory.CreateDirectory(directory);
        try
        {
            var action=new ActionDefinition{Name="manual chooser",Content=editor.Program};string path=System.IO.Path.Combine(directory,ActionLibrary.FileName);new ActionLibrary(path).Save(new(){Actions=[action]});var saved=new ActionLibrary(path).Document;var runtime=new ActionRuntime();int calls=0;
            var result=runtime.Run(saved.Resolve(action.Id),new(){OpenUrl=_=>{},SavedActionIds=new HashSet<string>{action.Id},ReadSelection=(request,_)=>{calls++;Assert.Equal("Manual",request.Location);Assert.Equal("6",request.KeepPosition);Assert.Equal("20,30,520,350",request.MaxSize);request.Memory.Set(request.MemoryKey,new(10,20,500,320));return new(true,[1]);}},saved);
            Assert.True(result.Completed,result.Failure?.Error);Assert.Equal(1,calls);Assert.Single(runtime.StateValues.Snapshot(action.Id));
        }
        finally{foreach(string file in System.IO.Directory.GetFiles(directory))System.IO.File.Delete(file);System.IO.Directory.Delete(directory);}
    });
    [Fact]
    public void A_tight_logical_work_area_keeps_long_rtl_content_scrollable_and_the_footer_inside_the_window()=>host.Invoke(()=>
    {
        var request=ActionSelectTests.Request("multi",string.Join('\n',Enumerable.Range(0,100).Select(i=>"Long option "+i+"|"+i)),operations:string.Join('\n',Enumerable.Range(0,24).Select(i=>"[=]!Long operation "+i+"|"+i)))
            with{Location="Manual",MaxSize="0,0,900,900",KeepPosition="0",Note=new string('中',4000),NoKeyboard=true,TopMost=false};
        var plan=ActionSelectLayout.Build(request,null,new(0,0,1366,696),1.5,1.5,560,420);
        var window=new ActionSelectWindow(request,()=>false,placeWindow:false){ShowActivated=false,Left=-10000,Top=-10000,FlowDirection=System.Windows.FlowDirection.RightToLeft};
        window.Loaded+=(_,_)=>{window.MinWidth=plan.MinWidth;window.MinHeight=plan.MinHeight;window.MaxWidth=plan.MaxWidth;window.MaxHeight=plan.MaxHeight;window.Width=plan.Width;window.Height=plan.Height;};
        try
        {
            window.Show();window.UpdateLayout();Assert.True(window.ActualHeight<=plan.MaxHeight+.1);Assert.True(((System.Windows.Controls.ListBox)window.FindName("ItemsList")).ActualHeight>0);
            foreach(string name in new[]{"AcceptButton","CancelButton"})
            {var button=(FrameworkElement)window.FindName(name);var bounds=button.TransformToAncestor(window).TransformBounds(new System.Windows.Rect(0,0,button.ActualWidth,button.ActualHeight));Assert.True(bounds.Top>=0);Assert.True(bounds.Bottom<=window.ActualHeight+.1);Assert.True(bounds.Right<=window.ActualWidth+.1);}
        }
        finally{window.Close();}
    });
}
