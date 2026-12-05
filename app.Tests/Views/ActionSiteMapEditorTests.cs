using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Clockwork.Core;
using Clockwork.Engine;
using Clockwork.Tests.Core;
using Clockwork.Tests.Native;
using Clockwork.Views;
using Button = System.Windows.Controls.Button;
using ComboBox = System.Windows.Controls.ComboBox;
using TextBox = System.Windows.Controls.TextBox;

namespace Clockwork.Tests.Views;

[Collection("WPF")]
public class ActionSiteMapEditorTests(WpfHost host)
{
    private static StackPanel Fields(ActionProgramWindow editor)=>(StackPanel)editor.FindName("ParameterPanel");
    private static void SelectStep(ActionProgramWindow editor)=>((TreeViewItem)((System.Windows.Controls.TreeView)editor.FindName("StepTree")).Items[0]).IsSelected=true;
    private static Button SiteButton(ActionProgramWindow editor)=>Fields(editor).Children.OfType<Button>().Single(b=>Equals(b.Tag,"edit:sites"));
    private static void Click(Button button)=>button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    [Theory] [InlineData("open")] [InlineData("reveal")] [InlineData("none")]
    public void Parameter_edit_draft_execution_save_and_reload_use_the_shared_mapping_table(string mode)=>host.Invoke(()=>
    {
        using var files=new ActionSiteMapHostTests();var original=ActionSiteMapTests.Body();Window? editOwner=null;
        var editor=new ActionProgramWindow(original,new(EditSiteMap:owner=>editOwner=owner)){ShowActivated=false,Left=-10000,Top=-10000,FlowDirection=System.Windows.FlowDirection.RightToLeft};Exception? failure=null;
        var calls=new List<string>();var flowHost=new ActionFlowHost{OpenUrl=_=>{},MapSiteSource=(request,cancel)=>ActionSiteMapHost.Execute(request,[files.Site],(operation,_,_)=>calls.Add(operation),cancel)};
        editor.Dispatcher.BeginInvoke(()=>{
            try{
                SelectStep(editor);ComboBox Pick(string tag)=>Fields(editor).Children.OfType<ComboBox>().Single(c=>Equals(c.Tag,tag));
                Pick("select:mode").SelectedValue=mode;Pick("url").SelectedValue="url";
                Assert.Equal(System.Windows.FlowDirection.LeftToRight,Fields(editor).Children.OfType<TextBox>().Single(c=>Equals(c.Tag,"url")).FlowDirection);
                Click(SiteButton(editor));Assert.Same(editor,editOwner);
                var draft=new ActionRuntime().Run(new(){Name="source draft",Content=editor.Program},flowHost);Assert.True(draft.Completed,draft.Failure?.Error);Assert.Equal(files.Source,draft.Variables["path"]);
                Assert.Equal("none",original.Steps[0].Inputs["mode"].Value);
                typeof(ActionProgramWindow).GetMethod("SaveProgram",BindingFlags.Instance|BindingFlags.NonPublic)!.Invoke(editor,[editor,new RoutedEventArgs()]);
            }catch(Exception error){failure=error;editor.Close();}
        },DispatcherPriority.ApplicationIdle);
        Assert.True(editor.ShowDialog());if(failure!=null)throw failure;
        var library=new ActionLibrary(Path.Combine(files.Root,ActionLibrary.FileName));var action=new ActionDefinition{Name="source",Content=editor.Program};library.Save(new(){Actions=[action]});
        var saved=new ActionLibrary(Path.Combine(files.Root,ActionLibrary.FileName)).Document;var result=new ActionRuntime().Run(saved.Resolve(action.Id),flowHost,saved);
        Assert.True(result.Completed,result.Failure?.Error);Assert.Equal(files.Source,result.Variables["path"]);Assert.Equal(mode=="none"?[]:new[]{mode,mode},calls);
    });
    [Theory] [InlineData(true)] [InlineData(false)]
    public void Owned_site_table_edits_a_copy_and_only_confirmation_updates_the_shared_value(bool accept)=>host.Invoke(()=>
    {
        using var files=new ActionSiteMapHostTests();var original=new List<SiteEntry>{files.Site};var shared=original;Exception? failure=null;
        var editor=new ActionProgramWindow(ActionSiteMapTests.Body(),new(EditSiteMap:owner=>{
            var table=new SiteMapEditorWindow(shared){Owner=owner,ShowActivated=false,Left=-10000,Top=-10000,WindowStartupLocation=WindowStartupLocation.Manual,FlowDirection=System.Windows.FlowDirection.RightToLeft};
            var pending=table.Dispatcher.BeginInvoke(()=>{
                try{Assert.Same(owner,table.Owner);foreach(string name in new[]{"HostsBox","RootBox","IndexBox"})Assert.Equal(System.Windows.FlowDirection.LeftToRight,((TextBox)table.FindName(name)).FlowDirection);
                    ((TextBox)table.FindName("NameBox")).Text="Edited";Assert.Equal("Example",original[0].Name);
                    if(accept)typeof(SiteMapEditorWindow).GetMethod("Ok_Click",BindingFlags.Instance|BindingFlags.NonPublic)!.Invoke(table,[table,new RoutedEventArgs()]);else table.Close();
                }catch(Exception error){failure=error;table.Close();}
            },DispatcherPriority.ApplicationIdle);
            try{if(table.ShowDialog()==true)shared=(List<SiteEntry>)typeof(SiteMapEditorWindow).GetField("_sites",BindingFlags.Instance|BindingFlags.NonPublic)!.GetValue(table)!;}
            catch(Exception error){failure=error;}finally{pending.Abort();if(table.IsVisible)table.Close();}
        })){ShowActivated=false,Left=-10000,Top=-10000};
        try{editor.Show();SelectStep(editor);Click(SiteButton(editor));Assert.Null(failure);Assert.True(editor.IsVisible);Assert.Equal(accept?"Edited":"Example",shared[0].Name);Assert.Equal("Example",original[0].Name);}
        finally{editor.Close();}
    });
    [Fact]
    public void Without_a_settings_host_the_site_table_button_is_visible_but_disabled()=>host.Invoke(()=>
    {
        var editor=new ActionProgramWindow(ActionSiteMapTests.Body()){ShowActivated=false,Left=-10000,Top=-10000};
        try{editor.Show();SelectStep(editor);Assert.False(SiteButton(editor).IsEnabled);}finally{editor.Close();}
    });
}
