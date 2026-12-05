using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Clockwork.Core;
using Clockwork.Views;
using Xunit;
// 这几个名字 WPF 与 WinForms 两边都有（同别处那几行）。
using Button = System.Windows.Controls.Button;
using ButtonBase = System.Windows.Controls.Primitives.ButtonBase;
using Panel = System.Windows.Controls.Panel;

// 提醒编辑器「计划时间」那一块的接线守卫。
//
// 这一批只问一件事：**界面摆出来的样子，和它保存下去的值，是不是同一句话**。
// 排版本身（切字、越界）归 --shots 与 DatePickerLayoutTests 那种量法；这里钉的是显隐与往返，
// 因为这次改动同时动了两侧——周期与时刻并成一行、新加一个「到期」开关，
// 而这两处最容易犯的错都是「框在、填了、不生效」或「藏起来了、值还留着」。
[Collection("WPF")]   // 全套测试共用一个 WPF 宿主：AppDomain 里只许有一个 Application
public class ReminderEditorUntilTests
{
    private readonly WpfHost _host;
    public ReminderEditorUntilTests(WpfHost host) => _host = host;

    // 在宿主线程上建一扇真的编辑器（不显示），把控件递出来问。
    private void WithEditor(Reminder r, Action<ReminderEditorWindow> body)
        => _host.Invoke(() =>
        {
            var w = new ReminderEditorWindow(r);
            w.WindowStartupLocation = WindowStartupLocation.Manual;
            w.Left = -32000; w.Top = -32000; w.ShowActivated = false;
            w.Show();
            Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ContextIdle);
            w.UpdateLayout();
            try { body(w); }
            finally { try { w.Close(); } catch { } }
        });

    private static Reminder TimeDaily(string until = "") => new()
    {
        Trigger = "time", Time = "09:00", RecurType = "daily", Days = new(), Message = "喝水", UntilDate = until,
    };

    // ① 周期与时刻现在共用一行（原来两行的显隐条件本来就是同一个判据）。
    [Fact]
    public void Period_and_time_share_one_row()
        => WithEditor(TimeDaily(), w =>
        {
            var parent = (Panel)w.RecurCombo.Parent;
            Assert.Same(parent, w.TimeBox.Parent);
            Assert.Same(w.ScheduleRow, parent);
            Assert.Equal(Visibility.Visible, w.ScheduleRow.Visibility);
        });

    // ② 事件触发下这一行整块收起——藏起来的周期框曾经「编辑器藏了、运行期照旧过滤」。
    [Fact]
    public void The_merged_row_hides_for_an_event_trigger()
        => WithEditor(new Reminder { Trigger = "unlock", RecurType = "daily", Days = new(), Message = "打卡" }, w =>
            Assert.NotEqual(Visibility.Visible, w.ScheduleRow.Visibility));

    // ③ 到期：勾了才出现日期框与选择按钮。
    [Fact]
    public void The_expiry_box_appears_only_when_the_switch_is_on()
    {
        WithEditor(TimeDaily(), w =>
        {
            Assert.False(w.UntilChk.IsChecked.GetValueOrDefault());
            Assert.Equal(Visibility.Collapsed, w.UntilBox.Visibility);
            Assert.Equal(Visibility.Collapsed, w.UntilPickBtn.Visibility);
        });
        WithEditor(TimeDaily("2026-12-31"), w =>
        {
            Assert.True(w.UntilChk.IsChecked.GetValueOrDefault());
            Assert.Equal(Visibility.Visible, w.UntilBox.Visibility);
            Assert.Equal("2026-12-31", w.UntilBox.Text);
            Assert.Equal(Visibility.Visible, w.UntilPickBtn.Visibility);
        });
    }

    // ④ 勾上之后取消勾：框收起来，而这条从此永不到期（保存那侧由 ⑧ 钉）。
    [Fact]
    public void Unchecking_hides_the_date_box()
        => WithEditor(TimeDaily("2026-12-31"), w =>
        {
            w.UntilChk.IsChecked = false;
            Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ContextIdle);
            Assert.Equal(Visibility.Collapsed, w.UntilBox.Visibility);
        });

    // ⑤ 「仅一次」不给到期框：它自己就带日期，且响完自动取消勾选，两个日期会打架。
    [Fact]
    public void A_one_off_is_not_offered_an_expiry_date()
        => WithEditor(new Reminder { Trigger = "time", Time = "09:00", RecurType = "once",
                                      OnceDate = "2026-12-31", Days = new(), Message = "交报告" }, w =>
        {
            Assert.Equal(Visibility.Visible, w.OnceRow.Visibility);
            Assert.Equal(Visibility.Collapsed, w.UntilRow.Visibility);
        });

    // ⑥ 事件与「登录时」照样有到期框——运行期那条 ShouldFire 的门对它们生效，界面不能不给入口。
    [Fact]
    public void Event_and_login_triggers_still_get_an_expiry_date()
    {
        WithEditor(new Reminder { Trigger = "unlock", RecurType = "daily", Days = new(), Message = "打卡", UntilDate = "2026-11-30" }, w =>
        {
            Assert.Equal(Visibility.Visible, w.UntilRow.Visibility);
            Assert.Equal(Visibility.Visible, w.UntilBox.Visibility);
        });
        WithEditor(new Reminder { Trigger = "startup", Days = new(), Message = "同步" }, w =>
            Assert.Equal(Visibility.Visible, w.UntilRow.Visibility));
    }

    // ⑦ 「登录时」这一档：错过必补要看得见（运行期那条「跨天的陈旧稍后补发一次」认它），
    // 宽限要收着（它量的是「到点之后几分钟内不算迟到」，登录没有可迟到的钟点）。
    // 这两行都在「进阶」折叠块里，而折叠块只有配过进阶项才自动展开——所以这里显式展开再量。
    // 没有这一条的话，A3 那个改动只被源文本守卫钉着，行为层没人接住（实测过：改回手写判据时
    // 只有源文本那条红）。
    [Fact]
    public void Login_trigger_shows_catch_up_but_not_grace()
    {
        var seed = new Reminder { Trigger = "startup", StartupHourMode = "before",
                                  StartupWithinMinutes = 30, Days = new(), Message = "同步" };
        WithEditor(seed, w =>
        {
            w.AdvExp.IsExpanded = true;
            w.UpdateLayout();
            Assert.Equal(Visibility.Visible, w.CatchUpRow.Visibility);
            Assert.Equal(Visibility.Collapsed, w.GraceRow.Visibility);
        });
        // 对照：按时间触发时两行都在。
        WithEditor(TimeDaily(), w =>
        {
            w.AdvExp.IsExpanded = true;
            w.UpdateLayout();
            Assert.Equal(Visibility.Visible, w.CatchUpRow.Visibility);
            Assert.Equal(Visibility.Visible, w.GraceRow.Visibility);
        });
        // 事件触发时两行都收（机器不在就没发生过，没有需要补的东西）。
        WithEditor(new Reminder { Trigger = "unlock", RecurType = "daily", Days = new(), Message = "打卡" }, w =>
        {
            w.AdvExp.IsExpanded = true;
            w.UpdateLayout();
            Assert.Equal(Visibility.Collapsed, w.CatchUpRow.Visibility);
            Assert.Equal(Visibility.Collapsed, w.GraceRow.Visibility);
        });
    }

    // ⑧ 保存往返：勾撤了就必须存成空串。
    //
    // 这是「假控件」的反面——框都收起来了，值还留着的话，用户下一次把它改回「每天」
    // 就会冒出一个他以为早就取消了的到期日。
    // 走真的 ShowDialog + 点「确定」：判据要落在**存出去的那条 Reminder** 上，不是落在控件上。
    [Fact]
    public void Saving_with_the_switch_off_stores_no_expiry()
        => SaveRoundTrip(new Reminder { Trigger = "time", Time = "09:00", RecurType = "daily",
                                         Days = new(), Message = "喝水", UntilDate = "2026-12-31" },
                         w => w.UntilChk.IsChecked = false,
                         got => Assert.Equal("", got.UntilDate));

    // ⑨ 勾着且日期合法 → 原样存下去（顺带证明这条路径不弹校验框）。
    [Fact]
    public void Saving_with_a_legal_date_keeps_it()
        => SaveRoundTrip(TimeDaily("2026-12-31"), w => { },
                         got => Assert.Equal("2026-12-31", got.UntilDate));

    private void SaveRoundTrip(Reminder seed, Action<ReminderEditorWindow> edit, Action<Reminder> assert)
        => _host.Invoke(() =>
        {
            Reminder? result = null;
            var w = new ReminderEditorWindow(seed);
            w.WindowStartupLocation = WindowStartupLocation.Manual;
            w.Left = -32000; w.Top = -32000; w.ShowActivated = false;

            // 在 ShowDialog 进去之前把改动做完，再挂一个泵：模态消息循环里 Sleep 是不转的。
            edit(w);
            var t = new DispatcherTimer(DispatcherPriority.Normal, Dispatcher.CurrentDispatcher)
            { Interval = TimeSpan.FromMilliseconds(200) };
            t.Tick += (_, _) =>
            {
                t.Stop();
                var ok = FindFirst<Button>(w, b => b.IsDefault);
                Assert.NotNull(ok);           // 找不到默认按钮=这扇窗的页脚变了形
                ok!.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                result = w.Result;
            };
            t.Start();
            w.ShowDialog();
            t.Stop();
            Assert.NotNull(result);           // 没走到确定=被一条校验框拦住了
            assert(result!);
        });

    private static T? FindFirst<T>(DependencyObject root, Func<T, bool> pred) where T : FrameworkElement
    {
        int n = System.Windows.Media.VisualTreeHelper.GetChildrenCount(root);
        for (int i = 0; i < n; i++)
        {
            var c = System.Windows.Media.VisualTreeHelper.GetChild(root, i);
            if (c is T t && pred(t)) return t;
            var r = FindFirst(c, pred);
            if (r != null) return r;
        }
        return null;
    }
}
