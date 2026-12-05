using System.Linq;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using Clockwork.Core;
using Clockwork.I18n;
// UseWindowsForms 把 WinForms 也加进了隐式全局 using，这些名字两边都有。
// 本项目以 WPF 为主（见 GlobalUsings.cs 的同款做法），在本文件里就近指明。
using Brush = System.Windows.Media.Brush;
using Brushes = System.Windows.Media.Brushes;
using Button = System.Windows.Controls.Button;
using DataObject = System.Windows.DataObject;
using DragDropEffects = System.Windows.DragDropEffects;
using DragEventArgs = System.Windows.DragEventArgs;
using MouseEventArgs = System.Windows.Input.MouseEventArgs;
using Point = System.Windows.Point;
using Cursors = System.Windows.Input.Cursors;
using FontFamily = System.Windows.Media.FontFamily;
using KeyEventArgs = System.Windows.Input.KeyEventArgs;
using Panel = System.Windows.Controls.Panel;
using Size = System.Windows.Size;

namespace Clockwork.Views;

/// <summary>面板上的一格：图标 + 标签 + 一个动作。禁用的格子仍然画出来（压暗），因为「这个组存在但被停用了」
/// 和「这个组不见了」是两件事，后者会让人以为面板漏了东西。
/// <paramref name="Icon"/> 说明这一格画什么：一个 MDL2 字形，或一个要取图标的文件路径（见 Core.PanelIcon）。</summary>
/// <param name="OnEdit">右键「编辑」。为 null 表示这一格不可编辑（夹板上那排自带操作就是）。</param>
/// <param name="OnDelete">右键「删除」。同上。</param>
/// <param name="Tip">悬停时说全的那句（「关闭窗口 Slack」）。为空则用 <paramref name="Label"/>——
/// 格子上的标题是给眼睛扫的，短；ToolTip 是给「这到底是哪个」兜底的，可以长。</param>
/// <param name="Search">搜索语料。为空就搜 <paramref name="Tip"/>。ToolTip 会把长路径截断，
/// 搜索却要搜得到路径尾巴，所以这一份必须是不截断的全文。</param>
public sealed record PanelTile(string Label, PanelIconSpec Icon, Action Run, bool Enabled = true,
                               Action? OnEdit = null, Action? OnDelete = null, string? Tip = null,
                               string? Search = null, bool FillsEmptyPanel = false, Action? OnSchedule = null, Action? OnRunNow = null)
{
    public IReadOnlyList<ActionMenuItem> ActionMenuItems { get; init; } = [];
    public Action<string, bool>? OnActionMenuRun { get; init; }
    public Action? OnDebugRun { get; init; }
    public Action? OnData { get; init; }
    internal (string GroupId, string LocationId)? Placement { get; init; }
    internal int? Slot { get; init; }
    internal ActionButtonState? ButtonState { get; init; }
    internal Func<IReadOnlyList<ActionMenuItem>>? ReadActionMenuItems { get; init; }
    /// <summary>便捷构造：直接给一个字形字符。托盘那几个自带操作用它。</summary>
    public PanelTile(string label, string glyph, Action run, bool enabled = true, bool fillsEmptyPanel = false)
        : this(label, new PanelIconSpec(PanelIconKind.Glyph, glyph, glyph), run, enabled,
               FillsEmptyPanel: fillsEmptyPanel) { }
}

/// <summary>一个动作分组及其磁贴。范围身份独立于显示名称。</summary>
public sealed record PanelTilePage(string Title, IReadOnlyList<PanelTile> Tiles, Action? OnAdd = null,
                                   string Tab = "", bool IsGlobal = false, string? ScopeId = null, string? ScopeDetail = null)
{
    internal string? GroupId { get; init; }
}

/// <summary>面板上能被回车触发的那一类按钮：格子、夹板上那排自带开关、表圈右端那几颗。</summary>
///
/// **为什么不能指望 WPF 自己处理**：回车只会激活 IsDefault="True" 的那颗按钮，
/// 而一块面板上有几十颗按钮，不可能有一颗是「默认按钮」。于是在 WPF 的默认行为里，
/// 焦点落在某一格上时按回车**什么也不会发生**（空格才有效）——
/// 「方向键挑中一颗、回车跑它」这条流程就此落空：挑中的那颗高亮着，回车没反应，
/// 而面板的其余部分照常工作，看上去像「这一格坏了」。
///
/// 每颗面板按钮把自己的动作挂在 Tag 上，窗口级回车据此找到它（见 <see cref="QuickPanelWindow.EnterTarget"/>）。
internal sealed class PanelAction
{
    public PanelAction(Action run, bool enabled = true, object? identity = null)
    {
        Run = run; Enabled = enabled; Identity = identity;
    }

    /// <summary>按下这一颗要做的事（与鼠标点下去走的是同一个动作）。</summary>
    public Action Run { get; }

    /// <summary>这一颗是不是停用的。停用的格子点不动，回车也不该跑它。</summary>
    public bool Enabled { get; }

    /// <summary>这一格的身份（分类名 / 页序号）——两条导航栏画选中态时要用。</summary>
    // 身份与动作住在一起，是因为 Tag 只有一格：两条栏原来拿 Tag 放身份，
    // 那样就没地方放动作了，于是这两颗按钮成了面板上唯二按回车没反应的。
    public object? Identity { get; }
}

/// <summary>Appearance settings shared by the quick panel and its layout editor.</summary>
public sealed record PanelLook(int Columns = 4, string TileSize = "normal", bool IconOnly = false, bool ShowOps = true,
                               int TopRows = 3, int BottomRows = 4, bool LeftTabs = true, bool TopTabs = true)
{
    internal static PanelLook FromSettings(AppSettings settings)
        => new(settings.PanelColumns, settings.PanelTileSize, settings.PanelIconOnly, settings.PanelShowOps,
            settings.PanelTopRows, settings.PanelBottomRows, settings.PanelLeftTabs, settings.PanelTopTabs);
}

// 快捷面板：热键或中键长按在光标处呼出的瓦片网格，点一下就跑，跑完自己关。
// 视觉定位与各处取舍写在 XAML 的注释里（机芯夹板 / 凹槽 / 刻度索引），这里只讲行为。
//
// 摆位为什么要自己算：本程序声明了 PerMonitorV2（见 app.manifest），不存在「整个桌面一个缩放」这回事。
// Left/Top 是 DIP，而光标位置是物理像素，两者之间的换算系数取决于光标落在哪块屏——
// 笔记本 200% 配外接 100% 时按主屏系数换算会把面板扔到另一块屏上去。
// 所以全程用物理像素算，最后一步 SetWindowPos 直接落物理坐标，中间不经过任何 DIP 往返。
public partial class QuickPanelWindow : Window
{
    [StructLayout(LayoutKind.Sequential)] private struct POINT { public int X, Y; }
    [StructLayout(LayoutKind.Sequential)] private struct RECT { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)]
    private struct MONITORINFO { public int cbSize; public RECT rcMonitor; public RECT rcWork; public uint dwFlags; }

    [DllImport("user32.dll")] private static extern bool GetCursorPos(out POINT p);
    [DllImport("user32.dll")] private static extern nint MonitorFromPoint(POINT p, uint flags);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern bool GetMonitorInfo(nint mon, ref MONITORINFO mi);
    [DllImport("user32.dll")] private static extern bool SetWindowPos(nint h, nint after, int x, int y, int cx, int cy, uint flags);
    [DllImport("shcore.dll")] private static extern int GetDpiForMonitor(nint mon, int type, out uint x, out uint y);

    private const uint MONITOR_DEFAULTTONEAREST = 2;
    private const int MDT_EFFECTIVE_DPI = 0;
    private const uint SWP_NOSIZE = 0x0001, SWP_NOACTIVATE = 0x0010, SWP_NOZORDER = 0x0004;
    // 工作区上下各留一点，面板不要顶满屏幕高——顶满时滚动条紧贴任务栏，看着像被裁了。
    // 留多少就是窗口自己那些高度（表圈、开关带、内边距），与 Core.PanelMetrics 共用同一个数：
    // 管理器那边要按同一份算式告诉用户「这块屏放得下几行」（见 PanelMetrics.ScreenRows）。
    private const double WorkAreaMargin = PanelMetrics.WindowChrome;

    private static readonly FontFamily IconFont = new("Segoe MDL2 Assets");

    private readonly PanelTilePage[] _pages;
    private readonly string? _emptyGlobalGroupId;
    private IReadOnlyList<PanelTile> _globalTiles;
    private const string TileDragFormat = "Clockwork.QuickPanel.Tile";
    private (Button Button, Point Origin)? _tilePress;
    private Button? _draggingTile;
    private PanelSlotGrid? _dropGrid;
    private readonly List<(string? GroupId, int Start)> _globalRanges = [];
    internal Func<ActionPanelMove, bool>? SaveTileOrder { get; init; }
    internal Func<IReadOnlyList<PanelTilePage>>? ReloadTilePages { get; init; }
    private readonly bool _hasContextPages;
    private readonly PanelLook _look;
    private readonly PanelTileMetrics _metrics;
    private int _page;
    private bool _closing;
    private bool _menuOpen;   // 右键菜单挂着：此刻的失焦是菜单造成的，不是用户点了别处
    private ContextMenu? _heldMenu;
    private bool _everActivated;   // Show 后到底真激活过没有：被前台锁拒掉时的即刻 Deactivated 不能关窗
    private int _watchTick;        // 看门狗已走过的拍数（补抢额度）：提成字段是为了 Revive 能把它清零重满
    private int _outsideTicks;     // 观察拍（没有任何一拍见过真前台的那类面板）里光标已连续离开面板矩形的拍数（回来即清零，判据见 PanelFocus.ZombieShouldDismiss）
    private bool _searching;  // 搜索态：凹坑里铺的是搜索结果，不是某一页
    private bool _hasSearch;  // Empty panels have nothing to search.
    private List<PanelTile> _hits = new();   // 当前搜索结果，按名次排好。
    // 「往这一页加一格」：动作随当前页变（每页加的是它自己），按钮是**一颗**——
    // 它挂在表圈右端，位置恒定，不随这一页放了多少东西而挪窝。
    private Action? _addAction;
    private Button? _addButton;
    // 格子区的可见高度上限。XAML 里那个 430 是「量不到屏幕时」的保守兜底，
    // 探测到工作区就换掉（见 PlaceAtCursor）；真正生效的是它与行数上限里小的那个。
    private double _workCap = 240;
    private DispatcherTimer? _focusWatch;
    private Native.ForegroundWatch? _fgWatch;   // 前台易主事件（快路）；250ms 轮询仍在，见 StartFocusWatch

    /// <summary>Show 之后到底真激活过没有。PanelCoordinator.TogglePanel 靠它分辨僵尸与正常面板（见 PanelFocus.DecideToggle）。</summary>
    public bool EverActivated => _everActivated;

    /// <param name="pages">用户自己的那些页：动作组、以及展开成单格的动作。</param>
    /// <param name="ops">夹板上那排自带操作：重跑清单 / 停止 / 勿扰 / 打开窗口。</param>
    /// <param name="look">外观设置。</param>
    /// <param name="chromeOps">Management shortcuts in the footer, shown independently of the built-in controls.</param>
    public QuickPanelWindow(IReadOnlyList<PanelTilePage> pages, IReadOnlyList<PanelTile>? ops = null,
                            PanelLook? look = null, IReadOnlyList<PanelTile>? chromeOps = null)
    {
        InitializeComponent();
        Native.DarkWindow.Apply(this);   // 深色标题栏用不上（无边框），要的是它消白闪的那半边
        // 这里不设 FlowDirection：RTL 由 App.ApplyUiCulture 在建任何窗口之前覆盖 Window 的默认元数据
        // 统一处理，逐窗口再设一遍只会多出一处将来会和它分歧的地方。

        _look = look ?? new PanelLook();
        _metrics = PanelMetrics.For(_look.TileSize, _look.IconOnly);
        // 一页都没有（全新安装、或把组全从面板上摘了）：留一页说明，别让凹槽缩成一条缝看着像坏了。
        _globalTiles = pages.Where(page => page.IsGlobal).SelectMany(page => page.Tiles).ToArray();
        _emptyGlobalGroupId = pages.FirstOrDefault(page => page.IsGlobal)?.GroupId;
        _pages = pages.Where(page => !page.IsGlobal).ToArray();
        _hasContextPages = _pages.Length > 0;
        if (!_hasContextPages) _pages = [new("", [], pages.FirstOrDefault(page => page.IsGlobal)?.OnAdd)];

        Tiles.Columns = GlobalTiles.Columns = PanelMetrics.ClampColumns(_look.Columns);
        Tiles.CellWidth = GlobalTiles.CellWidth = _metrics.Width + PanelMetrics.TileGap * 2;
        Tiles.CellHeight = GlobalTiles.CellHeight = PanelMetrics.RowHeight(_look.TileSize, _look.IconOnly);
        Tiles.Width = GlobalTiles.Width = Tiles.Columns * Tiles.CellWidth;
        EmptyBlock.MaxWidth = Tiles.Width;
        CategoryScroll.MaxWidth = Scroll.MaxWidth = Tiles.Width + SystemParameters.VerticalScrollBarWidth;
        GroupBar.MaxWidth = Scroll.MaxWidth + PanelBody.Margin.Left + PanelBody.Margin.Right;
        GlobalScroll.MaxWidth = Scroll.MaxWidth;
        RenderGlobal();
        GlobalBand.Visibility = Show(_globalTiles.Count > 0);
        if (_look.ShowOps)
            foreach (var tile in ops ?? []) Ops.Children.Add(MakeRailButton(tile));

        BuildCategoryBar();
        BuildChrome(chromeOps);
        ShowPage(0, animate: false);

        SourceInitialized += (_, _) => PlaceAtCursor();
        // 尺寸落定后重摆一次：SizeToContent 的最终高度到那时才定下来，
        // 而 SourceInitialized 时量到的比最终矮（差的是表圈、分类栏与底部那排自带操作）——
        // 照那个矮尺寸夹进工作区，面板随后长高，底边就掉到屏幕外去了。详见 PlaceAt 的说明。
        SizeChanged += (_, _) => PlaceAt((int)Math.Ceiling(ActualWidth * _anchorScale),
                                         (int)Math.Ceiling(ActualHeight * _anchorScale));
        Activated += (_, _) => _everActivated = true;
        // 焦点离开就关：点了别处、Alt+Tab 走了，面板都该消失——一个浮在所有窗口最上面、
        // 又不在任务栏里的东西，留着就是块甩不掉的牛皮癣。
        //
        // 但**从未激活过的那记 Deactivated 不能关**：Show 那一下的激活若被前台锁拒绝
        //（中键长按这条路没有「刚响应用户输入」的豁免，开机首次最容易踩），WPF 立刻给一记
        // Deactivated，照关就是「面板闪一下就没了 / 完全没出现」。看门狗同一条规矩：
        // 从没拿到过前台的面板自己不关（见 StartFocusWatch）。
        Deactivated += (_, _) => { if (!AnyMenuOpen && _everActivated) Dismiss(); };
    }

    // 此刻有没有菜单开着：右键菜单，或面板上开着的外部菜单。
    //
    // **判据用菜单自己的 IsOpen，不用另记一个布尔**：布尔在「菜单没能开起来」时会永远留在
    // true 上，面板从此再也不自动关；而 IsOpen 从设上去那一刻起就是真的。
    private bool AnyMenuOpen => _menuOpen || _heldMenu?.IsOpen == true;

    // Popup menus can temporarily take focus from the panel while an item is being chosen.
    internal void HoldMenu(ContextMenu menu)
    {
        _heldMenu = menu;
        menu.Closed += (_, _) => { if (ReferenceEquals(_heldMenu, menu)) _heldMenu = null; };
    }

    // ── 翻页 ──

    private bool MultiPage => _pages.Length > 1;

    // IReadOnlyList 没有 IndexOf，而页在这一份清单里是唯一的对象，按引用找就够。
    private int IndexOfPage(PanelTilePage p)
    {
        for (int i = 0; i < _pages.Length; i++) if (ReferenceEquals(_pages[i], p)) return i;
        return 0;
    }

    private static string CatOf(PanelTilePage page)
        => page.ScopeId is { } id ? "scope:" + id : "tab:" + PanelLayout.Category(page.Tab);

    private string CurrentCategory => CatOf(_pages[_page]);

    private IEnumerable<int> GroupChoices()
    {
        string category = CurrentCategory;
        for (int i = 0; i < _pages.Length; i++)
            if (!_look.TopTabs || PanelLayout.SameCategory(CatOf(_pages[i]), category)) yield return i;
    }

    // 顶栏：一格一个分类，点了跳到这一类的第一页。
    private void BuildCategoryBar()
    {
        TopTabBar.Children.Clear();
        var scopes = _pages.DistinctBy(CatOf, StringComparer.OrdinalIgnoreCase).ToArray();
        if (scopes.Length < 2) return;
        foreach (var firstPage in scopes)
        {
            string c = CatOf(firstPage);
            string label = string.IsNullOrWhiteSpace(firstPage.Tab) ? Strings.Get("Panel_Uncategorized") : firstPage.Tab.Trim();
            var text = RailLabel(label, 150);
            void JumpToCategory()
            {
                // Selecting the current scope should preserve its selected group.
                if (!PanelLayout.SameCategory(c, CurrentCategory)) ShowPage(IndexOfPage(firstPage));
            }
            var b = new Button
            {
                Style = (Style)FindResource("PanelTopTab"),
                Content = text,
                Tag = new PanelAction(JumpToCategory, identity: c),
                ToolTip = firstPage.ScopeDetail ?? label,
            };
            BindForeground(b, [text]);
            b.Click += (_, _) => JumpToCategory();
            System.Windows.Automation.AutomationProperties.SetName(b, label);
            TopTabBar.Children.Add(b);
        }
    }

    internal ContextMenu BuildGroupMenu()
    {
        var menu = new ContextMenu
        {
            Style = (Style)FindResource("PanelMenuStyle"),
            FlowDirection = FlowDirection,
            MaxHeight = Math.Min(320, MaxHeight),
        };
        foreach (int index in GroupChoices())
        {
            var page = _pages[index];
            var item = new MenuItem
            {
                Header = RailLabel(page.Title, 250),
                ToolTip = page.Title,
                IsCheckable = true,
                IsChecked = index == _page,
            };
            item.Click += (_, _) => { if (index != _page) ShowPage(index); };
            System.Windows.Automation.AutomationProperties.SetName(item, page.Title);
            menu.Items.Add(item);
        }
        return menu;
    }

    private void OpenGroupMenu()
    {
        if (_heldMenu?.IsOpen == true) return;
        var menu = BuildGroupMenu();
        HoldMenu(menu);
        EditorUi.OpenMenuAt(GroupSelector, menu, System.Windows.Controls.Primitives.PlacementMode.Bottom);
    }

    private static TextBlock RailLabel(string label, double maxWidth) => new()
    {
        Text = PanelLayout.SingleLineLabel(label),
        // Custom button content mirrors with the RTL panel. WPF still shapes Arabic runs in a left-to-right text host.
        FlowDirection = System.Windows.FlowDirection.LeftToRight,
        MaxWidth = maxWidth,
        TextTrimming = TextTrimming.CharacterEllipsis,
        VerticalAlignment = VerticalAlignment.Center,
    };

    private static Visibility Show(bool on) => on ? Visibility.Visible : Visibility.Collapsed;

    private void PaintScopeTabs()
    {
        string category = CurrentCategory;
        foreach (var child in TopTabBar.Children)
            if (child is Button b && b.Tag is PanelAction { Identity: string c })
            {
                bool on = PanelLayout.SameCategory(c, category);
                b.BorderBrush = on ? (Brush)FindResource("BrushPanelFocus") : Brushes.Transparent;
                b.Foreground = (Brush)FindResource(on ? "BrushPanelText" : "BrushPanelMuted");
                if (on && b.IsVisible) b.BringIntoView();
            }
    }

    private Action? _manage;
    private string _manageLabel = "";

    private void BuildChrome(IReadOnlyList<PanelTile>? chromeOps)
    {
        EmptyAction.Click += (_, _) => EnterTarget(EmptyAction)?.Run();
        CloseButton.Tag = new PanelAction(Dismiss);
        GroupSelector.Tag = new PanelAction(OpenGroupMenu);
        GroupSelector.Click += (_, _) => OpenGroupMenu();
        BindForeground(GroupSelector, [GroupSelectorLabel]);

        _hasSearch = _globalTiles.Count > 0 || _pages.Any(page => page.Tiles.Count > 0);
        SearchField.Visibility = Show(_hasSearch);
        SearchField.ToolTip = $"{Strings.Get("Panel_Search")} (/, Ctrl+F)";
        EmptyTitle.Visibility = Show(!_hasSearch);

        if (MultiPage)
        {
            GroupNavigation.Children.Add(MakeWaistButton("\uE70E", Strings.Get("Flow_OpPrevious"), () => ShowPage(_page - 1)));
            GroupNavigation.Children.Add(MakeWaistButton("\uE70D", Strings.Get("Flow_OpNext"), () => ShowPage(_page + 1)));
        }
        _addButton = MakeWaistButton("\uE710", Strings.Get("Panel_AddTile"), () => _addAction?.Invoke());
        PanelTools.Children.Add(_addButton);
        foreach (var op in chromeOps ?? [])
        {
            PanelTools.Children.Add(MakeWaistButton(op.Icon.Fallback, op.Label, () => { Dismiss(); op.Run(); }, op.Enabled));
            if (op.FillsEmptyPanel && _manage == null)
            {
                _manage = () => { Dismiss(); op.Run(); };
                _manageLabel = op.Label;
            }
        }
    }

    private void ClosePanel(object sender, RoutedEventArgs e) => Dismiss();

    private void UpdateTools()
    {
        bool hasEmptyAction = PanelBody.Visibility == Visibility.Visible && EmptyAction.Visibility == Visibility.Visible;
        if (_addButton != null) _addButton.Visibility = Show(!_searching && _addAction != null && !hasEmptyAction);
        OpsPlate.Visibility = Show(Ops.Children.Count != 0 || PanelTools.Children.OfType<Button>().Any(button => button.Visibility == Visibility.Visible));
    }

    private Button MakeWaistButton(string glyph, string tip, Action run, bool enabled = true)
    {
        var g = new TextBlock { Text = glyph, FontFamily = IconFont, FontSize = 12.5, VerticalAlignment = VerticalAlignment.Center };
        var b = new Button
        {
            Style = (Style)FindResource("QuickPanelRailButton"),
            Content = g,
            ToolTip = tip,
            IsEnabled = enabled,
        };
        // 没有文字的按钮必须显式给可访问名：内容只剩一个私用区码位，读屏软件念出来是乱码。
        System.Windows.Automation.AutomationProperties.SetName(b, tip);
        BindForeground(b, new[] { g });
        // 与格子同一件事：这一颗也要能被回车触发（见 PanelAction 的说明）。
        b.Tag = new PanelAction(run, enabled);
        b.Click += (_, _) => run();
        return b;
    }

    internal void StartSearch(string seed = "")
    {
        if (!_hasSearch) return;
        EnterSearchMode();
        if (SearchBox.Text == seed) ApplyFilter(seed);
        else SearchBox.Text = seed;
        SearchBox.CaretIndex = seed.Length;
        SearchBox.Focus();
    }

    private void FocusSearch()
    {
        if (!_searching) StartSearch();
        else SearchBox.Focus();
        SearchBox.SelectAll();
    }

    private void EnterSearchMode()
    {
        if (_searching) return;
        _searching = true;
        GlobalBand.Visibility = GroupBar.Visibility = TopTabRow.Visibility = Visibility.Collapsed;
        SearchCount.Visibility = Visibility.Visible;
        SearchBox.ToolTip = Strings.Get("Panel_HintBack");
        CloseButton.ToolTip = Strings.Get("Btn_Close");
        UpdateTools();
    }

    private void EndSearch()
    {
        _searching = false;
        SearchBox.Clear();
        SearchCount.Visibility = Visibility.Collapsed;
        SearchBox.ToolTip = null;
        CloseButton.ToolTip = Strings.Get("Panel_Hint");
        GlobalBand.Visibility = Show(_globalTiles.Count > 0);
        ShowPage(_page, animate: false);
        if (Scroll.IsLoaded) Scroll.ScrollToTop();
        FocusFirstTile();
    }

    private void Search_Changed(object sender, TextChangedEventArgs e)
    {
        if (!_hasSearch || !_searching && SearchBox.Text.Length == 0) return;
        EnterSearchMode();
        ApplyFilter(SearchBox.Text);
    }

    private void ApplyFilter(string query)
    {
        var q = (query ?? "").Trim();
        // 匹配与排序在 Core.ActionSearch（可测）：空格分词、拼音首字母、按命中得有多直接排序。
        // 这里只负责把结果铺出来。搜索走不截断的全文（Search），悬停那句截断过的 Tip 兜底。
        _hits = ActionSearch.Rank(_globalTiles.Concat(_pages.SelectMany(p => p.Tiles)), q, t => t.Label, t => t.Search ?? t.Tip);

        // 铺出来的结果有上限。**这不是为了好看，是量出来的**：搜索时每敲一个键都会把结果整批重造，
        // 实测 50 格 23ms、200 格 30ms，到 500 格就是 531ms——打两个字卡一秒，搜索框直接不能用了。
        // 上限按面板自己的「一屏装得下几格」算（两屏的量），所以它跟着用户的列数/行数设置走，
        // 不是拍脑袋的一个数。而且这个数远超一屏：没有人会滚到第五十个搜索结果，
        // 那时该做的是多打一个字。
        int cap = PanelMetrics.VisibleCapacity(_look.TopRows, _look.BottomRows, _look.Columns) * 2;
        bool cut = _hits.Count > cap;
        var show = cut ? _hits.Take(cap).ToList() : _hits;

        // 读数：没截断时就一个命中数；截断了才显示「显示数 / 命中数」——
        // 分数只在它有话要说的时候出现，平时一个数就够。截断绝不能不吭声。
        SearchCount.Text = cut
            ? $"{show.Count}/{_hits.Count}"
            : _hits.Count.ToString(System.Globalization.CultureInfo.InvariantCulture);
        SearchCount.ToolTip = cut ? Strings.Lf("Panel_SearchMore", show.Count, _hits.Count) : null;

        Tiles.Children.Clear();
        FillBand(Tiles, show, compact: true);
        PanelBody.Visibility = Visibility.Visible;
        if (Scroll.IsLoaded) Scroll.ScrollToTop();
        EmptyBlock.Visibility = _hits.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        MarkTopHit();

        if (_hits.Count == 0)
        {
            EmptyNote.Text = Strings.Get("Panel_SearchNone");
            EmptyAction.Visibility = Visibility.Collapsed;   // 搜不到不是「还没建东西」，别在这儿劝人去建
        }
        ApplyContentCap();
    }

    // 给排第一的那一格贴一条强调色指针：**回车跑的就是它**。
    //
    // 这是这一版最要紧的一处。上一版打完字按回车，会跑掉一个屏幕上没有任何标记的东西——
    // 一个会执行动作的界面，不能让人不知道自己即将执行什么。
    // 用强调色、贴在左缘，与页刻度、场景标签同一种「强调色 = 当前」的语汇；
    // 而强调色在这一屏上只出现这一处，正是「只在关键处发亮」。
    private void MarkTopHit()
    {
        if (FirstEnabled(Tiles) is not { Content: UIElement inner } first) return;
        first.Content = null;   // 必须先脱离，同一个元素不能挂在两个父级下

        var mark = new Border
        {
            Width = 3,
            CornerRadius = new CornerRadius(1.5),
            Background = (Brush)FindResource("BrushPanelFocus"),
            Margin = new Thickness(0, 7, 0, 7),
            VerticalAlignment = VerticalAlignment.Stretch,
        };
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.Children.Add(mark);
        Grid.SetColumn(inner, 1);
        grid.Children.Add(inner);
        first.Content = grid;
        if (Scroll.IsLoaded)
            Dispatcher.InvokeAsync(() => { if (first.IsVisible) first.BringIntoView(); }, DispatcherPriority.Loaded);
    }

    private void ShowPage(int index, bool animate = true)
    {
        if (_pages.Length == 0) return;
        // 环绕而不是夹住：滚到最后一页再滚一下回到第一页。面板的页数很少（页=组），
        // 环绕让「一路滚过去看看有什么」不会在两端卡住。
        int n = _pages.Length;
        int prev = _page;
        _page = ((index % n) + n) % n;
        var page = _pages[_page];

        // 换页就把滚动位置退回顶部：新的一页该从它的第一行看起。
        // 不退的话，上一页滚到一半留下的偏移会跟着过来——翻页时内容忽然少了半屏，
        // 读起来像「这一页少了点什么」。
        // IsLoaded 是必须的：模板还没贴上时 ScrollViewer 还没有 ScrollInfo，
        // 那会儿调 ScrollToTop 会空引用（构造函数里换页走的就是这条）。
        if (prev != _page && Scroll.IsLoaded) Scroll.ScrollToTop();

        RenderPage(page.Tiles, page.OnAdd);

        bool showScopeTabs = _look.TopTabs && TopTabBar.Children.Count > 1;
        TopTabRow.Visibility = Show(showScopeTabs);
        PaintScopeTabs();
        PageTitle.Text = GroupSelectorLabel.Text = PanelLayout.SingleLineLabel(page.Title);
        PageTitle.ToolTip = GroupSelector.ToolTip = page.Title;
        System.Windows.Automation.AutomationProperties.SetName(GroupSelector, page.Title);
        int[] choices = _look.LeftTabs ? GroupChoices().ToArray() : [];
        bool showSelector = choices.Length > 1;
        bool showPageTitle = !showSelector && !string.IsNullOrWhiteSpace(page.Title)
            && (!showScopeTabs || !PanelLayout.SameCategory(page.Title, page.Tab));
        bool showArrows = MultiPage && !showSelector && (!showScopeTabs || !_look.LeftTabs);
        GroupSelector.Visibility = Show(showSelector);
        PageTitle.Visibility = Show(showPageTitle);
        Grid.SetColumnSpan(PageTitle, showArrows ? 2 : 3);
        GroupNavigation.Visibility = Show(showArrows);
        GroupBar.Visibility = showSelector || showArrows || showPageTitle ? Visibility.Visible
            : MultiPage ? Visibility.Hidden : Visibility.Collapsed;
        PaintGroupPosition(choices);
        ApplyContentCap();

        if (animate) SlideIn();
    }

    private void PaintGroupPosition(int[] choices)
    {
        const int maxDots = 7;
        GroupDots.Children.Clear();
        GroupDots.Visibility = Show(choices.Length is > 1 and <= maxDots);
        GroupPosition.Visibility = Show(choices.Length > maxDots);
        if (choices.Length > maxDots) GroupPosition.Text = $"{Array.IndexOf(choices, _page) + 1} / {choices.Length}";
        if (GroupDots.Visibility != Visibility.Visible) return;

        foreach (int index in choices)
        {
            bool current = index == _page;
            GroupDots.Children.Add(new System.Windows.Shapes.Ellipse
            {
                Width = current ? 5 : 3,
                Height = current ? 5 : 3,
                Margin = new Thickness(2, 0, 2, 0),
                Fill = (Brush)FindResource("BrushPanelMuted"),
                Opacity = current ? 1 : 0.4,
                VerticalAlignment = VerticalAlignment.Center,
            });
        }
    }

    private void RenderPage(IReadOnlyList<PanelTile> tiles, Action? onAdd)
    {
        Tiles.Children.Clear();
        FillBand(Tiles, tiles);
        PanelBody.Visibility = Show(_hasContextPages || _globalTiles.Count == 0);
        _addAction = onAdd;
        EmptyBlock.Visibility = Show(tiles.Count == 0 && _draggingTile == null);
        EmptyNote.Text = Strings.Get(_hasContextPages ? "Panel_GroupEmpty" : "Panel_Empty");
        Action? emptyAction = onAdd ?? _manage;
        EmptyAction.Visibility = Show(tiles.Count == 0 && emptyAction != null);
        EmptyAction.Content = onAdd != null ? Strings.Get("Panel_AddTile") : _manageLabel;
        EmptyAction.Tag = emptyAction == null ? null : new PanelAction(emptyAction);
        UpdateTools();
    }

    private static int TileExtent(IReadOnlyList<PanelTile> tiles)
        => tiles.Select((tile, index) => tile.Slot ?? index).DefaultIfEmpty(-1).Max() + 1;

    private void RenderGlobal()
    {
        GlobalTiles.Children.Clear();
        _globalRanges.Clear();
        int start = 0;
        foreach (var group in _globalTiles.GroupBy(tile => tile.Placement?.GroupId))
        {
            var tiles = group.ToArray();
            _globalRanges.Add((group.Key, start));
            FillBand(GlobalTiles, tiles, start);
            start += TileExtent(tiles);
        }
    }

    private void FillBand(PanelSlotGrid band, IReadOnlyList<PanelTile> tiles, int start = 0, bool compact = false)
    {
        for (int i = 0; i < tiles.Count; i++)
        {
            var button = MakeTile(tiles[i]);
            int slot = start + (compact ? i : tiles[i].Slot ?? i);
            PanelSlotGrid.SetSlot(button, slot);
            Grid.SetRow(button, slot / band.Columns);
            Grid.SetColumn(button, slot % band.Columns);
            band.Children.Add(button);
        }
    }

    private Button? TileAt(Point position)
        => VisualTreeHelper.HitTest(this, position)?.VisualHit is { } hit
            ? DataGridReorder.FindParent<Button>(hit) : null;

    private static PanelTile? TileFor(Button? button)
        => (button?.Tag as PanelAction)?.Identity as PanelTile;

    protected override void OnPreviewMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnPreviewMouseLeftButtonDown(e);
        _tilePress = null;
        if (_searching || SaveTileOrder == null) return;
        var position = e.GetPosition(this);
        var button = TileAt(position);
        if (button != null && TileFor(button)?.Placement != null)
            _tilePress = (button, position);
    }

    protected override void OnPreviewMouseMove(MouseEventArgs e)
    {
        base.OnPreviewMouseMove(e);
        if (e.LeftButton != MouseButtonState.Pressed) _tilePress = null;
        if (_tilePress is not { } press || _searching || TileFor(press.Button)?.Placement is not { } placement) return;
        var delta = e.GetPosition(this) - press.Origin;
        if (Math.Abs(delta.X) < SystemParameters.MinimumHorizontalDragDistance
            && Math.Abs(delta.Y) < SystemParameters.MinimumVerticalDragDistance) return;

        _tilePress = null;
        _draggingTile = press.Button;
        e.Handled = true;
        // Cancel the button's pressed state before OLE takes over the left-button release.
        press.Button.ReleaseMouseCapture();
        try
        {
            if (IsCommonPage && _emptyGlobalGroupId != null) GlobalBand.Visibility = Visibility.Visible;
            EmptyBlock.Visibility = Visibility.Collapsed;
            ApplyContentCap();
            UpdateLayout();
            System.Windows.DragDrop.DoDragDrop(press.Button, new DataObject(TileDragFormat, placement.LocationId), DragDropEffects.Move);
        }
        finally
        {
            HighlightDrop(null, null);
            _draggingTile = null;
            GlobalBand.Visibility = Show(_globalTiles.Count > 0);
            EmptyBlock.Visibility = Show(_pages[_page].Tiles.Count == 0);
            ApplyContentCap();
        }
    }

    protected override void OnPreviewMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        _tilePress = null;
        base.OnPreviewMouseLeftButtonUp(e);
    }

    private bool IsCommonPage => _pages[_page] is { ScopeId: "", GroupId: not null };

    private (PanelSlotGrid Grid, int Slot)? DropTarget(DragEventArgs e)
    {
        if (_draggingTile is not { } source || TileFor(source)?.Placement is not { } placement
            || !Equals(e.Data.GetData(TileDragFormat, false), placement.LocationId)
            || InputHitTest(e.GetPosition(this)) is not DependencyObject hit
            || DataGridReorder.FindParent<PanelSlotGrid>(hit) is not { } grid
            || grid.SlotAt(e.GetPosition(grid)) is not int slot || GetTileMove(source, grid, slot) == null)
            return null;
        return (grid, slot);
    }

    private void HighlightDrop(PanelSlotGrid? grid, int? slot)
    {
        if (_dropGrid != grid) _dropGrid?.Highlight(null);
        _dropGrid = grid;
        grid?.Highlight(slot);
    }

    protected override void OnPreviewDragOver(DragEventArgs e)
    {
        var target = DropTarget(e);
        HighlightDrop(target?.Grid, target?.Slot);
        e.Effects = target != null ? DragDropEffects.Move : DragDropEffects.None;
        e.Handled = true;
    }

    protected override void OnPreviewDragLeave(DragEventArgs e)
    {
        HighlightDrop(null, null);
        base.OnPreviewDragLeave(e);
    }

    protected override void OnPreviewDrop(DragEventArgs e)
    {
        var target = DropTarget(e);
        e.Effects = target is { } cell && TryMoveTile(_draggingTile!, cell.Grid, cell.Slot) ? DragDropEffects.Move : DragDropEffects.None;
        e.Handled = true;
    }

    private ActionPanelMove? GetTileMove(Button source, PanelSlotGrid grid, int slot)
    {
        if (_searching || _closing || SaveTileOrder == null || ReloadTilePages == null
            || TileFor(source)?.Placement is not { } placement
            || (source.Parent != Tiles && source.Parent != GlobalTiles) || (grid != Tiles && grid != GlobalTiles)
            || (source.Parent != grid && !IsCommonPage)) return null;

        var target = grid.Children.OfType<Button>().FirstOrDefault(button => PanelSlotGrid.GetSlot(button) == slot);
        if (target == source) return null;
        var (groupId, start) = grid == GlobalTiles
            ? _globalRanges.LastOrDefault(range => range.Start <= slot)
            : (_pages[_page].GroupId, 0);
        groupId ??= grid == GlobalTiles ? _emptyGlobalGroupId : null;
        var targetId = TileFor(target)?.Placement?.LocationId;
        if (groupId == null || slot - start is < 0 or > ActionPanelLayout.MaxSlot
            || (source.Parent == grid && placement.GroupId != groupId)) return null;
        return new(placement.GroupId, placement.LocationId, groupId, targetId, slot - start);
    }

    internal bool TryMoveTile(Button source, PanelSlotGrid grid, int slot)
    {
        if (GetTileMove(source, grid, slot) is not { } move || !SaveTileOrder!(move)) return false;
        HighlightDrop(null, null);
        // Get the committed locations and the scope-dependent tooltip and search text.
        var pages = ReloadTilePages!();
        _globalTiles = pages.Where(page => page.IsGlobal).SelectMany(page => page.Tiles).ToArray();
        RenderGlobal();
        GlobalBand.Visibility = Show(_globalTiles.Count > 0 || (_draggingTile != null && IsCommonPage && _emptyGlobalGroupId != null));
        for (int i = 0; i < _pages.Length; i++)
            _pages[i] = pages.FirstOrDefault(page => !page.IsGlobal && page.GroupId == _pages[i].GroupId)
                ?? _pages[i] with { Tiles = [] };
        RenderPage(_pages[_page].Tiles, _pages[_page].OnAdd);
        ApplyContentCap();
        var moved = grid.Children.OfType<Button>().FirstOrDefault(button => TileFor(button)?.Placement?.LocationId == move.LocationId);
        moved?.Focus();
        moved?.BringIntoView();
        return true;
    }

    private void ApplyContentCap()
    {
        double cap = _workCap;
        bool showGlobal = GlobalBand.Visibility == Visibility.Visible;
        bool showContext = PanelBody.Visibility == Visibility.Visible;
        if (Content is FrameworkElement surface)
        {
            surface.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            double globalViewport = showGlobal ? Math.Max(0, GlobalScroll.DesiredSize.Height - GlobalScroll.Margin.Bottom) : 0;
            double chrome = Math.Max(0, surface.DesiredSize.Height - PanelBody.DesiredSize.Height - globalViewport);
            cap = Math.Min(cap, Math.Max(0, MaxHeight - chrome));
        }
        int columns = Tiles.Columns;
        double rowHeight = PanelMetrics.RowHeight(_look.TileSize, _look.IconOnly);
        int topLimit = Math.Max(1, PanelMetrics.ClampRows(_look.TopRows));
        int totalRows = Math.Max(1, PanelMetrics.ClampRows(_look.TopRows) + PanelMetrics.ClampRows(_look.BottomRows));
        int globalRows = showGlobal ? Math.Min(Math.Min(topLimit, Math.Max(1, totalRows - (showContext ? 1 : 0))),
            (_draggingTile != null ? topLimit : Math.Max(1, PanelSlotGrid.RowsFor(GlobalTiles.Extent, columns)))) : 0;
        // Leave room for the current page and snap to whole rows so global tiles are never sliced mid-row.
        double globalBudget = showContext ? Math.Max(cap / 2, cap - rowHeight) : cap;
        int fitGlobalRows = rowHeight > 0 && globalBudget >= rowHeight
            ? Math.Max(1, (int)Math.Floor(globalBudget / rowHeight)) : 0;
        double globalHeight = showGlobal
            ? (fitGlobalRows > 0 ? Math.Min(globalRows, fitGlobalRows) * rowHeight : Math.Min(globalRows * rowHeight, globalBudget))
            : 0;
        GlobalScroll.MaxHeight = globalHeight;
        GlobalScroll.Height = globalHeight;

        // Size the browsing viewport for all available groups so the footer stays put when switching.
        int tileCount = _searching ? Tiles.Children.Count : _pages.Max(page => TileExtent(page.Tiles));
        bool showEmptyNote = _searching ? tileCount == 0 : _pages.Any(page => page.Tiles.Count == 0);
        int contextLimit = Math.Max(1, totalRows - globalRows);
        int contextRows = _draggingTile != null ? contextLimit : Math.Min(contextLimit, PanelSlotGrid.RowsFor(tileCount, columns));
        double desiredContextHeight = Math.Max(contextRows * rowHeight, showEmptyNote ? 110 : 0);
        double contextHeight = showContext ? Math.Min(cap - globalHeight, desiredContextHeight) : 0;
        Scroll.MaxHeight = contextHeight;
        Scroll.Height = contextHeight;
        GlobalTiles.MinHeight = _draggingTile != null ? globalHeight : 0;
        Tiles.MinHeight = _draggingTile != null ? contextHeight : 0;
    }

    protected override void OnPropertyChanged(DependencyPropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);
        if (e.Property == MaxHeightProperty && _pages != null) ApplyContentCap();
    }

    // 换页时内容横向落位。机构不回弹，所以是线性收尾、没有 ease-out-back 那种弹性——
    // 幅度也压得很小（10px）：这一下是为了说明「内容换了一批」，不是为了表演。
    // 系统关掉动画效果时（辅助功能 / 远程桌面）直接不做，与 WPF 其它控件同一口径。
    private void SlideIn()
    {
        if (!SystemParameters.ClientAreaAnimation) return;
        ((TranslateTransform)FindResource("PageSlide")).BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation
        {
            From = 10,
            To = 0,
            Duration = TimeSpan.FromMilliseconds(110),
        });
    }

    protected override void OnPreviewMouseWheel(MouseWheelEventArgs e)
    {
        if (_heldMenu?.IsOpen == true) { base.OnPreviewMouseWheel(e); return; }
        if (CategoryScroll.IsMouseOver)
        {
            // Keep the selected group while scrolling to an off-screen tab.
            CategoryScroll.ScrollToHorizontalOffset(CategoryScroll.HorizontalOffset - e.Delta / 2.0);
            e.Handled = true;
            return;
        }
        // The wheel advances groups at the page edge. Search keeps its own results.
        if (MultiPage && !_searching && !GlobalScroll.IsMouseOver && AtScrollEdge(e.Delta < 0))
        {
            ShowPage(_page + (e.Delta < 0 ? 1 : -1));
            e.Handled = true;
            return;
        }
        base.OnPreviewMouseWheel(e);
    }

    // 这一轮滚动能不能继续：往下滚时已经在底（或根本没有可滚的），往上滚时已经在顶。
    // 「没有可滚的」也算到边——那种情况下滚轮本来就该交给翻页。
    private bool AtScrollEdge(bool forward)
    {
        double max = Scroll.ScrollableHeight;
        if (max <= 0) return true;
        double off = Scroll.VerticalOffset;
        return forward ? off >= max - 0.5 : off <= 0.5;
    }

    // Esc 关闭；PageUp / PageDown 翻页。
    // 用 Preview 是因为按钮会先吃掉普通的 KeyDown（空格走按钮自己的激活路径），
    // 而 Esc 必须在任何格子拿到它之前生效——它是这个窗口唯一的退出保证。
    // 方向键在**焦点已进格子区后**不接管：那是格子之间移动用的（DirectionalNavigation），
    // 两者抢同一组键的话，走到行尾到底是换行还是翻页就说不清了。焦点还在窗口上时接管
    //（见下面的落格 case）——那时 DirectionalNavigation 根本没上弦，不接管才是「按了没反应」。
    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        if (_heldMenu?.IsOpen == true) { base.OnPreviewKeyDown(e); return; }
        // **焦点在谁身上，看这一下事件自己的来源**，不看 Keyboard.FocusedElement。
        //
        // 后者是「**当前活动窗口**里的焦点元素」：面板被别的程序抢了前台、或者窗口刚
        // 弹出来还没拿到前台时，它答 null 或答着别的窗口的元素——于是一颗明明高亮着的
        // 格子按回车什么也不发生（用户报的正是这个）。键盘事件是**发给焦点元素**的，
        // 所以事件自己的来源就是「拿到键盘焦点的那颗」，不依赖本窗口是不是活动窗口。
        var focused = e.OriginalSource;

        switch (e.Key)
        {
            case Key.F when _hasSearch && Keyboard.Modifiers == ModifierKeys.Control:
                FocusSearch(); e.Handled = true; return;
            // 搜索态下 Esc 先退出搜索：一次按键撤一层，而不是把整个面板一起带走——
            // 打错一个字就得重新呼出面板，是最让人不想再用搜索的一种设计。
            case Key.Escape when _searching: EndSearch(); e.Handled = true; return;

            // 回车 = 跑焦点所在的那一颗。
            //
            // **WPF 的普通按钮不吃回车**：回车只激活 IsDefault="True" 的那颗，
            // 而一块面板上有几十颗按钮，不可能有一颗是「默认按钮」（空格才有效）。
            // 不接这一下，「方向键挑中一颗、回车跑它」这条流程就落空——挑中的那颗高亮着，
            // 回车什么也不发生，而面板的其余部分照常工作，看上去像「这一格坏了」。
            //
            case Key.Enter when EnterTarget(focused) is { } act:
                e.Handled = true;
                if (!act.Enabled) return;   // 停用的格子点不动，回车也不该跑它
                act.Run();
                return;

            // Use the same visible, runnable result that MarkTopHit highlights.
            case Key.Enter when _searching && ReferenceEquals(focused, SearchBox):
                e.Handled = true;
                EnterTarget(FirstEnabled(Tiles))?.Run();
                return;

            // ↓ 从输入框进结果区。进去之后方向键就是格子间移动（DirectionalNavigation），
            // 于是「打字缩小范围 → 方向键挑一个 → 回车」全程不用碰鼠标。
            //
            // **只在焦点还不在格子上时进结果区**：焦点已经在某颗结果上时，再按 ↓ 是
            // 「往下挑一颗」，不是「跳回第一颗」——旧写法每次都跳回第一颗，
            // 于是结果多于一颗时永远挑不到第二个。
            case Key.Down when ReferenceEquals(focused, SearchBox):
                if (_searching) FirstEnabled(Tiles)?.Focus();
                else FocusFirstTile();
                e.Handled = true;
                return;

            // 唤出后焦点在窗口、没在任何格子上（见 Popup 里那句 Focus）：第一下方向键/Tab/回车
            // 是「进格子区」的意图，落焦到第一格并**吃掉这一下**——回车只选不跑，
            // 下一回车（此刻焦点已是 ButtonBase，这条 case 让位）才由上面那条 case 跑那一颗。
            // 没有这段，窗口持焦时方向键无处可去（格子间的 DirectionalNavigation 要求焦点已在容器内）。
            case Key.Down or Key.Up or Key.Left or Key.Right or Key.Tab or Key.Enter
                when !_searching && focused is not System.Windows.Controls.Primitives.ButtonBase && !ReferenceEquals(focused, SearchBox):
                FocusFirstTile();
                e.Handled = true;
                return;

            // 方向键**跨带**的那一步：上带最后一行往下 = 下带第一行（同列）；下带第一行往上 = 上带最后一行。
            //
            // 两条带是两个网格（中间隔着腰那道夹板），WPF 的方向键导航在**一条带**里循环，
            // 跨带这一步得自己接——不然一屏装不下的那些格子，方向键永远够不着（只能滚轮/搜索过去）。
            case Key.Down or Key.Up when !_searching && CrossBandTarget(focused, e.Key) is { } cross:
                cross.Focus();
                e.Handled = true;
                return;

            case Key.Escape: Dismiss(); e.Handled = true; return;
            case Key.PageDown when MultiPage && !_searching: ShowPage(_page + 1); FocusFirstTile(); e.Handled = true; return;
            case Key.PageUp when MultiPage && !_searching: ShowPage(_page - 1); FocusFirstTile(); e.Handled = true; return;
        }
        base.OnPreviewKeyDown(e);
    }

    // 焦点所在的那颗面板按钮要跑的动作。焦点不在面板按钮上时是 null（回车另有去处）。
    //
    // 判据是 **Tag 里的 PanelAction**，不是「是不是 Button」：面板上的按钮分好几类，
    // 判据落在 Tag 的**类型**上，别的 Tag（两条导航栏的身份是分类名 / 页序号）不会误中。
    internal static PanelAction? EnterTarget(object? focused)
        => focused is System.Windows.Controls.Primitives.ButtonBase { Tag: PanelAction a } ? a : null;

    // 方向键跨带的那一颗：上带最后一行往下 = 下带第一行（同列）；下带第一行往上 = 上带最后一行。
    //
    // 带内那一步交给 WPF 的方向键导航（它在一条带里循环，见 XAML 里那句「方向键在网格内部循环」）。
    // 跨带这一步得自己接：两条带是两个网格，导航看不见对方。
    //
    // 判据用格子的行列坐标（FillBand 填的）——那是「它排在第几行第几列」的真话。
    private Button? CrossBandTarget(object? focused, Key key)
    {
        if (focused is not Button b) return null;
        int cols = Math.Max(1, Tiles.Columns);
        int row = Grid.GetRow(b), col = Grid.GetColumn(b);
        bool inTop = GlobalTiles.Children.Contains(b);
        bool inBottom = Tiles.Children.Contains(b);

        if (key == Key.Down && inTop)
        {
            int rowsTop = PanelSlotGrid.RowsFor(GlobalTiles.Extent, cols);
            if (row < rowsTop - 1) return null;   // 带内还有下一行，交给 WPF
            // 同一列的那颗；下带最后一行没排满时那一列不存在，就落到下带第一颗。
            return FirstAt(Tiles, row: 0, col: col) ?? FirstEnabled(Tiles);
        }
        if (key == Key.Up && inBottom && FirstEnabled(Tiles) is { } first && row == Grid.GetRow(first))
        {
            int rowsTop = PanelSlotGrid.RowsFor(GlobalTiles.Extent, cols);
            return FirstAt(GlobalTiles, row: rowsTop - 1, col: col) ?? LastEnabled(GlobalTiles);
        }
        return null;
    }

    // 某条带里第 row 行第 col 列那颗（停用的不算：点不动的东西也不该被键盘选中）。
    private static Button? FirstAt(PanelSlotGrid band, int row, int col)
        => band.Children.OfType<Button>().FirstOrDefault(b => b.IsEnabled && Grid.GetRow(b) == row && Grid.GetColumn(b) == col);

    // 某条带里第一颗 / 最后一颗能用的格子。
    private static Button? FirstEnabled(PanelSlotGrid band)
        => band.Children.OfType<Button>().FirstOrDefault(b => b.IsEnabled);

    private static Button? LastEnabled(PanelSlotGrid band)
        => band.Children.OfType<Button>().LastOrDefault(b => b.IsEnabled);

    // 直接打字就开始搜索，不必先去点那颗放大镜。面板是呼出来就要用的东西，
    // 手已经在键盘上了，让它先去找一颗按钮再回来打字是白绕一圈。
    // 只在「装了搜索」时接管——没装的时候打字应当什么也不发生，而不是弹出一个搜不了几个东西的框。
    protected override void OnPreviewTextInput(TextCompositionEventArgs e)
    {
        if (_heldMenu?.IsOpen != true && _hasSearch && !SearchBox.IsKeyboardFocusWithin
            && !ReferenceEquals(e.OriginalSource, SearchBox)
            && e.Text.Length > 0 && !char.IsControl(e.Text[0]))
        {
            // Use the typed character so the shortcut follows the active keyboard layout.
            if (e.Text == "/")
            {
                FocusSearch();
                e.Handled = true;
                return;
            }
            if (!_searching)
            {
                StartSearch(e.Text);
                e.Handled = true;
                return;
            }
        }
        base.OnPreviewTextInput(e);
    }



    // ── 格子 ──

    private Button MakeTile(PanelTile t)
    {
        var (content, iconBox) = IconVisual.MakePanelTileContent(t.Icon, t.Label, _metrics,
            (Brush)FindResource("BrushPanelText"));

        var b = new Button
        {
            Style = (Style)FindResource("QuickPanelTile"),
            Margin = new Thickness(PanelMetrics.TileGap),   // 数字在尺寸表里，样式里不再写一份
            Content = content,
            Width = _metrics.Width,
            Height = _metrics.Height,
            IsEnabled = t.Enabled,
            ToolTip = string.IsNullOrWhiteSpace(t.Tip) ? t.Label : t.Tip,   // 只显示图标时这是名字唯一的去处；有文字时它补上被截掉的部分
            // WPF needs an attached menu for the first right-click. Read live items only when it opens.
            ContextMenu = t.ReadActionMenuItems == null ? BuildTileMenu(t) : new ContextMenu(),
            // 回车要能找到这一颗的动作（见 PanelAction 的说明）：WPF 的普通按钮不吃回车。
            Tag = new PanelAction(() => { Dismiss(); t.Run(); }, t.Enabled, t),
        };
        // **禁用的格子也要能右键。** WPF 默认不在禁用元素上弹 ContextMenu，而「停用」正是用
        // IsEnabled=false 表达的（置灰而不是不显示，「它被关掉了」和「它没了」得分得清）。
        // 于是恰恰是最需要修的那一批格子，唯一的修法（右键 → 编辑 / 删除）也一起没了：
        // 点又点不动、菜单又出不来，面板上完全没有出路。
        // 隔壁面板管理器用 Opacity 表达停用，所以那边一直是可右键的——两处的表达方式不同，
        // 但「停用了还得能改」这条得一样。
        System.Windows.Controls.ContextMenuService.SetShowOnDisabled(b, true);
        System.Windows.Controls.ToolTipService.SetShowOnDisabled(b, true);
        if (t.ReadActionMenuItems != null) b.ContextMenuOpening += (_, _) => b.ContextMenu = BuildTileMenu(t);
        System.Windows.Automation.AutomationProperties.SetName(b, t.Label);
        if (t.ButtonState != null) AttachButtonState(b, iconBox, t.ButtonState);
        // 先关窗再执行：动作里有「激活某个窗口」「发送按键」这类要抢前台的步骤，
        // 面板还置顶挂着的话，按键会打到面板上、激活的窗口又立刻被面板压住。
        // 关窗把前台交还给用户原本在用的那个程序，动作再跑，目标才是对的。
        b.Click += (_, _) =>
        {
            if (_draggingTile != null) return;
            Dismiss();
            t.Run();
        };
        return b;
    }

    private void AttachButtonState(Button button, Grid iconBox, ActionButtonState state)
    {
        var text = new TextBlock { FontSize = 10, TextTrimming = TextTrimming.CharacterEllipsis, TextWrapping = TextWrapping.NoWrap,
            FlowDirection = System.Windows.FlowDirection.LeftToRight };
        var badge = new Border { Child = text, CornerRadius = new CornerRadius(6), Padding = new Thickness(4, 1, 4, 1),
            HorizontalAlignment = System.Windows.HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top,
            MaxWidth = Math.Max(16, _metrics.Width - 24), IsHitTestVisible = false, Visibility = Visibility.Collapsed };
        iconBox.Children.Add(badge);
        double decorationWidth = Math.Max(16, _metrics.Width - 24);
        iconBox.MinWidth = decorationWidth;
        double overlaySize = Math.Clamp(iconBox.Height * .4, 12, 18);
        var overlay = new Border { Width = overlaySize, Height = overlaySize, CornerRadius = new CornerRadius(3), Padding = new Thickness(1),
            HorizontalAlignment = System.Windows.HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Bottom,
            IsHitTestVisible = false, Visibility = Visibility.Collapsed };
        overlay.SetResourceReference(Border.BackgroundProperty, "BrushPanelChrome");
        iconBox.Children.Add(overlay);
        var tip = button.ToolTip;
        Brush ColorBrush(string? color, string fallback)
        {
            if (color == null) return (Brush)FindResource(fallback);
            var brush = new SolidColorBrush((System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString(color)); brush.Freeze(); return brush;
        }
        void Paint()
        {
            var value = state.Badge;
            badge.Visibility = value == null ? Visibility.Collapsed : Visibility.Visible;
            text.Text = PanelLayout.SingleLineLabel(value?.Text ?? "");
            badge.Background = ColorBrush(value?.Color, "BrushPanelChrome");
            text.Foreground = ColorBrush(value?.TextColor, "BrushPanelText");
            var symbol = state.Overlay;
            badge.MaxWidth = symbol == null ? decorationWidth : Math.Max(1, decorationWidth - overlaySize - 2);
            overlay.Visibility = symbol == null ? Visibility.Collapsed : Visibility.Visible;
            overlay.Child = symbol == null ? null : new FontAwesome.Sharp.IconBlock { Icon = symbol.Glyph, IconFont = symbol.Font,
                FontSize = overlaySize - 2, LineHeight = overlaySize - 2, LineStackingStrategy = LineStackingStrategy.BlockLineHeight,
                HorizontalAlignment = System.Windows.HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
                Foreground = ColorBrush(symbol.Color, "BrushPanelText"), FlowDirection = System.Windows.FlowDirection.LeftToRight };
            var help = string.Join(Environment.NewLine, new[] { value?.Text, symbol?.Tooltip }.Where(text => !string.IsNullOrEmpty(text)));
            button.ToolTip = help.Length == 0 ? tip : tip + Environment.NewLine + help;
            System.Windows.Automation.AutomationProperties.SetHelpText(button, help);
        }
        int queued = 0;
        void Changed()
        {
            if (Interlocked.Exchange(ref queued, 1) != 0 || Dispatcher.HasShutdownStarted) return;
            Dispatcher.BeginInvoke(() => { Interlocked.Exchange(ref queued, 0); if (button.IsLoaded) Paint(); });
        }
        // Subscribe only while rendered; page/search rebuilds must not retain old tile trees.
        button.Loaded += (_, _) => { state.Changed += Changed; Paint(); };
        button.Unloaded += (_, _) => state.Changed -= Changed;
        Paint();
    }

    // 右键菜单：编辑 / 删除。三条文案（新增/编辑/删除）主界面已经在用，18 语现成，不另造说法。
    //
    // 菜单弹出时面板会失去焦点，而面板的规矩是「失焦即关」——不挡住的话，
    // 菜单刚出来面板就没了，菜单项点下去指向的是一个已经关掉的窗口。
    // 故弹菜单期间挂起那条规矩，菜单关掉再恢复。
    private ContextMenu? BuildTileMenu(PanelTile t)
    {
        if (t.OnEdit == null && t.OnDelete == null && t.OnSchedule == null && t.OnActionMenuRun == null && t.OnData == null) return null;
        var menu = new ContextMenu { Style = (Style)FindResource("PanelMenuStyle") };
        if (t.OnActionMenuRun != null)
        {
            var run = ActionMenuView.Command(Strings.Get("Btn_Run"), () => { Dismiss(); t.Run(); });
            run.IsEnabled = t.Enabled;
            menu.Items.Add(run);
            if (t.OnDebugRun is { } debugRun)
            {
                var debug = ActionMenuView.Command(Strings.Get("Trace_Run"), () => { Dismiss(); debugRun(); });
                debug.IsEnabled = t.Enabled;
                menu.Items.Add(debug);
            }
        }
        if (t.OnRunNow is { } runNow)
            menu.Items.Add(NewMenuItem(Strings.Get("Btn_RunStep"), () => { Dismiss(); runNow(); }));
        if (t.OnSchedule is { } schedule)
            menu.Items.Add(NewMenuItem(Strings.Get("Panel_Schedule"), () => { Dismiss(); schedule(); }));
        if (t.OnEdit is { } edit)
            menu.Items.Add(NewMenuItem(Strings.Get("Btn_Edit"), () => { Dismiss(); edit(); }));
        if (t.OnData is { } data)
        {
            var info = new MenuItem { Header = Strings.Get("Action_Information") };
            info.Items.Add(NewMenuItem(Strings.Get("Action_Data"), () => { Dismiss(); data(); }));
            menu.Items.Add(info);
        }
        if (t.OnDelete is { } del)
            menu.Items.Add(NewMenuItem(Strings.Get("Btn_Delete"), () => { Dismiss(); del(); }));
        var customItems = t.ReadActionMenuItems?.Invoke() ?? t.ActionMenuItems;
        if (t.OnActionMenuRun is { } custom && customItems.Count > 0)
        {
            menu.Items.Add(new Separator());
            ActionMenuView.Append(menu, customItems, (parameter, debug) => { Dismiss(); custom(parameter, debug); }, t.Enabled);
        }
        menu.Opened += (_, _) => _menuOpen = true;
        menu.Closed += (_, _) => _menuOpen = false;
        return menu;
    }

    private static MenuItem NewMenuItem(string header, Action run)
    {
        var mi = new MenuItem { Header = header };
        mi.Click += (_, _) => run();
        return mi;
    }

    private Button MakeRailButton(PanelTile t)
    {
        // 只画图标，名字进 ToolTip（理由见 XAML 里那段）。字号比格子里的图标小一档：
        // 这排是仪器自己的开关，不该和你的动作抢分量。
        var glyph = new TextBlock
        {
            Text = t.Icon.Fallback,
            FontFamily = IconFont,
            FontSize = 14,
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = System.Windows.HorizontalAlignment.Center,
        };
        var b = new Button { Style = (Style)FindResource("QuickPanelRailButton"), Content = glyph, ToolTip = t.Label, IsEnabled = t.Enabled };
        // 没有文字的按钮必须显式给可访问名：内容只剩一个私用区码位，读屏软件念出来是一串乱码。
        // ToolTip 顶不了这个用——它是给鼠标的，不是给读屏的。
        System.Windows.Automation.AutomationProperties.SetName(b, t.Label);
        BindForeground(b, new[] { glyph });
        // 与格子同一件事：这一颗也要能被回车触发（见 PanelAction 的说明）。
        b.Tag = new PanelAction(() => { Dismiss(); t.Run(); }, t.Enabled);
        b.Click += (_, _) => { Dismiss(); t.Run(); };
        return b;
    }

    // 自己构造的 TextBlock 必须显式绑回按钮的 Foreground：不绑的话它们会命中全局 TextBlock 样式的纸白，
    // 于是「压暗」和「悬停提亮」只作用在背景上，字的亮度纹丝不动。
    private static void BindForeground(Button host, IEnumerable<TextBlock> texts)
    {
        foreach (var tb in texts)
            tb.SetBinding(TextBlock.ForegroundProperty,
                new System.Windows.Data.Binding(nameof(Button.Foreground)) { Source = host });
    }

    // ── 显示与摆位 ──

    /// <summary>关闭并保证只关一次。Deactivated 在关闭过程中还会再来一次，不挡住就会重入 Close()。</summary>
    public void Dismiss()
    {
        if (_closing) return;
        _closing = true;
        if (_heldMenu is { IsOpen: true } menu) menu.IsOpen = false;
        // 先停看门狗：关窗过程中它再跳一次没有意义，而 DispatcherTimer 不停会一直挂在
        // Dispatcher 的计时器表上，随窗口一起泄漏。
        try { _focusWatch?.Stop(); } catch { }
        _focusWatch = null;
        try { _fgWatch?.Dispose(); } catch { }
        _fgWatch = null;
        try { Close(); } catch { }
    }

    // 显示并把键盘焦点抢过来。
    //
    // Activate() 单独用不够：热键呼出时前台窗口属于别的进程，Windows 的前台锁会把这次激活降级成
    // 任务栏闪烁——面板出现了却收不到键盘，方向键和 Esc 全部失灵，只能用鼠标点掉。
    // SetForegroundWindow 走的是「本进程刚响应了一次全局热键」这条豁免路径，此刻调用是允许的。
    //
    // 返回是否真的拿到了前台。中键长按那条路没有豁免，抢前台失败并不少见——
    // 调用方据此留一行证据（见 PanelCoordinator.TogglePanel），看门狗会在 ~2 秒的额度窗口内逐拍补抢
    //（见 PanelFocus.MaxRetries）；仍不成则面板留着，下一次「唤出」走 Revive 分支救活它。
    public bool Popup()
    {
        Show();
        // ForceForeground 而不是裸的 SetForegroundWindow：中键长按那条路没有前台锁豁免，
        // 抢不到前台的话面板既收不到键盘、也永远不会触发「失焦即关」（见 Win32.ForceForeground）。
        // 走 ForegroundNudge 的专属泵线程（带 1200ms 超时）：原先直接在 UI 线程上调，
        // 目标程序一忙就会把 UI 线程按住——而面板自己就在 UI 线程上，卡的就是它。
        bool foreground;
        try { foreground = Native.ForegroundNudge.Activate(new WindowInteropHelper(this).Handle); }
        catch { foreground = false; }
        Activate();
        // 焦点落在**窗口自己**，不落第一格：唤出热键是 Ctrl+Alt+Space——预焦点一格后，
        // 按住不放/连击的 Space 会在面板刚开时激活第一格（出厂页第一格排得到「锁屏」）。
        // 窗口持焦时按键照样进本窗口的 OnPreviewKeyDown：打字即搜（窗口级 Preview）与
        // 第一下方向键落格（见落格 case）都不受影响。
        Focus();
        StartFocusWatch();
        return foreground || IsActive;
    }

    // 看门狗：定期确认自己还在前台，不在就按 PanelFocus.WatchTick 的裁决行事。
    //
    // Deactivated 事件是主路，这条是兜底——它专治「Deactivated 根本不会来」的那一类：
    // 从未激活的僵尸（前台压根没进来过），以及半激活（Activated 发过了，但 detach 后
    // 前台被系统回滚，之后没有任何一拍见到真前台——观察块注释里有部署日志指纹）。
    // 只有**真的见到过前台又丢了**才允许它直接关窗：否则一个抢不到前台、但用鼠标仍然
    // 点得动的面板会被关掉，那比不关更糟；没见过真前台的那一类走观察拍，三盏灯齐亮才收。
    //
    // 从未激活的那一类不再只补抢一次：旧版第一个 250ms 补抢一次就收手，而补抢那一下
    // 同样没有前台豁免、同样可能被拒——面板照样挂成一块收不到键盘的浮窗。现在在整个
    // 额度窗口里逐拍重试（PanelFocus.MaxRetries ≈ 2 秒），额度用尽记一行 GiveUp 就收手，
    // 面板留在屏幕上（可见可点），下一次「唤出」经 TogglePanel 的 Revive 分支救活它。
    // 补抢只认 everActivated 不认 hadFocus：半激活的面板对着用户正在打的字抢前台，
    // 一晚上八次回滚循环比晚 4 秒收起糟得多——那一类交给观察拍的三盏灯。
    // 判据本身在 Core.PanelFocus：分支挪错、额度被删，测试会红。
    private void StartFocusWatch()
    {
        bool hadFocus = false;
        _watchTick = 0;
        // 事件快路：外部进程**成为前台的那一拍**就复核一次失焦即关，不等轮询。
        // 只关「见过真前台」的面板（hadFocus）——僵尸/半激活那一类不会有对自己有意义的事件，
        // 它们的关闭路仍是观察拍；轮询照旧挂着，事件缺席时（含回调被系统吞掉的机器）行为不变。
        _fgWatch?.Dispose();
        _fgWatch = new Native.ForegroundWatch(_ =>
        {
            if (_closing || AnyMenuOpen || !hadFocus) return;
            var mine = new WindowInteropHelper(this).Handle;
            if (mine == 0 || Native.Win32.GetForegroundWindow() == mine) return;   // 前台又还回来了：这次事件作废
            Dismiss();
        });
        _focusWatch = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
        _focusWatch.Tick += (_, _) =>
        {
            if (_closing || AnyMenuOpen) return;   // 菜单挂着时的失焦不算，也不吃补抢额度
            var mine = new WindowInteropHelper(this).Handle;
            if (mine == 0) return;
            bool now = Native.Win32.GetForegroundWindow() == mine;
            switch (PanelFocus.WatchTick(hadFocus, now, _everActivated, _watchTick))
            {
                case PanelWatchAction.None: break;
                case PanelWatchAction.Retry:
                    try { Native.ForegroundNudge.Activate(mine); } catch { }
                    Activate();
                    break;
                case PanelWatchAction.Dismiss: Dismiss(); break;
                case PanelWatchAction.GiveUp:
                    // 只在这一拍记一次：额度用尽仍没抢到。面板留着（可见可点），
                    // 再按一次「唤出」走 TogglePanel 的 Revive 分支，GiveUp 不是死局。
                    App.Instance?.AppendErrorLog("panel gave up foreground retry (never activated)");
                    break;
            }
            // 观察拍：任何一块**没有哪一拍真正见过前台**的面板（从未激活的僵尸、以及下面这种「半激活」），
            // 若「前台属于别的程序 + 光标离开面板矩形且连续 8 拍（≈2 秒）没回来」三盏灯齐亮，
            // 就按「用户已经走开」收起。三盏灯各自的理由与失败方向都写在 Core.PanelFocus.ZombieShouldDismiss。
            //
            // 判据从「!_everActivated」放宽到「!hadFocus」是因为实测抓到一个落在所有分支缝里的类别
            //（部署日志 2026-09-26：连续 90+ 拍 now=False hadFocus=False ever=True，直到用户手动切窗才关）：
            // ForegroundNudge 校验前台是在 AttachThreadInput 挂着的那一刻做的，detach 后系统把前台回滚——
            // WPF 的 Activated 已发出（ever=True），但看门狗没有任何一拍见到真前台（hadFocus=False）。
            // 于是 WatchTick 的 Dismiss（要 hadFocus）、Retry（要 !everActivated）、僵尸观察（要 !everActivated）
            // 全都不认它，面板永久挂屏。hadFocus 是 OS 真相，把这一类比 everActivated 的口径宽，
            // 而误伤半径没有变大：真在前台、或用户光标还停在面板上的，三盏灯先把它挡下。
            // _menuOpen 的门在拍子最顶上（挂着菜单不吃拍也不判），孤儿菜单场景天然被挡。
            if (!hadFocus && _watchTick > PanelFocus.MaxRetries && !now)
            {
                bool inside = CursorInsidePanel();
                _outsideTicks = inside ? 0 : _outsideTicks + 1;
                bool otherFg = Native.Win32.GetForegroundWindow() != mine
                               && Native.Win32.ForegroundWindowOfOthers() != IntPtr.Zero;
                if (PanelFocus.ZombieShouldDismiss(otherFg, inside, _outsideTicks))
                {
                    // 这类面板是「失焦不关」投诉的本体，留一行常态证据（只在真要收它时才有，平时零噪音）。
                    App.Instance?.AppendErrorLog("panel dismissed by watchdog (no tick ever saw it in the foreground)");
                    Dismiss();
                    return;
                }
            }
            else _outsideTicks = 0;   // 不在观察窗口里（还在补抢额度内 / 见过真前台 / 这一拍就在前台）：计数清零
            if (now) hadFocus = true;
            _watchTick++;
        };
        _focusWatch.Start();
    }

    // 救活一块从未激活的面板：再抢一次前台，并把看门狗的补抢额度重新上满。
    //
    // 与 Popup 的区别：不 Show（窗本来就在）、不重新摆位——toggle 的语义是「还是那块面板」，
    // 不是「再呼出一次」；要跟着光标跑是另一个决定，别顺手改。
    // 看门狗计时器必然还活着（只有 Dismiss 停它，而这块面板从没被 Dismiss 过），
    // 把 _watchTick 清零就等于重新拿满额度。
    // 返回是否抢到了前台，PanelCoordinator.TogglePanel 据此留日志。
    public bool Revive()
    {
        if (_closing || AnyMenuOpen) return false;   // 关闭中 / 菜单挂着时都不动
        var hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd == 0) return false;
        bool ok;
        try { ok = Native.ForegroundNudge.Activate(hwnd); } catch { ok = false; }
        Activate();
        Focus();   // 与 Popup 同一口径：救活的是面板，不是替用户选中第一格
        _watchTick = 0; _outsideTicks = 0;   // 补抢额度与观察拍一起重新上满   // 补抢额度重新上满；计时器还在，下一拍照常走 WatchTick
        return ok || IsActive;
    }

    // 焦点落在第一个可用的格子：落格键 / 翻页 / 搜索态按 ↓ 进来时用，手不必先摸鼠标。
    // 跨凹槽与窄条一起找，且跳过占位文字和压暗的格子——第一格正好是个停用的组时，
    // 焦点落在一个按下去没反应的按钮上，看着就像面板坏了。
    // 顺序就是优先级：**先上带、再下带，最后才是开关带**。
    //
    // 漏掉下带曾让焦点直接跳过一整片格子落到开关带上：把上带行数设成 0
    //（PanelMetrics 允许 0）、或者上带那几个格子恰好全是停用的，第一下方向键 / 翻页之后
    // 焦点就在「重启 / 关机」那一排上，而回车紧跟其后——用户以为在选自己的动作，
    // 按下去跑的是仪器自己的开关。Ops 必须排在最后，那一排的分量本来就该最轻。
    // 光标（物理像素）是否落在本窗口的屏幕矩形内。PointToScreen 给出的就是设备像素，
    // 与 GetCursorPos 同一条坐标系，不必碰 DPI 换算。
    // 判不了时按「还在用」处理返回 true：这一路的失败方向必须是不关——误关一块用户正想
    // 点的面板，比多挂一会儿严重一个量级（下一拍条件还在，总能等到能判的时候）。
    private bool CursorInsidePanel()
    {
        try
        {
            var p = Native.Win32.CursorPos();
            var a = PointToScreen(new System.Windows.Point(0, 0));
            var b = PointToScreen(new System.Windows.Point(ActualWidth, ActualHeight));
            return p.X >= a.X && p.X < b.X && p.Y >= a.Y && p.Y < b.Y;
        }
        catch { return true; }
    }

    private void FocusFirstTile()
    {
        foreach (var grid in new Panel[] { Tiles, GlobalTiles, Ops })
            foreach (var child in grid.Children)
                if (child is Button { IsEnabled: true } b) { b.Focus(); return; }
        if (EmptyAction.IsVisible) EmptyAction.Focus();
        else CloseButton.Focus();
    }

    // 摆位的锚：打开那一刻的光标位置、它所在那块屏的工作区与缩放。
    //
    // 尺寸落定后还要**重摆一次**（见 PlaceAt），那时光标可能已经被用户动了——
    // 面板该待的地方是「打开时的那一点」，不是「重摆那一刻的那一点」。
    private bool _anchorSet;
    private int _anchorX, _anchorY;
    private RECT _anchorWork;
    private double _anchorScale;

    // 按光标所在那块屏幕摆位，光标落在面板正中。全程物理像素，理由见类头注释。
    // 任何一步取不到信息就原样退出：WPF 的 WindowStartupLocation="Manual" 会把它留在 (0,0)，
    // 位置不理想但窗口还在、还能用——比为了摆位失败就不开面板好。
    private void PlaceAtCursor()
    {
        try
        {
            var hwnd = new WindowInteropHelper(this).Handle;
            if (hwnd == 0 || !GetCursorPos(out var cur)) return;
            var mon = MonitorFromPoint(cur, MONITOR_DEFAULTTONEAREST);
            if (mon == 0) return;
            var mi = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
            if (!GetMonitorInfo(mon, ref mi)) return;

            // 缩放取目标屏的，不是本窗口当前的：窗口这会儿还没落到目标屏上，
            // VisualTreeHelper.GetDpi(this) 这时给的是它被创建时那块屏（通常是主屏）的系数。
            double scale = GetDpiForMonitor(mon, MDT_EFFECTIVE_DPI, out uint dpiX, out _) == 0 && dpiX > 0
                ? dpiX / 96.0 : 1.0;

            // 先按目标屏工作区收高度，再量尺寸——顺序反了的话量到的是 XAML 里那个兜底 MaxHeight
            // 撑出来的高度，在小屏上会算出一个比屏幕还高的面板，然后被夹到顶端、底下几排看不见。
            double workH = (mi.rcWork.Bottom - mi.rcWork.Top) / scale;
            MaxWidth = Math.Max(1, (mi.rcWork.Right - mi.rcWork.Left) / scale - 12);
            // 页签栏与格子区**同一个上限**：它俩并排在一个 Grid 里，谁高谁说了算。
            // 不封住页签栏的话，十几条页签会把整个面板撑得比屏幕还高，而那时连关都不好关
            //（这个窗口没有标题栏）。封住之后多出来的页签在自己那一栏里滚。
            if (workH - WorkAreaMargin > 140)
            {
                _workCap = workH - WorkAreaMargin;
                MaxHeight = workH - 12;
                ApplyContentCap();
            }

            // ShowActivated=false 意味着这次显示不是弹给用户看的（冒烟自查会把每扇窗挪到屏幕外、
            // 不激活地开一遍，见 DevChecks.Park）。那种场合追着光标跑会把面板拽回屏幕中央闪一下，
            // 正好破坏 Park 要的「不抢焦点、不进视野」。真正的呼出路径走 Popup()，那里是要激活的。
            //
            // **高度上限照算不误**：截图与自查要的是真机上那副尺寸（行数上限也得生效），
            // 不要的只是位置。把这条一起挡掉的话，截图里的面板会比实物矮一截——
            // 看着「版面没问题」的那张图其实是另一副版面。
            if (!ShowActivated) return;

            // 锚住「打开时的那一点」与那块屏：尺寸落定后还要重摆一次（见 PlaceAt 的说明），
            // 那时光标可能已经被用户动了，面板该待的地方是打开时的那一点。
            _anchorX = cur.X; _anchorY = cur.Y;
            _anchorWork = mi.rcWork; _anchorScale = scale;
            _anchorSet = true;

            // 先按**量到的**尺寸摆一个，别让窗口停在 (0,0) 闪一下。
            // 量到的尺寸比最终矮（差的是表圈、分类栏与底部那排自带操作），
            // 所以这只是初摆——真正的位置由尺寸落定后的那一次摆位定下来。
            // Measure 走一遍拿 DIP 尺寸。SizeToContent 下 ActualWidth/Height 此刻还是 0
            //（布局尚未跑过），量一次是唯一能在显示之前知道自己多大的办法。
            Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            PlaceAt((int)Math.Ceiling(DesiredSize.Width * scale),
                    (int)Math.Ceiling(DesiredSize.Height * scale));
        }
        catch { }
    }

    // 把面板摆成「光标落在正中」，再整体夹进那块屏的工作区。
    //
    // **为什么摆位要分两次**：SizeToContent 的最终高度在 SourceInitialized 时**还没落定**——
    // 那时量到的比最终矮一截（差的是表圈、分类栏与底部那排自带操作），
    // 于是「夹进工作区」夹的是那个矮尺寸：面板随后长高，底边就掉到屏幕外去了。
    // 实测：28 格的首页量到 866px、实际 1074px，光标靠近屏幕下沿时底部那排按钮整个看不见，
    // 面板也就没法在那一屏上关掉。
    //
    // 于是初摆按量到的尺寸（只为别停在 (0,0)），尺寸落定后（SizeChanged）再按**实际**尺寸摆一次。
    // 摆位是纯算术（PanelPlacement.Place），重摆一次没有副作用；
    // SetWindowPos 不改尺寸，所以不会又触发一次 SizeChanged——收敛。
    private void PlaceAt(int w, int h)
    {
        try
        {
            var hwnd = new WindowInteropHelper(this).Handle;
            if (hwnd == 0 || !_anchorSet || w <= 0 || h <= 0) return;
            var (x, y) = PanelPlacement.Place(_anchorX, _anchorY, w, h,
                _anchorWork.Left, _anchorWork.Top, _anchorWork.Right, _anchorWork.Bottom);
            // NOSIZE：尺寸交给 SizeToContent，这里只搬位置。NOACTIVATE：激活由 Popup 统一负责，
            // 在窗口还没 Show 之前激活它没有意义。NOZORDER：z 序不归这里管（面板是 Topmost，
            // 而 SetWindowPos 会绕到 WPF 背后改 WS_EX_TOPMOST——绝不在置顶窗上动 z 序）。
            SetWindowPos(hwnd, 0, x, y, 0, 0, SWP_NOSIZE | SWP_NOACTIVATE | SWP_NOZORDER);
        }
        catch { }
    }
}
