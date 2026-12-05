using System.Reflection;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Clockwork.Core;
using Clockwork.Views;
using CheckBox = System.Windows.Controls.CheckBox;
using ComboBox = System.Windows.Controls.ComboBox;
using FlowDirection = System.Windows.FlowDirection;
using Point = System.Windows.Point;

namespace Clockwork.Tests.Views;

[Collection("WPF")]
public class CommonActionEditorTests(WpfHost host)
{
    [Theory]
    [InlineData("zh-CN")]
    [InlineData("en")]
    [InlineData("de")]
    [InlineData("ar")]
    public void Common_action_dialogs_keep_the_save_button_inside_the_monitor(string language)
        => host.Invoke(() =>
        {
            var oldCulture = CultureInfo.CurrentUICulture;
            CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo(language);
            try
            {
                var (action, reminder) = ScenarioTemplates.Instantiate(ScenarioTemplates.All().First(s => s.Key == "shutdown"));
                var close = (ActionProgram)ScenarioTemplates.All().First(s => s.Key == "closeProgram").Action.Content;
                // Construct on demand so an assertion cannot leave later, unshown windows in Application.Windows.
                foreach (var create in new Func<Window>[] { () => new ScenarioWindow(() => new() { Actions = [action] }) { Width = 520, Height = 392 },
                    () => new ActionCombineWindow([]) { Width = 460, Height = 320 },
                    () => { var picker = ActionCombineWindow.ForTask(new() { Actions = [action] }, [action.Id]);
                        picker.Width = 460; picker.Height = 320; return picker; },
                    () => new ActionProgramWindow((ActionProgram)action.Content), () => new ReminderEditorWindow(null),
                    () =>
                    {
                        var task = new ReminderEditorWindow(null, actions: new()) { Width = 560, Height = 400 };
                        task.ActLibrary.IsChecked = true;
                        return task;
                    },
                    () =>
                    {
                        var task = new ReminderEditorWindow(null, actions: new()) { Width = 560, Height = 400 };
                        task.ActLibrary.IsChecked = true;
                        task.PickTaskActionsButton.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
                        return task;
                    },
                    () =>
                    {
                        var task = new ReminderEditorWindow(null, actions: new()) { Width = 560, Height = 400 };
                        task.ActLibrary.IsChecked = true;
                        task.NewProgramButton.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
                        task.SnapshotLaunchEditor.TargetBox.Text = "notepad.exe";
                        task.SnapshotLaunchEditor.ArgumentsBox.Text = "notes.txt";
                        task.AppendUrlStep.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
                        task.LaunchSteps.AddWait.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
                        task.LaunchSteps.AddFolder.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
                        return task;
                    },
                    () => new ReminderEditorWindow(reminder), () => new ActionProgramWindow(close),
                    () => new ActionTemplateEditorWindow(ActionTemplates.BuiltIn("typeLines"), new()) })
                {
                    var window = create();
                    try
                    {
                        window.FlowDirection = CultureInfo.CurrentUICulture.TextInfo.IsRightToLeft ? FlowDirection.RightToLeft : FlowDirection.LeftToRight;
                        window.ShowActivated = false;
                        window.WindowStartupLocation = WindowStartupLocation.CenterScreen;
                        window.Show();
                        window.Dispatcher.Invoke(() => { }, DispatcherPriority.Loaded);
                        window.UpdateLayout();
                        var button = window is ActionProgramWindow ? (System.Windows.Controls.Button)window.FindName("SaveProgramButton") : Descendants(window).OfType<System.Windows.Controls.Button>().Single(b => b.IsDefault);
                        Assert.True(button.IsVisible);
                        Assert.True(button.ActualHeight > 0);
                        var work = System.Windows.Forms.Screen.FromHandle(new WindowInteropHelper(window).Handle).WorkingArea;
                        var start = button.PointToScreen(new Point(0, 0));
                        var end = button.PointToScreen(new Point(button.ActualWidth, button.ActualHeight));
                        Assert.True(Math.Min(start.X, end.X) >= work.Left && Math.Max(start.X, end.X) <= work.Right
                            && start.Y >= work.Top && end.Y <= work.Bottom,
                            $"{language} {window.GetType().Name}: save button {start}..{end} outside {work}; window={window.Left},{window.Top} {window.ActualWidth}x{window.ActualHeight}, dpi={VisualTreeHelper.GetDpi(window)}, cap={window.MaxHeight}");
                    }
                    finally { window.Close(); }
                }
            }
            finally { CultureInfo.CurrentUICulture = oldCulture; }
        });

    private static IEnumerable<DependencyObject> Descendants(DependencyObject parent)
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i);
            yield return child;
            foreach (var descendant in Descendants(child)) yield return descendant;
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Combine_from_a_filtered_library_keeps_checked_actions_and_reviews_only_the_confirmed_order(bool confirm)
        => host.Invoke(() =>
        {
            var document = new ActionLibraryDocument { Actions = [
                new() { Id = "a", Name = "Mail", Content = new UrlOperation { Url = "https://example.com/mail" } },
                new() { Id = "b", Name = "Calendar", Content = new UrlOperation { Url = "https://example.com/calendar" } }] };
            var reviewed = new List<ActionDefinition>();
            var config = new RootConfig();
            config.Settings.Language = Clockwork.I18n.Languages.Normalize(CultureInfo.CurrentUICulture.Name);
            var main = new MainWindow(config, () => Assert.Fail("Unexpected config write"), startupCatalog: () => document,
                saveStartup: _ => Assert.Fail("Unexpected library write"), editAction: (_, draft) => reviewed.Add(draft!)) { AllowClose = true };
            WpfHost.DriveModal(main, queue =>
            {
                main.Tabs.SelectedItem = main.TabActions;
                main.ActionSearch.Text = confirm ? "Mail" : "No match";
                main.GridGroup.SelectedIndex = confirm ? 0 : -1;
                Assert.True(main.GCombine.IsEnabled);
                queue(() =>
                {
                    var picker = main.OwnedWindows.OfType<ActionCombineWindow>().Single();
                    Assert.Equal(confirm ? new[] { "a" } : Array.Empty<string>(), picker.OrderedIds);
                    Assert.False(picker.OkBtn.IsEnabled);
                    Assert.Equal(2, picker.Library.Items.Count);
                    picker.SearchBox.Text = "Calendar";
                    picker.UpdateLayout();
                    Assert.Single(picker.Library.Items);
                    var check = Descendants(picker.Library).OfType<CheckBox>().Single();
                    Assert.Contains(Descendants(check).OfType<TextBlock>(), label => label.Text == "Calendar");
                    ((IToggleProvider)new CheckBoxAutomationPeer(check)).Toggle();
                    picker.SearchBox.Text = "No match";
                    Assert.Equal(Visibility.Visible, picker.EmptyHint.Visibility);
                    Assert.Equal(confirm, picker.OkBtn.IsEnabled);
                    if (confirm)
                    {
                        picker.Uncheck.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
                        Assert.False(picker.OkBtn.IsEnabled);
                        picker.SearchBox.Text = "Calendar";
                        picker.UpdateLayout();
                        check = Descendants(picker.Library).OfType<CheckBox>().Single();
                        Assert.False(check.IsChecked);
                        ((IToggleProvider)new CheckBoxAutomationPeer(check)).Toggle();
                        picker.MoveUp.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
                        Assert.False(picker.MoveUp.IsEnabled);
                        Assert.True(picker.MoveDown.IsEnabled);
                        Assert.Equal(new[] { "b", "a" }, picker.OrderedIds);
                        picker.OkBtn.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
                    }
                    else
                    {
                        picker.SearchBox.Text = "Mail";
                        picker.UpdateLayout();
                        check = Descendants(picker.Library).OfType<CheckBox>().Single();
                        ((IToggleProvider)new CheckBoxAutomationPeer(check)).Toggle();
                        Assert.True(picker.OkBtn.IsEnabled);
                        picker.Close();
                    }
                });
                main.GCombine.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
                if (confirm)
                {
                    var program = Assert.IsType<ActionProgram>(Assert.Single(reviewed).Content);
                    Assert.Equal(new[] { "b", "a" }, program.Steps.Select(step => step.Inputs["actionId"].Value));
                }
                else Assert.Empty(reviewed);
                Assert.Empty(document.TrayActions);
                Assert.Equal(new[] { "a", "b" }, document.Actions.Select(action => action.Id));
                main.Close();
            }, TimeSpan.FromSeconds(10));
        });

    [Theory]
    [InlineData("shutdown", true)][InlineData("shutdown", false)][InlineData("openProgram", true)][InlineData("openSite", true)][InlineData("closeProgram", true)]
    public void Common_action_entry_commits_only_the_accepted_private_snapshot(string key, bool save) => host.Invoke(() =>
    {
        var config = new RootConfig { Settings = new() { Language = CultureInfo.CurrentUICulture.Name } }; int writes = 0;
        var main = new MainWindow(config, () => writes++) { AllowClose = true, ShowActivated = false, WindowStartupLocation = WindowStartupLocation.Manual, Left = -10000 };
        var scenario = ScenarioTemplates.All().Single(s => s.Key == key); Exception? error = null;
        var previousRehearsal = BrandDialog.Rehearse;
        BrandDialog.Rehearse = dialog => dialog.Dispatcher.BeginInvoke(() => {
            error ??= new InvalidOperationException("Unexpected validation dialog in scenario workflow"); dialog.Close();
            dialog.Dispatcher.BeginInvoke(() => { foreach (var task in System.Windows.Application.Current.Windows.OfType<ReminderEditorWindow>().ToArray()) task.Close(); });
        });
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(50) }; var elapsed = System.Diagnostics.Stopwatch.StartNew();
        timer.Tick += (_, _) => {
            try {
                if (elapsed.Elapsed > TimeSpan.FromSeconds(10)) throw new TimeoutException("Scenario dialog chain did not finish");
                var windows = System.Windows.Application.Current.Windows.Cast<Window>().Where(w => w.IsVisible).ToArray();
                if (windows.OfType<ScenarioWindow>().FirstOrDefault() is { } chooser) {
                    ((System.Windows.Controls.TextBox)chooser.FindName("SearchBox")).Text = scenario.Name;
                    typeof(ScenarioWindow).GetMethod("Ok_Click", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(chooser, [chooser, new RoutedEventArgs()]);
                } else if (windows.OfType<ActionProgramWindow>().FirstOrDefault() is { } program) {
                    Assert.Equal(1, ((System.Windows.Controls.TabControl)program.FindName("ProgramTabs")).SelectedIndex);
                    var grid = (System.Windows.Controls.DataGrid)program.FindName("VariablesGrid"); grid.Items.OfType<ActionVariable>().Single(v => v.Name == "process").DefaultValue = "notepad";
                    typeof(ActionProgramWindow).GetMethod("SaveProgram", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(program, [program, new RoutedEventArgs()]);
                } else if (windows.OfType<ReminderEditorWindow>().FirstOrDefault() is { } editor) {
                    timer.Stop();
                    if (!save) { editor.Close(); return; }
                    ((System.Windows.Controls.TextBox)editor.FindName("TimeBox")).Text = "22:30";
                    if (scenario.RecurType == "once") ((System.Windows.Controls.TextBox)editor.FindName("OnceDateBox")).Text = ReminderEngine.DateKey(DateTime.Today.AddDays(1));
                    if (key == "openSite") ((System.Windows.Controls.TextBox)editor.FindName("SnapshotUrlBox")).Text = "https://example.com";
                    if (key == "openProgram") ((ActionLaunchEditor)editor.FindName("SnapshotLaunchEditor")).TargetBox.Text = "notepad.exe";
                    typeof(ReminderEditorWindow).GetMethod("Ok_Click", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(editor, [editor, new RoutedEventArgs()]);
                }
            } catch (Exception failure) { error = failure; timer.Stop(); foreach (var window in System.Windows.Application.Current.Windows.Cast<Window>().Where(w => w != main).ToArray()) window.Close(); }
        };
        try {
            main.Show(); timer.Start(); typeof(MainWindow).GetMethod("RScenario_Click", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(main, [main, new RoutedEventArgs()]);
            Assert.Null(error);
            if (save) {
                Assert.True(writes > 0); var reminder = Assert.Single(config.Reminders); Assert.Equal("22:30", reminder.Time);
                Assert.NotNull(reminder.LibraryAction?.Snapshot);
            } else { Assert.Empty(config.Reminders); Assert.Equal(0, writes); }
        } finally { timer.Stop(); BrandDialog.Rehearse = previousRehearsal; main.Close(); }
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Library_picker_in_the_scenario_window_creates_a_shared_target_or_returns_to_the_chooser(bool cancel) => host.Invoke(() =>
    {
        var action = new ActionDefinition { Name = "My report", Content = new UrlOperation { Url = "https://example.org" } };
        var window = new ScenarioWindow(() => new() { Actions = [action] });
        bool? accepted = WpfHost.DriveModal(window, queue => {
            window.SearchBox.Text = Clockwork.I18n.Strings.Get("Startup_Add");
            Assert.Single(window.List.Items.Cast<object>());
            Assert.True(window.PickLibraryButton.IsVisible);
            queue(() => {
                var picker = window.OwnedWindows.OfType<ActionSelectWindow>().Single();
                picker.SetFilter("report");
                if (cancel) picker.Close(); else picker.ChooseVisible(0);
            });
            window.PickLibraryButton.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
            if (cancel) { Assert.True(window.IsVisible); window.Close(); }
        }, TimeSpan.FromSeconds(6));
        if (cancel) { Assert.NotEqual(true, accepted); Assert.Null(window.Selected); return; }
        Assert.True(accepted); Assert.NotNull(window.Selected);
        var reminder = ScenarioTemplates.Instantiate(window.Selected).Reminder;
        Assert.Equal(action.Id, reminder.LibraryAction!.ActionId); Assert.Null(reminder.LibraryAction.Snapshot);
    });

    [Fact]
    public void Scenario_search_filters_selects_the_visible_action_and_handles_no_matches()
        => host.Invoke(() =>
        {
            var oldCulture = CultureInfo.CurrentUICulture;
            CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo("zh-CN");
            var window = new ScenarioWindow();
            try
            {
                window.ShowActivated = false;
                window.WindowStartupLocation = WindowStartupLocation.Manual;
                window.Left = -10000;
                window.Show();
                var search = (System.Windows.Controls.TextBox)window.FindName("SearchBox");
                var list = (System.Windows.Controls.ListBox)window.FindName("List");
                var ok = (System.Windows.Controls.Button)window.FindName("OkBtn");
                var hint = (FrameworkElement)window.FindName("EmptyHint");
                int total = list.Items.Count;
                search.Text = "静音";
                window.UpdateLayout();
                Assert.Equal(3, list.Items.Count);
                Assert.True(ok.IsEnabled);
                Assert.True(list.SelectedIndex >= 0);
                search.Text = "no-such-action-12345";
                window.UpdateLayout();
                Assert.Empty(list.Items.Cast<object>());
                Assert.False(ok.IsEnabled);
                Assert.Equal(Visibility.Visible, hint.Visibility);
                search.Text = "";
                window.UpdateLayout();
                Assert.Equal(total, list.Items.Count);
                Assert.False(ok.IsEnabled);
                var power = (System.Windows.Controls.ComboBox)window.FindName("PowerChoice");
                Assert.Equal(6, power.Items.Count);
                search.Text = "定时重启";
                Assert.Single(list.Items.Cast<object>());
                Assert.Equal("restart", Assert.IsType<ScenarioTemplates.Scenario>(power.SelectedItem).Key);
                Assert.True(ok.IsEnabled);
                power.SelectedIndex = 3;
                Assert.Equal("hibernate", Assert.IsType<ScenarioTemplates.Scenario>(power.SelectedItem).Key);
                search.Text = "关闭软件";
                window.UpdateLayout();
                Assert.Single(list.Items.Cast<object>());
                window.Dispatcher.BeginInvoke(() =>
                    typeof(ScenarioWindow).GetMethod("Ok_Click", BindingFlags.Instance | BindingFlags.NonPublic)!
                        .Invoke(window, [window, new RoutedEventArgs()]), DispatcherPriority.ApplicationIdle);
                window.Hide();
                window.ShowDialog();
                Assert.Equal("closeProgram", window.Selected?.Key);
            }
            finally { window.Close(); CultureInfo.CurrentUICulture = oldCulture; }
        });
}
