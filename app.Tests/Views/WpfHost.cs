using System;
using System.Runtime.ExceptionServices;
using System.Threading;
using System.Windows;
using System.Windows.Threading;
using Xunit;
using Application = System.Windows.Application;

namespace Clockwork.Views;

/// <summary>
/// 一个专属的 WPF 宿主：一个 Application + 一条常驻的 STA 线程。
///
/// **为什么需要它。** 两件事同时成立才需要这个：
///   · WPF 控件必须在 STA 线程上构造，而 xunit 的测试线程是 MTA；
///   · 一个 AppDomain 里只能 new 一个 System.Windows.Application（第二个直接抛），
///     而主题（Theme.xaml + 调色板）是靠 Application.Resources 里的合并字典生效的。
///
/// **为什么必须是「常驻线程 + 用完销毁」。** Application 的 Dispatcher 属于创建它的那条线程。
/// 那条线程一死，Application.Current 还挂着，却指向一个死掉的 Dispatcher——
/// 之后全进程再碰 WPF 都是「调用线程无法访问此对象，因为另一个线程拥有该对象」。
/// 这个坑踩过一次：把 Application 建在一次性线程上，菜单布局测试全红，
/// 而错在测试基础设施上，不是被测代码上。
///
/// **销毁必须从别的线程调 Shutdown。** Shutdown() 要让 Dispatcher.Run() 退出才算完；
/// 在拥有者线程上直接调（而那个线程上没有消息循环）不会真正结束，Application.Current 也就不清。
/// 故 Dispose 里从当前线程 Dispatcher.Invoke 过去调，再 join 那条线程。
/// </summary>
public sealed class WpfHost : IDisposable
{
    private readonly Thread _thread;
    private Application? _app;

    /// <summary>宿主线程的 Dispatcher。所有 WPF 操作都得 Dispatcher.Invoke 过去做。</summary>
    public Dispatcher Dispatcher { get; }

    public WpfHost()
    {
        var ready = new ManualResetEventSlim(false);
        Dispatcher? dispatcher = null;

        _thread = new Thread(() =>
        {
            var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
            app.Resources.MergedDictionaries.Add(new ResourceDictionary
            {
                Source = new Uri("pack://application:,,,/Clockwork;component/Palette.Dark.xaml"),
            });
            app.Resources.MergedDictionaries.Add(new ResourceDictionary
            {
                Source = new Uri("pack://application:,,,/Clockwork;component/Theme.xaml"),
            });
            _app = app;
            dispatcher = Dispatcher.CurrentDispatcher;
            ready.Set();
            Dispatcher.Run();   // 常驻：这条线程一死，Application 的 Dispatcher 就成了死线程
        })
        { IsBackground = true, Name = "cw-wpf-host" };
        _thread.SetApartmentState(ApartmentState.STA);
        _thread.Start();
        ready.Wait();
        Dispatcher = dispatcher ?? throw new InvalidOperationException("WPF 宿主线程没起来");
    }

    /// <summary>在宿主线程上做一件事，并把异常原样带回调用方。</summary>
    public void Invoke(Action body)
    {
        ExceptionDispatchInfo? error = null;
        Dispatcher.Invoke(() =>
        {
            try { body(); }
            catch (Exception ex) { error = ExceptionDispatchInfo.Capture(ex); }
        });
        error?.Throw();
    }

    internal static bool? DriveModal(Window root, Action<Action<Action>> script, TimeSpan timeout,
        Action<BrandDialog>? respond = null)
    {
        var existing = Application.Current.Windows.Cast<Window>().ToHashSet();
        var pending = new List<DispatcherOperation>();
        var previous = BrandDialog.Rehearse;
        Exception? failure = null;

        void CloseChain()
        {
            foreach (var operation in pending) operation.Abort();
            // Closing the owner also dismisses editors that would cancel a direct Close().
            root.Close();
            // A failed script can leave an ownerless dialog in the shared WPF host.
            foreach (var window in Application.Current.Windows.Cast<Window>()
                .Where(window => window != root && !existing.Contains(window)).Reverse().ToArray())
                window.Close();
        }

        void Queue(Action action) => pending.Add(root.Dispatcher.BeginInvoke(() =>
        {
            try { action(); }
            catch (Exception error) { failure ??= error; CloseChain(); }
        }, DispatcherPriority.Background));

        BrandDialog.Rehearse = dialog => Queue(() =>
        {
            if (respond == null) throw new InvalidOperationException($"Unexpected dialog: {dialog.Title}");
            respond(dialog);
        });
        var guard = new DispatcherTimer { Interval = timeout };
        guard.Tick += (_, _) => { guard.Stop(); failure ??= new TimeoutException("Modal test script did not finish"); CloseChain(); };
        root.ShowActivated = false;
        root.WindowStartupLocation = WindowStartupLocation.Manual;
        root.Left = root.Top = -10000;
        try
        {
            Queue(() => script(Queue));
            guard.Start();
            var result = root.ShowDialog();
            Assert.Null(failure);
            return result;
        }
        finally
        {
            guard.Stop();
            BrandDialog.Rehearse = previous;
            CloseChain();
        }
    }

    internal static IEnumerable<DependencyObject> Descendants(DependencyObject root)
    {
        yield return root;
        for (int i = 0; i < System.Windows.Media.VisualTreeHelper.GetChildrenCount(root); i++)
            foreach (var child in Descendants(System.Windows.Media.VisualTreeHelper.GetChild(root, i))) yield return child;
    }

    internal static void ChooseMenu(System.Windows.Controls.Button button, params string[] path)
    {
        button.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
        var menu = PresentationSource.CurrentSources.OfType<System.Windows.Interop.HwndSource>()
            .Where(source => source.RootVisual != null).SelectMany(source => Descendants(source.RootVisual))
            .OfType<System.Windows.Controls.ContextMenu>().Single(menu => menu.PlacementTarget == button && menu.IsOpen);
        try
        {
            System.Windows.Controls.ItemsControl parent = menu;
            foreach (var label in path)
                parent = parent.Items.OfType<System.Windows.Controls.MenuItem>().Single(item => Equals(item.Header, label));
            menu.IsOpen = false;
            parent.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.MenuItem.ClickEvent));
        }
        finally { menu.IsOpen = false; }
    }

    internal static void TypeKeyCombo(System.Windows.Controls.TextBox box, string combo)
    {
        box.RaiseEvent(new System.Windows.Input.MouseButtonEventArgs(System.Windows.Input.Mouse.PrimaryDevice, 0, System.Windows.Input.MouseButton.Left)
            { RoutedEvent = System.Windows.Controls.Control.MouseDoubleClickEvent });
        Assert.False(box.IsReadOnly);
        box.Text = combo;
        box.RaiseEvent(new System.Windows.Input.KeyEventArgs(System.Windows.Input.Keyboard.PrimaryDevice, PresentationSource.FromVisual(box)!, 0, System.Windows.Input.Key.Enter)
            { RoutedEvent = System.Windows.Input.Keyboard.PreviewKeyDownEvent });
    }

    public void Dispose()
    {
        var app = _app;
        if (app != null)
        {
            // 从别的线程调 Shutdown：它要让 Dispatcher.Run() 退出，才算真的收尾。
            try { app.Dispatcher.Invoke(() => app.Shutdown()); } catch { }
            _thread.Join(3000);
        }
        _app = null;
    }
}

/// <summary>整套测试共用的那一个 WPF 宿主（测试类打 [Collection("WPF")] 就拿到它）。</summary>
//
// 为什么必须**共用**而不是每类一份：上面那条注释写着「一个 AppDomain 里只能 new 一个 Application，
// 第二个直接抛」——那么「每个类一个宿主」的形状最多只容得下一个用它的类。
// 两个类同时在场时，第二个的宿主在构造里抛 InvalidOperationException：
// MTP 把它记成一条**错误**、不计进「失败用例」，而整个运行从那里往后一条都不再执行
// （实测：套件共有 3193 条，跑到第二扇 WpfHost 宿主为止只报了 1368 条，剩下的静默没跑）。
// 报告里的「失败: 0」于是成了假绿——它没说有多少条根本没轮到。
[CollectionDefinition("WPF")]
public sealed class WpfHostCollection : ICollectionFixture<WpfHost>
{
    // 这个类不带任何逻辑：xUnit 只用它把 WpfHost 声明成集合级 fixture。
}
