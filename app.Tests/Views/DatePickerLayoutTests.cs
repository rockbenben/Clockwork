using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Threading;
using Xunit;
using Clockwork.Views;
// 这两边同名，显式钉到 WPF。
using Application = System.Windows.Application;
using Button = System.Windows.Controls.Button;
using ButtonBase = System.Windows.Controls.Primitives.ButtonBase;
using Calendar = System.Windows.Controls.Calendar;
using CalendarButton = System.Windows.Controls.Primitives.CalendarButton;
using CalendarDayButton = System.Windows.Controls.Primitives.CalendarDayButton;
using CalendarItem = System.Windows.Controls.Primitives.CalendarItem;
using Grid = System.Windows.Controls.Grid;
using Point = System.Windows.Point;
using ScrollViewer = System.Windows.Controls.ScrollViewer;
using Size = System.Windows.Size;
using TextBlock = System.Windows.Controls.TextBlock;

// 「选日期」这扇窗的两个裁切缺陷的回归守卫。
//
// **两个都是「量不出来就看不见」的缺陷**，而它们偏偏都发生在用户最常开的一扇窗上：
//   1. 月份标题（2026年11月）的上下被切掉一点 —— 全局 Button 样式的 Padding 是 7,7，
//      而模板给标题钉了 Height=28，内容盒只剩 14px，装不下 13px 半粗字体的行高（15.6px）。
//   2. 最后一周的日期格被切掉半个 —— 日历本体要 253 DIP，而旧版把窗高写死成 340，
//      扣掉标题栏/边距/按钮行之后只剩 240 给它，差的 13 DIP 全从末行上切掉了。
//
// 两者都是「差几个像素」——截图里常常看不出，肉眼 review 抓不住。
// 而 2 更彻底：点月份标题时标题文字在变，底下的格子纹丝不动，
// 「选月份 / 选年份」这两层根本进不去（自带模板靠两条 DataTrigger 换视图，
// 我们重写了模板就必须把那两条一并抄过来，见 Theme.xaml 的 CalItem）。
//
// **宿主是共享的**（WpfHost）：一个 AppDomain 只能有一个 Application，
// 而它必须活到这些用例跑完、又必须在这批用例跑完后死掉——
// 它活着的时候别的 WPF 用例会挂在「另一个线程拥有该对象」上。
[Collection("WPF")]   // 全套测试共用一个 WPF 宿主：AppDomain 里只许有一个 Application
public class DatePickerLayoutTests
{
    private readonly WpfHost _host;
    public DatePickerLayoutTests(WpfHost host) => _host = host;

    // 把生产用的那扇窗摆出来（不显示），量它的真实排版。
    // culture 非空时**在宿主线程上**切界面语言——CurrentUICulture 是线程局部的，
    // 在测试线程上切了对宿主线程没有影响（而窗是在宿主线程上建的）。
    private void WithDateDialog(Action<Window, Calendar> body, string? culture = null)
        => _host.Invoke(() =>
        {
            var save = System.Globalization.CultureInfo.CurrentUICulture;
            if (culture != null)
            {
                // 与 Strings.ApplyCulture 同一套：界面语言与数值格式分家，两处都设。
                var ci = System.Globalization.CultureInfo.GetCultureInfo(culture);
                System.Globalization.CultureInfo.CurrentUICulture = ci;
                System.Globalization.CultureInfo.DefaultThreadCurrentUICulture = ci;
            }
            try { Build(body); }
            finally
            {
                System.Globalization.CultureInfo.CurrentUICulture = save;
                System.Globalization.CultureInfo.DefaultThreadCurrentUICulture = save;
            }
        });

    private void Build(Action<Window, Calendar> body)
    {
        {
            var dlg = Pickers.BuildDateDialog(null, "2026-11-01");
            // 挪出屏幕再显示：不居中、不抢焦点、不进任务栏视野。
            dlg.WindowStartupLocation = WindowStartupLocation.Manual;
            dlg.Left = -32000; dlg.Top = -32000;
            dlg.ShowActivated = false;
            dlg.Show();
            Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ContextIdle);
            dlg.UpdateLayout();

            var scroll = ((Grid)dlg.Content).Children.OfType<ScrollViewer>().First();
            var cal = (Calendar)scroll.Content;
            try { body(dlg, cal); }
            finally { try { dlg.Close(); } catch { } }
        }
    }

    private static T? FindFirst<T>(DependencyObject root) where T : DependencyObject
    {
        int n = VisualTreeHelper.GetChildrenCount(root);
        for (int i = 0; i < n; i++)
        {
            var c = VisualTreeHelper.GetChild(root, i);
            if (c is T t) return t;
            var r = FindFirst<T>(c);
            if (r != null) return r;
        }
        return null;
    }

    private static List<T> All<T>(DependencyObject root) where T : DependencyObject
    {
        var res = new List<T>();
        void Walk(DependencyObject o)
        {
            int n = VisualTreeHelper.GetChildrenCount(o);
            for (int i = 0; i < n; i++)
            {
                var c = VisualTreeHelper.GetChild(o, i);
                if (c is T t) res.Add(t);
                Walk(c);
            }
        }
        Walk(root);
        return res;
    }

    // **最后一周的日期格不许越过日历的下沿。**
    //
    // 这是缺陷 2 的判据：旧版末行下沿 241.3 > 日历下沿 240.7，差的那 0.67 DIP
    // 就是被切掉的那半行。留 0.5 DIP 的容差给像素取整（实测值带 .333 的小数尾巴）。
    [Fact]
    public void The_last_week_of_days_is_not_cut_off()
    {
        WithDateDialog((dlg, cal) =>
        {
            var days = All<CalendarDayButton>(cal);
            Assert.NotEmpty(days);
            var last = days[days.Count - 1];
            double bottom = last.TransformToAncestor(cal).Transform(new Point(0, 0)).Y + last.ActualHeight;
            Assert.True(bottom <= cal.ActualHeight + 0.5,
                $"最后一周的日期格下沿是 {bottom:F1}，越过日历下沿 {cal.ActualHeight:F1} —— 被切掉了");
        });
    }

    // **月份标题的字不许被切。**
    //
    // 这是缺陷 1 的判据：标题按钮的内容盒（实际高 − 上下 Padding）必须装得下
    // 同样字体同样字号的一行字（旧版是 14 < 15.6，上下各切一点）。
    [Fact]
    public void The_month_header_text_is_not_cut_off()
    {
        WithDateDialog((dlg, cal) =>
        {
            var item = FindFirst<CalendarItem>(cal);
            Assert.NotNull(item);
            var header = item!.Template.FindName("PART_HeaderButton", item) as Button;
            Assert.NotNull(header);

            // 标题的实际内容（CalendarItem 把它设成「2026年11月」这类文字）。
            var text = (header!.Content as string) ?? "";
            Assert.NotEqual("", text);

            var probe = new TextBlock
            {
                Text = text,
                FontSize = header.FontSize,
                FontFamily = header.FontFamily,
                FontWeight = header.FontWeight,
            };
            probe.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            double contentBox = header.ActualHeight - header.Padding.Top - header.Padding.Bottom;
            Assert.True(contentBox >= probe.DesiredSize.Height,
                $"标题「{text}」的内容盒只有 {contentBox:F1}，装不下这行字需要的 {probe.DesiredSize.Height:F1}");
        });
    }

    // **点月份标题要能进「选月份 / 选年份」那两层。**
    //
    // 自带模板（Aero2）靠两条 DataTrigger 换视图：绑定外层 Calendar 的 DisplayMode，
    // 值是 Year / Decade 时收起日期网格、放出年/十年网格。
    // 我们重写了 CalendarItem 的模板，于是必须把这两条一并抄过来——
    // 少了它们，点标题时只有标题文字在变（2026年11月 → 2026 → 2020-2029），
    // 底下的格子纹丝不动，那两层根本进不去。
    [Fact]
    public void Clicking_the_month_header_switches_to_the_month_and_year_views()
    {
        WithDateDialog((dlg, cal) =>
        {
            var item = FindFirst<CalendarItem>(cal);
            var header = item!.Template.FindName("PART_HeaderButton", item) as Button;
            var monthView = item.Template.FindName("PART_MonthView", item) as Grid;
            var yearView = item.Template.FindName("PART_YearView", item) as Grid;
            Assert.NotNull(header); Assert.NotNull(monthView); Assert.NotNull(yearView);

            // 起点：日期网格在，年/十年网格收着。
            Assert.Equal(Visibility.Visible, monthView!.Visibility);
            Assert.Equal(Visibility.Hidden, yearView.Visibility);

            // 点一下 → 选月份层：日期网格收起，年/十年网格放出来。
            header!.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ContextIdle);
            dlg.UpdateLayout();

            Assert.Equal(Visibility.Hidden, monthView.Visibility);
            Assert.Equal(Visibility.Visible, yearView.Visibility);
        });
    }

    // **年/十年那层的格子要真的填上了**：4 列 × 3 行 = 12 个（先是月份，再是年份）。
    //
    // CalendarItem 在自定义模板里照样按名字找这两个网格并往里塞按钮——
    // 模板只管把网格摆好、行列数给对。网格是**一开始就填好**的（点标题切的是可见性，
    // 不是内容），所以这里量的是它的结构：行列数与按钮个数。
    [Fact]
    public void The_year_view_has_twelve_cells_ready_for_months_and_years()
    {
        WithDateDialog((dlg, cal) =>
        {
            var item = FindFirst<CalendarItem>(cal);
            var yearView = item!.Template.FindName("PART_YearView", item) as Grid;
            Assert.NotNull(yearView);

            // 4 列 × 3 行 = 12 格：先放 12 个月，再放 12 个年份。
            Assert.Equal(4, yearView!.ColumnDefinitions.Count);
            Assert.Equal(3, yearView.RowDefinitions.Count);
            Assert.Equal(12, yearView.Children.Count);
            foreach (var c in yearView.Children) Assert.IsType<CalendarButton>(c);
        });
    }

    // **月份名与星期名要跟界面语言走，不跟系统区域走。**
    //
    // 实测（中文系统 + 界面切德语）：月份名仍是「2026年11月」、星期名仍是「一 二 三 四 五 六 日」，
    // 而同一扇窗里的「确定/取消」已是德语——半屏德语半屏中文。
    //
    // 原因：Calendar 控件的月份名走 CurrentCulture，而本程序只改 CurrentUICulture
    // （界面语言与数值格式分家，数值/日期按系统区域，见 Strings.ApplyCulture）。
    // 月份名是**界面文案**（用户在读它），该跟界面语言走，故显式设 Language。
    [Fact]
    public void The_month_and_weekday_names_follow_the_ui_language()
    {
        // 界面语言德语，但**系统区域仍是中文**——正是「中文系统的德国用户」那一档。
        // （CurrentCulture 不动：它定的是数值格式，本程序按约定让它跟系统区域走。）
        WithDateDialog((dlg, cal) =>
        {
            var item = FindFirst<CalendarItem>(cal);
            var header = item!.Template.FindName("PART_HeaderButton", item) as Button;
            var text = (header?.Content as string) ?? "";
            Assert.True(text.Contains("November"),
                $"德语界面下月份名应是「November 2026」，实际是「{text}」——它跟了系统区域而不是界面语言");

            // 星期名同理：德语是 M D M D F S S，中文是 一 二 三 四 五 六 日。
            var monthView = item.Template.FindName("PART_MonthView", item) as Grid;
            Assert.NotNull(monthView);
            var weekdays = monthView!.Children.OfType<TextBlock>().Select(t => t.Text).ToArray();
            Assert.Equal(7, weekdays.Length);
            Assert.DoesNotContain(weekdays, w => w.Contains("一"));
            Assert.Contains(weekdays, w => w.Contains("M"));
        }, "de");
    }

    // **这扇窗的高度由内容决定，不写死。**
    //
    // 写死的数字跟日历的真实高度（253 DIP）没有任何关系，它只是「看着差不多」，
    // 于是差的那一点永远从某处切掉——原先是从最后一周的日期格上切的。
    // 改成 SizeToContent 之后，窗口高度永远等于内容高度，任何 DPI、任何语言都不再切。
    [Fact]
    public void The_dialog_is_sized_to_its_content()
    {
        WithDateDialog((dlg, cal) =>
        {
            Assert.Equal(SizeToContent.Height, dlg.SizeToContent);
            // 窗口要比日历本身高（差的是边距、按钮行与标题栏），但不能高得离谱。
            Assert.True(dlg.ActualHeight >= cal.ActualHeight,
                $"窗高 {dlg.ActualHeight:F1} 比日历 {cal.ActualHeight:F1} 还矮 —— 日历被切了");
            Assert.True(dlg.ActualHeight < cal.ActualHeight + 140,
                $"窗高 {dlg.ActualHeight:F1} 比日历 {cal.ActualHeight:F1} 高出太多 —— 高度没跟着内容走");
        });
    }

    // **工作区不够高时，缩的是日历那一行，按钮那一行留在原处。**
    //
    // 反过来的话，「确定 / 取消」会被挤出可视区——用户连取消都点不着，
    // 只能去任务栏找那个窗口。窗被封顶时滚的是日历（ScrollViewer），
    // 切掉的则是不该切的按钮行。
    [Fact]
    public void The_buttons_stay_put_when_the_window_is_capped()
    {
        WithDateDialog((dlg, cal) =>
        {
            var root = (Grid)dlg.Content;
            var scroll = root.Children.OfType<ScrollViewer>().First();
            var buttons = root.Children.OfType<System.Windows.Controls.StackPanel>().First();

            // 把窗压到很小，模拟工作区不够高。
            dlg.Height = 200;
            Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ContextIdle);
            dlg.UpdateLayout();

            // 按钮仍在内容区里（没被挤出去）。
            double bottom = buttons.TransformToAncestor(root).Transform(new Point(0, 0)).Y + buttons.ActualHeight;
            Assert.True(bottom <= root.ActualHeight + 0.5,
                $"封顶后按钮下沿 {bottom:F1} 越过了内容区下沿 {root.ActualHeight:F1} —— 按钮被挤出可视区");
            Assert.True(bottom > 0, "封顶后按钮整个不见了");
            Assert.NotNull(scroll);
        });
    }
}
