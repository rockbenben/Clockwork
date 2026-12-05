using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using Button = System.Windows.Controls.Button;
using Brush = System.Windows.Media.Brush;

namespace Clockwork.Views;

public partial class ActionSelectWindow
{
    private Popup? _mouseMenu;
    internal Popup? MouseMenu => _mouseMenu;

    internal Popup CreateMouseMenu(bool global)
    {
        // ContextMenu enters keyboard menu mode and restores focus on close; a mouse-only popup must do neither.
        double width=Math.Max(80,ActualWidth>0?ActualWidth:Width);
        double workHeight=WindowSizing.WorkAreaHeight(this);
        var rows=new StackPanel();
        var scroll=new ScrollViewer{Content=rows,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled,Focusable=false,MaxHeight=workHeight>24?workHeight-24:400};
        var surface=new Border{Child=scroll,Background=Background,BorderBrush=(Brush)FindResource("BrushLine"),BorderThickness=new Thickness(1),Padding=new Thickness(4),MaxWidth=width};
        surface.PreviewGotKeyboardFocus+=(_,e)=>e.Handled=true;
        var popup=new Popup{Child=surface,StaysOpen=false,AllowsTransparency=true,Focusable=false,FlowDirection=FlowDirection};
        foreach(var operation in _request.Operations.Where(o=>o.Global==global&&!o.Button))
        {
            var content=new StackPanel{Orientation=System.Windows.Controls.Orientation.Horizontal};
            if(operation.Icon.Length>0)content.Children.Add(new ContentControl{Content=ActionMessageContent.Icon(operation.Icon,_request.IconSize,Foreground),Margin=new Thickness(0,0,8,0)});
            content.Children.Add(new TextBlock{Text=operation.Title,TextWrapping=TextWrapping.Wrap,MaxWidth=Math.Max(40,width-80),Foreground=Foreground});
            var button=new Button{Content=content,ContentTemplate=null,ToolTip=operation.Tooltip,Tag=operation.Index,
                Style=(Style)FindResource("DialogButton"),Focusable=false,IsTabStop=false,HorizontalContentAlignment=System.Windows.HorizontalAlignment.Left,
                FontSize=_request.FontSize,Margin=new Thickness(0,0,0,2)};
            if(_request.FontFamily.Length>0)button.FontFamily=new System.Windows.Media.FontFamily(_request.FontFamily);
            System.Windows.Automation.AutomationProperties.SetName(button,operation.Title);
            button.Click+=(_,_)=>{popup.IsOpen=false;Confirm(operation.Index);};rows.Children.Add(button);
        }
        popup.Opened+=(_,_)=>{if(PresentationSource.FromVisual(surface) is HwndSource source)source.AddHook(NoActivate);};
        return popup;
    }

    private void ShowMouseMenu(bool global,FrameworkElement target)
    {
        CloseMouseMenu();
        var popup=CreateMouseMenu(global);
        if(((StackPanel)((ScrollViewer)((Border)popup.Child).Child).Content).Children.Count==0)return;
        popup.PlacementTarget=target;popup.Placement=global?PlacementMode.Bottom:PlacementMode.MousePoint;
        _mouseMenu=popup;_menuOpen=true;
        popup.Closed+=(_,_)=>{if(ReferenceEquals(_mouseMenu,popup)){_mouseMenu=null;_menuOpen=false;}};
        popup.IsOpen=true;
    }

    private void CloseMouseMenu(){if(_mouseMenu is {} popup){_mouseMenu=null;_menuOpen=false;popup.IsOpen=false;}}
}
