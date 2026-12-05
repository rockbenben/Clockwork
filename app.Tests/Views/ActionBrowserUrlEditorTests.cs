using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Clockwork.Core;
using Clockwork.Tests.Core;
using Clockwork.Views;
using ComboBox = System.Windows.Controls.ComboBox;
using TextBox = System.Windows.Controls.TextBox;

namespace Clockwork.Tests.Views;

[Collection("WPF")]
public class ActionBrowserUrlEditorTests(WpfHost host)
{
    [Theory] [InlineData(true)] [InlineData(false)]
    public void Draft_run_binding_save_and_reload_share_the_new_module_contract(bool success)=>host.Invoke(()=>
    {
        var original=ActionBrowserUrlTests.Body();original.Steps[0].Inputs["stopIfFail"].Value="true";
        original.Variables.Add(new(){Name="policy",Type=ActionValueType.Boolean,DefaultValue="$= false"});
        var editor=new ActionProgramWindow(original){ShowActivated=false,Left=-10000,Top=-10000,FlowDirection=System.Windows.FlowDirection.RightToLeft};Exception? failure=null;
        var flowHost=new ActionFlowHost{OpenUrl=_=>{},ReadBrowserUrl=_=>new(success,"https://example.com/current","copy unavailable")};
        editor.Dispatcher.BeginInvoke(()=>{
            try{
                ((TreeViewItem)((System.Windows.Controls.TreeView)editor.FindName("StepTree")).Items[0]).IsSelected=true;
                var fields=(StackPanel)editor.FindName("ParameterPanel");ComboBox Pick(string key)=>fields.Children.OfType<ComboBox>().Single(c=>Equals(c.Tag,key));
                Pick("stopIfFail").SelectedValue="policy";Assert.False(fields.Children.OfType<TextBox>().Single(t=>Equals(t.Tag,"stopIfFail")).IsEnabled);
                Pick("isSuccess").SelectedValue="ok";Pick("output").SelectedValue="url";
                var draft=new ActionRuntime().Run(new(){Name="draft",Content=editor.Program},flowHost);
                Assert.True(draft.Completed,draft.Failure?.Error);Assert.Equal(success,draft.Variables["ok"]);Assert.Equal(success?"https://example.com/current":"",draft.Variables["url"]);
                Assert.Equal("true",original.Steps[0].Inputs["stopIfFail"].Value);Assert.Equal("",original.Steps[0].Inputs["stopIfFail"].Variable);
                typeof(ActionProgramWindow).GetMethod("SaveProgram",BindingFlags.NonPublic|BindingFlags.Instance)!.Invoke(editor,[editor,new RoutedEventArgs()]);
            }catch(Exception error){failure=error;editor.Close();}
        },DispatcherPriority.ApplicationIdle);
        Assert.True(editor.ShowDialog());if(failure!=null)throw failure;
        string directory=Path.Combine(Path.GetTempPath(),"cw-browser-url-editor-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(directory);
        var library=new ActionLibrary(Path.Combine(directory,ActionLibrary.FileName));var definition=new ActionDefinition{Name="browser",Content=editor.Program};library.Save(new(){Actions=[definition]});
        var saved=new ActionLibrary(Path.Combine(directory,ActionLibrary.FileName)).Document;var result=new ActionRuntime().Run(saved.Resolve(definition.Id),flowHost,saved);
        Assert.True(result.Completed,result.Failure?.Error);Assert.Equal(success,result.Variables["ok"]);Assert.Equal(success?"https://example.com/current":"",result.Variables["url"]);
    });
}
