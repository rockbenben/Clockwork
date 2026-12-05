using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Clockwork.Core;
using Clockwork.I18n;
using Clockwork.Native;
using Button = System.Windows.Controls.Button;
using Control = System.Windows.Controls.Control;
using KeyEventArgs = System.Windows.Input.KeyEventArgs;
using MouseEventArgs = System.Windows.Input.MouseEventArgs;
using FontFamily = System.Windows.Media.FontFamily;
using SelectionMode = System.Windows.Controls.SelectionMode;
using Brush = System.Windows.Media.Brush;

namespace Clockwork.Views;

public partial class ActionSelectWindow : Window
{
    [StructLayout(LayoutKind.Sequential)] private struct NativeRect { public int Left,Top,Right,Bottom; }
    [DllImport("user32.dll")] private static extern bool GetWindowRect(nint window,out NativeRect rect);
    [DllImport("user32.dll")] private static extern bool MoveWindow(nint window,int x,int y,int width,int height,bool repaint);
    [DllImport("user32.dll")] private static extern int SetWindowLong(nint window,int index,int value);
    private sealed record Row(ActionSelectItem Item,double Size,Brush Ink)
    {
        public object? IconView => Item.Icon.Length>0?ActionMessageContent.Icon(Item.Icon,Size,Ink):null;
    }
    private readonly ActionSelectRequest _request;
    private readonly Func<bool> _cancelled;
    private readonly bool _place;
    private readonly System.Drawing.Point _cursor;
    private readonly HashSet<int> _selected = [];
    private readonly DispatcherTimer _timer;
    private readonly ActionSelectPlacement? _previous;
    private System.Drawing.Point? _keyPosition;
    private Row[] _rows = [], _visible = [];
    private bool _ready,_sync,_closing,_menuOpen,_placed;
    private int _cursorIndex;
    private long _deadline;
    private ContextMenu? _menu;
    public ActionSelectReply Reply { get; private set; } = new(false,[]);
    internal IReadOnlyList<int> Selection => _selected.Order().ToArray();
    private bool Expired => _deadline>0&&Environment.TickCount64>=_deadline;
    private bool Cancelled()=>_closing||_cancelled();
    public ActionSelectWindow(ActionSelectRequest request,Func<bool> cancelled,bool placeWindow=true)
    {
        _request=request;_cancelled=cancelled;_place=placeWindow;
        ActionSelect.Size(request.MaxSize,request.Location=="Manual");
        if(placeWindow){var p=Win32.CursorPos();_cursor=new(p.X,p.Y);}
        _previous=request.KeepPosition!="0"?request.Memory.Get(request.MemoryKey):null;
        InitializeComponent();WindowSizing.FitToWorkArea(this,24);DarkWindow.Apply(this);
        Title=request.Title;Topmost=request.TopMost;NoteText.Text=request.Note;ItemsList.FontSize=request.FontSize;
        if(request.FontFamily.Length>0)ItemsList.FontFamily=new FontFamily(request.FontFamily);
        ItemsList.SelectionMode=request.Type=="multi"?SelectionMode.Multiple:SelectionMode.Single;
        if(request.NoKeyboard)
        {
            foreach(var control in new Control[]{ItemsList,HelpButton,MoreButton,AcceptButton,CancelButton}){control.Focusable=false;control.IsTabStop=false;}
            var itemStyle=new Style(typeof(ListBoxItem),ItemsList.TryFindResource(typeof(ListBoxItem)) as Style);
            itemStyle.Setters.Add(new Setter(FocusableProperty,false));ItemsList.ItemContainerStyle=itemStyle;
        }
        _rows=request.Items.Select(i=>new Row(i,request.IconSize,Foreground)).ToArray();
        if(request.Operations.Any(o=>!o.Global))ItemsList.ContextMenu=new ContextMenu();
        foreach(int index in request.Defaults)_selected.Add(index);
        FilterBox.Text=request.Filter;
        FilterBox.Visibility=!request.NoKeyboard&&(request.ShowFilter=="1"||request.ShowFilter=="auto"&&(request.Items.Count>10||request.Filter.Length>0))?Visibility.Visible:Visibility.Collapsed;
        if(!request.NoKeyboard&&request.ImeState!="NO_CONTROL")InputMethod.SetPreferredImeState(FilterBox,request.ImeState=="ON"?InputMethodState.On:InputMethodState.Off);
        HelpButton.Visibility=request.Help.Length>0?Visibility.Visible:Visibility.Collapsed;
        MoreButton.Visibility=request.Operations.Any(o=>o.Global&&!o.Button)?Visibility.Visible:Visibility.Collapsed;
        foreach(var operation in request.Operations.Where(o=>o.Global&&o.Button))
        {
            var button=new Button{Content=operation.Title,ToolTip=operation.Tooltip,Tag=operation.Index,Style=(Style)FindResource("DialogButton"),MaxWidth=240,Margin=new Thickness(0,0,6,4),Focusable=!request.NoKeyboard,IsTabStop=!request.NoKeyboard};
            if(operation.Icon.Length>0)
            {
                var content=new StackPanel{Orientation=System.Windows.Controls.Orientation.Horizontal};
                content.Children.Add(new ContentControl{Content=ActionMessageContent.Icon(operation.Icon,request.IconSize,Foreground),Margin=new Thickness(0,0,6,0)});
                content.Children.Add(new TextBlock{Text=operation.Title,TextWrapping=TextWrapping.Wrap,MaxWidth=180});button.Content=content;button.ContentTemplate=null;
            }
            System.Windows.Automation.AutomationProperties.SetName(button,operation.Title);
            button.Click+=(_,_)=>Confirm(operation.Index);OperationButtons.Children.Add(button);
        }
        _timer=new DispatcherTimer(DispatcherPriority.Normal,Dispatcher){Interval=TimeSpan.FromMilliseconds(100)};
        _timer.Tick+=(_,_)=>{if(IsVisible&&Win32.IsWindowEnabled(new WindowInteropHelper(this).Handle)){if(_cancelled())Close();else if(Expired)AutoClose();}};
        SourceInitialized+=(_,_)=>{
            if(request.NoKeyboard){nint handle=new WindowInteropHelper(this).Handle;SetWindowLong(handle,-20,Win32.GetWindowLong(handle,-20)|0x08000000);HwndSource.FromHwnd(handle)?.AddHook(NoActivate);}
        };
        if (!request.NoKeyboard)
            FocusManager.SetFocusedElement(this, FilterBox.Visibility == Visibility.Visible ? FilterBox : ItemsList);
        Loaded+=(_,_)=>{Place();if(request.AutoCloseSeconds>0)_deadline=Environment.TickCount64+(long)Math.Ceiling(request.AutoCloseSeconds*1000);_timer.Start();};
        DpiChanged+=(_,_)=>Dispatcher.BeginInvoke(()=>{if(!_closing)Place(force:true);},DispatcherPriority.Loaded);
        Deactivated+=(_,_)=>CloseIfDeactivated();
        Closed+=(_,_)=>_timer.Stop();
        SizeChanged+=(_,_)=>{NoteScroll.MaxHeight=Math.Max(0,ActualHeight*.12);OperationScroll.MaxHeight=Math.Max(0,ActualHeight*.16);};
        _ready=true;ApplyFilter();
    }
    private static nint NoActivate(nint hwnd,int message,nint wparam,nint lparam,ref bool handled){if(message==0x21){handled=true;return 3;}return 0;}
    protected override void OnClosing(System.ComponentModel.CancelEventArgs e)
    {
        base.OnClosing(e);
        if(e.Cancel)return;
        _closing=true;Reply=Reply with{Filter=CurrentFilter};if(_menu!=null)_menu.IsOpen=false;CloseMouseMenu();
        if(_request.KeepPosition!="0"&&ActualWidth>0&&ActualHeight>0&&GetWindowRect(new WindowInteropHelper(this).Handle,out var rect))
            _request.Memory.Set(_request.MemoryKey,new(rect.Left,rect.Top,ActualWidth,ActualHeight));
    }
    internal void PrepareKeyedReplacement()
        =>_keyPosition=ReplaceKeyedWindow(_request.WindowKey,_cancelled,Dispatcher,this);
    private static System.Drawing.Point? ReplaceKeyedWindow(string key,Func<bool> cancelled,Dispatcher dispatcher,ActionSelectWindow? except=null)
    {
        if(key.Length==0)return null;
        if(cancelled())throw new OperationCanceledException();
        var previous=System.Windows.Application.Current?.Windows.OfType<ActionSelectWindow>().LastOrDefault(window=>
            window!=except&&window.Dispatcher==dispatcher&&window.IsVisible&&!window._closing&&
            string.Equals(window._request.WindowKey,key,StringComparison.Ordinal));
        if(previous==null)return null;
        if(!GetWindowRect(new WindowInteropHelper(previous).Handle,out var rect))throw new InvalidOperationException(Strings.Get("Flow_WindowInvalid"));
        if(cancelled())throw new OperationCanceledException();
        previous.Close();
        if(previous.IsVisible)throw new InvalidOperationException(Strings.Get("Flow_SelectReplaceBlocked"));
        return new(rect.Left,rect.Top);
    }
    private string CurrentFilter=>FilterBox.Visibility==Visibility.Visible?FilterBox.Text:"";
    private void FilterChanged(object sender,TextChangedEventArgs e){if(_ready)ApplyFilter();}
    private void ApplyFilter()
    {
        _sync=true;
        try{_visible=_rows.Where(row=>ActionSelect.Match(row.Item.SearchText ?? row.Item.Title,CurrentFilter)).ToArray();ItemsList.ItemsSource=_visible;
            if(_request.Type=="single"){ItemsList.SelectedItem=_visible.FirstOrDefault(r=>_selected.Contains(r.Item.Index));int at=Array.FindIndex(_visible,r=>_selected.Contains(r.Item.Index));if(at>=0)_cursorIndex=at;}
            else foreach(var row in _visible.Where(r=>_selected.Contains(r.Item.Index)))ItemsList.SelectedItems.Add(row);
            _cursorIndex=Math.Clamp(_cursorIndex,0,Math.Max(0,_visible.Length-1));}
        finally{_sync=false;}
        AcceptButton.IsEnabled=_request.AllowEmpty||_selected.Count>0;
    }
    internal void Select(params int[] indices)
    {
        if(indices.Any(i=>i<0||i>=_rows.Length)||_request.Type=="single"&&indices.Length>1)throw ActionModules.Invalid("selectedIndex");
        _selected.Clear();foreach(int index in indices)_selected.Add(index);ApplyFilter();
    }
    internal void SetFilter(string value){if(_request.NoKeyboard)return;ActionSelect.Query(value);FilterBox.Visibility=Visibility.Visible;FilterBox.Text=value;ApplyFilter();}
    private void SelectionChanged(object sender,SelectionChangedEventArgs e)
    {
        if(_sync||!_ready)return;
        if(_request.Type=="single")_selected.Clear();
        else foreach(Row row in e.RemovedItems)_selected.Remove(row.Item.Index);
        foreach(Row row in e.AddedItems)_selected.Add(row.Item.Index);
        AcceptButton.IsEnabled=_request.AllowEmpty||_selected.Count>0;
    }
    private Row? RowAt(DependencyObject? source)
    {
        var element=source==null?null:ItemsControl.ContainerFromElement(ItemsList,source) as ListBoxItem;
        return element?.DataContext as Row;
    }
    private void ItemDown(object sender,MouseButtonEventArgs e)
    {
        if(!_request.NoKeyboard||RowAt(e.OriginalSource as DependencyObject) is not {} row)return;
        e.Handled=true;
        // ListBoxItem normally couples selection to Focus(); mouse-only rows cannot use that path.
        if(_request.Type=="single")Select(row.Item.Index);
        else{if(!_selected.Add(row.Item.Index))_selected.Remove(row.Item.Index);ApplyFilter();}
    }
    private void ItemClick(object sender,MouseButtonEventArgs e){if(_request.Type=="single"&&_request.QuickConfirm&&RowAt(e.OriginalSource as DependencyObject)!=null)Confirm();}
    private void ItemDrag(object sender,MouseEventArgs e){if(_request.Type=="multi"&&e.LeftButton==MouseButtonState.Pressed&&RowAt(e.OriginalSource as DependencyObject) is{} row&&_selected.Add(row.Item.Index))ApplyFilter();}
    private void RightClick(object sender,MouseButtonEventArgs e){if(RowAt(e.OriginalSource as DependencyObject) is{} row&&!_selected.Contains(row.Item.Index))Select(row.Item.Index);}
    private void Accept(object sender,RoutedEventArgs e)=>Confirm();
    internal void Confirm(int operation=-1)
    {
        if(Cancelled()){if(IsVisible)Close();return;}
        var reply=new ActionSelectReply(true,Selection,CurrentFilter,operation);
        var previous=Reply;
        try{ActionSelect.Outputs(_request,reply);Reply=reply;Close();if(IsVisible)Reply=previous;}
        catch(Exception error){if(IsVisible)Reply=previous;ErrorText.Text=error.Message;}
    }
    internal void AutoClose(){if(_selected.Count>0)Confirm();else Close();}
    internal void CloseIfDeactivated(){if(_request.CloseOnDeactivated&&!_request.NoKeyboard&&!_closing&&!_menuOpen&&IsVisible&&!IsActive&&Win32.IsWindowEnabled(new WindowInteropHelper(this).Handle)&&!OwnedWindows.Cast<Window>().Any(w=>w.IsActive))Close();}
    private void Keys(object sender,KeyEventArgs e)
    {
        if(_request.NoKeyboard){e.Handled=true;return;}var key=e.Key==Key.System?e.SystemKey:e.Key;
        if(Keyboard.Modifiers.HasFlag(ModifierKeys.Control)&&key==Key.F){e.Handled=true;SetFilter(FilterBox.Text);FilterBox.Focus();return;}
        if(Keyboard.Modifiers.HasFlag(ModifierKeys.Alt)&&key==Key.M){e.Handled=true;More(sender,e);return;}
        if(Keyboard.Modifiers.HasFlag(ModifierKeys.Control)&&key>=Key.D1&&key<=Key.D9){e.Handled=true;ChooseVisible(key-Key.D1);return;}
        if(e.OriginalSource is System.Windows.Controls.TextBox)return;
        if(key is Key.Down or Key.Up){e.Handled=true;if(_visible.Length==0)return;_cursorIndex=Math.Clamp(_cursorIndex+(key==Key.Down?1:-1),0,_visible.Length-1);if(_request.Type=="single")Select(_visible[_cursorIndex].Item.Index);ItemsList.ScrollIntoView(_visible[_cursorIndex]);return;}
        if(key==Key.Space){e.Handled=true;ChooseVisible(_cursorIndex);}
    }
    internal void ChooseVisible(int index)
    {
        if(index<0||index>=_visible.Length)return;_cursorIndex=index;int id=_visible[index].Item.Index;
        if(_request.Type=="single"){Select(id);Confirm();}else{if(!_selected.Add(id))_selected.Remove(id);ApplyFilter();}
    }
    internal ContextMenu CreateMenu(bool global)
    {
        var menu=new ContextMenu{FlowDirection=FlowDirection};
        foreach(var operation in _request.Operations.Where(o=>o.Global==global&&!o.Button))
        {
            var item=ActionMenuView.Command(operation.Title,()=>{menu.IsOpen=false;Confirm(operation.Index);});
            item.ToolTip=operation.Tooltip;if(operation.Icon.Length>0)item.Icon=ActionMessageContent.Icon(operation.Icon,_request.IconSize,Foreground);menu.Items.Add(item);
        }
        return menu;
    }
    internal void ShowMenu(bool global,FrameworkElement target)
    {
        if(_request.NoKeyboard){ShowMouseMenu(global,target);return;}
        var menu=CreateMenu(global);if(menu.Items.Count==0)return;_menu=menu;_menuOpen=true;menu.PlacementTarget=target;
        menu.Closed+=(_,_)=>{_menuOpen=false;if(_place)Dispatcher.BeginInvoke(CloseIfDeactivated,DispatcherPriority.Background);};menu.IsOpen=true;
    }
    private void More(object sender,RoutedEventArgs e)=>ShowMenu(true,MoreButton);
    private void OpenContext(object sender,ContextMenuEventArgs e){e.Handled=true;ShowMenu(false,ItemsList);}
    private void Help(object sender,RoutedEventArgs e)
    {
        bool Stop()=>Cancelled()||Expired;
        try{ActionMessageBoxWindow.Prompt(new("custom","MD:"+_request.Help,Strings.Get("Btn_Help"),"",ActionMessageBox.StandardButtons("OK"),"OK",false,""),Stop,this,manageForeground:_place);}
        catch(OperationCanceledException) when(Stop()){}catch(Exception error){ErrorText.Text=error.Message;}
    }
    private void Place(bool force=false)
    {
        if(!_place||_placed&&!force)return;bool preserveCurrent=force&&_placed;_placed=true;
        bool previousPosition=_previous!=null&&ActionSelect.KeepsPosition(_request.KeepPosition);
        var point=_keyPosition??(previousPosition?new System.Drawing.Point(_previous!.X,_previous.Y):_cursor);
        nint handle=new WindowInteropHelper(this).Handle;
        var work=preserveCurrent?System.Windows.Forms.Screen.FromHandle(handle).WorkingArea:System.Windows.Forms.Screen.FromPoint(point).WorkingArea;
        NativeRect current=default;bool hasCurrent=preserveCurrent&&GetWindowRect(handle,out current);
        var dpi=VisualTreeHelper.GetDpi(this);var layout=ActionSelectLayout.Build(_request,_previous,work,dpi.DpiScaleX,dpi.DpiScaleY,Width,Height,!preserveCurrent);
        MinWidth=layout.MinWidth;MinHeight=layout.MinHeight;MaxWidth=layout.MaxWidth;MaxHeight=layout.MaxHeight;
        Width=layout.Width;Height=layout.Height;UpdateLayout();if(!GetWindowRect(handle,out var rect))return;
        int width=rect.Right-rect.Left,height=rect.Bottom-rect.Top;
        var destination=hasCurrent?ActionSelectLayout.Clamp(new(current.Left,current.Top),work,width,height)
            :_keyPosition is {} keyed?ActionSelectLayout.Clamp(keyed,work,width,height)
            :previousPosition?ActionSelectLayout.Clamp(new(_previous!.X,_previous.Y),work,width,height)
            :layout.ManualPosition is {} manual?ActionSelectLayout.Clamp(manual,work,width,height)
            :ActionWaitWindowView.Position(work,width,height,_request.Location,_cursor);
        MoveWindow(handle,destination.X,destination.Y,rect.Right-rect.Left,rect.Bottom-rect.Top,true);
    }
    internal static ActionSelectReply Read(ActionSelectRequest request,Func<bool> cancelled,Dispatcher dispatcher,Window? owner=null,bool manageForeground=true)
    {
        if(cancelled())throw new OperationCanceledException();
        if(manageForeground&&Win32.InTestHost)throw new InvalidOperationException("Selection tests require an explicit nonactivating presenter.");
        if(dispatcher.CheckAccess())return Prompt(request,cancelled,owner,manageForeground);
        var completion=new TaskCompletionSource<ActionSelectReply>(TaskCreationOptions.RunContinuationsAsynchronously);
        System.Drawing.Point? origin=null;
        void Queue(DispatcherPriority priority)
        {
            var operation=dispatcher.BeginInvoke(priority,(Action)Open);
            operation.Aborted+=(_,_)=>completion.TrySetCanceled();
            if(operation.Status==DispatcherOperationStatus.Aborted)completion.TrySetCanceled();
        }
        void Open()
        {
            if(completion.Task.IsCompleted)return;
            try
            {
                if(cancelled())throw new OperationCanceledException();
                if(ReplaceKeyedWindow(request.WindowKey,cancelled,dispatcher) is {} position)
                {
                    origin=position;
                    // Unwind the closed modal frame before opening its replacement; preserve queued admission order.
                    Queue(DispatcherPriority.Send);return;
                }
                completion.TrySetResult(PromptCore(request,cancelled,owner,manageForeground,origin));
            }
            catch(Exception error){completion.TrySetException(error);}
        }
        Queue(DispatcherPriority.Normal);
        return completion.Task.GetAwaiter().GetResult();
    }
    public static ActionSelectReply Prompt(ActionSelectRequest request,Func<bool> cancelled,Window? owner=null,bool manageForeground=true)
        =>PromptCore(request,cancelled,owner,manageForeground,null);
    private static ActionSelectReply PromptCore(ActionSelectRequest request,Func<bool> cancelled,Window? owner,bool manageForeground,System.Drawing.Point? origin)
    {
        if(cancelled())throw new OperationCanceledException();if(manageForeground&&Win32.InTestHost)throw new InvalidOperationException("Selection tests require an explicit nonactivating presenter.");
        using var focus=manageForeground&&!request.NoKeyboard&&request.RestoreForeground?ActionDialogFocus.Capture():null;
        var window=new ActionSelectWindow(request,cancelled,manageForeground);
        if(cancelled()){window.Close();throw new OperationCanceledException();}
        try{window.PrepareKeyedReplacement();window._keyPosition??=origin;if(cancelled())throw new OperationCanceledException();}
        catch{window.Close();throw;}
        owner??=System.Windows.Application.Current?.Windows.Cast<Window>().LastOrDefault(w=>w!=window&&w.IsActive&&w.IsEnabled&&w.WindowState!=WindowState.Minimized);
        if(owner?.IsVisible==true){window.Owner=owner;window.ShowInTaskbar=false;window.ShowActivated=owner.ShowActivated&&!request.NoKeyboard;}
        if(manageForeground&&!request.NoKeyboard)DialogForeground.Arm(window,cancelled);
        if(!manageForeground){window.Left=-10000;window.Top=-10000;window.ShowActivated=false;}if(request.NoKeyboard)window.ShowActivated=false;
        if(manageForeground){var p=window._keyPosition??(window._previous!=null&&ActionSelect.KeepsPosition(request.KeepPosition)?new System.Drawing.Point(window._previous.X,window._previous.Y):window._cursor);
            var work=System.Windows.Forms.Screen.FromPoint(p).WorkingArea;
            double width=window.Width,height=window.Height;
            MoveWindow(new WindowInteropHelper(window).EnsureHandle(),work.Left+12,work.Top+12,560,420,false);
            // Seeding the monitor uses physical pixels; keep the requested size in window DIPs.
            window.Width=width;window.Height=height;}
        bool restore=false;window.Closing+=(_,_)=>restore=manageForeground&&Win32.GetForegroundWindow()==new WindowInteropHelper(window).Handle;
        try{window.ShowDialog();if(cancelled())throw new OperationCanceledException();return window.Reply;}
        finally{if(restore)focus?.Restore(new WindowInteropHelper(window).Handle,owner==null?0:new WindowInteropHelper(owner).Handle);}
    }
}
